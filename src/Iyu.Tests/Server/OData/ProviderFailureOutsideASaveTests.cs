using System.Data.Common;
using System.Net;
using Iyu.Data;
using Iyu.MainServer;
using Iyu.Server.OData;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.Server.OData;

/// <summary>
/// The provider's own exception — from <c>ExecuteUpdate</c>, raw SQL or a commit, where no save wraps it — answers the
/// transient conflict when it is a lost race, and nothing else is classified.
/// </summary>
public class ProviderFailureOutsideASaveTests
{
    public sealed class EmptyContext(DbContextOptions<EmptyContext> options) : IyuDbContext(options);

    private static async Task<WebApplication> StartAsync(ISqlStateTranslator? translator = null)
    {
        var dbName = "provider-failure-" + Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddIyuMainServer<EmptyContext>(db => db.UseInMemoryDatabase(dbName), _ => { });
        if (translator is not null) builder.Services.AddSingleton(translator);
        var app = builder.Build();
        app.UseIyuMainServer();
        app.MapPost("/fail", (string? state, bool? wrapped) => Fail(state, wrapped));
        app.MapGet("/fail", (string? state, bool? wrapped) => Fail(state, wrapped));
        await app.StartAsync();
        return app;
    }

    private sealed class ProviderException(string? state) : DbException("provider text that must not leak")
    {
        public override string? SqlState => state;
    }

    private static IResult Fail(string? state, bool? wrapped)
    {
        var failure = new ProviderException(state);
        // Entity Framework's execution strategy wraps a failure it takes for transient.
        throw wrapped == true ? new InvalidOperationException("likely transient", failure) : failure;
    }

    [Theory]
    [InlineData("40001", false)]
    [InlineData("40P01", false)]
    [InlineData("40001", true)]
    public async Task A_lost_race_outside_a_save_is_the_transient_conflict(string state, bool wrapped)
    {
        await using var app = await StartAsync();
        using var http = app.GetTestServer().CreateClient();

        using var response = await http.PostAsync($"/fail?state={state}&wrapped={wrapped}", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains($"\"code\":\"{ODataErrorCodes.TransientConflict}\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("must not leak", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("POST", "23505")] // without the failed rows the other states are ambiguous
    [InlineData("POST", "40002")]
    [InlineData("POST", null)]
    [InlineData("GET", "40001")]  // a read collided with nothing it wrote
    public async Task Any_other_failure_outside_a_save_is_left_unclassified(string method, string? state)
    {
        await using var app = await StartAsync();
        using var http = app.GetTestServer().CreateClient();

        using var response = await http.SendAsync(new HttpRequestMessage(new HttpMethod(method), $"/fail?state={state}"));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    /// <summary>A provider whose client reports no SQLSTATE, as SQL Server's does.</summary>
    private sealed class Translator : ISqlStateTranslator
    {
        public string? SqlStateOf(DbException exception) => exception is ProviderException ? "40001" : null;
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Conflict)]
    [InlineData(false, HttpStatusCode.InternalServerError)]
    public async Task A_provider_without_a_sql_state_is_read_through_its_translator(bool registered, HttpStatusCode expected)
    {
        await using var app = await StartAsync(registered ? new Translator() : null);
        using var http = app.GetTestServer().CreateClient();

        using var response = await http.PostAsync("/fail", null);

        Assert.Equal(expected, response.StatusCode);
    }
}
