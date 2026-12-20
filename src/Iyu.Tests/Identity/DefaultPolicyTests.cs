using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Iyu.MainServer.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.Identity;

/// <summary>
/// An endpoint that asks only for a signed-in caller (<c>RequireAuthorization()</c>, which every module's routes use unless told
/// otherwise) takes a person by the session cookie or by the application's own bearer token.
/// </summary>
public class DefaultPolicyTests
{
    private static async Task<WebApplication> StartAsync(Action<IServiceCollection>? before = null)
    {
        var accounts = new FakeUserClaimsSource();
        accounts.Set("u1");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IUserClaimsSource>(accounts);
        before?.Invoke(builder.Services);
        builder.Services.AddIyuIdentity(new IdentityTokenOptions { SigningKey = new string('k', 32) }, permissionCatalog: ["orders.read"]);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/signed-in", () => "in").RequireAuthorization();
        app.MapPost("/sign-in", async (HttpContext http, UserSessionService sessions)
            => await sessions.SignInAsync(http, "u1") ? Results.Ok() : Results.Unauthorized()).AllowAnonymous();
        await app.StartAsync();
        return app;
    }

    private static async Task<HttpClient> WithTokenAsync(WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var issued = await scope.ServiceProvider.GetRequiredService<UserAccessTokenService>().IssueAsync("u1");
        var http = app.GetTestServer().CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issued.AccessToken);
        return http;
    }

    [Fact]
    public async Task The_applications_own_token_is_a_signed_in_caller()
    {
        await using var app = await StartAsync();
        using var http = await WithTokenAsync(app);

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/signed-in")).StatusCode);
    }

    [Fact]
    public async Task The_session_cookie_still_is_and_nobody_is_not()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestServer().CreateClient();
        http.BaseAddress = new Uri("https://localhost");

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/signed-in")).StatusCode);

        var signIn = await http.PostAsync("/sign-in", null);
        http.DefaultRequestHeaders.Add("Cookie", signIn.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/signed-in")).StatusCode);
    }

    [Fact]
    public async Task A_default_policy_the_application_set_first_is_kept()
    {
        await using var app = await StartAsync(services => services.AddAuthorization(o => o.DefaultPolicy =
            new AuthorizationPolicyBuilder(CookieAuthenticationDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build()));
        using var http = await WithTokenAsync(app);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/signed-in")).StatusCode);
    }

    /// <summary>
    /// A service client signs in as itself, with the codes it was given and no others. An endpoint that names no code has nothing to hold
    /// it to, so it is let in only where a code is asked for.
    /// </summary>
    [Fact]
    public async Task A_service_client_is_let_in_by_a_code_and_not_by_having_signed_in()
    {
        var store = new FakeIdentityStore();
        var owner = store.AddUser("owner", "Owner", perms: ["orders.read"]);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IServiceClientStore>(store);
        builder.Services.AddSingleton(store.Claims);
        builder.Services.AddIyuIdentity(new IdentityTokenOptions { SigningKey = new string('k', 32) }, permissionCatalog: ["orders.read"]);
        builder.Services.AddIyuServiceClients();
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("assertion", p => p.RequireAssertion(_ => true))
            .AddPolicy("other-claim", p => p.RequireClaim(IyuIdentityClaims.ServiceClientStampClaimType))
            .AddPolicy("any-code", p => p.RequireClaim("perm"));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/signed-in", () => "in").RequireAuthorization();
        app.MapGet("/orders", (HttpContext http) => http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value).RequireAuthorization("orders.read");
        // A group that asks for a signed-in caller, and an endpoint in it that asks for a code.
        var group = app.MapGroup("/group").RequireAuthorization();
        group.MapGet("/orders", () => "orders").RequireAuthorization("orders.read");
        // Policies that ask for something, and not for a code: they hold a client to nothing it was given.
        group.MapGet("/assertion", () => "in").RequireAuthorization("assertion");
        group.MapGet("/other-claim", () => "in").RequireAuthorization("other-claim");
        group.MapGet("/any-code", () => "in").RequireAuthorization("any-code");
        await app.StartAsync();

        var (clientId, secret, hash) = ServiceClientSecrets.Generate();
        store.AddClient(clientId, hash, owner, expiresAt: null, perms: ["orders.read"]);
        await using var scope = app.Services.CreateAsyncScope();
        var issued = await scope.ServiceProvider.GetRequiredService<ServiceClientTokenService>().IssueClientCredentialsAsync(clientId, secret, default);
        using var http = app.GetTestServer().CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issued.AccessToken);

        Assert.Equal(clientId, await http.GetStringAsync("/orders"));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/group/orders")).StatusCode);
        foreach (var path in new[] { "/signed-in", "/group/assertion", "/group/other-claim", "/group/any-code" })
            Assert.Equal((path, HttpStatusCode.Forbidden), (path, (await http.GetAsync(path)).StatusCode));
    }
}
