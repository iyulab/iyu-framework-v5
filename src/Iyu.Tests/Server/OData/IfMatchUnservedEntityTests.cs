using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.Json;
using Iyu.Core.Entities;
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

/// <summary>A document no OData set serves: its own endpoint holds its rules.</summary>
public sealed class ExpenseClaim : IyuEntity
{
    public string Title { get; set; } = "";
    [Timestamp] public uint Version { get; set; }
}

public sealed class ExpenseLine : IyuEntity
{
    public Guid ClaimId { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>The SQL Server shape of a version.</summary>
public sealed class BinaryVersioned : IyuEntity
{
    [Timestamp] public byte[] Version { get; set; } = [];
}

public sealed class Unversioned : IyuEntity
{
    public string Title { get; set; } = "";
}

public sealed class ExpenseContext(DbContextOptions<ExpenseContext> options) : IyuDbContext(options)
{
    public DbSet<ExpenseClaim> Claims => Set<ExpenseClaim>();
    public DbSet<ExpenseLine> Lines => Set<ExpenseLine>();
    public DbSet<BinaryVersioned> Binary => Set<BinaryVersioned>();
    public DbSet<Unversioned> Plain => Set<Unversioned>();
}

/// <summary>
/// The version check for an entity OData does not serve, on a host with no OData set at all: the version comes from
/// Entity Framework's concurrency token, and a save that changes only a document's lines still checks the document.
/// </summary>
/// <remarks>
/// InMemory checks a token's original value on a row it writes but does not advance a version; that the database
/// advances it on such a write is checked against PostgreSQL and SQL Server outside this project.
/// </remarks>
public class IfMatchUnservedEntityTests
{
    private static readonly Guid ClaimId = Guid.NewGuid();

    private sealed record Host(WebApplication App, HttpClient Http) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() { Http.Dispose(); await App.DisposeAsync(); }

        public IfMatchPrecondition IfMatch => App.Services.GetRequiredService<IfMatchPrecondition>();

        public async Task<T> WithDbAsync<T>(Func<ExpenseContext, Task<T>> action)
        {
            using var scope = App.Services.CreateScope();
            return await action(scope.ServiceProvider.GetRequiredService<ExpenseContext>());
        }

        public Task<string?> VersionAsync()
            => WithDbAsync(async db => IfMatch.VersionOf(db, await db.Claims.AsNoTracking().SingleAsync()));

        public Task<int> OtherWriterAsync() => WithDbAsync(async db =>
        {
            var claim = await db.Claims.SingleAsync();
            claim.Title = "theirs";
            claim.Version++;
            return await db.SaveChangesAsync();
        });

        public Task<ExpenseClaim> StoredAsync() => WithDbAsync(db => db.Claims.AsNoTracking().SingleAsync());
    }

    private static async Task<Host> StartAsync()
    {
        var dbName = "if-match-unserved-" + Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddIyuMainServer<ExpenseContext>(db => db.UseInMemoryDatabase(dbName), _ => { });
        var app = builder.Build();
        app.UseIyuMainServer();
        app.MapPost("/claims/{id:guid}/title", async (
            Guid id, string title, HttpRequest request, ExpenseContext db, IfMatchPrecondition ifMatch, CancellationToken ct) =>
        {
            var claim = await db.Claims.SingleAsync(c => c.Id == id, ct);
            var precondition = ifMatch.Evaluate(request, db, claim);
            if (precondition.Failed) return IfMatchPrecondition.PreconditionFailed();
            claim.Title = title;
            if (!await IfMatchPrecondition.SaveAsync(db, precondition, ct)) return IfMatchPrecondition.PreconditionFailed();
            return Results.NoContent();
        });
        await app.StartAsync();
        var host = new Host(app, app.GetTestServer().CreateClient());
        await host.WithDbAsync(async db =>
        {
            db.Claims.Add(new ExpenseClaim { Id = ClaimId, Title = "first", Version = 7 });
            return await db.SaveChangesAsync();
        });
        return host;
    }

    private static async Task<HttpResponseMessage> SetTitleAsync(Host host, string? ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/claims/{ClaimId}/title?title=mine");
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return await host.Http.SendAsync(request);
    }

    [Fact]
    public async Task The_version_given_out_is_accepted_and_one_the_row_no_longer_has_is_a_412()
    {
        await using var host = await StartAsync();
        var version = await host.VersionAsync();

        using var current = await SetTitleAsync(host, version);
        await host.OtherWriterAsync();
        using var stale = await SetTitleAsync(host, version);

        Assert.Equal(HttpStatusCode.NoContent, current.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var body = JsonDocument.Parse(await stale.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(ODataErrorCodes.PreconditionFailed, body.GetProperty("code").GetString());
        Assert.Equal("theirs", (await host.StoredAsync()).Title);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("*")]
    public async Task No_header_or_any_version_writes_unconditionally(string? ifMatch)
    {
        await using var host = await StartAsync();

        using var response = await SetTitleAsync(host, ifMatch);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Theory]
    [InlineData("not an entity tag")]
    [InlineData("W/\"LTE=\"")]     // -1
    [InlineData("W/\"J2En\"")]     // 'a' — text where a number stands
    [InlineData("W/\"bnVsbA==\"")] // null
    [InlineData("W/\"Nw==,Nw==\"")] // two values for one token
    [InlineData("W/\"%%\"")]       // not base64
    [InlineData("\"\"")]
    public async Task Text_that_names_no_version_of_the_row_is_refused(string version)
    {
        await using var host = await StartAsync();

        var precondition = await host.WithDbAsync(async db => host.IfMatch.Evaluate(db, await db.Claims.SingleAsync(), version));
        using var response = await SetTitleAsync(host, version);

        Assert.True(precondition.Failed);
        // Text that is not an entity tag at all is a header ASP.NET Core does not read: no condition, as on the OData route.
        Assert.Equal(version == "not an entity tag" ? HttpStatusCode.NoContent : HttpStatusCode.PreconditionFailed, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_conditional_save_of_lines_only_still_checks_the_document(bool interfere)
    {
        await using var host = await StartAsync();
        var version = await host.VersionAsync();

        var saved = await host.WithDbAsync(async db =>
        {
            var precondition = host.IfMatch.Evaluate(db, await db.Claims.SingleAsync(), version);
            Assert.False(precondition.Failed);
            if (interfere) await host.OtherWriterAsync();
            db.Lines.Add(new ExpenseLine { ClaimId = ClaimId, Amount = 10 });
            return await IfMatchPrecondition.SaveAsync(db, precondition);
        });

        Assert.Equal(!interfere, saved);
    }

    [Fact]
    public async Task Touch_writes_the_document_when_only_its_lines_changed()
    {
        await using var host = await StartAsync();
        var before = (await host.StoredAsync()).UpdatedAt;

        await host.WithDbAsync(async db =>
        {
            IfMatchPrecondition.Touch(db, await db.Claims.SingleAsync());
            db.Lines.Add(new ExpenseLine { ClaimId = ClaimId, Amount = 10 });
            return await IfMatchPrecondition.SaveAsync(db, default);
        });

        Assert.True((await host.StoredAsync()).UpdatedAt > before);
    }

    [Fact]
    public async Task Touch_leaves_a_removed_entity_removed_and_refuses_one_the_context_does_not_track()
    {
        await using var host = await StartAsync();

        await host.WithDbAsync(async db =>
        {
            var claim = await db.Claims.SingleAsync();
            db.Remove(claim);
            IfMatchPrecondition.Touch(db, claim);
            Assert.Equal(EntityState.Deleted, db.Entry(claim).State);
            Assert.Throws<InvalidOperationException>(() => IfMatchPrecondition.Touch(db, new ExpenseClaim()));
            Assert.Throws<InvalidOperationException>(() => host.IfMatch.Evaluate(db, new ExpenseClaim(), "W/\"Nw==\""));
            return 0;
        });
    }

    [Fact]
    public async Task An_entity_without_a_version_has_none_and_its_writes_are_unconditional()
    {
        await using var host = await StartAsync();

        await host.WithDbAsync(async db =>
        {
            var plain = new Unversioned { Id = Guid.NewGuid() };
            db.Add(plain);
            await db.SaveChangesAsync();
            Assert.Null(host.IfMatch.VersionOf(db, plain));
            Assert.Equal(default, host.IfMatch.Evaluate(db, plain, "W/\"Nw==\""));
            return 0;
        });
    }

    [Fact]
    public async Task A_binary_version_is_accepted_and_another_is_refused()
    {
        await using var host = await StartAsync();

        await host.WithDbAsync(async db =>
        {
            var row = new BinaryVersioned { Id = Guid.NewGuid(), Version = [0, 0, 0, 0, 0, 0, 7, 209] };
            db.Add(row);
            await db.SaveChangesAsync();
            var version = host.IfMatch.VersionOf(db, row);
            var other = host.IfMatch.VersionOf(db, new BinaryVersioned { Version = [0, 0, 0, 0, 0, 0, 7, 210] });
            Assert.False(host.IfMatch.Evaluate(db, row, version).Failed);
            Assert.True(host.IfMatch.Evaluate(db, row, other).Failed);
            return 0;
        });
    }
}
