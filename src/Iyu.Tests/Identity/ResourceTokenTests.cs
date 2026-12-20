using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Iyu.MainServer.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Xunit;
using static Iyu.Tests.Identity.OidcStandIn;

namespace Iyu.Tests.Identity;

/// <summary>
/// A person's token bound to a named resource (<c>AddIyuTokenResource</c>): its audience is the resource's, so the
/// application's bearer scheme refuses it on every path it guards — nothing about those paths changes — and only an
/// endpoint that names the resource's policy admits it. It carries the person's own permissions, is issued only inside a
/// cookie session and ends with that session.
/// </summary>
public class ResourceTokenTests
{
    private const string Account = "u1";
    private const string Resource = "boards";

    private sealed record Host(WebApplication App, HttpClient Http) : IAsyncDisposable
    {
        public async Task<string> SignInAsync(string who = Account, string path = "/sign-in")
        {
            using var response = await Http.SendAsync(With(HttpMethod.Post, $"{path}?who={who}", ""));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return CookiesFrom(response);
        }

        public async Task SignOutAsync(string cookies)
        {
            using var response = await Http.SendAsync(With(HttpMethod.Post, "/sign-out", cookies));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        /// <summary>What the application's account screen does: issue a token for the resource to the person signed in.</summary>
        public async Task<HttpResponseMessage> IssueAsync(string cookies = "", string? bearer = null)
        {
            var request = With(HttpMethod.Post, "/issue", cookies);
            if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            return await Http.SendAsync(request);
        }

        public async Task<string> ResourceTokenAsync(string cookies)
        {
            using var response = await IssueAsync(cookies);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }

        public async Task<HttpStatusCode> BearerStatusAsync(string path, string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await Http.SendAsync(request);
            return response.StatusCode;
        }

        public async Task<HttpStatusCode> CookieStatusAsync(string path, string cookies)
        {
            using var response = await Http.SendAsync(With(HttpMethod.Get, path, cookies));
            return response.StatusCode;
        }

        public async Task<string> AppTokenAsync()
        {
            await using var scope = App.Services.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<UserAccessTokenService>().IssueAsync(Account)).AccessToken!;
        }

        public async ValueTask DisposeAsync() { Http.Dispose(); await App.DisposeAsync(); }
    }

    /// <summary>The distributed-cache store, with what it was told to keep and until when.</summary>
    private sealed class RecordingStore(IDistributedCache cache) : ISessionEndStore
    {
        private readonly DistributedCacheSessionEndStore _inner = new(cache);
        public Dictionary<SessionKey, DateTimeOffset> Ended { get; } = [];

        public Task RecordEndedAsync(SessionKey session, DateTimeOffset keepUntil, CancellationToken ct)
        {
            Ended[session] = keepUntil;
            return _inner.RecordEndedAsync(session, keepUntil, ct);
        }

        public Task<bool> HasEndedAsync(SessionKey session, CancellationToken ct) => _inner.HasEndedAsync(session, ct);
    }

    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(10);

    private static async Task<Host> StartAsync()
    {
        var accounts = new FakeUserClaimsSource();
        accounts.Set(Account, "orders.read");
        accounts.Set("u2");
        accounts.Set("u3", "orders.read");

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IUserClaimsSource>(accounts);
        builder.Services.AddIyuIdentity(new IdentityTokenOptions { SigningKey = new string('k', 32) },
            permissionCatalog: ["orders.read"]);
        builder.Services.AddDistributedMemoryCache();
        builder.Services.AddIyuSessionEnds();
        builder.Services.AddSingleton<RecordingStore>();
        builder.Services.AddSingleton<ISessionEndStore>(sp => sp.GetRequiredService<RecordingStore>());
        // A session cookie that lives a minute: a token for the resource lives ten.
        builder.Services.Configure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme,
            o => o.ExpireTimeSpan = TimeSpan.FromMinutes(1));
        builder.Services.AddIyuTokenResource(Resource, TokenLifetime);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();

        // Every kind of guard an application puts on its own paths.
        app.MapGet("/whoami", (ClaimsPrincipal user) => IyuIdentityClaims.FindSubject(user) ?? "(none)");
        app.MapGet("/orders", () => "orders").RequireAuthorization("orders.read");
        app.MapGet("/signed-in", () => "any").RequireAuthorization();
        app.MapGet("/cookie-only", () => "cookie").RequireAuthorization(IyuIdentityServiceCollectionExtensions.CookiePolicyName);
        app.MapGet("/both", () => "both").RequireAuthorization(IyuIdentityServiceCollectionExtensions.CookiePolicyName)
            .RequireAuthorization(IyuTokenResource.PolicyFor(Resource)).RequireAuthorization("orders.read");

        // The resource's own group.
        var resource = app.MapGroup("/resource").RequireAuthorization(IyuTokenResource.PolicyFor(Resource));
        resource.MapGet("/me", (ClaimsPrincipal user) =>
            IyuIdentityClaims.FindSubject(user) + ":" + string.Join(",", user.FindAll("perm").Select(c => c.Value)));
        // An endpoint in the group that asks for a permission too: its schemes join the group's.
        resource.MapGet("/orders", (ClaimsPrincipal user) => IyuIdentityClaims.FindSubject(user)).RequireAuthorization("orders.read");

