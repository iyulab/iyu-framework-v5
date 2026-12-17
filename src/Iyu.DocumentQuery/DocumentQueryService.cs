using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Iyu.DocumentQuery;

/// <summary>A passage given as evidence: read from the document as it is now, not from the index.</summary>
public sealed record DocumentCitation(string DocumentId, string Title, string Scope, string? Heading, int Seq, string Content, double Score);

/// <summary>What a reconcile pass did.</summary>
/// <param name="Checked">Documents in use that were compared with the index.</param>
/// <param name="Repaired">Documents whose passages were written again.</param>
/// <param name="Failed">Documents that could not be repaired or removed; the next pass tries again.</param>
/// <param name="Skipped">True when the pass did not run: another process held the lock, or the index is closed.</param>
/// <param name="Reason">Why the pass did not run.</param>
/// <param name="Reembedded">
/// Passages embedded again because the configured embedding model changed (see <see cref="IDocumentIndex.SwitchModelAsync"/>); 0 otherwise.
/// </param>
/// <param name="Removed">Documents whose passages were taken out because the application no longer has them, or no longer uses them.</param>
public sealed record DocumentReconcileResult(int Checked, int Repaired, int Failed, bool Skipped = false, string? Reason = null, int Reembedded = 0, int Removed = 0);

/// <summary>Options of <see cref="DocumentQueryService"/>.</summary>
public sealed class DocumentQueryOptions
{
    /// <summary>How many citations a search returns at most. Default 3.</summary>
    public int Top { get; set; } = 3;

    /// <summary>
    /// The lowest score a passage needs to be evidence. Null leaves it to the index's own default. The right value depends on the
    /// embedding model and on the documents — pick it from your own labelled questions and pick it again when either changes.
    /// </summary>
    public double? MinScore { get; set; }

    /// <summary>
    /// Wraps a question before it is embedded — for a model that wants an instruction on the query side only. Null embeds the question
    /// as it is.
    /// </summary>
    public Func<string, string>? QueryText { get; set; }

    /// <summary>How the default chunker splits.</summary>
    public DocumentChunkingOptions Chunking { get; } = new();

    /// <summary>How often the background reconcile runs after its first pass. Default 10 minutes; zero runs the first pass only.</summary>
    public TimeSpan ReconcileInterval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Whether the background reconcile runs at all. Default true.</summary>
    public bool BackgroundReconcile { get; set; } = true;

    /// <summary>How many document ids a reconcile reads from the source at a time. Default 100.</summary>
    public int ReconcileBatchSize { get; set; } = 100;
}

