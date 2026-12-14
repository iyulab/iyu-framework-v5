namespace Iyu.DataQuery;

/// <summary>
/// Takes one query or JSON block out of a model's reply. Models fence and explain in different shapes — some open no fence and close one after
/// the query, then add an explanation — so stripping only the first and last fence lets the explanation into the query.
/// </summary>
public static class CodeBlock
{
    /// <summary>
    /// The block to use: with no fence, the whole reply; otherwise the first non-empty block in the requested language, then the first with no
    /// language, then the first. A reply that starts without a fence and has an odd number of fences, the first carrying no language after some
    /// text, treats that fence as a closing one.
    /// </summary>
    /// <param name="output">The model's reply.</param>
    /// <param name="language">The language the block should be in (<c>"sql"</c>, <c>"json"</c>).</param>
    public static string Extract(string output, string language)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(language);
        var lines = output.Replace("\r\n", "\n").Split('\n');
        var fences = Enumerable.Range(0, lines.Length).Where(i => lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal)).ToList();
        if (fences.Count == 0) return output.Trim();

        var blocks = new List<(string Lang, string Body)>();
        var f = 0;
        if (InfoOf(lines[fences[0]]).Length == 0 && fences.Count % 2 == 1 && lines.Take(fences[0]).Any(l => l.Trim().Length > 0))
        {
            blocks.Add(("", Join(lines, 0, fences[0])));
            f = 1;
        }
        while (f < fences.Count)
        {
            var open = fences[f];
            var close = f + 1 < fences.Count ? fences[f + 1] : lines.Length;
            blocks.Add((InfoOf(lines[open]), Join(lines, open + 1, close)));
            f += 2;
        }
        var pick = blocks.FirstOrDefault(b => b.Lang.Equals(language, StringComparison.OrdinalIgnoreCase) && b.Body.Length > 0);
        if (pick.Body is null) pick = blocks.FirstOrDefault(b => b.Lang.Length == 0 && b.Body.Length > 0);
        if (pick.Body is null) pick = blocks.FirstOrDefault(b => b.Body.Length > 0);
        return pick.Body ?? "";
    }

    private static string InfoOf(string fenceLine) => fenceLine.Trim()[3..].Trim();

    private static string Join(string[] lines, int from, int to) => string.Join("\n", lines[from..to]).Trim();
}
