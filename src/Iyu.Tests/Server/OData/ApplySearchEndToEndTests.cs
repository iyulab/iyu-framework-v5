using System.Net;
using System.Text.Json;
using Iyu.MainServer;
using Iyu.Server.OData;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.Server.OData;

/// <summary>
/// <c>$apply=search(…)/…</c> narrows the rows by the rule the set's <c>$search</c> applies before the rest of the apply
/// runs — a total over the rows a list shows for a search. The same rule means the same rows: the searched properties,
/// the step into a searchable reference, a reference the caller may not read left out, and a property read policy that
/// refuses the search.
/// </summary>
public class ApplySearchEndToEndTests
{
    private const string CustomersRead = "customers.read";

    private static async Task<WebApplication> StartOrdersAsync()
    {
        var dbName = "apply-search-" + Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, HeaderClaimAuthHandler>("Test", null);
        builder.Services.AddAuthorization(o => o.AddPolicy(CustomersRead, p => p.RequireClaim("perm", CustomersRead)));
        builder.Services.AddIyuMainServer<RefContext>(
            configureDb: db => db.UseInMemoryDatabase(dbName),
            configure: options =>
            {
                options.ControllerAssemblies.Add(typeof(RefOrdersController).Assembly);
                options.ODataModel.AddEntityPair<RefOrderExt, RefOrder>("RefOrders");
                options.ODataModel.AddEntityPair<RefCustomerExt, RefCustomer>("RefCustomers");
                options.Authorize<RefCustomerExt>(read: CustomersRead);
            });
        var app = builder.Build();
        app.UseAuthentication();
        app.UseIyuMainServer();
        await app.StartAsync();

        using var scope = app.Services.CreateScope();
        var ctx = scope.ServiceProvider.GetRequiredService<RefContext>();
        var acme = Guid.NewGuid();
        var other = Guid.NewGuid();
        ctx.CustomersExt.Add(new RefCustomerExt { Id = acme, Name = "ACME Corp" });
        ctx.CustomersExt.Add(new RefCustomerExt { Id = other, Name = "Globex" });
        // Two rows say "wrong" in their own text, one only through its customer, one neither.
        ctx.OrdersExt.Add(new RefOrderExt { Id = Guid.NewGuid(), Note = "wrong size", CustomerId = other });
        ctx.OrdersExt.Add(new RefOrderExt { Id = Guid.NewGuid(), Note = "wrong colour, acme", CustomerId = other });
        ctx.OrdersExt.Add(new RefOrderExt { Id = Guid.NewGuid(), Note = "fine", CustomerId = acme });
        ctx.OrdersExt.Add(new RefOrderExt { Id = Guid.NewGuid(), Note = "fine", CustomerId = other });
        await ctx.SaveChangesAsync();
        return app;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, string Raw, string? Excluded)> GetAsync(
        WebApplication app, string query, string? perm = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/$data/RefOrders?" + query);
        request.Headers.Add("X-Test-Perm", perm ?? "anyone");
        using var response = await app.GetTestServer().CreateClient().SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        var excluded = response.Headers.TryGetValues(IyuStringSearchBinder.ExcludedHeader, out var v) ? string.Join(",", v) : null;
        return (response.StatusCode, raw.Length > 0 ? JsonDocument.Parse(raw).RootElement.Clone() : default, raw, excluded);
    }

    private static async Task<int> ListedAsync(WebApplication app, string search, string? perm = null)
    {
        var (status, body, raw, _) = await GetAsync(app, $"$search={search}&$count=true&$top=0", perm);
        Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {raw}");
        return body.GetProperty("@odata.count").GetInt32();
    }

    private static async Task<int> CountedAsync(WebApplication app, string apply, string? perm = null)
    {
        var (status, body, raw, _) = await GetAsync(app, "$apply=" + apply, perm);
        Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {raw}");
        var rows = body.GetProperty("value");
        return rows.GetArrayLength() == 0 ? 0 : rows[0].GetProperty("n").GetInt32();
    }

    [Theory]
    [InlineData("wrong", null)]
    [InlineData("acme", null)]
    [InlineData("acme", CustomersRead)]
    [InlineData("\"wrong colour\"", null)]
    [InlineData("wrong NOT size", null)]
    public async Task A_total_counts_the_rows_the_list_shows_for_the_same_search(string search, string? perm)
    {
        var app = await StartOrdersAsync();
        try
        {
            var listed = await ListedAsync(app, search, perm);
            var counted = await CountedAsync(app, $"search({search})/aggregate($count as n)", perm);
            Assert.Equal(listed, counted);
            Assert.True(listed > 0);
        }
        finally { await app.DisposeAsync(); }
    }

    /// <summary>The reference is followed for the caller who may read the customers and left out — and named — for one who may not.</summary>
    [Fact]
    public async Task A_reference_the_caller_may_not_read_is_left_out_and_named_as_the_list_names_it()
    {
        var app = await StartOrdersAsync();
        try
        {
            Assert.Equal(2, await CountedAsync(app, "search(acme)/aggregate($count as n)", CustomersRead));
            Assert.Equal(1, await CountedAsync(app, "search(acme)/aggregate($count as n)"));

            var (_, _, _, excluded) = await GetAsync(app, "$apply=search(acme)/aggregate($count as n)");
            Assert.Equal("Customer", excluded);
        }
        finally { await app.DisposeAsync(); }
    }