/// <summary>
/// Keeps the index in step with the application's documents and answers a search with citations the caller may see. A citation is
/// given only when its document is still in use, still in one of the caller's scopes and unchanged since the passage was indexed — so
/// an index that lags behind the documents (a save it has not seen yet, a delete that failed) never gives stale evidence.
/// </summary>
public sealed class DocumentQueryService(
    IDocumentSource source,
    IDocumentIndex index,
    IDocumentChunker chunker,
    IOptions<DocumentQueryOptions> options,
    ILogger<DocumentQueryService>? logger = null)
{
    private readonly DocumentQueryOptions _options = options.Value;
    private readonly ILogger _log = logger ?? NullLogger<DocumentQueryService>.Instance;

    /// <summary>
    /// Brings one document's passages in step with the document as it is now: writes them when it is in use and changed, removes them when
    /// it is gone or not in use. Call it after the document's own save has committed. When it fails the document is saved all the same and
    /// only its evidence is late — the next reconcile repairs it.
    /// </summary>
    /// <returns>True when the index was written to; false when it already matched.</returns>
    public async Task<bool> SyncAsync(string documentId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(documentId);
        var found = await source.GetAsync([documentId], cancellationToken);
        var document = found.FirstOrDefault(d => d.Id == documentId);
        if (document is not { Active: true })
        {
            await index.DeleteAsync(documentId, cancellationToken);
            return true;
        }
        return await SyncAsync(document, cancellationToken);
    }

    /// <summary>Removes a document's passages. Call it after the document's own delete has committed.</summary>
    public Task DeleteAsync(string documentId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(documentId);
        return index.DeleteAsync(documentId, cancellationToken);
    }

    private async Task<bool> SyncAsync(SourceDocument document, CancellationToken cancellationToken)
    {
        if (document.Id.Contains(':', StringComparison.Ordinal))
            throw new ArgumentException($"A document id must not contain ':' (it is part of a passage id): {document.Id}");
        var passages = PassagesOf(document);
        var indexed = await index.GetPassageIdsAsync(document.Id, cancellationToken);
        if (indexed.SetEquals(passages.Select(p => p.Id))) return false;
        await index.ReplaceAsync(document.Id, passages, cancellationToken);
        return true;
    }

    internal IReadOnlyList<IndexPassage> PassagesOf(SourceDocument document)
    {
        var stamp = DocumentStamp.Of(document, chunker.Version);
        return [.. chunker.Split(document.Content).Select((p, i) => new IndexPassage(
            DocumentStamp.PassageId(document.Id, stamp, i + 1), document.Id, i + 1, p.Heading, p.Content,
            $"{document.Title} {p.Heading}\n{p.Content}", document.Scope, stamp))];
    }

    /// <summary>
    /// Compares every document in use with the index and writes again the ones that differ, then takes out what the index holds of
    /// documents that are gone or not in use. One process at a time runs it (the index's
    /// lock); a failing document does not stop the others. When the configured embedding model has changed it first moves the index to
    /// it (<see cref="IDocumentIndex.SwitchModelAsync"/>) — search stays closed until that is done, and an unfinished move is continued by
    /// the next pass.
    /// </summary>
    public async Task<DocumentReconcileResult> ReconcileAsync(CancellationToken cancellationToken = default)
    {
        var state = await index.CheckAsync(cancellationToken);
        if (!state.Open && !state.ModelChanged) return new DocumentReconcileResult(0, 0, 0, Skipped: true, state.Reason);
        await using var held = await index.TryLockReconcileAsync(cancellationToken);
        if (held is null) return new DocumentReconcileResult(0, 0, 0, Skipped: true, "another process is reconciling");

        var reembedded = 0;
        if (!state.Open)
        {
            try
            {
                reembedded = await index.SwitchModelAsync(cancellationToken);
                _log.LogInformation("The document index moved to the configured embedding model: {Passages} passage(s) embedded again", reembedded);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _log.LogWarning(e, "The document index could not be moved to the configured embedding model; the next reconcile continues");
                return new DocumentReconcileResult(0, 0, 0, Skipped: true, $"the move to the configured embedding model did not finish: {e.GetType().Name}");
            }
            state = await index.CheckAsync(cancellationToken);
            if (!state.Open) return new DocumentReconcileResult(0, 0, 0, Skipped: true, state.Reason, reembedded);
        }

        int @checked = 0, repaired = 0, failed = 0;
        string? after = null;
        while (true)
        {
            var ids = await source.ListActiveIdsAsync(after, Math.Max(1, _options.ReconcileBatchSize), cancellationToken);
            if (ids.Count == 0) break;
            after = ids[^1];
            foreach (var document in await source.GetAsync(ids, cancellationToken))
            {
                if (!document.Active) continue;
                @checked++;
                try
                {
                    if (await SyncAsync(document, cancellationToken)) repaired++;
                }
                catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    failed++;
                    _log.LogWarning(e, "Document {DocumentId} could not be indexed; the next reconcile tries again", document.Id);
                }
            }
        }
        var (removed, notRemoved) = await RemoveLeftoversAsync(cancellationToken);
        return new DocumentReconcileResult(@checked, repaired, failed + notRemoved, Reembedded: reembedded, Removed: removed);
    }

    /// <summary>
    /// The index is read first and the documents after it, so a document saved and indexed meanwhile is found among the documents.
    /// </summary>
    private async Task<(int Removed, int Failed)> RemoveLeftoversAsync(CancellationToken cancellationToken)
    {
        int removed = 0, failed = 0;
        await foreach (var ids in index.GetDocumentIdsAsync(cancellationToken).Chunk(Math.Max(1, _options.ReconcileBatchSize)).WithCancellation(cancellationToken))
        {
            var inUse = (await source.GetAsync(ids, cancellationToken)).Where(d => d.Active).Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var id in ids.Where(id => !inUse.Contains(id)))
            {
                try
                {
                    // The store may hold documents another use of it wrote; only what this module wrote is its to remove.
                    var passages = await index.GetPassageIdsAsync(id, cancellationToken);
                    if (passages.Count == 0 || !passages.All(p => p.StartsWith(id + ":", StringComparison.Ordinal))) continue;
                    await index.DeleteAsync(id, cancellationToken);
                    removed++;
                }
                catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    failed++;
                    _log.LogWarning(e, "The passages of document {DocumentId}, which is gone or not in use, could not be removed; the next reconcile tries again", id);
                }
            }
        }
        return (removed, failed);
    }

    /// <summary>
    /// The passages closest to <paramref name="question"/> within <paramref name="scopes"/>, as citations read from the documents. An empty
    /// scope list returns nothing without embedding the question — a search with no scope filter would search everything. A closed index
    /// (see <see cref="IDocumentIndex.CheckAsync"/>) returns nothing as well; the reason is logged.
    /// </summary>
    public async Task<IReadOnlyList<DocumentCitation>> SearchAsync(
        string question, IReadOnlyCollection<string> scopes, int? top = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentNullException.ThrowIfNull(scopes);
        var allowed = scopes.Where(s => !string.IsNullOrEmpty(s)).ToHashSet(StringComparer.Ordinal);
        if (allowed.Count == 0) return [];
        var state = await index.CheckAsync(cancellationToken);
        if (!state.Open)
        {
            _log.LogWarning("Document search is closed: {Reason}", state.Reason);
            return [];
        }

        var k = top ?? _options.Top;
        var query = _options.QueryText is { } wrap ? wrap(question) : question;
        var hits = await index.SearchAsync(query, allowed, k, _options.MinScore, cancellationToken);
        if (hits.Count == 0) return [];

        // The index decides closeness; the documents decide what may be shown. A hit whose document is gone, not in use, out of the
        // caller's scopes or changed since it was indexed is dropped, and the citation's text is cut from the document as it is now.
        var documents = (await source.GetAsync([.. hits.Select(h => h.DocumentId).Distinct()], cancellationToken))
            .Where(d => d.Active && allowed.Contains(d.Scope))
            .ToDictionary(d => d.Id, StringComparer.Ordinal);
        var current = new Dictionary<string, IReadOnlyList<IndexPassage>>(StringComparer.Ordinal);
        var citations = new List<DocumentCitation>();
        foreach (var hit in hits)
        {
            if (!documents.TryGetValue(hit.DocumentId, out var document)) continue;
            if (!current.TryGetValue(document.Id, out var passages)) current[document.Id] = passages = PassagesOf(document);
            if (passages.FirstOrDefault(p => p.Id == hit.Id) is not { } passage) continue;
            if (_options.MinScore is { } floor && hit.Score < floor) continue;
            citations.Add(new DocumentCitation(document.Id, document.Title, document.Scope, passage.Heading, passage.Seq, passage.Content, hit.Score));
        }
        return [.. citations.OrderByDescending(c => c.Score).ThenBy(c => c.Title, StringComparer.Ordinal).ThenBy(c => c.Seq).Take(k)];
    }
}
