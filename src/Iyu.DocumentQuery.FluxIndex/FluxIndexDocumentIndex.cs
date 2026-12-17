using FluxIndex.Core.Application.Interfaces;
using FluxIndex.Core.Domain.Models;
using FluxIndex.Core.Domain.ValueObjects;
using FluxIndex.SDK;
using FluxIndex.Storage.PostgreSQL;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Iyu.DocumentQuery.FluxIndex;

/// <summary>Options of the FluxIndex index.</summary>
public sealed class FluxIndexDocumentQueryOptions
{
    /// <summary>
    /// The PostgreSQL connection string of the database the index lives in (usually the application's). The index opens its own pool
    /// from it, named by <see cref="ApplicationName"/> and capped by <see cref="MaxPoolSize"/>.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>The index pool's cap — it counts against the role's connection limit beside the application's pool. Default 2.</summary>
    public int MaxPoolSize { get; set; } = 2;

    /// <summary>The <c>application_name</c> of the index's connections, so they can be told apart. Default <c>iyu-document-query</c>.</summary>
    public string ApplicationName { get; set; } = "iyu-document-query";

    /// <summary>
    /// Whether FluxIndex creates its tables. Default true. Turn it off when a schema tool owns the database; FluxIndex then expects the
    /// tables to exist.
    /// </summary>
    public bool AutoMigrate { get; set; } = true;

    /// <summary>
    /// Supplies the embedding: call <c>UseEmbeddingService</c> or <c>UseEmbeddingGenerator</c> on the builder. Required — the module ships
    /// no model.
    /// </summary>
    public Action<FluxIndexContextBuilder>? Embedding { get; set; }
}

/// <summary>
/// <see cref="IDocumentIndex"/> on FluxIndex with its PostgreSQL store. Vector search only (no keyword index, no graph, no search cache —
/// another instance's writes would not invalidate it). Scope, stamp, position and heading travel as chunk metadata; the scope filter is
/// applied by the store.
/// </summary>
public sealed class FluxIndexDocumentIndex : IDocumentIndex, IAsyncDisposable
{
    internal const string ScopeKey = "scope", StampKey = "stamp", SeqKey = "seq", HeadingKey = "heading", ContentKey = "content";

    /// <summary>pgvector before 0.8 has no iterative scan: a filtered HNSW search can return fewer than asked, so search stays closed.</summary>
    public static readonly Version MinimumPgvector = new(0, 8);

    private readonly FluxIndexDocumentQueryOptions _options;
    private readonly string _connectionString;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _firstUse = new(1, 1);
    private IFluxIndexContext? _context;

    public FluxIndexDocumentIndex(FluxIndexDocumentQueryOptions options, ILoggerFactory? logs = null)
    {
        Validate(options);
        _options = options;
        _connectionString = PoolConnectionString(options);
        _log = (logs ?? NullLoggerFactory.Instance).CreateLogger<FluxIndexDocumentIndex>();
    }

    internal static void Validate(FluxIndexDocumentQueryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Iyu.DocumentQuery.FluxIndex: ConnectionString is required.");
        if (options.Embedding is null)
            throw new InvalidOperationException("Iyu.DocumentQuery.FluxIndex: Embedding is required — call UseEmbeddingService or UseEmbeddingGenerator on the builder.");
        if (options.MaxPoolSize < 1)
            throw new InvalidOperationException("Iyu.DocumentQuery.FluxIndex: MaxPoolSize must be at least 1.");
    }

    internal static string PoolConnectionString(FluxIndexDocumentQueryOptions options) => new NpgsqlConnectionStringBuilder(options.ConnectionString)
    {
        ApplicationName = options.ApplicationName,
        MaxPoolSize = options.MaxPoolSize,
        Enlist = false,
    }.ConnectionString;

    private IFluxIndexContext Build()
    {
        var builder = FluxIndexContext.CreateBuilder().UsePostgreSQL(_connectionString);
        builder.Options.VectorStore.EnableAutoMigration = _options.AutoMigrate;
        builder.Options.GraphStore.Provider = "None";
        builder.Options.Cache.EnableSearchCache = false;
        builder.WithIndexerOptions(o => o.IndexKeyword = false);
        _options.Embedding!(builder);
        return builder.AddPostgreSQLStorage().SuppressStartupMessages().Build();
    }

