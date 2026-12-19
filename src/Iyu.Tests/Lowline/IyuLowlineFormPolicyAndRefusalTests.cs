using Iyu.Lowline.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Iyu.Lowline;
using Lowline;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Iyu.Tests.Lowline;

/// <summary>
/// A form's own authorization policy, judged on the route the standard way, and the one place an application gives the
/// routes' refusals its own shape.
/// </summary>
public sealed class IyuLowlineFormPolicyAndRefusalTests : IAsyncLifetime
{
    private const string OrderForm =
        """{"form":{"fields":[{"name":"customer","kind":"choice","choices":["acme","globex"]},{"name":"colour","kind":"choice","choices":["red","blue"]}]}}""";

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"iyu-lowline-{Guid.NewGuid():N}.db");
    private readonly OrderHook _order = new();
    private readonly RecordingRefusals _refusals = new();
    private WebApplication? _app;
    private HttpClient _client = null!;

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

    private WebApplication Build(
        Action<IyuLowlineOptions>? configure = null,
        bool refusals = false,
        Action<IServiceCollection>? services = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddLogging();
        builder.Services.AddDbContext<LowlineTestDb>(o => o.UseSqlite($"Data Source={_file}"));
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, LowlineTestAuthHandler>("Test", null)
            .AddScheme<AuthenticationSchemeOptions, OtherSchemeHandler>("Other", null);
        builder.Services.AddAuthorization(o =>
        {
            o.AddPolicy("order.write", p => p.RequireClaim("perm", "order.write"));
            // One policy that tells the forms apart by the resource it is judged against.
            o.AddPolicy("quote-only", p => p.RequireAssertion(c => c.Resource is "quote"));
            // Permission policies that list the schemes to ask, as an identity module's do.
            o.AddPolicy("order.write.schemes", p => p.AddAuthenticationSchemes("Test", "Other").RequireClaim("perm", "order.write"));
            o.AddPolicy("order.write.other", p => p.AddAuthenticationSchemes("Other").RequireClaim("perm", "order.write"));
        });
        builder.Services.AddIyuLowline<LowlineTestDb, LowlineTestRecord, LowlineTestTuning>(o =>
        {
            o.Engine.Form("order", OrderForm);
            o.Engine.Form("quote", OrderForm);
            configure?.Invoke(o);
        });
        builder.Services.AddScoped<ILowlineFormHook>(_ => _order);
        builder.Services.AddScoped<ILowlineFormHook, QuoteHook>();
        if (refusals) builder.Services.AddSingleton<ILowlineRouteRefusals>(_refusals);
        services?.Invoke(builder.Services);
        return builder.Build();
    }

    private async Task StartAsync(
        Action<IyuLowlineOptions>? configure = null,
        bool refusals = false,
        Action<IServiceCollection>? services = null)
    {
        _app = Build(configure, refusals, services);
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapIyuLowline();
        await _app.StartAsync();
        using (var scope = _app.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<LowlineTestDb>().Database.EnsureCreated();
        _client = _app.GetTestClient();
    }

    private static HttpRequestMessage Post(string url, string json, string? user = "alice", string? perm = null, string contentType = "application/json")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, contentType) };
        if (user is not null) request.Headers.Add("X-Test-User", user);
        if (perm is not null) request.Headers.Add("X-Test-Perm", perm);
        return request;
    }

    private const string ProposeBody = """{"id":"new","values":{"customer":"acme"}}""";

    // ---- A form's own policy ----

    [Fact]
    public async Task A_caller_without_the_forms_policy_is_403_before_the_body_is_read_or_the_hook_asked()
    {
        await StartAsync(o => o.FormPolicies["order"] = "order.write");
        _order.Save("r1", "alice", "plant-a", "acme", "red");

        // The body does not read: had it been read first, this would be a 400.
        var propose = await _client.SendAsync(Post("/lowline/order/propose", "{"));
        var settle = await _client.SendAsync(Post("/lowline/order/settle", """{"id":"r1","draft":null}"""));

        Assert.Equal(HttpStatusCode.Forbidden, propose.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, settle.StatusCode);
        Assert.Equal(0, _order.Opens);
        Assert.Equal(0, _order.Reads);
    }

    [Fact]
    public async Task A_caller_with_the_forms_policy_gets_through()
    {
        await StartAsync(o => o.FormPolicies["order"] = "order.write");

        var response = await _client.SendAsync(Post("/lowline/order/propose", ProposeBody, perm: "order.write"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, _order.Opens);
    }

    [Fact]
    public async Task A_form_without_a_policy_of_its_own_is_not_narrowed_by_anothers()
    {
        await StartAsync(o => o.FormPolicies["order"] = "order.write");

        var response = await _client.SendAsync(Post("/lowline/quote/propose", ProposeBody));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_forms_policy_is_judged_with_the_form_as_its_resource()
    {
        await StartAsync(o =>
        {
            o.FormPolicies["order"] = "quote-only";
            o.FormPolicies["quote"] = "quote-only";
        });

        Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(Post("/lowline/order/propose", ProposeBody))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(Post("/lowline/quote/propose", ProposeBody))).StatusCode);
    }

    [Fact]
    public async Task A_form_policy_leaves_the_routes_own_requirement_in_place_for_a_caller_who_is_not_signed_in()
    {
        await StartAsync(o => o.FormPolicies["quote"] = "quote-only");

        var response = await _client.SendAsync(Post("/lowline/quote/propose", ProposeBody, user: null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_forms_policy_refusal_goes_through_the_hosts_authorization_result_handler()
    {
        await StartAsync(
            o => o.FormPolicies["order"] = "order.write",
            refusals: true,
            services: s => s.AddSingleton<IAuthorizationMiddlewareResultHandler, HostForbidden>());

        var response = await _client.SendAsync(Post("/lowline/order/propose", ProposeBody));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("host-forbidden", await response.Content.ReadAsStringAsync());
        // The same answer as the host's other 403s, so the refusal place does not see it.
        Assert.Empty(_refusals.Seen);
    }

    [Fact]
    public async Task A_settle_refused_by_the_forms_policy_goes_through_the_hosts_handler_before_the_record_is_read()
    {
        await StartAsync(
            o => o.FormPolicies["order"] = "order.write",
            refusals: true,
            services: s => s.AddSingleton<IAuthorizationMiddlewareResultHandler, HostForbidden>());
        _order.Save("r1", "alice", "plant-a", "acme", "red");

        var response = await _client.SendAsync(Post("/lowline/order/settle", """{"id":"r1","draft":null}"""));

        Assert.Equal("host-forbidden", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, _order.Reads);
        Assert.Empty(_refusals.Seen);
    }

    [Fact]
    public async Task A_permission_policy_that_lists_authentication_schemes_is_judged_by_its_requirements()
    {
        await StartAsync(o =>
        {
            o.Policy = "order.write.schemes";
            o.FormPolicies["order"] = "order.write.schemes";
            o.FormPolicies["quote"] = "quote-only";
        });

        var holder = await _client.SendAsync(Post("/lowline/order/propose", ProposeBody, perm: "order.write"));
        var quote = await _client.SendAsync(Post("/lowline/quote/propose", ProposeBody, perm: "order.write"));

        Assert.Equal(HttpStatusCode.OK, holder.StatusCode);
        Assert.Equal(HttpStatusCode.OK, quote.StatusCode);
    }

    [Fact]
    public async Task A_caller_without_a_scheme_listing_policys_permission_is_403()
    {
        await StartAsync(o => o.FormPolicies["order"] = "order.write.schemes");

        var response = await _client.SendAsync(Post("/lowline/order/propose", ProposeBody));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, _order.Opens);
    }

    [Fact]
    public async Task A_form_policy_never_signs_the_caller_in_again_by_the_schemes_it_lists()
    {
        // The group admits alice by the default scheme, without the permission. The form's policy lists a scheme that would
        // answer for the same request with a caller who holds it; asked again, that caller would get through.
        await StartAsync(o => o.FormPolicies["order"] = "order.write.other");
        var request = Post("/lowline/order/propose", ProposeBody);
        request.Headers.Add("X-Other-Perm", "order.write");

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, _order.Opens);
    }

    [Theory]
    [InlineData("form")]
    [InlineData("group")]
    public async Task A_policy_name_nobody_defined_stops_the_host(string where)
    {
        var app = Build(o =>
        {
            if (where == "form") o.FormPolicies["order"] = "order.wirte";
            else o.Policy = "order.wirte";
        });

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());

        Assert.Contains("order.wirte", refusal.Message);
        await app.DisposeAsync();
    }

    [Fact]
    public async Task A_policy_named_for_a_form_that_is_not_defined_stops_the_host()
    {
        var app = Build(o => o.FormPolicies["invoice"] = "order.write");

        var refusal = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync());

        Assert.Contains("invoice", refusal.Message);
        await app.DisposeAsync();
    }

    [Fact]
    public async Task A_form_policy_with_no_name_stops_the_host()
    {
        var app = Build(o => o.FormPolicies["order"] = " ");

        await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync());
        await app.DisposeAsync();
    }

    // ---- The application's refusal place ----

    [Fact]
    public async Task When_the_refusal_place_answers_null_the_route_answers_itself()
    {
        await StartAsync(refusals: true);
        _refusals.Answer = _ => null;
        _order.Closed.Add("theirs");

        var response = await _client.SendAsync(Post("/lowline/order/propose", """{"id":"theirs","values":{}}"""));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("record_not_found", await RefusalBody.CodeAsync(response));
        var seen = Assert.Single(_refusals.Seen);
        Assert.Equal(new LowlineRouteRefusal("propose", "order", LowlineRefusalKind.RecordNotFound, 404), seen);
    }

    /// <summary>The form element shows a refusal's <c>detail</c> to the person, so a route gives one only where it has something to tell them.</summary>
    [Theory]
    [InlineData("order", "{", "application/json", 400, "invalid_body", true)]
    [InlineData("order", "id=new", "application/x-www-form-urlencoded", 415, "not_json", false)]
    [InlineData("nothing", """{"id":"new","values":{}}""", "application/json", 404, "form_unknown", false)]
    public async Task Without_a_refusal_place_a_refusal_is_problem_details_with_a_code(
        string form, string body, string contentType, int status, string code, bool detail)
    {
        await StartAsync();

        var response = await _client.SendAsync(Post($"/lowline/{form}/propose", body, contentType: contentType));

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(code, await RefusalBody.CodeAsync(response));
        Assert.Equal(detail, (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("detail", out _));
    }

    [Theory]
    [InlineData("propose", """{"id":"theirs","values":{}}""", "application/json", LowlineRefusalKind.RecordNotFound, 404)]
    [InlineData("settle", """{"id":"nobody","draft":null}""", "application/json", LowlineRefusalKind.RecordNotFound, 404)]
    [InlineData("propose", "{", "application/json", LowlineRefusalKind.BodyUnreadable, 400)]
    [InlineData("settle", """{"draft":null}""", "application/json", LowlineRefusalKind.BodyUnreadable, 400)]
    [InlineData("propose", "id=new", "application/x-www-form-urlencoded", LowlineRefusalKind.NotJson, 415)]
    public async Task The_hosts_refusal_place_answers_with_its_own_shape_and_is_told_what_was_refused(
        string route, string body, string contentType, LowlineRefusalKind kind, int status)
    {
        await StartAsync(refusals: true);
        _order.Closed.Add("theirs");

        var response = await _client.SendAsync(Post($"/lowline/order/{route}", body, contentType: contentType));

        Assert.Equal(status, (int)response.StatusCode);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(kind.ToString(), answer.GetProperty("code").GetString());
        var seen = Assert.Single(_refusals.Seen);
        Assert.Equal((route, "order", kind, status), (seen.Route, seen.Form, seen.Kind, seen.StatusCode));
    }

    [Fact]
    public async Task A_form_that_is_not_defined_reaches_the_refusal_place_on_both_routes()
    {
        await StartAsync(refusals: true);

        await _client.SendAsync(Post("/lowline/invoice/propose", ProposeBody));
        await _client.SendAsync(Post("/lowline/invoice/settle", """{"id":"r1","draft":null}"""));

        Assert.Equal(
            [new("propose", "invoice", LowlineRefusalKind.FormUnknown, 404), new("settle", "invoice", LowlineRefusalKind.FormUnknown, 404)],
            _refusals.Seen);
    }

    [Fact]
    public async Task A_body_over_the_limit_reaches_the_refusal_place_as_413()
    {
        await StartAsync(o => o.MaxRequestBytes = 64, refusals: true);

        var response = await _client.SendAsync(Post("/lowline/order/propose", "{\"id\":\"" + new string('x', 200) + "\",\"values\":{}}"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(LowlineRefusalKind.BodyTooLarge, Assert.Single(_refusals.Seen).Kind);
    }

    [Fact]
    public async Task A_proposal_the_engine_refuses_for_the_callers_own_values_carries_the_engines_words()
    {
        await StartAsync(refusals: true);

        var response = await _client.SendAsync(Post("/lowline/order/propose", """{"id":"new","values":{"customer":["a","b"]}}"""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var seen = Assert.Single(_refusals.Seen);
        Assert.Equal((LowlineRefusalKind.InputRefused, 400), (seen.Kind, seen.StatusCode));
        Assert.Contains("customer", seen.Detail);
        // The field and the reason come as structure, so the application can put its own sentence beside that field.
        Assert.Equal(("customer", RefusalReason.TakesOne), (seen.Field, seen.Reason));
    }

    [Fact]
    public async Task A_proposal_the_engine_refuses_for_values_the_hook_made_quotes_none_of_them()
    {
        await StartAsync(refusals: true);
        _order.MakeValues = _ => new Dictionary<string, FieldValue> { ["customer"] = FieldValue.Many(["server-made-1", "server-made-2"]) };

        var response = await _client.SendAsync(Post("/lowline/order/propose", ProposeBody));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var seen = Assert.Single(_refusals.Seen);
        Assert.Equal(LowlineRefusalKind.InputRefused, seen.Kind);
        Assert.DoesNotContain("server-made", seen.Detail);
        Assert.DoesNotContain("server-made", await response.Content.ReadAsStringAsync());
        // A field's name and the reason quote no value, so they are given here too.
        Assert.Equal(("customer", RefusalReason.TakesOne), (seen.Field, seen.Reason));
    }

    [Fact]
    public async Task A_settle_the_engine_refuses_is_told_as_not_learned_without_the_engines_words()
    {
        await StartAsync(refusals: true);
        _order.Save("r1", "alice", "plant-a", "acme", "stored-secret-value");

        var response = await _client.SendAsync(Post("/lowline/order/settle", """{"id":"r1","draft":null}"""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var seen = Assert.Single(_refusals.Seen);
        Assert.Equal(LowlineRefusalKind.NotLearned, seen.Kind);
        Assert.Null(seen.Detail);
        // Which field, and why — but never the stored value the engine refused.
        Assert.Equal(("colour", RefusalReason.NotAChoice), (seen.Field, seen.Reason));
        Assert.DoesNotContain("stored-secret-value", seen.ToString());
    }

    [Fact]
    public async Task A_draft_over_the_limit_reaches_the_refusal_place_as_its_own_kind()
    {
        await StartAsync(o => o.MaxDraftLength = 16, refusals: true);
        _order.Save("r1", "alice", "plant-a", "acme", "red");

        var response = await _client.SendAsync(Post("/lowline/order/settle", """{"id":"r1","draft":{"note":"longer than sixteen characters"}}"""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(LowlineRefusalKind.DraftTooLarge, Assert.Single(_refusals.Seen).Kind);
    }

    [Theory]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Origin", "https://elsewhere.example")]
    public async Task A_request_from_another_site_never_reaches_the_refusal_place(string header, string value)
    {
        await StartAsync(refusals: true);
        var request = Post("/lowline/order/propose", ProposeBody);
        request.Headers.Add(header, value);

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_refusals.Seen);
    }

    [Theory]
    // The browser's word decides when it gives one — a proxy in front of the host may rewrite the address the host sees.
    [InlineData("same-origin", "https://forms.example", null, HttpStatusCode.OK)]
    [InlineData("same-origin", null, null, HttpStatusCode.OK)]
    [InlineData("cross-site", "http://localhost", null, HttpStatusCode.Forbidden)]
    [InlineData("same-site", null, null, HttpStatusCode.Forbidden)]
    // Without it, the Origin (or the Referer) is compared with the address the host was reached at.
    [InlineData(null, "http://localhost", null, HttpStatusCode.OK)]
    [InlineData(null, "https://forms.example", null, HttpStatusCode.Forbidden)]
    [InlineData(null, "null", null, HttpStatusCode.Forbidden)]
    [InlineData(null, null, "https://elsewhere.example/page", HttpStatusCode.Forbidden)]
    [InlineData(null, null, null, HttpStatusCode.OK)]
    public async Task Where_a_request_came_from_is_the_browsers_word_when_it_gives_one(
        string? site, string? origin, string? referer, HttpStatusCode expected)
    {
        await StartAsync(refusals: true);
        var request = Post("/lowline/order/propose", ProposeBody);
        if (site is not null) request.Headers.Add("Sec-Fetch-Site", site);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (referer is not null) request.Headers.Add("Referer", referer);

        var response = await _client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        Assert.Empty(_refusals.Seen);
    }

    [Fact]
    public async Task A_proposal_is_answered_by_the_route_not_the_refusal_place()
    {
        await StartAsync(refusals: true);

        var response = await _client.SendAsync(Post("/lowline/order/propose", ProposeBody));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Array, (await response.Content.ReadFromJsonAsync<JsonElement>()).ValueKind);
        Assert.Empty(_refusals.Seen);
    }

    [Fact]
    public async Task A_settlement_is_answered_by_the_route_not_the_refusal_place()
    {
        await StartAsync(refusals: true);
        _order.Save("r1", "alice", "plant-a", "acme", "red");

        var response = await _client.SendAsync(Post("/lowline/order/settle", """{"id":"r1","draft":null}"""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(_refusals.Seen);
    }

    // ---- The settle service tells its refusals apart ----

    [Fact]
    public async Task The_settle_service_names_why_it_refused()
    {
        // With a salt the settler is named by the account id claim, so a caller without it has none to be named by.
        await StartAsync(o => o.Settler.Salt = new string('s', IyuLowlineSettlerOptions.MinSaltLength));
        _order.Save("r1", "alice", "plant-a", "acme", "stored-secret-value");
        var alice = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "alice"), new Claim(ClaimTypes.NameIdentifier, "account-alice")], "Test"));
        var noAccount = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "Test"));

        using var scope = _app!.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IyuLowlineSettleService>();

        Assert.Equal(IyuLowlineSettleRefusal.NotLearned, (await service.SettleAsync("order", "r1", null, alice)).Refusal);
        Assert.Equal(IyuLowlineSettleRefusal.RecordIdMissing, (await service.SettleAsync("order", " ", null, alice)).Refusal);
        Assert.Equal(IyuLowlineSettleRefusal.DraftTooLarge,
            (await service.SettleAsync("order", "r1", new string('x', 64 * 1024 + 1), alice)).Refusal);
        Assert.Equal(IyuLowlineSettleRefusal.AccountIdMissing, (await service.SettleAsync("order", "r1", null, noAccount)).Refusal);
        // Only a refusal names a reason.
        Assert.Null((await service.SettleAsync("order", "missing", null, alice)).Refusal);
    }

    private sealed class QuoteHook : ILowlineFormHook
    {
        public string Form => "quote";

        public Task<LowlineFormContext?> OpenAsync(string recordId, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            Task.FromResult<LowlineFormContext?>(new LowlineFormContext("plant-a"));

        public Task<LowlineSavedRecord?> ReadSavedAsync(string recordId, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            Task.FromResult<LowlineSavedRecord?>(null);
    }

    /// <summary>A second scheme that answers for the same request with another caller, one holding the permissions it is sent.</summary>
    private sealed class OtherSchemeHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, Microsoft.Extensions.Logging.ILoggerFactory logger, System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Other-Perm", out var perms))
                return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<Claim> { new(ClaimTypes.Name, "mallory"), new(ClaimTypes.NameIdentifier, "account-mallory") };
            claims.AddRange(perms.Select(p => new Claim("perm", p!)));
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Other")), "Other")));
        }
    }

    private sealed class RecordingRefusals : ILowlineRouteRefusals
    {
        public List<LowlineRouteRefusal> Seen { get; } = [];

        public Func<LowlineRouteRefusal, IResult?> Answer { get; set; } =
            r => Results.Json(new { code = r.Kind.ToString() }, statusCode: r.StatusCode);

        public IResult? Refuse(LowlineRouteRefusal refusal, HttpContext http)
        {
            Seen.Add(refusal);
            return Answer(refusal);
        }
    }

    private sealed class HostForbidden : IAuthorizationMiddlewareResultHandler
    {
        private readonly AuthorizationMiddlewareResultHandler _default = new();

        public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            if (authorizeResult.Forbidden)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync("host-forbidden");
                return;
            }
            await _default.HandleAsync(next, context, policy, authorizeResult);
        }
    }
}
