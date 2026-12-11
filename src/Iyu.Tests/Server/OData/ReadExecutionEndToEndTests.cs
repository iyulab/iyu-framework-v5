using System.Collections.Concurrent;
using System.Data.Common;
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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Iyu.Tests.Server.OData;

// Top-level public types for the reason ODataTestServerRoutingTests documents.

public sealed class ExecItem : IyuEntity
{
    public int Seq { get; set; }
    public string Name { get; set; } = "";
    public Guid? BoxId { get; set; }
}

public sealed class ExecItemExt : IyuEntity
{
    public int Seq { get; set; }
    [Iyu.Core.Attributes.Searchable] public string Name { get; set; } = "";
    public Guid? BoxId { get; set; }
    public ExecBoxExt? Box { get; set; }
}

public sealed class ExecBox : IyuEntity { public int Seq { get; set; } }

public sealed class ExecBoxExt : IyuEntity
{
    public int Seq { get; set; }
    public List<ExecItemExt> Items { get; set; } = [];
}

public sealed class ExecNote : IyuEntity { public int Seq { get; set; } }
public sealed class ExecNoteExt : IyuEntity { public int Seq { get; set; } }
public sealed class ExecTag : IyuEntity { public int Seq { get; set; } }
public sealed class ExecTagExt : IyuEntity { public int Seq { get; set; } }

public sealed class ExecContext(DbContextOptions<ExecContext> options) : IyuDbContext(options)
{
    public DbSet<ExecItemExt> Items => Set<ExecItemExt>();
    public DbSet<ExecBoxExt> Boxes => Set<ExecBoxExt>();
    public DbSet<ExecNoteExt> Notes => Set<ExecNoteExt>();
    public DbSet<ExecTagExt> Tags => Set<ExecTagExt>();
}

public sealed class ExecItemsController(ExecContext ctx) : IyuODataController<ExecItemExt, ExecItem>(ctx);
public sealed class ExecBoxesController(ExecContext ctx) : IyuODataController<ExecBoxExt, ExecBox>(ctx);

/// <summary>A subclass that narrows the rows in its own <c>ApplyQuery</c> — to odd sequence numbers.</summary>
public sealed class OddSeqOnlyAttribute : IyuEnableQueryAttribute
{
    public override IQueryable ApplyQuery(IQueryable queryable, ODataQueryOptions queryOptions)
        => base.ApplyQuery(((IQueryable<ExecNoteExt>)queryable).Where(n => n.Seq % 2 == 1), queryOptions);
}

// Not derived from the generic controller, whose Get carries IyuEnableQuery and would stack a second query filter.
public sealed class ExecNotesController(ExecContext ctx) : Microsoft.AspNetCore.OData.Routing.Controllers.ODataController
{
    [OddSeqOnly]
    public IQueryable<ExecNoteExt> Get() => ctx.Notes.AsNoTracking();
}

/// <summary>A set whose GET answers from memory, not from the database.</summary>
public sealed class ExecTagsController(ExecContext ctx) : IyuODataController<ExecTagExt, ExecTag>(ctx)
{
    [IyuEnableQuery]
    public override IQueryable<ExecTagExt> Get()
        => Enumerable.Range(0, 5).Select(i => new ExecTagExt { Id = Guid.NewGuid(), Seq = i }).ToList().AsQueryable();
}

/// <summary>
/// Every statement a GET runs goes to the database asynchronously, carrying the request's abort token — so a
/// request the client has left stops its statement instead of running it to the end on a blocked thread.
/// </summary>
/// <remarks>
/// The stock query attribute runs the page of a paged list, a single entity and <c>/$count</c> synchronously inside
/// the filter, and an unpaged list and <c>$count=true</c> synchronously while the response is written. A command
/// interceptor records how each statement ran and with which token; the request's abort token is replaced by one
/// the test owns, so "the token reached the command" is an identity check rather than a guess.
/// </remarks>
public sealed class ReadExecutionEndToEndTests : IAsyncLifetime
{
    private const string Items = "ExecItems";
    private const string Boxes = "ExecBoxes";
    private const string Notes = "ExecNotes";
    private const string Tags = "ExecTags";
    private const int Rows = 7;

    private readonly string _path = Path.Combine(Path.GetTempPath(), "iyu-exec-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly Recorder _recorder = new();
    private readonly LogCollector _logs = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private Guid _boxId;
    private Guid _firstItemId;

    private sealed record Execution(bool Async, CancellationToken Token, string Sql);

    private sealed class Recorder : DbCommandInterceptor
    {
        public ConcurrentQueue<Execution> Executions { get; } = new();
        public CancellationTokenSource Abort { get; set; } = new();

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Executions.Enqueue(new(false, CancellationToken.None, command.CommandText));
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Executions.Enqueue(new(true, cancellationToken, command.CommandText));
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Executions.Enqueue(new(false, CancellationToken.None, command.CommandText));
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Executions.Enqueue(new(true, cancellationToken, command.CommandText));
            return ValueTask.FromResult(result);
        }
    }

