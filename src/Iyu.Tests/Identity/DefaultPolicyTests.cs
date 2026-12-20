using System.Net;
using System.Net.Http.Headers;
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
/// otherwise) takes what an endpoint that asks for nothing takes: the session cookie or the application's own bearer token.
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
}
