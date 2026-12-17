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

/// <summary>Write side with a numeric row version — the shape PostgreSQL's <c>xmin</c> takes in EF.</summary>
public sealed class GuardedNote : IyuEntity
{
    public string Memo { get; set; } = "";
    [Timestamp] public uint Version { get; set; }
}

public sealed class GuardedNoteExt : IyuEntity
{
    public string Memo { get; set; } = "";
    [Timestamp] public uint Version { get; set; }
}

/// <summary>A set with no version at all.</summary>
public sealed class LooseNote : IyuEntity
{
    public string Memo { get; set; } = "";
}

public sealed class LooseNoteExt : IyuEntity
{
    public string Memo { get; set; } = "";
}

public sealed class GuardedNoteContext(DbContextOptions<GuardedNoteContext> options) : IyuDbContext(options)
{
    public DbSet<GuardedNote> Notes => Set<GuardedNote>();
    public DbSet<GuardedNoteExt> NotesExt => Set<GuardedNoteExt>();
    public DbSet<LooseNote> Loose => Set<LooseNote>();
    public DbSet<LooseNoteExt> LooseExt => Set<LooseNoteExt>();
}

public sealed class GuardedNotesController(GuardedNoteContext ctx) : IyuODataController<GuardedNoteExt, GuardedNote>(ctx);

public sealed class LooseNotesController(GuardedNoteContext ctx) : IyuODataController<LooseNoteExt, LooseNote>(ctx);

/// <summary>
/// <see cref="IfMatchPrecondition"/> on a dedicated endpoint and in a worker: the version OData gives a row is
/// the one checked, a stale one is a 412 with the OData endpoints' code, and a change landing between the check
/// and the save loses the same way.
/// </summary>
/// <remarks>
/// InMemory does not maintain a row version, so "someone else's" write moves the version itself — as the OData
/// If-Match tests do. It does check a concurrency token's original value at save, which is what the
/// between-check-and-save case relies on.
/// </remarks>
public class IfMatchOutsideODataTests
{
    private static readonly Guid NoteId = Guid.NewGuid();
    private static readonly Guid LooseId = Guid.NewGuid();

    private sealed record Host(WebApplication App, HttpClient Http) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() { Http.Dispose(); await App.DisposeAsync(); }

        public async Task<T> WithDbAsync<T>(Func<GuardedNoteContext, Task<T>> action)
        {
            using var scope = App.Services.CreateScope();
            return await action(scope.ServiceProvider.GetRequiredService<GuardedNoteContext>());
        }