    private sealed class LogCollector : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Category, string Message)> Entries { get; } = new();
        private string _category = "";
        public ILogger CreateLogger(string categoryName) => new Scoped(this, categoryName);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, _category, formatter(state, exception)));
        public void Dispose() { }

        private sealed class Scoped(LogCollector owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => owner.Entries.Enqueue((logLevel, category, formatter(state, exception)));
        }
    }

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        builder.Logging.AddProvider(_logs);
        builder.Services.AddIyuMainServer<ExecContext>(
            configureDb: db => db.UseSqlite($"Data Source={_path}").AddInterceptors(_recorder),
            configure: options =>
            {
                options.ControllerAssemblies.Add(typeof(ExecItemsController).Assembly);
                options.ODataModel.AddEntityPair<ExecItemExt, ExecItem>(Items);
                options.ODataModel.AddEntityPair<ExecBoxExt, ExecBox>(Boxes);
                options.ODataModel.AddEntityPair<ExecNoteExt, ExecNote>(Notes);
                options.ODataModel.AddEntityPair<ExecTagExt, ExecTag>(Tags);
                options.ODataModel.DefaultPageSize = 3;
                // Boxes is unpaged: its list is written straight from the query, not from a cut page.
                options.ODataModel.Page(Boxes, maxTop: null, pageSize: null);
            });

        _app = builder.Build();
        _app.Use((context, next) =>
        {
            context.RequestAborted = _recorder.Abort.Token;
            return next(context);
        });
        _app.UseIyuMainServer();

        using (var scope = _app.Services.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<ExecContext>();
            await ctx.Database.EnsureCreatedAsync();
            var box = new ExecBoxExt { Id = Guid.NewGuid(), Seq = 1 };
            ctx.Boxes.Add(box);
            for (var i = 0; i < Rows; i++)
            {
                var item = new ExecItemExt { Id = Guid.NewGuid(), Seq = i, Name = "n" + i, BoxId = box.Id };
                if (i == 0) _firstItemId = item.Id;
                ctx.Items.Add(item);
            }
            for (var i = 0; i < 6; i++) ctx.Notes.Add(new ExecNoteExt { Id = Guid.NewGuid(), Seq = i });
            await ctx.SaveChangesAsync();
            _boxId = box.Id;
        }

        await _app.StartAsync();
        _client = _app.GetTestClient();
        _recorder.Executions.Clear();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(string url)
    {
        _recorder.Executions.Clear();
        using var response = await _client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return (response.StatusCode, document.RootElement.Clone());
    }

    private void AssertEveryStatementAsyncWithTheRequestToken(int atLeast)
    {
        var executions = _recorder.Executions.ToArray();
        Assert.True(executions.Length >= atLeast, $"expected at least {atLeast} statements, saw {executions.Length}");
        Assert.All(executions, e =>
        {
            Assert.True(e.Async, "ran synchronously: " + e.Sql);
            Assert.Equal(_recorder.Abort.Token, e.Token);
        });
    }

    [Theory]
    [InlineData($"/$data/{Items}")]
    [InlineData($"/$data/{Items}?$select=Seq&$top=2")]
    [InlineData($"/$data/{Items}?$filter=Seq gt 1&$orderby=Name desc")]
    [InlineData($"/$data/{Items}?$expand=Box")]
    [InlineData($"/$data/{Boxes}?$expand=Items")]
    [InlineData($"/$data/{Items}?$search=%22n1%22&$count=true")]
    [InlineData($"/$data/{Items}?$apply=search(%22n1%22)/aggregate($count as Total)")]
    [InlineData($"/$data/{Items}?$apply=groupby((Name),aggregate(Seq with sum as Total))")]
    public async Task A_list_runs_its_statement_asynchronously(string url)
    {
        var (status, body) = await GetAsync(url);

        Assert.True(status == HttpStatusCode.OK, body.ToString());
        AssertEveryStatementAsyncWithTheRequestToken(atLeast: 1);
    }

    [Fact]
    public async Task A_paged_list_keeps_its_stable_order_count_and_next_link()
    {
        var (status, first) = await GetAsync($"/$data/{Items}?$count=true");

        Assert.Equal(HttpStatusCode.OK, status);
        AssertEveryStatementAsyncWithTheRequestToken(atLeast: 2);
        Assert.Contains(_recorder.Executions, e => e.Sql.Contains("ORDER BY", StringComparison.Ordinal));
        Assert.Equal(Rows, first.GetProperty("@odata.count").GetInt32());
        Assert.Equal(3, first.GetProperty("value").GetArrayLength());

        var seen = new List<Guid>();
        var page = first;
        while (true)
        {
            seen.AddRange(page.GetProperty("value").EnumerateArray().Select(r => r.GetProperty("Id").GetGuid()));
            if (!page.TryGetProperty("@odata.nextLink", out var next)) break;
            (status, page) = await GetAsync(next.GetString()!);
            Assert.Equal(HttpStatusCode.OK, status);
            AssertEveryStatementAsyncWithTheRequestToken(atLeast: 1);
        }

        Assert.Equal(Rows, seen.Distinct().Count());
    }

    [Fact]
    public async Task An_unpaged_list_is_written_from_the_query_asynchronously()
    {
        var (status, body) = await GetAsync($"/$data/{Boxes}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, body.GetProperty("value").GetArrayLength());
        Assert.False(body.TryGetProperty("@odata.nextLink", out _));
        AssertEveryStatementAsyncWithTheRequestToken(atLeast: 1);
    }

    [Fact]
    public async Task The_count_segment_runs_asynchronously()
    {
        _recorder.Executions.Clear();
        using var response = await _client.GetAsync($"/$data/{Items}/$count?$filter=Seq lt 5");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("5", await response.Content.ReadAsStringAsync());
        AssertEveryStatementAsyncWithTheRequestToken(atLeast: 1);
    }

    [Fact]
    public async Task A_single_entity_runs_asynchronously_and_a_missing_key_is_still_404()
    {
        var (status, body) = await GetAsync($"/$data/{Items}({_firstItemId})?$select=Seq&$expand=Box");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(0, body.GetProperty("Seq").GetInt32());
        Assert.Equal(_boxId, body.GetProperty("Box").GetProperty("Id").GetGuid());
        AssertEveryStatementAsyncWithTheRequestToken(atLeast: 1);

        (status, body) = await GetAsync($"/$data/{Items}({Guid.NewGuid()})");

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(ODataErrorCodes.KeyNotFound, body.GetProperty("error").GetProperty("code").GetString());
        AssertEveryStatementAsyncWithTheRequestToken(atLeast: 1);
    }

    [Fact]
    public async Task A_client_preference_lowers_the_page()
    {
        _recorder.Executions.Clear();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/$data/{Items}");
        request.Headers.Add("Prefer", "odata.maxpagesize=2");
        using var response = await _client.SendAsync(request);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var body = document.RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, body.GetProperty("value").GetArrayLength());
        Assert.EndsWith("$skip=2", body.GetProperty("@odata.nextLink").GetString());
        AssertEveryStatementAsyncWithTheRequestToken(atLeast: 1);
    }

    [Fact]
    public async Task A_subclass_that_composes_the_query_itself_keeps_its_rows()
    {
        var (status, body) = await GetAsync($"/$data/{Notes}?$orderby=Seq");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([1, 3, 5], body.GetProperty("value").EnumerateArray().Select(r => r.GetProperty("Seq").GetInt32()));
    }

    [Fact]
    public async Task An_in_memory_result_is_queried_as_before()
    {
        var (status, body) = await GetAsync($"/$data/{Tags}?$filter=Seq ge 2&$orderby=Seq desc&$count=true");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(3, body.GetProperty("@odata.count").GetInt32());
        Assert.Equal([4, 3, 2], body.GetProperty("value").EnumerateArray().Select(r => r.GetProperty("Seq").GetInt32()));
        Assert.Empty(_recorder.Executions);
    }

    /// <summary>
    /// The client has gone and the statement runs inside the filter (a page, <c>/$count</c>): it is cancelled before the
    /// response starts, and the request ends as <c>499</c> with nothing logged at Warning or above.
    /// </summary>
    [Theory]
    [InlineData($"/$data/{Items}?$count=true")]
    [InlineData($"/$data/{Items}/$count")]
    [InlineData($"/$data/{Items}(00000000-0000-0000-0000-000000000000)")]
    public async Task A_request_the_client_has_left_ends_as_499_without_a_warning(string url)
    {
        await _recorder.Abort.CancelAsync();
        try
        {
            _logs.Entries.Clear();
            using var response = await _client.GetAsync(url, CancellationToken.None);

            Assert.Equal(499, (int)response.StatusCode);
            Assert.DoesNotContain(_logs.Entries, e => e.Level >= LogLevel.Warning);
        }
        finally
        {
            _recorder.Abort = new CancellationTokenSource();
        }
    }

    /// <summary>
    /// An unpaged list is read while the response is written, so its status is already sent when the client's leaving
    /// cancels the read: the body stops short, and nothing is logged at Warning or above.
    /// </summary>
    [Fact]
    public async Task An_unpaged_list_the_client_has_left_stops_short_without_a_warning()
    {
        await _recorder.Abort.CancelAsync();
        try
        {
            _logs.Entries.Clear();
            using var response = await _client.GetAsync($"/$data/{Boxes}", CancellationToken.None);
            var text = await response.Content.ReadAsStringAsync();

            Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(text).Dispose());
            Assert.DoesNotContain(_recorder.Executions, e => !e.Async);
            Assert.DoesNotContain(_logs.Entries, e => e.Level >= LogLevel.Warning);
        }
        finally
        {
            _recorder.Abort = new CancellationTokenSource();
        }
    }
}
