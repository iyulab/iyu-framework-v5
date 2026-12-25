using System.Globalization;

namespace Iyu.ML;

/// <summary>Reading numbers out of the loosely typed values a row carries.</summary>
internal static class MLValues
{
    /// <summary>
    /// Reads <paramref name="value"/> as a number. <c>null</c> is "no value" and returns <c>false</c>; a numeric value returns
    /// <c>true</c>; anything else — text, a boolean, a non-finite number — is an error naming <paramref name="column"/>, because
    /// guessing at what a value was meant to be would turn a data mistake into a quietly wrong answer.
    /// </summary>
    public static bool TryRead(object? value, string column, out double number)
    {
        number = 0;
        if (value is null)
            return false;

        switch (value)
        {
            case double or float or decimal or sbyte or byte or short or ushort or int or uint or long or ulong:
                number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
            default:
                throw new ArgumentException($"Column '{column}' holds a {value.GetType().Name}, which is not a number.", "row");
        }

        if (!double.IsFinite(number))
            throw new ArgumentException($"Column '{column}' holds a number that is not finite.", "row");
        return true;
    }

    /// <summary>The median of <paramref name="sorted"/>, which must be sorted ascending and not empty.</summary>
    public static double Median(IReadOnlyList<double> sorted)
    {
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>
    /// Where the next value lies with probability <paramref name="coverage"/> when it comes from where <paramref name="sorted"/> came
    /// from, or <c>null</c> when there are too few values to say. The bounds are values themselves, chosen so that the share holds for a
    /// new value and not only for the ones at hand, among which any interval looks better than it is.
    /// </summary>
    public static MLInterval? IntervalOf(IReadOnlyList<double> sorted, double coverage)
    {
        // The next of n + 1 values is equally likely to take any place among them. The small addition undoes the rounding of 1 - coverage.
        var outside = (int)Math.Floor((sorted.Count + 1) * (1 - coverage) / 2 + 1e-9);
        return outside < 1 ? null : new MLInterval(sorted[outside - 1], sorted[^outside], coverage);
    }

    /// <summary>The label column, or a refusal: what is fitted or measured here needs an answer to go by.</summary>
    public static string LabelOf(MLDatasetDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Label
            ?? throw new ArgumentException($"Dataset '{definition.Name}' has no label column, so there is no answer to go by.", nameof(definition));
    }

    /// <summary>Adds the label of a row, if it has one, as a number.</summary>
    public static void AddNumber(List<double> values, IReadOnlyDictionary<string, object?> row, string label)
    {
        if (row.TryGetValue(label, out var value) && TryRead(value, label, out var number))
            values.Add(number);
    }

    /// <summary>Refuses a baseline that could not be told from another.</summary>
    public static void RequireNames(string modelName, string version)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            throw new ArgumentException("A baseline needs a model name.", nameof(modelName));
        if (string.IsNullOrWhiteSpace(version))
            throw new ArgumentException("A baseline needs a version.", nameof(version));
    }

    /// <summary>A fresh identifier for one answer; time-ordered, so answers sort in the order they were given.</summary>
    public static string NewPredictionId() => Guid.CreateVersion7().ToString("N", CultureInfo.InvariantCulture);
}