        app.MapPost("/sign-in", async (string who, HttpContext http, UserSessionService sessions)
            => await sessions.SignInAsync(http, who) ? Results.Ok() : Results.Unauthorized()).AllowAnonymous();
        // A session cookie the framework did not open: it names no session.
        app.MapPost("/raw-sign-in", async (string who, HttpContext http) =>
        {
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, who)], "test")));
            return Results.Ok();
        }).AllowAnonymous();
        app.MapPost("/sign-out", async (HttpContext http, UserSessionService sessions) =>
        {
            await sessions.SignOutAsync(http);
            return Results.Ok();
        }).AllowAnonymous();
        app.MapPost("/issue", async (HttpContext http, ResourceTokenService tokens) =>
        {
            var issued = await tokens.IssueAsync(http, Resource);
            return issued.Ok ? Results.Text(issued.AccessToken!) : Results.BadRequest(issued.Error);
        }).AllowAnonymous();

        await app.StartAsync();
        var http = app.GetTestServer().CreateClient();
        http.BaseAddress = new Uri("https://localhost");
        return new Host(app, http);
    }

    /// <summary>Every GET the application maps that requires a signed-in caller, outside the resource's group.</summary>
    private static IReadOnlyList<string> GuardedApplicationPaths(WebApplication app)
        => app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => !p.StartsWith("/resource", StringComparison.Ordinal))
            .ToList();

    [Fact]
    public async Task The_token_names_the_resource_as_its_audience_and_carries_the_person_s_own_permissions()
    {
        await using var host = await StartAsync();
        var token = await host.ResourceTokenAsync(await host.SignInAsync());

        var jwt = new JsonWebToken(token);
        Assert.Equal(["iyu-api/boards"], jwt.Audiences);
        Assert.Equal(Account, jwt.Subject);
        Assert.Equal(HttpStatusCode.OK, await host.BearerStatusAsync("/resource/me", token));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/resource/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await host.Http.SendAsync(request);
        Assert.Equal("u1:orders.read", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Every_path_the_application_guards_refuses_the_resource_token()
    {
        await using var host = await StartAsync();
        var token = await host.ResourceTokenAsync(await host.SignInAsync());
        var appToken = await host.AppTokenAsync();

        var paths = GuardedApplicationPaths(host.App);
        Assert.Contains("/orders", paths);   // the enumeration found the application's paths at all
        var openToAppToken = new List<string>();
        foreach (var path in paths)
        {
            if (await host.BearerStatusAsync(path, appToken) == HttpStatusCode.OK) openToAppToken.Add(path);
            // The resource token carries the same person and permissions, and passes nowhere.
            var status = await host.BearerStatusAsync(path, token);
            Assert.True(status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{path}: {status}");
        }
        // The control: the application's own token does pass where a bearer token may - the fallback policy, the default
        // policy and a permission's policy.
        Assert.Equal(["/orders", "/signed-in", "/whoami"], openToAppToken.Order().ToArray());
    }

    [Fact]
    public async Task The_resource_s_group_admits_only_the_resource_token()
    {
        await using var host = await StartAsync();
        var cookies = await host.SignInAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, await host.BearerStatusAsync("/resource/me", await host.AppTokenAsync()));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.CookieStatusAsync("/resource/me", cookies));
        Assert.Equal(HttpStatusCode.OK, await host.BearerStatusAsync("/resource/me", await host.ResourceTokenAsync(cookies)));
    }

    [Fact]
    public async Task Signing_out_of_the_session_it_was_issued_in_ends_the_token()
    {
        await using var host = await StartAsync();
        var cookies = await host.SignInAsync();
        var token = await host.ResourceTokenAsync(cookies);
        Assert.Equal(HttpStatusCode.OK, await host.BearerStatusAsync("/resource/me", token));

        await host.SignOutAsync(cookies);

        Assert.Equal(HttpStatusCode.Unauthorized, await host.BearerStatusAsync("/resource/me", token));
    }

    [Fact]
    public async Task It_is_issued_only_inside_a_cookie_session()
    {
        await using var host = await StartAsync();

        using var anonymous = await host.IssueAsync();
        Assert.Equal(HttpStatusCode.BadRequest, anonymous.StatusCode);

        // A bearer token - the application's own, or a resource token - does not mint another.
        using var byAppToken = await host.IssueAsync(bearer: await host.AppTokenAsync());
        Assert.Equal(HttpStatusCode.BadRequest, byAppToken.StatusCode);
        using var byResourceToken = await host.IssueAsync(bearer: await host.ResourceTokenAsync(await host.SignInAsync()));
        Assert.Equal(HttpStatusCode.BadRequest, byResourceToken.StatusCode);
    }

    [Fact]
    public async Task An_endpoint_in_the_group_that_asks_for_a_permission_too_still_admits_only_the_resource_token()
    {
        // The permission's policy lists the cookie and the application's bearer scheme: joined with the group's, those are
        // asked as well. Neither may stand in for the resource token.
        await using var host = await StartAsync();
        var cookies = await host.SignInAsync();

        Assert.Equal(HttpStatusCode.OK, await host.BearerStatusAsync("/resource/orders", await host.ResourceTokenAsync(cookies)));
        Assert.NotEqual(HttpStatusCode.OK, await host.CookieStatusAsync("/resource/orders", cookies));
        Assert.NotEqual(HttpStatusCode.OK, await host.BearerStatusAsync("/resource/orders", await host.AppTokenAsync()));
    }

    [Fact]
    public async Task The_permission_is_met_by_the_resource_token_s_person_not_by_a_cookie_beside_it()
    {
        await using var host = await StartAsync();
        var withPermission = await host.SignInAsync();
        var without = await host.ResourceTokenAsync(await host.SignInAsync("u2"));

        // u2's resource token, presented with u1's session cookie: the merged principal holds the permission, u2 does not.
        var request = With(HttpMethod.Get, "/resource/orders", withPermission);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", without);
        using var response = await host.Http.SendAsync(request);
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// An endpoint that asks for the session cookie and for the resource's token asks for both, of one person, who meets the endpoint's
    /// other policies.
    /// </summary>
    [Fact]
    public async Task An_endpoint_that_asks_for_the_session_cookie_too_takes_the_two_together()
    {
        await using var host = await StartAsync();
        var cookies = await host.SignInAsync();
        var token = await host.ResourceTokenAsync(cookies);
        async Task<HttpStatusCode> WithBothAsync(string cookie)
        {
            using var request = With(HttpMethod.Get, "/both", cookie);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await host.Http.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await WithBothAsync(cookies));
        Assert.NotEqual(HttpStatusCode.OK, await host.BearerStatusAsync("/both", token));
        Assert.NotEqual(HttpStatusCode.OK, await host.CookieStatusAsync("/both", cookies));
        // Another account's cookie beside the token: that account does not hold the permission.
        Assert.Equal(HttpStatusCode.Forbidden, await WithBothAsync(await host.SignInAsync("u2")));
        // One that does hold it is still somebody else: whom would the endpoint act for?
        Assert.Equal(HttpStatusCode.Forbidden, await WithBothAsync(await host.SignInAsync("u3")));
    }

    [Fact]
    public async Task The_session_s_end_is_kept_as_long_as_a_token_issued_in_it_can_live()
    {
        // The cookie lives a minute; were its end forgotten after a minute, a token issued in it would come back to life.
        await using var host = await StartAsync();
        var cookies = await host.SignInAsync();
        await host.ResourceTokenAsync(cookies);
        var before = DateTimeOffset.UtcNow;

        await host.SignOutAsync(cookies);

        var keptUntil = Assert.Single(host.App.Services.GetRequiredService<RecordingStore>().Ended).Value;
        Assert.True(keptUntil >= before + TokenLifetime, $"kept until {keptUntil:O}, issued tokens live until {before + TokenLifetime:O}");
    }

    [Fact]
    public async Task A_token_does_not_outlive_the_lifetime_its_resource_was_registered_with()
    {
        await using var host = await StartAsync();
        await using var scope = host.App.Services.CreateAsyncScope();
        var tokens = scope.ServiceProvider.GetRequiredService<ResourceTokenService>();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            tokens.IssueAsync(new DefaultHttpContext(), Resource, TokenLifetime + TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task A_session_cookie_that_names_no_session_cannot_be_ended_so_it_issues_none()
    {
        await using var host = await StartAsync();
        var cookies = await host.SignInAsync(path: "/raw-sign-in");
        Assert.Equal(HttpStatusCode.OK, await host.CookieStatusAsync("/whoami", cookies));

        using var response = await host.IssueAsync(cookies);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_resource_that_was_not_registered_is_refused()
    {
        await using var host = await StartAsync();
        await using var scope = host.App.Services.CreateAsyncScope();
        var tokens = scope.ServiceProvider.GetRequiredService<ResourceTokenService>();

        await Assert.ThrowsAsync<ArgumentException>(() => tokens.IssueAsync(new DefaultHttpContext(), "reports"));
    }

    [Fact]
    public void Registration_needs_the_identity_runtime_first_and_a_name_once()
    {
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddIyuTokenResource(Resource, TimeSpan.FromMinutes(5)));

        var services = new ServiceCollection();
        services.AddIyuIdentity(new IdentityTokenOptions { SigningKey = new string('k', 32) }, permissionCatalog: []);
        services.AddIyuTokenResource(Resource, TimeSpan.FromMinutes(5));
        Assert.Throws<InvalidOperationException>(() => services.AddIyuTokenResource(Resource, TimeSpan.FromMinutes(5)));
        Assert.Throws<ArgumentException>(() => services.AddIyuTokenResource("Not A Name", TimeSpan.FromMinutes(5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddIyuTokenResource("other", TimeSpan.Zero));
    }
}
