using System.Globalization;

namespace Iyu.Shared;

/// <summary>
/// A number as the decimal a person reads in it. A binary floating-point value holds 49.97 as 49.96999999999999886…; .NET 10 rounded
/// the conversion to the digits the type can vouch for, .NET 11 keeps every one of them. Rounding here gives one answer on both.
/// </summary>
internal static class DecimalReading
{
    /// <exception cref="OverflowException">The value is beyond what a decimal holds.</exception>
    /// <exception cref="FormatException">The value is not a number.</exception>
    public static decimal Of(object? value) => value switch
    {
        double d => Parse(d.ToString("G15", CultureInfo.InvariantCulture)),
        float f => Parse(f.ToString("G7", CultureInfo.InvariantCulture)),
        _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
    };

    private static decimal Parse(string digits) => decimal.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture);
}
