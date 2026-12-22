using System.Net;
using System.Text;
using Iyu.Lowline;
using Iyu.Lowline.EntityFrameworkCore;
using Iyu.MainServer.Identity;
using Iyu.Tests.Identity;
using Lowline;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.Lowline;

/// <summary>
/// The identity module's permission policies — which list the session cookie and the bearer scheme — named as forms' own
/// policies, for a person signed in with a session cookie.
/// </summary>
public sealed class IyuLowlineIdentityFormPolicyTests : IAsyncLifetime
{
    private const string Form =
        """{"form":{"fields":[{"name":"customer","kind":"choice","choices":["acme","globex"]},{"name":"colour","kind":"choice","choices":["red","blue"]}]}}""";

    private const string ProposeBody = """{"id":"new","values":{"customer":"acme"}}""";

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"iyu-lowline-{Guid.NewGuid():N}.db");
    private readonly OrderHook _order = new();
    private WebApplication? _app;
    private HttpClient _client = null!;
    private string _clientId = "";
    private string _clientSecret = "";

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            var forms = _app.Services.GetRequiredService<LowlineForms>();
            foreach (var form in new[] { "order", "quote" })
                await forms.WhenTunedAsync(new LowlineScope(form, "plant-a"));
            _client.Dispose();
            await _app.DisposeAsync();
        }
        SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    private async Task StartAsync(string? groupPolicy, string orderPolicy = "order.write")
    {
        var accounts = new FakeUserClaimsSource();
        accounts.Set("writer", "order.write");
        accounts.Set("lead", "order.admin");
        accounts.Set("quoter", "quote.write");
        accounts.Set("reader");

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IUserClaimsSource>(accounts);
        builder.Services.AddIyuIdentity(new IdentityTokenOptions { SigningKey = new string('k', 32) },
            permissionCatalog: ["order.write", "order.admin", "quote.write"],
            permissionImplications: [new PermissionImplication("order.admin", "order.write")]);
        var store = new FakeIdentityStore();
        (_clientId, _clientSecret, var hash) = ServiceClientSecrets.Generate();
        var toolOwner = store.AddUser("owner", "Owner", perms: ["order.write"]);
        store.AddClient(_clientId, hash, toolOwner, perms: ["order.write"]);
        accounts.Set(toolOwner.ToString(), "order.write");
        builder.Services.AddSingleton<IServiceClientStore>(store);
        builder.Services.AddIyuServiceClients();
        builder.Services.AddDbContext<LowlineTestDb>(o => o.UseSqlite($"Data Source={_file}"));
        builder.Services.AddIyuLowline<LowlineTestDb, LowlineTestRecord, LowlineTestTuning>(o =>
        {
            o.Engine.Form("order", Form);
            o.Engine.Form("quote", Form);
            o.Policy = groupPolicy;
            o.FormPolicies["order"] = orderPolicy;
            o.FormPolicies["quote"] = "quote.write";
        });
        builder.Services.AddScoped<ILowlineFormHook>(_ => _order);

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapPost("/sign-in", async (string who, HttpContext http, UserSessionService sessions)
            => await sessions.SignInAsync(http, who) ? Results.Ok() : Results.Unauthorized()).AllowAnonymous();
        _app.MapIyuLowline();
        await _app.StartAsync();
        using (var scope = _app.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<LowlineTestDb>().Database.EnsureCreated();
        _client = _app.GetTestClient();
    }

    private async Task<HttpStatusCode> ProposeAsync(string who, string form)
    {
        using var signIn = await _client.SendAsync(OidcStandIn.With(HttpMethod.Post, $"/sign-in?who={who}", ""));
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        var request = OidcStandIn.With(HttpMethod.Post, $"/lowline/{form}/propose", OidcStandIn.CookiesFrom(signIn),
            new StringContent(ProposeBody, Encoding.UTF8, "application/json"));
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var response = await _client.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task A_service_client_s_token_is_403_on_the_settle_route_and_nothing_is_read()
    {
        await StartAsync("order.write");
        _order.Save("r1", "tool", "plant-a", "acme", "red");
        string token;
        await using (var scope = _app!.Services.CreateAsyncScope())
            token = (await scope.ServiceProvider.GetRequiredService<ServiceClientTokenService>()
                .IssueClientCredentialsAsync(_clientId, _clientSecret, default)).AccessToken!;
        var request = new HttpRequestMessage(HttpMethod.Post, "/lowline/order/settle")
        {
            Content = new StringContent("""{"id":"r1","draft":null}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new("Bearer", token);

        using var response = await _client.SendAsync(request);
        using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        // The route's own refusal, not the policy's: the token holds the permission.
        Assert.Equal("machine_caller", body.RootElement.GetProperty("code").GetString());
        Assert.Equal(0, _order.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_permission_is_named_as_a_forms_policy_as_it_is(bool groupAsksForAPermission)
    {
        await StartAsync(groupAsksForAPermission ? "quote.write" : null);

        Assert.Equal(HttpStatusCode.Forbidden, await ProposeAsync("reader", "order"));
        if (!groupAsksForAPermission)
        {
            Assert.Equal(HttpStatusCode.OK, await ProposeAsync("writer", "order"));
            // A permission that implies the form's meets it.
            Assert.Equal(HttpStatusCode.OK, await ProposeAsync("lead", "order"));
            // Each form its own permission: the quote form's holder does not write orders.
            Assert.Equal(HttpStatusCode.Forbidden, await ProposeAsync("quoter", "order"));
            // ...and passes the quote form's policy (the form has no hook, so it is not found — after the policy, not by it).
            Assert.Equal(HttpStatusCode.NotFound, await ProposeAsync("quoter", "quote"));
        }
        else
        {
            // The group asks for the quote permission and the order form for its own on top: holding one is not enough.
            Assert.Equal(HttpStatusCode.Forbidden, await ProposeAsync("writer", "order"));
            Assert.Equal(HttpStatusCode.Forbidden, await ProposeAsync("quoter", "order"));
        }
    }

    [Fact]
    public async Task The_same_permission_as_the_group_and_the_forms_policy_admits_its_holder()
    {
        await StartAsync("order.write");

        Assert.Equal(HttpStatusCode.OK, await ProposeAsync("writer", "order"));
        Assert.Equal(HttpStatusCode.OK, await ProposeAsync("lead", "order"));
        Assert.Equal(HttpStatusCode.Forbidden, await ProposeAsync("writer", "quote"));
        Assert.Equal(HttpStatusCode.Forbidden, await ProposeAsync("reader", "order"));
    }

    [Fact]
    public async Task The_session_cookie_policy_reads_the_request_and_as_a_forms_policy_is_met_by_nobody()
    {
        await StartAsync(null, IyuIdentityServiceCollectionExtensions.CookiePolicyName);

        Assert.Equal(HttpStatusCode.Forbidden, await ProposeAsync("writer", "order"));
    }
}
