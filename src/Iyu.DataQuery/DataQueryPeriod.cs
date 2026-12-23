using System.Globalization;

namespace Iyu.DataQuery;

/// <summary>The period a question names — «last month», «this week» — as dates, both ends included.</summary>
/// <param name="From">The first day.</param>
/// <param name="To">The last day.</param>
public sealed record DataQueryPeriod(DateOnly From, DateOnly To)
{
    /// <summary>The first day.</summary>
    public DateOnly From { get; } = To >= From ? From : throw new ArgumentException("A period cannot end before it starts.", nameof(To));

    /// <summary>The month as <c>yyyy-MM</c> when the period is one whole calendar month; otherwise <c>null</c>.</summary>
    public string? Month => From.Day == 1 && To == From.AddMonths(1).AddDays(-1) ? From.ToString("yyyy-MM", CultureInfo.InvariantCulture) : null;

    /// <summary>Whether <paramref name="day"/> falls inside the period.</summary>
    public bool Covers(DateOnly day) => From <= day && day <= To;

    /// <summary>
    /// Whether <paramref name="sql"/> filters by this period, as far as its text shows: it names the first day, the last day, the day after
    /// the last (a half-open range) — as <c>yyyy-MM-dd</c> or <c>'yyyyMMdd'</c> — or, for a whole month, the month as <c>'yyyy-MM'</c>. A statement that computes its bounds from
    /// <c>current_date</c> is not recognised, which is why the prompt gives the dates.
    /// </summary>
    public bool IsUsedBy(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        bool Basic(DateOnly d) => sql.Contains(d.ToString("\\'yyyyMMdd\\'", CultureInfo.InvariantCulture), StringComparison.Ordinal);
        static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return sql.Contains(Iso(From), StringComparison.Ordinal) || sql.Contains(Iso(To), StringComparison.Ordinal)
            || sql.Contains(Iso(To.AddDays(1)), StringComparison.Ordinal)
            || (Month is { } month && sql.Contains($"'{month}'", StringComparison.Ordinal))
            || Basic(From) || Basic(To) || Basic(To.AddDays(1));
    }
}

/// <summary>Reads the period a question names. How a period is said is a language's — the application supplies the reader; without one,
/// questions have no period and the flow does not check for one.</summary>
public interface IDataQueryPeriodReader
{
    /// <summary>The period <paramref name="question"/> names, read on <paramref name="today"/>; <c>null</c> when it names none.</summary>
    DataQueryPeriod? Read(string question, DateOnly today);
}

internal sealed class NoDataQueryPeriod : IDataQueryPeriodReader
{
    public DataQueryPeriod? Read(string question, DateOnly today) => null;
}
