using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Iyu.MainServer.Identity;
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
        public async Task<string> SignInAsync()
        {
            using var response = await Http.SendAsync(With(HttpMethod.Post, "/sign-in", ""));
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

    private static async Task<Host> StartAsync()
    {
        var accounts = new FakeUserClaimsSource();
        accounts.Set(Account, "orders.read");

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IUserClaimsSource>(accounts);
        builder.Services.AddIyuIdentity(new IdentityTokenOptions { SigningKey = new string('k', 32) },
            permissionCatalog: ["orders.read"]);
        builder.Services.AddDistributedMemoryCache();
        builder.Services.AddIyuSessionEnds();
        builder.Services.AddSingleton<ISessionEndStore, DistributedCacheSessionEndStore>();
        builder.Services.AddIyuTokenResource(Resource, TimeSpan.FromMinutes(10));

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();

        // Every kind of guard an application puts on its own paths.
        app.MapGet("/whoami", (ClaimsPrincipal user) => IyuIdentityClaims.FindSubject(user) ?? "(none)");
        app.MapGet("/orders", () => "orders").RequireAuthorization("orders.read");
        app.MapGet("/signed-in", () => "any").RequireAuthorization();
        app.MapGet("/cookie-only", () => "cookie").RequireAuthorization(IyuIdentityServiceCollectionExtensions.CookiePolicyName);

        // The resource's own group.
        var resource = app.MapGroup("/resource").RequireAuthorization(IyuTokenResource.PolicyFor(Resource));
        resource.MapGet("/me", (ClaimsPrincipal user) =>
            IyuIdentityClaims.FindSubject(user) + ":" + string.Join(",", user.FindAll("perm").Select(c => c.Value)));

        app.MapPost("/sign-in", async (HttpContext http, UserSessionService sessions)
            => await sessions.SignInAsync(http, Account) ? Results.Ok() : Results.Unauthorized()).AllowAnonymous();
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
        // The control: the application's own token does pass where a bearer token may - the fallback policy and a
        // permission's policy ("/signed-in" uses the default policy, which names the cookie scheme alone).
        Assert.Equal(["/orders", "/whoami"], openToAppToken.Order().ToArray());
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
