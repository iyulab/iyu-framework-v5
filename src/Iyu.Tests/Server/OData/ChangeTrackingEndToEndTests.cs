using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.Serialization;
using System.Text.Json;
using Iyu.Core.Entities;
using Iyu.Data;
using Iyu.Data.ChangeFeed;
using Iyu.MainServer;
using Iyu.Server.OData;
using Iyu.Tests.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Iyu.Tests.Server.OData;

// Top-level public types: MVC's ControllerFeatureProvider skips a nested controller.

public enum TrackedNoteStatus
{
    [EnumMember(Value = "draft")] Draft,
    [EnumMember(Value = "in_review")] InReview,
}

public sealed class TrackedNote : IyuEntity
{
    public string Title { get; set; } = "";
    public int Pages { get; set; }
    public TrackedNoteStatus Status { get; set; }
    public string Secret { get; set; } = "";
}

public sealed class UntrackedNote : IyuEntity
{
    public string Title { get; set; } = "";
}

public sealed class NarrowedNote : IyuEntity
{
    public string Title { get; set; } = "";
}

public sealed class ComposedNote : IyuEntity
{
    public string Title { get; set; } = "";
}

/// <summary>A query attribute that narrows the rows in a hook of its own.</summary>
public sealed class NarrowingQueryAttribute : IyuEnableQueryAttribute
{
    public override IQueryable ApplyQuery(IQueryable queryable, ODataQueryOptions queryOptions) =>
        base.ApplyQuery(((IQueryable<ComposedNote>)queryable).Where(n => !n.Title.StartsWith("hidden")), queryOptions);
}

public sealed class TrackedHostContext(DbContextOptions<TrackedHostContext> options) : IyuDbContext(options)
{
    public DbSet<TrackedNote> Notes => Set<TrackedNote>();
    public DbSet<UntrackedNote> Untracked => Set<UntrackedNote>();
    public DbSet<NarrowedNote> Narrowed => Set<NarrowedNote>();
    public DbSet<ComposedNote> Composed => Set<ComposedNote>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        var record = model.Entity<CfRecord>();
        record.Property(x => x.Id).ValueGeneratedNever();
        record.Property(x => x.Seq).HasDefaultValueSql("0");
        record.HasIndex(x => new { x.Dataset, x.Seq });
        // SQLite compares a DateTimeOffset only as a number.
        record.Property(x => x.At).HasConversion<Microsoft.EntityFrameworkCore.Storage.ValueConversion.DateTimeOffsetToBinaryConverter>();
        // The sequence SQLite writes for the test dialect: the row's own rowid.
        record.ToTable(t => t.HasTrigger("cf_seq"));
    }
}

public sealed class TrackedNotesController(TrackedHostContext ctx) : IyuODataController<TrackedNote, TrackedNote>(ctx);

public sealed class UntrackedNotesController(TrackedHostContext ctx) : IyuODataController<UntrackedNote, UntrackedNote>(ctx);

public sealed class NarrowedNotesController(TrackedHostContext ctx) : IyuODataController<NarrowedNote, NarrowedNote>(ctx)
{
    [IyuEnableQuery]
    public override IQueryable<NarrowedNote> Get() => base.Get().Where(n => !n.Title.StartsWith("hidden"));
}

public sealed class ComposedNotesController(TrackedHostContext ctx) : IyuODataController<ComposedNote, ComposedNote>(ctx)
{
    [NarrowingQuery]
    public override IQueryable<ComposedNote> Get() => base.Get();
}

/// <summary>
/// A change record over SQLite, for tests: the sequence is the record row's rowid (written by a trigger), every row is
/// committed (SQLite has one writer), so the bound is one past the highest.
/// </summary>
public sealed class SqliteChangeFeedDialect : ChangeFeedDialect
{
    private static readonly Microsoft.EntityFrameworkCore.Storage.ValueConversion.DateTimeOffsetToBinaryConverter At = new();

