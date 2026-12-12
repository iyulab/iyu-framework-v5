using System.Net;
using System.Text.Json;
using Iyu.Core.Entities;
using Iyu.Data;
using Iyu.MainServer;
using Iyu.Server.OData;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Iyu.Tests.Server.OData;

public sealed class StampedRow : IyuEntity
{
    public int Seq { get; set; }
}

public sealed class StampedEvent : IyuEntity
{
    public int Seq { get; set; }
    public DateTimeOffset? HappenedAt { get; set; }
}

public sealed class StampedRowContext(DbContextOptions<StampedRowContext> options) : IyuDbContext(options)
{
    public DbSet<StampedRow> Rows => Set<StampedRow>();
    public DbSet<StampedEvent> Events => Set<StampedEvent>();
}

public sealed class StampedRowsController(StampedRowContext ctx) : IyuODataController<StampedRow, StampedRow>(ctx);
public sealed class StampedEventsController(StampedRowContext ctx) : IyuODataController<StampedEvent, StampedEvent>(ctx);

/// <summary>
/// On SQLite, a filter or an order on a <see cref="DateTimeOffset"/> — the <c>UpdatedAt</c> every entity carries — runs, over
/// values already stored in the provider's own text; and a query the database cannot run is answered <c>501</c>, not <c>500</c>,
/// whether the list is streamed (<c>StampedRows</c>, unpaged) or cut into pages (<c>StampedEvents</c>), and when it is counted.
/// </summary>
public sealed class SqliteDateTimeOffsetEndToEndTests : IAsyncDisposable
{
    private readonly SharedMemorySqlite _db = new();
    private WebApplication? _app;