    [Fact]
    public async Task Search_and_filter_steps_narrow_the_rows_before_a_grouping()
    {
        var app = await StartOrdersAsync();
        try
        {
            Assert.Equal(1, await CountedAsync(app, "filter(contains(Note,'size'))/search(wrong)/aggregate($count as n)"));
            Assert.Equal(1, await CountedAsync(app, "search(wrong)/filter(contains(Note,'size'))/aggregate($count as n)"));

            var (status, body, raw, _) = await GetAsync(app, "$apply=search(wrong)/groupby((Note),aggregate($count as n))");
            Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {raw}");
            Assert.Equal(2, body.GetProperty("value").GetArrayLength());

            // On its own the search returns the rows it selects.
            (status, body, raw, _) = await GetAsync(app, "$apply=search(wrong)");
            Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {raw}");
            Assert.Equal(2, body.GetProperty("value").GetArrayLength());

            // The option without its dollar sign is the same option.
            (status, body, raw, _) = await GetAsync(app, "apply=search(wrong)/aggregate($count as n)");
            Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {raw}");
            Assert.Equal(2, body.GetProperty("value")[0].GetProperty("n").GetInt32());
        }
        finally { await app.DisposeAsync(); }
    }

    [Theory]
    [InlineData("groupby((Note))/search(wrong)")]
    [InlineData("aggregate($count as n)/search(wrong)")]
    [InlineData("search()/aggregate($count as n)")]
    [InlineData("search(\"unclosed)/aggregate($count as n)")]
    public async Task A_search_that_is_not_a_leading_step_or_not_a_search_is_refused_as_an_invalid_query(string apply)
    {
        var app = await StartOrdersAsync();
        try
        {
            var (status, body, raw, _) = await GetAsync(app, "$apply=" + Uri.EscapeDataString(apply));
            Assert.True(status == HttpStatusCode.BadRequest, $"{(int)status}: {raw}");
            Assert.Equal(ODataErrorCodes.InvalidQuery, body.GetProperty("error").GetProperty("code").GetString());
        }
        finally { await app.DisposeAsync(); }
    }

    /// <summary>
    /// A search tests every property of the set, so a caller held off one of them by a property read policy is refused a
    /// <c>$search</c> — and the same search inside <c>$apply</c>, which would otherwise count the rows a guess matches.
    /// </summary>
    [Fact]
    public async Task A_caller_refused_a_search_by_a_property_read_policy_is_refused_it_inside_apply_too()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, HeaderClaimAuthHandler>("Test", null);
        builder.Services.AddAuthorization(o => o.AddPolicy("names.read", p => p.RequireClaim("perm", "names.read")));
        var dbName = "apply-search-policy-" + Guid.NewGuid().ToString("N");
        builder.Services.AddIyuMainServer<ReachContext>(
            configureDb: db => db.UseInMemoryDatabase(dbName),
            configure: options =>
            {
                options.ControllerAssemblies.Add(typeof(ReachTeamsController).Assembly);
                options.ODataModel.AddEntityPair<ReachPersonExt, ReachPerson>("ReachPeople");
                options.ODataModel.AddEntityPair<ReachSiteExt, ReachSite>("ReachSites");
                options.ODataModel.AddEntityPair<ReachTeamExt, ReachTeam>("ReachTeams");
                options.ODataModel.AddEntityPair<ReachTaskExt, ReachTask>("ReachTasks");
                options.AuthorizeProperty<ReachPersonExt>(x => x.Name, "names.read");
            });
        var app = builder.Build();
        app.UseAuthentication();
        app.UseIyuMainServer();
        await app.StartAsync();
        try
        {
            async Task<HttpStatusCode> StatusAsync(string query, string perm)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/$data/ReachPeople?" + query);
                request.Headers.Add("X-Test-Perm", perm);
                using var response = await app.GetTestServer().CreateClient().SendAsync(request);
                return response.StatusCode;
            }

            var listed = await StatusAsync("$search=Kim", "something.else");
            Assert.True(listed is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, $"$search answered {(int)listed}");
            Assert.Equal(listed, await StatusAsync("$apply=search(Kim)/aggregate($count as n)", "something.else"));

            // Without a search the same aggregation is not a test of the name.
            Assert.Equal(HttpStatusCode.OK, await StatusAsync("$apply=aggregate($count as n)", "something.else"));
            Assert.Equal(HttpStatusCode.OK, await StatusAsync("$apply=search(Kim)/aggregate($count as n)", "names.read"));
        }
        finally { await app.DisposeAsync(); }
    }

    [Theory]
    [InlineData("search(a)/aggregate($count as n)", new[] { "search(a)", "aggregate($count as n)" })]
    [InlineData("filter(Name eq 'a/b')/search(\"x/y\")", new[] { "filter(Name eq 'a/b')", "search(\"x/y\")" })]
    [InlineData("filter(Name eq 'it''s/')/groupby((A/B))", new[] { "filter(Name eq 'it''s/')", "groupby((A/B))" })]
    [InlineData("search(\"say \\\"a/b\\\"\")", new[] { "search(\"say \\\"a/b\\\"\")" })]
    public void An_apply_is_split_at_the_slashes_between_its_steps_only(string apply, string[] steps)
        => Assert.Equal(steps, IyuApplySearchAttribute.Steps(apply));
}
