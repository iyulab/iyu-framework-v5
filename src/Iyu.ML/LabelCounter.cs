namespace Iyu.ML;

/// <summary>Counts labels and says which one was seen most.</summary>
internal sealed class LabelCounter
{
    private readonly Dictionary<string, (object Sample, long Count)> _counts = new(StringComparer.Ordinal);

    /// <summary>How many labels were counted.</summary>
    public long Total { get; private set; }

    public void Add(IReadOnlyDictionary<string, object?> row, string label)
    {
        if (!row.TryGetValue(label, out var value) || value is null)
            return;
        var key = MLCsv.Format(value);
        _counts[key] = _counts.TryGetValue(key, out var seen) ? (seen.Sample, seen.Count + 1) : (value, 1);
        Total++;
    }

    /// <summary>The label and its share. On a tie the label that sorts first, so the answer does not depend on the order rows arrived in.</summary>
    public (object Value, double Share) MostFrequent()
    {
        var best = _counts.OrderByDescending(p => p.Value.Count).ThenBy(p => p.Key, StringComparer.Ordinal).First();
        return (best.Value.Sample, (double)best.Value.Count / Total);
    }
}