    /// <summary>
    /// The context, built on first use and then shared. The first use runs alone: it builds the context and reads the store's recorded
    /// model once, while no other call holds a connection of the pool.
    /// TODO(upstream): FluxIndex 0.112.0 provisions its schema on a second pooled connection while the caller already holds one, so
    /// overlapping first calls on a new database exhaust a small pool. Drop the gate once a FluxIndex release runs that provisioning on the
    /// caller's own connection.
    /// </summary>
    private async Task<IFluxIndexContext> ContextAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _context) is { } ready) return ready;
        await _firstUse.WaitAsync(cancellationToken);
        try
        {
            if (_context is { } built) return built;
            var context = Build();
            try
            {
                await StoreOf(context).GetRecordedIdentityAsync(cancellationToken);
            }
            catch
            {
                await DisposeContextAsync(context);
                throw;
            }
            Volatile.Write(ref _context, context);
            return context;
        }
        finally
        {
            _firstUse.Release();
        }
    }

    private static IVectorStore StoreOf(IFluxIndexContext context) => (IVectorStore)context.ServiceProvider.GetService(typeof(IVectorStore))!;

    private static IEmbeddingService EmbeddingOf(IFluxIndexContext context) =>
        (IEmbeddingService)context.ServiceProvider.GetService(typeof(IEmbeddingService))!;

    public async Task<IReadOnlySet<string>> GetPassageIdsAsync(string documentId, CancellationToken cancellationToken) =>
        (await StoreOf(await ContextAsync(cancellationToken)).GetChunkIdsByDocumentIdAsync(documentId, cancellationToken)).ToHashSet(StringComparer.Ordinal);

    public async Task ReplaceAsync(string documentId, IReadOnlyList<IndexPassage> passages, CancellationToken cancellationToken)
    {
        if (passages.Count == 0)
        {
            await DeleteAsync(documentId, cancellationToken);
            return;
        }
        var chunks = passages.Select(p => new CacheDocumentChunk
        {
            Id = p.Id,
            DocumentId = documentId,
            ChunkIndex = p.Seq - 1,
            TotalChunks = passages.Count,
            Content = p.EmbedText,
            Metadata = new Dictionary<string, object>
            {
                [ScopeKey] = p.Scope, [StampKey] = p.Stamp, [SeqKey] = p.Seq, [HeadingKey] = p.Heading ?? "", [ContentKey] = p.Content,
            },
        }).ToList();
        await (await ContextAsync(cancellationToken)).Indexer.IndexChunksAsync(chunks, documentId, new Dictionary<string, object> { [ScopeKey] = passages[0].Scope }, cancellationToken);
        // Indexing a document replaces its chunks, so the passages of its previous version go with it. Whatever a failure leaves behind,
        // search drops by its stamp and the next reconcile writes again.
    }

    public async Task DeleteAsync(string documentId, CancellationToken cancellationToken) =>
        await (await ContextAsync(cancellationToken)).Indexer.DeleteByDocumentIdAsync(documentId, cancellationToken);

    public async Task<IReadOnlyList<IndexHit>> SearchAsync(string query, IReadOnlyCollection<string> scopes, int top, double? minScore, CancellationToken cancellationToken)
    {
        if (scopes.Count == 0) return [];   // never an unfiltered search
        // The vector-only overload: the scope filter (any of the values) is applied by the store, the floor by FluxIndex.
        var found = await (await ContextAsync(cancellationToken)).Retriever.SearchAsync(query, top, minScore is { } floor ? (float)floor : null,
            new Dictionary<string, object> { [ScopeKey] = scopes.ToArray() }, cancellationToken);
        var hits = new List<IndexHit>();
        foreach (var r in found)
        {
            var chunk = r.DocumentChunk;
            if (chunk is null) continue;
            var m = chunk.Metadata ?? new Dictionary<string, object>();
            if (Text(m, ScopeKey) is not { } scope || Text(m, StampKey) is not { } stamp || Text(m, ContentKey) is not { } content) continue;
            hits.Add(new IndexHit(chunk.Id, chunk.DocumentId, int.TryParse(Text(m, SeqKey), out var seq) ? seq : 0,
                Text(m, HeadingKey) is { Length: > 0 } h ? h : null, content, scope, stamp, r.Score));
        }
        return hits;
    }

    private static string? Text(IDictionary<string, object> metadata, string key) =>
        metadata.TryGetValue(key, out var v) ? v switch { null => null, System.Text.Json.JsonElement j => j.ToString(), _ => v.ToString() } : null;

    public async Task<IndexState> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var version = await PgvectorVersionAsync(cancellationToken);
            if (version is null) return IndexState.Closed("the pgvector extension is not installed");
            if (version < MinimumPgvector) return IndexState.Closed($"pgvector {version} has no iterative scan (0.8 or later needed)");
            var context = await ContextAsync(cancellationToken);
            var current = EmbeddingOf(context).GetIdentity();
            var store = StoreOf(context);
            if (await store.GetRecordedIdentityAsync(cancellationToken) is { } recorded && !recorded.Equals(current))
                return store.SupportsEmbeddingSpaces
                    ? IndexState.OtherModel($"the index was built with {recorded} and the configured embedding is {current}; the next reconcile moves it")
                    : IndexState.Closed($"the index was built with {recorded} and the configured embedding is {current}, and its store cannot switch models");
            return IndexState.Ready;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _log.LogWarning(e, "The document index could not be checked");
            return IndexState.Closed($"the index could not be checked: {e.GetType().Name}");
        }
    }

    internal async Task<Version?> PgvectorVersionAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT extversion FROM pg_extension WHERE extname = 'vector'", connection);
        return await command.ExecuteScalarAsync(cancellationToken) is string text && Version.TryParse(text, out var v) ? v : null;
    }

    public async Task<int> SwitchModelAsync(CancellationToken cancellationToken)
    {
        var context = await ContextAsync(cancellationToken);
        var previous = await StoreOf(context).GetRecordedIdentityAsync(cancellationToken);
        // FluxIndex builds the configured model's space beside the active one, checks it, then makes it active in one step.
        var result = await context.Indexer.SwitchEmbeddingAsync(EmbeddingOf(context), new EmbeddingSwitchOptions(), cancellationToken);
        if (result.Outcome == EmbeddingSwitchOutcome.Switched && previous is not null && !previous.Equals(EmbeddingOf(context).GetIdentity()))
            await DropAsync(context, previous, cancellationToken);
        return result.Embedded;
    }

    /// <summary>
    /// Removes the space the switch left behind: its vectors answer nothing once the configured model's are active, and a later switch back
    /// embeds again in any case.
    /// </summary>
    private async Task DropAsync(IFluxIndexContext context, EmbeddingIdentity previous, CancellationToken cancellationToken)
    {
        try
        {
            await context.Indexer.DropEmbeddingSpaceAsync(previous, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _log.LogWarning(e, "The vectors of the previous embedding model {Model} could not be removed; they take space and answer nothing", previous);
        }
    }

    public async Task<IAsyncDisposable?> TryLockReconcileAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtext('iyu-document-query:reconcile'))", connection);
            if (await command.ExecuteScalarAsync(cancellationToken) is true) return new ReconcileLock(connection);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
        await connection.DisposeAsync();
        return null;
    }

    private sealed class ReconcileLock(NpgsqlConnection connection) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtext('iyu-document-query:reconcile'))", connection);
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            finally
            {
                await connection.DisposeAsync();   // closing the session releases the lock as well
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _context, null) is { } context) await DisposeContextAsync(context);
        _firstUse.Dispose();
    }

    private static async ValueTask DisposeContextAsync(IFluxIndexContext context)
    {
        if (context is IAsyncDisposable a) await a.DisposeAsync();
        else (context as IDisposable)?.Dispose();
    }
}
