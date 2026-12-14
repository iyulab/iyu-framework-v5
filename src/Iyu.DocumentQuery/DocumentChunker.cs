using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Iyu.DocumentQuery;

/// <summary>One passage of a document, before it is indexed.</summary>
public sealed record DocumentPassage(string? Heading, string Content);

/// <summary>Splits a document into passages. Replace it to split differently.</summary>
public interface IDocumentChunker
{
    /// <summary>
    /// Names how this chunker splits — change it when the splitting changes. It is part of every document's stamp, so changing it makes
    /// the next reconcile index every document again.
    /// </summary>
    string Version { get; }

    IReadOnlyList<DocumentPassage> Split(string content);
}

/// <summary>
/// The default chunker: a heading line starts a passage and becomes its heading; a passage longer than
/// <see cref="DocumentChunkingOptions.MaxLength"/> is cut at sentence ends.
/// </summary>
public sealed class DocumentChunker : IDocumentChunker
{
    private static readonly Regex MarkdownHeading = new(@"^#{1,4}\s+(.+)$", RegexOptions.CultureInvariant);
    private static readonly Regex SentenceEnd = new(@"(?<=[.!?。])\s+|\n", RegexOptions.CultureInvariant);

    private readonly Regex[] _headings;
    private readonly int _maxLength;

    public DocumentChunker(DocumentChunkingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxLength < 50)
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxLength, "MaxLength must be at least 50 characters.");
        _maxLength = options.MaxLength;
        _headings = [MarkdownHeading, .. options.HeadingPatterns.Select(p => new Regex(p, RegexOptions.CultureInvariant))];
        Version = $"headings:{string.Join('|', options.HeadingPatterns)};max:{_maxLength}";
    }

    public string Version { get; }

    public IReadOnlyList<DocumentPassage> Split(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var passages = new List<DocumentPassage>();
        string? heading = null;
        var lines = new List<string>();
        foreach (var line in content.ReplaceLineEndings("\n").Split('\n'))
        {
            var trimmed = line.Trim();
            if (HeadingOf(trimmed) is { } next)
            {
                Flush(passages, heading, lines);
                heading = next;
            }
            else lines.Add(line);
        }
        Flush(passages, heading, lines);
        return passages;
    }

    private string? HeadingOf(string line)
    {
        foreach (var pattern in _headings)
            if (pattern.Match(line) is { Success: true } m)
                return (m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : m.Value).Trim();
        return null;
    }

    private void Flush(List<DocumentPassage> passages, string? heading, List<string> lines)
    {
        var text = string.Join("\n", lines).Trim();
        lines.Clear();
        if (text.Length == 0) return;
        var current = new StringBuilder();
        foreach (var sentence in SentenceEnd.Split(text))
        {
            if (sentence.Length == 0) continue;
            if (current.Length > 0 && current.Length + sentence.Length > _maxLength)
            {
                passages.Add(new DocumentPassage(heading, current.ToString().Trim()));
                current.Clear();
            }
            current.Append(sentence).Append('\n');
        }
        if (current.ToString().Trim() is { Length: > 0 } rest) passages.Add(new DocumentPassage(heading, rest));
    }
}

/// <summary>How the default chunker splits.</summary>
public sealed class DocumentChunkingOptions
{
    /// <summary>
    /// Extra patterns, beyond Markdown headings, for a line that starts a passage — for example a numbered article («Article 3 …»). The
    /// first capture group is the heading; without one, the whole match is.
    /// </summary>
    public IList<string> HeadingPatterns { get; } = [];

    /// <summary>The longest a passage grows before it is cut at a sentence end. Default 600 characters.</summary>
    public int MaxLength { get; set; } = 600;
}

/// <summary>The stamp of a document's content: what decides whether an indexed passage still belongs to the document as it is now.</summary>
public static class DocumentStamp
{
    /// <summary>The first 16 hex characters of SHA-256 over the title, scope, content and the chunker's version.</summary>
    public static string Of(SourceDocument document, string chunkerVersion)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = string.Join('\u001f', document.Title, document.Scope, document.Content, chunkerVersion);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    /// <summary>A passage's id: document id, stamp and its 1-based position.</summary>
    public static string PassageId(string documentId, string stamp, int seq) => $"{documentId}:{stamp}:{seq}";
}