    public override Task<ChangeFeedRead> ReadAsync(
        DbContext context, ChangeFeedTable t, string dataset, ChangeFeedPosition? after, int limit, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT {t.Id}, {t.Key}, {t.Removed}, {t.At}, {t.Seq} FROM {t.Name}
             WHERE {t.Dataset} = @dataset {(after is null ? "" : $"AND {t.Seq} > @seq")}
             ORDER BY {t.Seq} LIMIT @limit;
            SELECT COALESCE((SELECT MAX({t.Seq}) FROM {t.Name}), 0) + 1,
                   (SELECT MAX(CAST({t.Key} AS INTEGER)) FROM {t.Name} WHERE {t.Dataset} = @floor);
            """;
        List<(string, object?)> parameters = [("@dataset", dataset), ("@limit", limit), ("@floor", "$" + dataset)];
        if (after is { } position) parameters.Add(("@seq", position.Seq));
        return RunAsync(context, sql, parameters, async (DbDataReader reader, CancellationToken ct) =>
        {
            var rows = new List<ChangeFeedRow>();
            while (await reader.ReadAsync(ct))
                rows.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetBoolean(2),
                    (DateTimeOffset)At.ConvertFromProvider(reader.GetInt64(3))!, reader.GetInt64(4)));
            await reader.NextResultAsync(ct);
            await reader.ReadAsync(ct);
            return new ChangeFeedRead(rows, reader.GetInt64(0), DateTimeOffset.UtcNow, false,
                reader.IsDBNull(1) ? null : reader.GetInt64(1));
        }, cancellationToken);
    }
}

/// <summary>
/// OData change tracking end to end: a read asked to track changes ends with a delta link, and the delta link answers what
/// was added, changed and removed since — under the set's policies, by <c>$select</c>, never losing a row to paging.
/// </summary>
public sealed class ChangeTrackingEndToEndTests : IAsyncDisposable
{
    private const string SecretPolicy = "secret";
    private const string ReadPolicy = "read";

    private readonly SharedMemorySqlite _db = new();
    private WebApplication? _app;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        _db.Dispose();
    }

    private async Task<HttpClient> HostAsync(
        bool restrictRead = false, bool narrowedOptIn = false, TimeSpan? retention = null, Func<Task>? beforeStart = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, HeaderClaimAuthHandler>("Test", null);
        builder.Services.AddAuthorization(o =>
        {
            o.AddPolicy(SecretPolicy, p => p.RequireClaim("perm", SecretPolicy));
            o.AddPolicy(ReadPolicy, p => p.RequireClaim("perm", ReadPolicy));
        });
        builder.Services.AddIyuMainServer<TrackedHostContext>(
            configureDb: db => db.UseSqlite(_db.ConnectionString),
            configure: options =>
            {
                options.ControllerAssemblies.Add(typeof(TrackedNotesController).Assembly);
                options.ODataModel.AddEntityPair<TrackedNote, TrackedNote>("TrackedNotes");
                options.ODataModel.AddEntityPair<UntrackedNote, UntrackedNote>("UntrackedNotes");
                options.ODataModel.AddEntityPair<NarrowedNote, NarrowedNote>("NarrowedNotes");
                options.ODataModel.AddEntityPair<ComposedNote, ComposedNote>("ComposedNotes");
                options.AuthorizeProperty<TrackedNote>(n => n.Secret, read: SecretPolicy);
                if (restrictRead) options.Authorize<TrackedNote>(read: ReadPolicy);
            });
        builder.Services.AddIyuChangeFeed<TrackedHostContext, CfRecord>(o =>
        {
            o.Track<TrackedNote>("notes");
            o.Track<NarrowedNote>("narrowed", keysVisibleToEveryReader: narrowedOptIn);
            o.Track<ComposedNote>("composed", keysVisibleToEveryReader: true);
            o.Dialect = new SqliteChangeFeedDialect();
            o.Retention = retention;
        });

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseIyuMainServer();

        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TrackedHostContext>();
            await db.Database.EnsureCreatedAsync();
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER IF NOT EXISTS cf_seq AFTER INSERT ON CfRecord BEGIN UPDATE CfRecord SET Seq = NEW.rowid WHERE rowid = NEW.rowid; END;");
        }
        if (beforeStart is not null) await beforeStart();
        await _app.StartAsync();
        return _app.GetTestServer().CreateClient();
    }

    private async Task WriteAsync(Action<TrackedHostContext> change)
    {
        using var scope = _app!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TrackedHostContext>();
        change(db);
        await db.SaveChangesAsync();
    }

    private static Guid N(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private Task SeedAsync(int count) => WriteAsync(db =>
    {
        for (var i = 1; i <= count; i++)
            db.Notes.Add(new TrackedNote { Id = N(i), Title = $"t{i}", Pages = i, Secret = $"s{i}" });
    });

    private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> Get(
        HttpClient client, string url, bool track = false, int? maxPage = null, string? perm = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        var prefer = new List<string>();
        if (track) prefer.Add("odata.track-changes");
        if (maxPage is { } size) prefer.Add($"odata.maxpagesize={size}");
        if (prefer.Count > 0) request.Headers.Add("Prefer", string.Join(", ", prefer));
        if (perm is not null) request.Headers.Add("X-Test-Perm", perm);
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var body = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        return (response.StatusCode, body, response);
    }

    private static string? Link(JsonElement body, string name) =>
        body.TryGetProperty("@odata." + name, out var link) ? link.GetString() : null;

    private static List<JsonElement> Rows(JsonElement body) => [.. body.GetProperty("value").EnumerateArray()];

    // The whole tracked read, page by page: its rows and the delta link it ends with.
    private static async Task<(List<JsonElement> Rows, string DeltaLink)> ReadTracked(
        HttpClient client, string url, int pageSize, string? perm = null, Func<int, Task>? betweenPages = null)
    {
        var rows = new List<JsonElement>();
        var (status, body, response) = await Get(client, url, track: true, maxPage: pageSize, perm: perm);
        Assert.True(status == HttpStatusCode.OK, $"{status}: {body}");
        Assert.Contains("odata.track-changes", response.Headers.GetValues("Preference-Applied"));
        var page = 0;
        while (true)
        {
            rows.AddRange(Rows(body));
            if (Link(body, "deltaLink") is { } delta) return (rows, delta);
            var next = Link(body, "nextLink") ?? throw new Xunit.Sdk.XunitException("A page with neither link: " + body);
            if (betweenPages is not null) await betweenPages(++page);
            (status, body, _) = await Get(client, next, maxPage: pageSize, perm: perm);
            Assert.True(status == HttpStatusCode.OK, $"{status} {next}: {body}");
        }
    }

    [Fact]
    public async Task A_tracked_read_ends_with_a_delta_link_that_answers_what_was_added_changed_and_removed()
    {
        var client = await HostAsync();
        await SeedAsync(3);

        var (rows, deltaLink) = await ReadTracked(client, "/$data/TrackedNotes?$select=Title,Status", pageSize: 2);
        Assert.Equal(["t1", "t2", "t3"], rows.Select(r => r.GetProperty("Title").GetString()));
        // The key is always there: a reader applies every delta by it.
        Assert.Equal([N(1), N(2), N(3)], rows.Select(r => r.GetProperty("Id").GetGuid()));
        Assert.Contains("$select=Id,Title,Status", Uri.UnescapeDataString(deltaLink));

        var (status, empty, _) = await Get(client, deltaLink);
        Assert.True(status == HttpStatusCode.OK, $"{status} {deltaLink}: {empty}");
        Assert.Empty(Rows(empty));
        Assert.EndsWith("/$delta", empty.GetProperty("@odata.context").GetString());

        await WriteAsync(db =>
        {
            db.Notes.Add(new TrackedNote { Id = N(4), Title = "t4", Status = TrackedNoteStatus.InReview });
            db.Notes.Find(N(2))!.Title = "t2b";
            db.Notes.Remove(db.Notes.Find(N(3))!);
        });

        var (status2, delta, response) = await Get(client, Link(empty, "deltaLink")!);
        Assert.Equal(HttpStatusCode.OK, status2);
        Assert.True(response.Headers.Contains(IyuChangeTrackingHeaders.CaughtUpTo));
        var byId = Rows(delta).ToDictionary(r => r.GetProperty("Id").GetGuid());
        Assert.Equal(3, byId.Count);
        Assert.Equal("t2b", byId[N(2)].GetProperty("Title").GetString());
        Assert.Equal("in_review", byId[N(4)].GetProperty("Status").GetString());
        Assert.False(byId[N(4)].TryGetProperty("Pages", out _));
        Assert.Equal("deleted", byId[N(3)].GetProperty("@odata.removed").GetProperty("reason").GetString());
        Assert.NotNull(Link(delta, "deltaLink"));
    }

    [Fact]
    public async Task A_changed_row_in_a_delta_reads_the_same_as_the_row_read_by_key()
    {
        var client = await HostAsync();
        var (_, deltaLink) = await ReadTracked(client, "/$data/TrackedNotes?$select=Title,Pages,Status", pageSize: 10);
        await WriteAsync(db => db.Notes.Add(new TrackedNote { Id = N(7), Title = "seven", Pages = 7, Status = TrackedNoteStatus.InReview }));

        var (_, delta, _) = await Get(client, deltaLink);
        var (_, single, _) = await Get(client, $"/$data/TrackedNotes({N(7)})?$select=Title,Pages,Status");
        var row = Assert.Single(Rows(delta));
        Assert.Equal(N(7), row.GetProperty("Id").GetGuid());
        foreach (var name in new[] { "Title", "Pages", "Status" })
            Assert.Equal(single.GetProperty(name).ToString(), row.GetProperty(name).ToString());
    }

    [Fact]
    public async Task A_row_removed_from_a_page_already_read_does_not_hide_a_later_row()
    {
        var client = await HostAsync();
        await SeedAsync(6);

        // Between the first and second of three pages, a row of the first page goes: $skip would step over t3.
        var pages = 0;
        var (rows, deltaLink) = await ReadTracked(client, "/$data/TrackedNotes?$select=Title", pageSize: 2,
            betweenPages: page =>
            {
                pages = page;
                return page == 1 ? WriteAsync(db => db.Notes.Remove(db.Notes.Find(N(1))!)) : Task.CompletedTask;
            });
        Assert.Equal(2, pages);
        Assert.Equal(["t1", "t2", "t3", "t4", "t5", "t6"], rows.Select(r => r.GetProperty("Title").GetString()));

        // The removal made while the pages were read comes in the first delta.
        var (_, delta, _) = await Get(client, deltaLink);
        var removed = Assert.Single(Rows(delta));
        Assert.Equal(N(1), removed.GetProperty("Id").GetGuid());
        Assert.True(removed.TryGetProperty("@odata.removed", out _));
    }

    [Fact]
    public async Task A_delta_is_read_under_the_sets_policies()
    {
        var client = await HostAsync(restrictRead: true);
        var (_, deltaLink) = await ReadTracked(client, "/$data/TrackedNotes?$select=Title", pageSize: 10, perm: ReadPolicy);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(client, deltaLink)).Status);

        // A property a policy guards: refused when the delta would print it, allowed when $select leaves it out.
        var secretLink = Uri.UnescapeDataString(deltaLink).Replace("$select=Id,Title", "$select=Id,Secret");
        Assert.Contains("Secret", secretLink);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(client, secretLink, perm: ReadPolicy)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Get(client, deltaLink, perm: ReadPolicy)).Status);
    }

    [Fact]
    public async Task A_delta_token_is_refused_where_it_cannot_be_answered()
    {
        var client = await HostAsync();

        var untracked = await Get(client, "/$data/UntrackedNotes?$deltatoken=abc");
        Assert.True(untracked.Status == HttpStatusCode.BadRequest, $"{untracked.Status}: {untracked.Body} {untracked.Response.Headers}");

        var bad = await Get(client, "/$data/TrackedNotes?$select=Title&$deltatoken=not-a-token");
        Assert.True(bad.Status == HttpStatusCode.BadRequest, $"{bad.Status}: {bad.Body}");
        Assert.Equal(HttpStatusCode.BadRequest, (await Get(client, "/$data/TrackedNotes?$select=Title&$filter=Pages gt 1", track: true)).Status);

        // An untracked set reads as usual when asked to track: the preference is not applied.
        var plain = await Get(client, "/$data/UntrackedNotes", track: true);
        Assert.Equal(HttpStatusCode.OK, plain.Status);
        Assert.False(plain.Response.Headers.Contains("Preference-Applied"));
    }

    [Fact]
    public async Task A_delta_token_from_before_the_purge_is_gone()
    {
        var client = await HostAsync(retention: TimeSpan.FromMilliseconds(1));
        var (_, deltaLink) = await ReadTracked(client, "/$data/TrackedNotes", pageSize: 10, perm: SecretPolicy);
        await SeedAsync(2);
        await Task.Delay(20);
        using (var scope = _app!.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IIyuChangeFeed>().PurgeAsync();

        Assert.Equal(HttpStatusCode.Gone, (await Get(client, deltaLink, perm: SecretPolicy)).Status);
    }

    [Fact]
    public async Task The_floor_in_force_is_the_highest_and_a_purge_never_lowers_it()
    {
        var client = await HostAsync(retention: TimeSpan.FromMilliseconds(1));
        var (_, deltaLink) = await ReadTracked(client, "/$data/TrackedNotes", pageSize: 10, perm: SecretPolicy);
        string fromNow;
        using (var scope = _app!.Services.CreateScope())
            fromNow = await scope.ServiceProvider.GetRequiredService<IIyuChangeFeed>().StartFromNowAsync("notes");
        await SeedAsync(3);
        long first;
        string afterFirst;
        using (var scope = _app!.Services.CreateScope())
        {
            first = await scope.ServiceProvider.GetRequiredService<TrackedHostContext>().Set<CfRecord>()
                .Where(r => r.Dataset == "notes").MinAsync(r => r.Seq);
            afterFirst = (await scope.ServiceProvider.GetRequiredService<IIyuChangeFeed>().ReadAsync("notes", fromNow, 1)).Token;
        }
        await Task.Delay(20);
        await PurgeAsync();

        // The floor is the newest change past the retention; that change itself is kept, every one below it goes.
        long floor;
        using (var scope = _app!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TrackedHostContext>();
            Assert.Equal(1, await db.Set<CfRecord>().CountAsync(r => r.Dataset == "notes"));
            floor = long.Parse(await db.Set<CfRecord>().Where(r => r.Dataset == "$notes").Select(r => r.Key).SingleAsync(),
                System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(floor, await db.Set<CfRecord>().Where(r => r.Dataset == "notes").Select(r => r.Seq).SingleAsync());

            // A second host that read an older floor writes it after this one: it is the newest row, not the floor in force.
            db.Add(new CfRecord
            {
                Id = Guid.NewGuid(), Dataset = "$notes", Key = first.ToString(System.Globalization.CultureInfo.InvariantCulture),
                At = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        // Read by the newest floor row, a reader after the first change would pass and miss the two purged after it.
        Assert.True(first < floor);
        using (var scope = _app!.Services.CreateScope())
            await Assert.ThrowsAsync<ChangeFeedTokenExpiredException>(() =>
                scope.ServiceProvider.GetRequiredService<IIyuChangeFeed>().ReadAsync("notes", afterFirst, 10));
        Assert.Equal(HttpStatusCode.Gone, (await Get(client, deltaLink, perm: SecretPolicy)).Status);

        await PurgeAsync();
        using (var scope = _app!.Services.CreateScope())
        {
            var floors = await scope.ServiceProvider.GetRequiredService<TrackedHostContext>().Set<CfRecord>()
                .Where(r => r.Dataset == "$notes").Select(r => r.Key).ToListAsync();
            Assert.Equal([floor.ToString(System.Globalization.CultureInfo.InvariantCulture)], floors);
        }
    }

    private async Task PurgeAsync()
    {
        using var scope = _app!.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IIyuChangeFeed>().PurgeAsync();
    }

    [Fact]
    public async Task A_set_whose_controller_narrows_its_rows_is_tracked_only_when_every_key_may_be_seen()
    {
        var refused = await HostAsync();
        var untracked = await Get(refused, "/$data/NarrowedNotes", track: true);
        Assert.Equal(HttpStatusCode.OK, untracked.Status);
        Assert.False(untracked.Response.Headers.Contains("Preference-Applied"));
        var token = await Get(refused, "/$data/NarrowedNotes?$deltatoken=abc");
        Assert.Equal(HttpStatusCode.BadRequest, token.Status);
        Assert.Contains("keysVisibleToEveryReader", token.Body.GetProperty("error").GetProperty("message").GetString());
        await _app!.DisposeAsync();
        _app = null;

        var client = await HostAsync(narrowedOptIn: true);
        var (_, deltaLink) = await ReadTracked(client, "/$data/NarrowedNotes", pageSize: 10);
        await WriteAsync(db => db.Narrowed.Add(new NarrowedNote { Id = N(9), Title = "hidden" }));

        // The record names the key; the caller cannot read the row, so it comes as gone from the caller's view.
        var (_, delta, _) = await Get(client, deltaLink);
        var row = Assert.Single(Rows(delta));
        Assert.Equal(N(9), row.GetProperty("Id").GetGuid());
        Assert.Equal("changed", row.GetProperty("@odata.removed").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task The_selection_is_read_as_the_query_pipeline_reads_it()
    {
        var client = await HostAsync();
        await SeedAsync(1);

        // The spelling without '$' selects the guarded property just the same: refused without its policy.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(client, "/$data/TrackedNotes?select=Secret", track: true)).Status);

        var (status, body, _) = await Get(client, "/$data/TrackedNotes?select=Secret", track: true, perm: SecretPolicy);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("s1", Assert.Single(Rows(body)).GetProperty("Secret").GetString());
        Assert.Contains("$select=Id,Secret", Uri.UnescapeDataString(Link(body, "deltaLink")!));
    }

    [Fact]
    public async Task A_set_whose_query_attribute_composes_the_query_itself_offers_no_change_tracking()
    {
        var client = await HostAsync();

        var plain = await Get(client, "/$data/ComposedNotes", track: true);
        Assert.Equal(HttpStatusCode.OK, plain.Status);
        Assert.False(plain.Response.Headers.Contains("Preference-Applied"));
        Assert.Null(Link(plain.Body, "deltaLink"));

        Assert.Equal(HttpStatusCode.BadRequest, (await Get(client, "/$data/ComposedNotes?$deltatoken=abc")).Status);
    }

    [Fact]
    public async Task A_delta_longer_than_a_page_is_read_through_its_next_links()
    {
        var client = await HostAsync();
        var (_, deltaLink) = await ReadTracked(client, "/$data/TrackedNotes?$select=Title", pageSize: 10);
        await SeedAsync(5);

        var seen = new List<Guid>();
        var (status, body, _) = await Get(client, deltaLink, maxPage: 2);
        var pages = 1;
        while (true)
        {
            Assert.Equal(HttpStatusCode.OK, status);
            seen.AddRange(Rows(body).Select(r => r.GetProperty("Id").GetGuid()));
            if (Link(body, "nextLink") is not { } next) break;
            (status, body, _) = await Get(client, next, maxPage: 2);
            pages++;
        }

        Assert.Equal(3, pages);
        Assert.Equal(Enumerable.Range(1, 5).Select(N), seen.Order());
        Assert.NotNull(Link(body, "deltaLink"));
    }

    [Fact]
    public async Task An_OData_4_01_client_asks_without_the_odata_prefix()
    {
        var client = await HostAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/$data/TrackedNotes?$select=Title");
        request.Headers.Add("Prefer", "track-changes, maxpagesize=5");
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("track-changes", Assert.Single(response.Headers.GetValues("Preference-Applied")));
    }

    [Fact]
    public async Task The_host_purges_changes_past_the_retention_on_its_own()
    {
        var client = await HostAsync(retention: TimeSpan.FromMilliseconds(1), beforeStart: async () =>
        {
            await SeedAsync(3);
            await Task.Delay(20);
        });

        // The purge runs as the host starts; the floor's own change is kept, every one below it goes.
        var left = int.MaxValue;
        for (var i = 0; i < 50 && left > 1; i++)
        {
            using var scope = _app!.Services.CreateScope();
            left = await scope.ServiceProvider.GetRequiredService<TrackedHostContext>().Set<CfRecord>().CountAsync(r => r.Dataset == "notes");
            if (left > 1) await Task.Delay(100);
        }
        Assert.Equal(1, left);
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/$data/TrackedNotes?$select=Title")).Status);
    }
}