    // Stored as the SQLite provider writes a DateTimeOffset by itself, before this context declared the column as text:
    // whole seconds have no fraction, and trailing zeros of a fraction are dropped — the shapes a text order could get wrong.
    private static readonly (int Seq, string Stored)[] Stamps =
    [
        (0, "2026-01-01 12:00:00+00:00"),
        (1, "2026-01-01 12:00:00.5+00:00"),
        (2, "2026-01-01 12:00:00.25+00:00"),
        (3, "2025-12-31 23:59:59.9999999+00:00"),
    ];

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        _db.Dispose();
    }

    private async Task<HttpClient> HostAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddIyuMainServer<StampedRowContext>(
            configureDb: db => db.UseSqlite(_db.ConnectionString),
            configure: options =>
            {
                options.ControllerAssemblies.Add(typeof(StampedRowsController).Assembly);
                options.ODataModel.AddEntityPair<StampedRow, StampedRow>("StampedRows");
                options.ODataModel.AddEntityPair<StampedEvent, StampedEvent>("StampedEvents");
                options.ODataModel.Page("StampedRows", maxTop: null, pageSize: null);
                options.ODataModel.Page("StampedEvents", maxTop: null, pageSize: 2);
            });
        _app = builder.Build();
        _app.UseIyuMainServer();
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StampedRowContext>();
            await db.Database.EnsureCreatedAsync();
            foreach (var (seq, _) in Stamps) db.Rows.Add(new StampedRow { Id = Guid.NewGuid(), Seq = seq });
            db.Events.Add(new StampedEvent { Id = Guid.NewGuid(), Seq = 0, HappenedAt = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.FromHours(9)) });
            db.Events.Add(new StampedEvent { Id = Guid.NewGuid(), Seq = 1, HappenedAt = null });
            db.Events.Add(new StampedEvent { Id = Guid.NewGuid(), Seq = 2, HappenedAt = new DateTimeOffset(2026, 2, 28, 23, 0, 0, TimeSpan.Zero) });
            db.Events.Add(new StampedEvent { Id = Guid.NewGuid(), Seq = 3, HappenedAt = new DateTimeOffset(2026, 3, 1, 1, 0, 0, TimeSpan.Zero) });
            await db.SaveChangesAsync();
            foreach (var (seq, stored) in Stamps)
                await db.Database.ExecuteSqlAsync($"UPDATE Rows SET UpdatedAt = {stored} WHERE Seq = {seq}");
        }
        await _app.StartAsync();
        return _app.GetTestServer().CreateClient();
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Get(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static int[] Seqs(JsonElement body) => body.GetProperty("value").EnumerateArray().Select(r => r.GetProperty("Seq").GetInt32()).ToArray();

    [Fact]
    public async Task Rows_are_ordered_by_the_instant_they_were_stamped()
    {
        var client = await HostAsync();

        var (status, body) = await Get(client, "/$data/StampedRows?$select=Seq&$orderby=UpdatedAt desc");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([1, 2, 0, 3], Seqs(body));
    }

    [Fact]
    public async Task Rows_are_filtered_by_an_instant_given_at_any_offset_and_counted()
    {
        var client = await HostAsync();

        var (utc, utcBody) = await Get(client, "/$data/StampedRows?$select=Seq&$filter=UpdatedAt ge 2026-01-01T12:00:00.3Z&$count=true");
        var (seoul, seoulBody) = await Get(client, "/$data/StampedRows?$select=Seq&$filter=UpdatedAt ge 2026-01-01T21:00:00.3%2B09:00");

        Assert.Equal(HttpStatusCode.OK, utc);
        Assert.Equal([1], Seqs(utcBody));
        Assert.Equal(1, utcBody.GetProperty("@odata.count").GetInt32());
        Assert.Equal(HttpStatusCode.OK, seoul);
        Assert.Equal([1], Seqs(seoulBody));
    }

    [Fact]
    public async Task A_value_stored_in_the_providers_own_text_reads_back_unchanged()
    {
        var client = await HostAsync();

        var (status, body) = await Get(client, "/$data/StampedRows?$select=Seq,UpdatedAt&$filter=Seq eq 2");

        Assert.Equal(HttpStatusCode.OK, status);
        var stamp = body.GetProperty("value")[0].GetProperty("UpdatedAt").GetDateTimeOffset();
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 12, 0, 0, 250, TimeSpan.Zero), stamp);
    }

    [Fact]
    public async Task A_nullable_instant_saved_at_another_offset_is_ordered_and_filtered_as_the_instant()
    {
        var client = await HostAsync();

        // 09:00+09:00 is 00:00Z: before 01:00Z, after the previous day's 23:00Z. The empty one orders first.
        var (ordered, orderedBody) = await Get(client, "/$data/StampedEvents?$select=Seq&$orderby=HappenedAt&$top=4");
        var (later, laterBody) = await Get(client, "/$data/StampedEvents?$select=Seq&$filter=HappenedAt gt 2026-02-28T23:30:00Z&$orderby=Seq");

        Assert.Equal(HttpStatusCode.OK, ordered);
        Assert.Equal([1, 2], Seqs(orderedBody)); // the first page of two
        Assert.Equal(HttpStatusCode.OK, later);
        Assert.Equal([0, 3], Seqs(laterBody));
    }

    [Theory]
    [InlineData("/$data/StampedRows?$select=Seq&$filter=year(UpdatedAt) eq 2026")]                // streamed
    [InlineData("/$data/StampedEvents?$select=Seq&$filter=year(HappenedAt) eq 2026")]             // paged
    [InlineData("/$data/StampedRows/$count?$filter=year(UpdatedAt) eq 2026")]                     // counted
    [InlineData("/$data/StampedEvents?$select=Seq&$filter=year(HappenedAt) eq 2026&$count=true")] // counted and paged
    public async Task A_query_the_database_cannot_run_is_not_implemented_not_a_server_failure(string url)
    {
        var client = await HostAsync();

        var (status, body) = await Get(client, url);

        Assert.Equal(HttpStatusCode.NotImplemented, status);
        var error = body.GetProperty("error");
        Assert.Equal(ODataErrorCodes.UnsupportedQuery, error.GetProperty("code").GetString());
        // The provider's sentence quotes the expression tree; it stays out of the message.
        var message = error.GetProperty("message").GetString()!;
        Assert.DoesNotContain("LINQ", message);
        Assert.DoesNotContain(nameof(StampedRow), message);
        Assert.False(error.TryGetProperty("innererror", out _));
    }
}