        public IfMatchPrecondition IfMatch => App.Services.GetRequiredService<IfMatchPrecondition>();
    }

    private static async Task<Host> StartAsync()
    {
        var dbName = "if-match-outside-" + Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddIyuMainServer<GuardedNoteContext>(
            configureDb: db => db.UseInMemoryDatabase(dbName),
            configure: options =>
            {
                options.ControllerAssemblies.Add(typeof(GuardedNotesController).Assembly);
                options.ODataModel.AddEntityPair<GuardedNoteExt, GuardedNote>("GuardedNotes");
                options.ODataModel.AddEntityPair<LooseNoteExt, LooseNote>("LooseNotes");
            });
        var app = builder.Build();
        app.UseIyuMainServer();

        // A dedicated endpoint, written the way the type's documentation says. `interfere` lands another
        // writer's change after the check and before the save.
        app.MapPost("/notes/{id:guid}/memo", async (
            Guid id, string memo, bool? interfere, HttpRequest request, GuardedNoteContext db,
            IfMatchPrecondition ifMatch, IServiceProvider services, CancellationToken ct) =>
        {
            var note = await db.Notes.FirstOrDefaultAsync(n => n.Id == id, ct);
            if (note is null) return Results.NotFound();
            var precondition = await ifMatch.EvaluateAsync<GuardedNoteExt, GuardedNote>(request, db, note, ct);
            if (precondition.Failed) return IfMatchPrecondition.PreconditionFailed();

            if (interfere == true)
            {
                using var other = services.CreateScope();
                await MoveToNextVersionAsync(other.ServiceProvider.GetRequiredService<GuardedNoteContext>(), "theirs");
            }

            note.Memo = memo;
            if (!await IfMatchPrecondition.SaveAsync(db, precondition, ct)) return IfMatchPrecondition.PreconditionFailed();
            return Results.NoContent();
        });
        app.MapPost("/loose/{id:guid}/memo", async (
            Guid id, string memo, HttpRequest request, GuardedNoteContext db, IfMatchPrecondition ifMatch, CancellationToken ct) =>
        {
            var note = await db.Loose.FirstAsync(n => n.Id == id, ct);
            var precondition = await ifMatch.EvaluateAsync<LooseNoteExt, LooseNote>(request, db, note, ct);
            if (precondition.Failed) return IfMatchPrecondition.PreconditionFailed();
            note.Memo = memo;
            await IfMatchPrecondition.SaveAsync(db, precondition, ct);
            return Results.NoContent();
        });

        await app.StartAsync();
        var host = new Host(app, app.GetTestServer().CreateClient());
        await host.WithDbAsync(async db =>
        {
            db.Notes.Add(new GuardedNote { Id = NoteId, Memo = "first", Version = 7 });
            db.NotesExt.Add(new GuardedNoteExt { Id = NoteId, Memo = "first", Version = 7 });
            db.Loose.Add(new LooseNote { Id = LooseId, Memo = "first" });
            db.LooseExt.Add(new LooseNoteExt { Id = LooseId, Memo = "first" });
            return await db.SaveChangesAsync();
        });
        return host;
    }

    private static async Task<int> MoveToNextVersionAsync(GuardedNoteContext db, string memo)
    {
        var note = await db.Notes.SingleAsync(n => n.Id == NoteId);
        var view = await db.NotesExt.SingleAsync(n => n.Id == NoteId);
        note.Memo = view.Memo = memo;
        note.Version = view.Version = note.Version + 1;
        return await db.SaveChangesAsync();
    }

    private static async Task<string> ODataEtagAsync(Host host)
    {
        var body = await host.Http.GetStringAsync($"/$data/GuardedNotes({NoteId})");
        return JsonDocument.Parse(body).RootElement.GetProperty("@odata.etag").GetString()!;
    }

    private static HttpRequestMessage SetMemo(string memo, string? ifMatch, bool interfere = false)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"/notes/{NoteId}/memo?memo={memo}&interfere={interfere}");
        if (ifMatch is not null) req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return req;
    }

    private static Task<string> StoredMemoAsync(Host host)
        => host.WithDbAsync(async db => (await db.Notes.AsNoTracking().SingleAsync(n => n.Id == NoteId)).Memo);

    private static async Task AssertPreconditionFailedAsync(HttpResponseMessage res)
    {
        Assert.Equal(HttpStatusCode.PreconditionFailed, res.StatusCode);
        var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(ODataErrorCodes.PreconditionFailed, body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_version_read_through_OData_is_accepted_by_the_dedicated_endpoint()
    {
        await using var host = await StartAsync();

        using var res = await host.Http.SendAsync(SetMemo("mine", await ODataEtagAsync(host)));

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal("mine", await StoredMemoAsync(host));
    }

    [Fact]
    public async Task A_version_the_row_no_longer_has_is_refused_with_the_OData_code()
    {
        await using var host = await StartAsync();
        var etag = await ODataEtagAsync(host);
        await host.WithDbAsync(db => MoveToNextVersionAsync(db, "theirs"));

        using var res = await host.Http.SendAsync(SetMemo("mine", etag));

        await AssertPreconditionFailedAsync(res);
        Assert.Equal("theirs", await StoredMemoAsync(host));
    }

    [Theory]
    [InlineData("W/\"%%\"")] // not base64
    [InlineData("\"\"")]     // an entity tag with nothing in it
    public async Task A_tag_OData_never_wrote_is_a_412_on_both_routes(string ifMatch)
    {
        await using var host = await StartAsync();
        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/$data/GuardedNotes({NoteId})")
        {
            Content = new StringContent("{\"Memo\":\"mine\"}", System.Text.Encoding.UTF8, "application/json"),
        };
        patch.Headers.TryAddWithoutValidation("If-Match", ifMatch);

        using var dedicated = await host.Http.SendAsync(SetMemo("mine", ifMatch));
        using var odata = await host.Http.SendAsync(patch);

        Assert.Equal(HttpStatusCode.PreconditionFailed, dedicated.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, odata.StatusCode);
    }

    [Fact]
    public async Task A_change_between_the_check_and_the_save_loses_with_the_same_412()
    {
        await using var host = await StartAsync();

        using var res = await host.Http.SendAsync(SetMemo("mine", await ODataEtagAsync(host), interfere: true));

        await AssertPreconditionFailedAsync(res);
        Assert.Equal("theirs", await StoredMemoAsync(host));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("*")]
    public async Task No_header_or_any_version_writes_unconditionally(string? ifMatch)
    {
        await using var host = await StartAsync();
        await host.WithDbAsync(db => MoveToNextVersionAsync(db, "theirs"));

        using var res = await host.Http.SendAsync(SetMemo("mine", ifMatch));

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal("mine", await StoredMemoAsync(host));
    }

    [Fact]
    public async Task A_set_without_a_version_ignores_the_header()
    {
        await using var host = await StartAsync();
        var req = new HttpRequestMessage(HttpMethod.Post, $"/loose/{LooseId}/memo?memo=mine");
        req.Headers.TryAddWithoutValidation("If-Match", "W/\"Nw==\"");

        using var res = await host.Http.SendAsync(req);

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
    }

    [Fact]
    public async Task ETagOf_gives_the_string_OData_gives_the_same_row()
    {
        await using var host = await StartAsync();
        var odata = await ODataEtagAsync(host);

        var row = await host.WithDbAsync(db => db.NotesExt.AsNoTracking().SingleAsync(n => n.Id == NoteId));

        Assert.Equal(odata, host.IfMatch.ETagOf(row));
        // The write type's own version is the same string where the pair names the token alike.
        Assert.Equal(odata, await host.WithDbAsync(async db => host.IfMatch.VersionOf(db, await db.Notes.SingleAsync(n => n.Id == NoteId))));
    }

    [Fact]
    public async Task ETagOf_a_set_without_a_version_is_null()
    {
        await using var host = await StartAsync();

        Assert.Null(host.IfMatch.ETagOf(new LooseNoteExt { Id = LooseId }));
    }

    [Fact]
    public async Task A_worker_naming_the_version_it_read_writes_and_a_stale_one_does_not()
    {
        await using var host = await StartAsync();
        var etag = await ODataEtagAsync(host);

        var first = await host.WithDbAsync(async db =>
        {
            var note = await db.Notes.SingleAsync(n => n.Id == NoteId);
            var precondition = await host.IfMatch.EvaluateAsync<GuardedNoteExt, GuardedNote>(db, note, etag);
            note.Memo = "worker";
            note.Version++;
            var view = await db.NotesExt.SingleAsync(n => n.Id == NoteId);
            view.Version = note.Version;
            return !precondition.Failed && await IfMatchPrecondition.SaveAsync(db, precondition);
        });
        var second = await host.WithDbAsync(async db =>
        {
            var note = await db.Notes.SingleAsync(n => n.Id == NoteId);
            return await host.IfMatch.EvaluateAsync<GuardedNoteExt, GuardedNote>(db, note, etag);
        });

        Assert.True(first);
        Assert.Equal("worker", await StoredMemoAsync(host));
        Assert.True(second.Failed);
    }

    [Theory]
    [InlineData("not an entity tag")]
    [InlineData("W/\"LTE=\"")] // -1: no version a uint row version can have
    public async Task A_worker_handed_text_that_names_no_version_is_refused(string etag)
    {
        await using var host = await StartAsync();

        var precondition = await host.WithDbAsync(async db =>
        {
            var note = await db.Notes.SingleAsync(n => n.Id == NoteId);
            return await host.IfMatch.EvaluateAsync<GuardedNoteExt, GuardedNote>(db, note, etag);
        });

        Assert.True(precondition.Failed);
    }

    [Fact]
    public async Task A_read_type_that_is_not_served_is_a_programming_error()
    {
        await using var host = await StartAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.WithDbAsync(async db =>
        {
            var note = await db.Notes.SingleAsync(n => n.Id == NoteId);
            return await host.IfMatch.EvaluateAsync<StampedOrderExt, GuardedNote>(db, note, "W/\"Nw==\"");
        }));
    }
}

