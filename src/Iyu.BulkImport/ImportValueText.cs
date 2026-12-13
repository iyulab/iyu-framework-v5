using System.Globalization;

namespace Iyu.BulkImport;

/// <summary>
/// Writes a converted value as text and reads it back as the same value — how a store keeps <see cref="ImportRow.Values"/> in a text
/// column without losing their types. The column's <see cref="ImportValueKind"/> says what the text reads back as.
/// </summary>
public static class ImportValueText
{
    /// <summary>The value as invariant text; null for null.</summary>
    /// <param name="value">A value a conversion produced.</param>
    /// <exception cref="ArgumentException">The value is not of a type any <see cref="ImportValueKind"/> converts to.</exception>
    public static string? Format(object? value) => value switch
    {
        null => null,
        string text => text,
        long whole => whole.ToString(CultureInfo.InvariantCulture),
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        bool flag => flag ? "true" : "false",
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTime moment => moment.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"A value of type {value.GetType().Name} is not an import value.", nameof(value)),
    };

    /// <summary>Reads <paramref name="text"/> back as a value of <paramref name="kind"/>.</summary>
    /// <param name="kind">The column's kind.</param>
    /// <param name="text">What <see cref="Format"/> wrote.</param>
    public static object? Parse(ImportValueKind kind, string? text) => text is null ? null : kind switch
    {
        ImportValueKind.Text or ImportValueKind.Code => text,
        ImportValueKind.Integer => long.Parse(text, CultureInfo.InvariantCulture),
        ImportValueKind.Decimal => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture),
        ImportValueKind.Boolean => text == "true",
        ImportValueKind.Date => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture),
        ImportValueKind.Time => TimeOnly.ParseExact(text, "HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        ImportValueKind.DateTime => DateTime.ParseExact(text, "yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
