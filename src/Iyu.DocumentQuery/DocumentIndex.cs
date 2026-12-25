namespace Iyu.DocumentQuery;

/// <summary>A passage to put in the index. <see cref="EmbedText"/> is what is embedded; <see cref="Content"/> is what a citation shows.</summary>
public sealed record IndexPassage(string Id, string DocumentId, int Seq, string? Heading, string Content, string EmbedText, string Scope, string Stamp);

/// <summary>A passage the index found, with the values it was stored with.</summary>
public sealed record IndexHit(string Id, string DocumentId, int Seq, string? Heading, string Content, string Scope, string Stamp, double Score);

/// <summary>Whether the index can be searched now.</summary>
/// <param name="Open">False closes search: it returns no evidence instead of evidence that may be wrong.</param>
/// <param name="Reason">Why it is closed — for logs, never shown to a caller.</param>
/// <param name="ModelChanged">
/// True when it is closed only because the stored vectors were made by another embedding model than the configured one, and
/// <see cref="IDocumentIndex.SwitchModelAsync"/> can move them to the configured one.
/// </param>
public sealed record IndexState(bool Open, string? Reason = null, bool ModelChanged = false)
{
    public static readonly IndexState Ready = new(true);

    public static IndexState Closed(string reason) => new(false, reason);

    /// <summary>Closed until the index is moved to the configured embedding model (<see cref="IDocumentIndex.SwitchModelAsync"/>).</summary>
    public static IndexState OtherModel(string reason) => new(false, reason, ModelChanged: true);
}

/// <summary>
/// The index an adapter supplies. The module decides what goes in and what a hit is worth; the adapter only stores, finds and removes
/// passages.
/// </summary>
public interface IDocumentIndex
{
    /// <summary>The ids of the passages the index holds for a document.</summary>
    Task<IReadOnlySet<string>> GetPassageIdsAsync(string documentId, CancellationToken cancellationToken);

    /// <summary>
    /// Makes the document consist of exactly these passages: the new ones are written first and the others removed after, so a failure
    /// leaves the previous passages in place.
    /// </summary>
    Task ReplaceAsync(string documentId, IReadOnlyList<IndexPassage> passages, CancellationToken cancellationToken);

    /// <summary>
    /// The ids of the documents the index holds passages of, each once, in any order. The reconcile pass reads it to find the documents the
    /// application no longer has, and deletes them while it reads.
    /// </summary>
    IAsyncEnumerable<string> GetDocumentIdsAsync(CancellationToken cancellationToken);

    /// <summary>Removes every passage of a document.</summary>
    Task DeleteAsync(string documentId, CancellationToken cancellationToken);

    /// <summary>
    /// The passages closest to <paramref name="query"/> within <paramref name="scopes"/> (never empty — the module does not call it then),
    /// at most <paramref name="top"/>, scoring at least <paramref name="minScore"/> when one is given.
    /// </summary>
    Task<IReadOnlyList<IndexHit>> SearchAsync(string query, IReadOnlyCollection<string> scopes, int top, double? minScore, CancellationToken cancellationToken);

    /// <summary>Whether search is open now (the store is reachable, the stored vectors were made by the current embedding model, …).</summary>
    Task<IndexState> CheckAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Moves the index to the configured embedding model after <see cref="CheckAsync"/> reported <see cref="IndexState.ModelChanged"/>:
    /// every stored passage is embedded again with it, the new vectors become the ones searched, and the old ones are removed. Search stays
    /// closed until it returns. A failure leaves the old vectors in use and what was embedded so far kept, so calling it again continues.
    /// An adapter may empty the index instead and leave the writing to the reconcile pass, which goes on to compare every document.
    /// The reconcile pass calls it while holding the reconcile lock.
    /// </summary>
    /// <returns>The passages embedded by this call (0 when the index was already on the configured model).</returns>
    Task<int> SwitchModelAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Takes the lock that lets one process reconcile at a time, or returns null when another holds it. Disposing the result releases it.
    /// </summary>
    Task<IAsyncDisposable?> TryLockReconcileAsync(CancellationToken cancellationToken);
}