/// <summary>The SQL Server shape (<c>rowversion</c> as <c>byte[]</c>): the ETag the type gives is OData's.</summary>
public class IfMatchOutsideODataBinaryVersionTests
{
    [Fact]
    public async Task ETagOf_a_binary_row_version_gives_the_string_OData_gives()
    {
        var id = Guid.NewGuid();
        var dbName = "if-match-outside-binary-" + Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddIyuMainServer<StampedOrderContext>(
            configureDb: db => db.UseInMemoryDatabase(dbName),
            configure: options =>
            {
                options.ControllerAssemblies.Add(typeof(StampedOrdersController).Assembly);
                options.ODataModel.AddEntityPair<StampedOrderExt, StampedOrder>("StampedOrders");
            });
        await using var app = builder.Build();
        app.UseIyuMainServer();
        await app.StartAsync();
        var row = new StampedOrderExt { Id = id, Memo = "a", Version = [0, 0, 0, 0, 0, 0, 7, 209] };
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StampedOrderContext>();
            db.Orders.Add(new StampedOrder { Id = id, Memo = "a", Version = row.Version });
            db.OrdersExt.Add(row);
            await db.SaveChangesAsync();
        }
        using var http = app.GetTestServer().CreateClient();
        var body = JsonDocument.Parse(await http.GetStringAsync($"/$data/StampedOrders({id})")).RootElement;

        var etag = app.Services.GetRequiredService<IfMatchPrecondition>().ETagOf(row);

        Assert.Equal(body.GetProperty("@odata.etag").GetString(), etag);
        using var read = app.Services.CreateScope();
        var context = read.ServiceProvider.GetRequiredService<StampedOrderContext>();
        Assert.Equal(etag, app.Services.GetRequiredService<IfMatchPrecondition>().VersionOf(context, await context.Orders.SingleAsync()));
    }
}
