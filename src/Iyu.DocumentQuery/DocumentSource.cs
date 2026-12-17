namespace Iyu.DocumentQuery;

/// <summary>
/// A document as the application holds it now. <see cref="Scope"/> is the key a caller's access is decided by (a category, a folder,
/// a department) — the application computes which keys a caller may see and passes them to the search.
/// </summary>
/// <param name="Id">The document's id. It becomes part of every passage id, so it must not contain ':'.</param>
/// <param name="Title">The title. It is embedded with every passage, so a question that names the document finds it.</param>
/// <param name="Scope">The access key.</param>
/// <param name="Content">The text. Markdown headings start a new passage.</param>
/// <param name="Active">Whether the document is in use. A document that is not gives no evidence and is taken out of the index.</param>
public sealed record SourceDocument(string Id, string Title, string Scope, string Content, bool Active = true);

/// <summary>
/// The application's documents — the source of truth the index follows. Implement it over the application's own table; the module never
/// writes to it.
/// </summary>
public interface IDocumentSource
{
    /// <summary>
    /// The ids of the documents in use, in a stable order, at most <paramref name="limit"/> of them after <paramref name="after"/> (null:
    /// from the start). An empty list ends the listing.
    /// </summary>
    Task<IReadOnlyList<string>> ListActiveIdsAsync(string? after, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// The documents with these ids as they are now. An id with no document is left out — and the reconcile pass takes its passages out of the
    /// index, so this does not filter by who asks.
    /// </summary>
    Task<IReadOnlyList<SourceDocument>> GetAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken);
}
