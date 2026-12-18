using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Iyu.DataQuery;

/// <summary>What <see cref="AnswerEvidence.Check"/> found: every number, date and code of the answer is in the evidence, or the ones that are not.</summary>
/// <param name="Ok">Nothing in the answer is missing from the evidence.</param>
/// <param name="Unknown">What the answer states that the evidence does not hold, as the answer wrote it (numbers normalised, dates as ISO text).</param>
public sealed record AnswerEvidenceResult(bool Ok, IReadOnlyList<string> Unknown);

/// <summary>
/// The written forms of one language that <see cref="AnswerEvidence"/> reads besides the ones every answer shares (ISO dates, numbers, codes,
/// UUIDs) — so that «November 3» or «3일» is compared as a date and «980만» as an amount, instead of being split into numbers the evidence
/// does not hold.
/// </summary>
public sealed class EvidenceLanguage
{
    private EvidenceLanguage(string name, bool readsKorean)
    {
        Name = name;
        ReadsKorean = readsKorean;
    }

    /// <summary>Only the shared forms.</summary>
    public static EvidenceLanguage None { get; } = new("none", false);

    /// <summary>
    /// Korean: dates written <c>2026년 11월 3일</c>, <c>11월 3일</c>, <c>11월</c>, <c>2026년</c>; day ranges in a month (<c>12월 14일~16일</c>,
    /// <c>14일부터 16일까지</c>, a range without a month taking the month before it); ranks (<c>3위</c>, <c>상위 5</c>); and amounts in
    /// 만 · 억, compared with the evidence rounded to the unit written.
    /// </summary>
    public static EvidenceLanguage Korean { get; } = new("ko", true);

    /// <summary>The language's tag.</summary>
    public string Name { get; }

    internal bool ReadsKorean { get; }

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>Counts in a result table that a summary may state — see <see cref="AnswerEvidence.CountsOf"/>. Put it into the evidence to make them count.</summary>
/// <param name="Values">The counts.</param>
public sealed record CountedValues(IReadOnlyCollection<int> Values);

/// <summary>
/// A list cut off before its end — the first rows of a larger result. Its items count as evidence; its length does not, because «N rows» of
/// a cut-off list is not a fact about the whole.
/// </summary>
/// <param name="Items">The items there are.</param>
public sealed record PartialList(System.Collections.IEnumerable Items);

/// <summary>
/// Checks that an answer written from a query result states nothing the result does not hold. The answer and the evidence are read into the
/// same tokens: a UUID or a code (a word that starts with a letter and holds a digit, such as <c>KX480</c> or <c>R7-QC-2</c>) is compared
/// whole and its digits are not numbers; a date or a month is compared with the evidence's dates (date values, date text, a period given);
/// any other number must be one of the evidence's numbers — a value as stored, rounded to a whole number or to one decimal, or the length of a
/// list (an answer's «N rows»). Thousands separators and trailing decimal zeros do not make a different value.
/// </summary>
/// <remarks>
/// The evidence is any object: rows, dictionaries, records and anonymous objects (their public properties), lists, tuples and JSON nodes are
/// read to a depth of twelve. Sums and group counts a summary may state are not in a table; add <see cref="TotalsOf"/> and
/// <see cref="CountsOf"/> to the evidence to let them count.
/// </remarks>
public static partial class AnswerEvidence
{
    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}(?![0-9A-Za-z])")]
    private static partial Regex Uuids();

    // A code candidate: letters and digits starting with a letter, pieces joined by «-». Only the ones holding a digit are codes.
    [GeneratedRegex(@"(?<![A-Za-z0-9_-])[A-Za-z][A-Za-z0-9_]*(?:-[A-Za-z0-9_]+)*")]
    private static partial Regex Codes();

    // ISO dates and months (YYYY-MM-DD, YYYY-MM; - or /, the same both times). A dot only for a full YYYY.MM.DD — «2026.11» is a decimal.
    // A time after the date is ignored.
    [GeneratedRegex(@"(?<![\d.])((?:19|20)\d\d)([-/]|\.(?=\d{1,2}\.\d))(\d{1,2})(?:\2(\d{1,2}))?(?![\d]|\.\d)")]
    private static partial Regex IsoDates();

    [GeneratedRegex(@"(?:((?:19|20)\d\d)\s*년\s*)?(?<!\d)(\d{1,2})\s*월(?:\s*(\d{1,2})\s*일)?|((?:19|20)\d\d)\s*년")]
    private static partial Regex KoDates();

    [GeneratedRegex(@"(?:((?:19|20)\d\d)\s*년\s*)?(?<!\d)(\d{1,2})\s*월\s*(\d{1,2})\s*(?:일\s*(?:부터\s*)?)?(?:[~∼〜–-]\s*|(?<=부터\s*))(\d{1,2})\s*일")]
    private static partial Regex KoDayRanges();

    [GeneratedRegex(@"(?<![\d월])(\d{1,2})\s*일\s*(?:부터\s*|[~∼〜–-]\s*)(\d{1,2})\s*일")]
    private static partial Regex KoDayOnlyRanges();

    // A rank: «N위» or «상위 N». A number before another word starting with 위 (위험 · 위원 · 위치 · 위반 · 위탁 · 위임) is not a rank.
    [GeneratedRegex(@"(?<![\d.])(\d+)\s*위(?!험|원|치|반|탁|임)|상위\s*(\d+)")]
    private static partial Regex KoRanks();

    [GeneratedRegex(@"(?<![A-Za-z0-9_.,])(\d[\d,]*(?:\.\d+)?)\s*(억|만)(?:\s*(\d[\d,]*)\s*만)?")]
    private static partial Regex KoUnits();

    // A number; a sign only when what precedes it is not a letter, digit or dot («3-5» is 3 and 5).
    [GeneratedRegex(@"(?<![A-Za-z0-9_.])[-+]?\d[\d,]*(?:\.\d+)?")]
    private static partial Regex Numbers();

    // Where a sentence ends. A dot inside a number («1,200.50») is followed by a digit, not by a space.
    [GeneratedRegex(@"[.!?。](?=\s|$)|[\n;]")]
    private static partial Regex SentenceEnds();

    [GeneratedRegex(@"^[ \t]*(\d{1,2})[.)](?=\s)", RegexOptions.Multiline)]
    private static partial Regex ListNumbers();

    private const int MaxDepth = 12;

    /// <summary>Checks <paramref name="answer"/> against <paramref name="evidence"/>.</summary>
    /// <param name="answer">The answer the model wrote.</param>
    /// <param name="evidence">What the answer may state: the result rows, the period asked about, totals, counts, the question itself.</param>
    /// <param name="language">The written forms to read besides the shared ones; <see cref="EvidenceLanguage.None"/> when not given.</param>
    public static AnswerEvidenceResult Check(string answer, object? evidence, EvidenceLanguage? language = null)
    {
        language ??= EvidenceLanguage.None;
        var pool = new Pool();
        Add(evidence, pool, 0, language);
        var t = Tokenize(answer ?? "", language);
        var unknown = new List<string>();
        unknown.AddRange(t.Codes.Where(c => !pool.Codes.Contains(c)));
        unknown.AddRange(t.Dates.Where(d => !pool.Dates.Contains(d.Key)).Select(d => d.Text));
        unknown.AddRange(t.Ranks.Where(r => r < 1 || r > pool.MaxList).Select(r => r.ToString(CultureInfo.InvariantCulture)));
        unknown.AddRange(t.Numbers.Where(n => !pool.Numbers.Contains(n)));
        unknown.AddRange(t.Units.Where(u => !pool.Values.Any(v => Rounded(v, u.Step) == u.Value)).Select(u => u.Text));
        var distinct = unknown.Distinct().ToList();
        return new AnswerEvidenceResult(distinct.Count == 0, distinct);
    }

    /// <summary>
    /// The totals <paramref name="answer"/> gives to one row: a number that is a column's total and no row's value, written right after the
    /// one label it follows («Meetings came to 605,000», where 605,000 is what every category spent together). <see cref="Check"/> lets
    /// such a sentence through, since the number is in the evidence; this reads what the number is said of.
    /// </summary>
    /// <remarks>
    /// A label is a text value that tells rows apart: at least two characters (three, for one in Latin letters), and not in every row.
    /// Only the words between the number and the number before it in the same sentence are read. A total after two labels or more
    /// («travel, supplies and meetings: 605,000») is the total of a list and passes; so does one with a number between it and the label
    /// («meetings 65,000 of 605,000»), and one that may be a count. A sentence that names one row on the way to the total («with
    /// meetings, 605,000 in all») is taken for a total given to that row — the price of not letting the other kind through.
    /// </remarks>
    /// <param name="answer">The answer the model wrote.</param>
    /// <param name="rows">The whole result; of a result that was cut off, nothing is a total.</param>
    /// <param name="language">The written forms to read besides the shared ones.</param>
    /// <returns>The numbers, as the answer wrote them; empty when there is none.</returns>
    public static IReadOnlyList<string> TotalsGivenToOneRow(string answer, IEnumerable<IReadOnlyDictionary<string, object?>> rows, EvidenceLanguage? language = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        language ??= EvidenceLanguage.None;
        var list = rows.ToList();
        if (string.IsNullOrEmpty(answer) || list.Count < 2) return [];

        // What a number may be besides a total: a row's value, the number of rows, a count.
        var held = new Pool();
        foreach (var value in list.SelectMany(r => r.Values)) Add(value, held, MaxDepth, language);
        held.AddList(list.Count);
        Add(CountsOf(list), held, 0, language);
        var totals = new Pool();
        foreach (var total in TotalsOf(list).Values) AddNumber(total, totals);
        totals.Numbers.ExceptWith(held.Numbers);

        var labels = LabelsOf(list);
        if (labels.Count == 0) return [];

        var places = Tokenize(answer, language).Places.OrderBy(p => p.Index).ToList();
        var ends = SentenceEnds().Matches(answer).Select(m => m.Index + m.Length).ToList();
        var given = new List<string>();
        for (var i = 0; i < places.Count; i++)
        {
            var place = places[i];
            var isTotal = place.Unit is { } unit
                ? totals.Values.Any(v => Rounded(v, unit.Step) == unit.Value) && !held.Values.Any(v => Rounded(v, unit.Step) == unit.Value)
                : totals.Numbers.Contains(place.Number!);
            if (isTotal && OneLabelBefore(answer, places, ends, i, labels) is not null) given.Add(place.Text);
        }
        return [.. given.Distinct()];
    }

    /// <summary>
    /// The values <paramref name="answer"/> gives to another row than the one that holds them: a number that is some row's value, written
    /// right after the one label it follows, where no row with that label holds the number («Meetings came to 420,000», where 420,000 is
    /// what travel spent). <see cref="Check"/> lets such a sentence through, since the number is in the evidence.
    /// </summary>
    /// <remarks>
    /// Labels and the words that are read are those of <see cref="TotalsGivenToOneRow"/>. A number that may also be a count, the number of
    /// rows or a column's total is left to that check. A sentence that names one row on the way to another's value («more than
    /// meetings: 420,000, for travel») is taken for a value given to the wrong row.
    /// </remarks>
    /// <param name="answer">The answer the model wrote.</param>
    /// <param name="rows">The whole result; of a result that was cut off, a row that is not there may hold the number.</param>
    /// <param name="language">The written forms to read besides the shared ones.</param>
    /// <returns>The numbers, as the answer wrote them; empty when there is none.</returns>
    public static IReadOnlyList<string> ValuesGivenToAnotherRow(string answer, IEnumerable<IReadOnlyDictionary<string, object?>> rows, EvidenceLanguage? language = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        language ??= EvidenceLanguage.None;
        var list = rows.ToList();
        if (string.IsNullOrEmpty(answer) || list.Count < 2) return [];
        var labels = LabelsOf(list);
        if (labels.Count == 0) return [];

        var perRow = list.Select(row =>
        {
            var pool = new Pool();
            foreach (var value in row.Values) Add(value, pool, MaxDepth, language);
            return pool;
        }).ToList();
        // What the number may be besides one row's value.
        var shared = new Pool();
        shared.AddList(list.Count);
        Add(CountsOf(list), shared, 0, language);
        foreach (var total in TotalsOf(list).Values) AddNumber(total, shared);

        var places = Tokenize(answer, language).Places.OrderBy(p => p.Index).ToList();
        var ends = SentenceEnds().Matches(answer).Select(m => m.Index + m.Length).ToList();
        var given = new List<string>();
        for (var i = 0; i < places.Count; i++)
        {
            var place = places[i];
            bool In(Pool pool) => place.Unit is { } unit ? pool.Values.Any(v => Rounded(v, unit.Step) == unit.Value) : pool.Numbers.Contains(place.Number!);
            if (In(shared) || !perRow.Any(In)) continue;
            if (OneLabelBefore(answer, places, ends, i, labels) is not { } label) continue;
            var named = Enumerable.Range(0, list.Count)
                .Where(r => list[r].Values.Any(v => v is string s && string.Equals(s.Trim(), label, StringComparison.OrdinalIgnoreCase))).ToList();
            if (named.Count > 0 && !named.Any(r => In(perRow[r]))) given.Add(place.Text);
        }
        return [.. given.Distinct()];
    }

    private static List<string> LabelsOf(List<IReadOnlyDictionary<string, object?>> list) =>
        list.SelectMany(r => r).Where(c => c.Value is string).GroupBy(c => c.Key, StringComparer.Ordinal)
            .SelectMany(column => column.Select(c => ((string)c.Value!).Trim()).GroupBy(v => v, StringComparer.OrdinalIgnoreCase)
                .Where(same => same.Count() < list.Count).Select(same => same.Key))
            .Where(IsLabel).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The one label named between the number at <paramref name="i"/> and the number before it in the same sentence, if it is one.</summary>
    private static string? OneLabelBefore(string answer, List<Place> places, List<int> ends, int i, List<string> labels)
    {
        var from = Math.Max(i > 0 ? places[i - 1].End : 0, ends.LastOrDefault(e => e <= places[i].Index));
        var before = answer[from..places[i].Index];
        var named = labels.Where(l => Names(before, l)).ToList();
        // «meeting» inside «meeting room» is one mention, not two.
        var whole = named.Where(l => !named.Any(other => other.Length > l.Length && other.Contains(l, StringComparison.OrdinalIgnoreCase))).ToList();
        return whole.Count == 1 ? whole[0] : null;
    }

    private static decimal Rounded(decimal value, decimal step) => Math.Round(value / step, MidpointRounding.AwayFromZero) * step;

    private static bool IsLabel(string value) =>
        value.Length >= (value.All(char.IsAscii) ? 3 : 2) && value.Any(char.IsLetter) && !value.Any(char.IsAsciiDigit);

    // A label in Latin letters is named where a word begins with it («Meetings» names «meeting», «committee» does not name «tee»).
    private static bool Names(string text, string label)
    {
        for (var at = text.IndexOf(label, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(label, at + 1, StringComparison.OrdinalIgnoreCase))
            if (!char.IsAsciiLetter(label[0]) || at == 0 || !char.IsAsciiLetterOrDigit(text[at - 1])) return true;
        return false;
    }

    /// <summary>
    /// The counts a summary may read off a result table: for every text or yes/no column, how many rows hold each value — and, for a column with
    /// three to eight values of which some repeat, every sum of those counts («in progress (preparing · running) 11»). A column whose every value
    /// appears once (names) gives no sums, which would otherwise let every small number through. No totals or averages: counting only.
    /// </summary>
    public static CountedValues CountsOf(IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var counts = new HashSet<int>();
        foreach (var column in rows.SelectMany(r => r).Where(c => c.Value is string or bool).GroupBy(c => c.Key))
        {
            var sizes = column.GroupBy(c => c.Value is bool b ? (b ? "true" : "false") : (string)c.Value!, StringComparer.Ordinal).Select(g => g.Count()).ToList();
            foreach (var n in sizes) counts.Add(n);
            if (sizes.Count is > 2 and <= 8 && sizes.Any(n => n > 1))
                for (var mask = 1; mask < 1 << sizes.Count; mask++)
                    counts.Add(sizes.Where((_, i) => (mask & (1 << i)) != 0).Sum());
        }
        return new CountedValues(counts);
    }

    /// <summary>
    /// The total of every numeric column of a result with two rows or more, by column name — for a summary to state and for the check to accept.
    /// Columns whose sum means nothing (a rate, a unit price) are not told apart here: the check asks only whether a value is right.
    /// </summary>
    public static IReadOnlyDictionary<string, decimal> TotalsOf(IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var list = rows.ToList();
        var totals = new Dictionary<string, decimal>(StringComparer.Ordinal);
        if (list.Count < 2) return totals;
        foreach (var column in list.SelectMany(r => r).Where(c => c.Value is decimal or int or long or short or double or float).GroupBy(c => c.Key))
            totals[column.Key] = column.Sum(c => Convert.ToDecimal(c.Value, CultureInfo.InvariantCulture));
        return totals;
    }

    // What the evidence holds: numbers, raw values (for amounts in units), codes, date keys, and the longest list's length.
    private sealed class Pool
    {
        public HashSet<string> Numbers { get; } = new(StringComparer.Ordinal);
        public List<decimal> Values { get; } = [];
        public HashSet<string> Codes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Dates { get; } = new(StringComparer.Ordinal);
        public int MaxList { get; private set; }

        public void AddList(int count)
        {
            Numbers.Add(count.ToString(CultureInfo.InvariantCulture));
            MaxList = Math.Max(MaxList, count);
        }

        public void AddDate(int y, int m, int? d)
        {
            Dates.Add($"Y:{y}");
            Dates.Add($"YM:{y}-{m}");
            Dates.Add($"M:{m}");
            if (d is { } day)
            {
                Dates.Add($"YMD:{y}-{m}-{day}");
                Dates.Add($"MD:{m}-{day}");
            }
        }
    }

    private sealed record DateToken(string Key, string Text, int Y, int M, int? D);

    // An amount in 만 or 억, with the step it was rounded to («1.2억» is to ten million, «980만» to ten thousand).
    private sealed record UnitToken(string Text, decimal Value, decimal Step);

    // Where the answer wrote a number or an amount in units.
    private sealed record Place(int Index, int End, string Text, string? Number, UnitToken? Unit);

    private sealed record Tokens(List<string> Codes, List<DateToken> Dates, List<int> Ranks, List<string> Numbers, List<UnitToken> Units, List<Place> Places);

    private static string Norm(string s)
    {
        var n = s.Replace(",", "").TrimStart('+');
        if (n.Contains('.')) n = n.TrimEnd('0').TrimEnd('.');
        return n is "-0" or "" ? "0" : n;
    }

    private static bool ValidDate(int m, int? d) => m is >= 1 and <= 12 && d is null or >= 1 and <= 31;

    private static int Int(Group g) => int.Parse(g.Value, CultureInfo.InvariantCulture);

    private static Tokens Tokenize(string text, EvidenceLanguage language)
    {
        var chars = text.ToCharArray();
        void Blank(Match m) { for (var i = m.Index; i < m.Index + m.Length; i++) chars[i] = ' '; }
        string Current() => new(chars);
        var codes = new List<string>();
        foreach (Match m in Uuids().Matches(Current())) { codes.Add(m.Value); Blank(m); }
        foreach (Match m in Codes().Matches(Current()))
            if (m.Value.Any(char.IsAsciiDigit)) { codes.Add(m.Value); Blank(m); }
        var dates = new List<DateToken>();
        var months = new List<(int Index, int? Y, int M)>();   // months in the text, by position — a day range without a month takes the one before it
        foreach (Match m in IsoDates().Matches(Current()))
        {
            var (y, mo) = (Int(m.Groups[1]), Int(m.Groups[3]));
            int? d = m.Groups[4].Success ? Int(m.Groups[4]) : null;
            if (!ValidDate(mo, d)) continue;
            months.Add((m.Index, y, mo));
            dates.Add(d is { } dd ? new($"YMD:{y}-{mo}-{dd}", $"{y:0000}-{mo:00}-{dd:00}", y, mo, dd) : new($"YM:{y}-{mo}", $"{y:0000}-{mo:00}", y, mo, null));
            Blank(m);
        }
        // The numbers of a list the answer counts itself («1. … 2. … 3. …») say nothing of the result: a number at the start of a line,
        // before a full stop or a bracket, and they count up from one, two of them at least.
        var listed = new List<Match>();
        foreach (Match m in ListNumbers().Matches(Current()))
            if (int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture) == listed.Count + 1) listed.Add(m);
        if (listed.Count >= 2) listed.ForEach(Blank);
        var ranks = new List<int>();
        var units = new List<UnitToken>();
        var places = new List<Place>();
        if (language.ReadsKorean) ReadKorean(Current, Blank, dates, months, ranks, units, places);
        var numbers = new List<string>();
        foreach (Match m in Numbers().Matches(Current()))
        {
            numbers.Add(Norm(m.Value));
            places.Add(new Place(m.Index, m.Index + m.Length, m.Value, numbers[^1], null));
        }
        return new Tokens(codes, dates, ranks, numbers, units, places);
    }

    private static void ReadKorean(Func<string> current, Action<Match> blank, List<DateToken> dates, List<(int Index, int? Y, int M)> months, List<int> ranks, List<UnitToken> units, List<Place> places)
    {
        DateToken Day(int? y, int mo, int d) => y is { } yy ? new($"YMD:{yy}-{mo}-{d}", $"{yy:0000}-{mo:00}-{d:00}", yy, mo, d) : new($"MD:{mo}-{d}", $"{mo}월 {d}일", 0, mo, d);
        foreach (Match m in KoDayRanges().Matches(current()))
        {
            int? y = m.Groups[1].Success ? Int(m.Groups[1]) : null;
            var (mo, from, to) = (Int(m.Groups[2]), Int(m.Groups[3]), Int(m.Groups[4]));
            if (!ValidDate(mo, from) || !ValidDate(mo, to)) continue;
            months.Add((m.Index, y, mo));
            dates.Add(Day(y, mo, from));
            dates.Add(Day(y, mo, to));
            blank(m);
        }
        foreach (Match m in KoDates().Matches(current()))
        {
            if (m.Groups[4].Success)
            {
                var year = Int(m.Groups[4]);
                dates.Add(new($"Y:{year}", $"{year}년", year, 0, null));
                blank(m);
                continue;
            }
            int? y = m.Groups[1].Success ? Int(m.Groups[1]) : null;
            var mo = Int(m.Groups[2]);
            int? d = m.Groups[3].Success ? Int(m.Groups[3]) : null;
            if (!ValidDate(mo, d)) continue;
            months.Add((m.Index, y, mo));
            dates.Add((y, d) switch
            {
                ({ } yy, { } dd) => new($"YMD:{yy}-{mo}-{dd}", $"{yy:0000}-{mo:00}-{dd:00}", yy, mo, dd),
                ({ } yy, null) => new($"YM:{yy}-{mo}", $"{yy:0000}-{mo:00}", yy, mo, null),
                (null, { } dd) => new($"MD:{mo}-{dd}", $"{mo}월 {dd}일", 0, mo, dd),
                _ => new($"M:{mo}", $"{mo}월", 0, mo, null),
            });
            blank(m);
        }
        foreach (Match m in KoDayOnlyRanges().Matches(current()))
        {
            if (months.Where(x => x.Index < m.Index).OrderBy(x => x.Index).LastOrDefault() is not { M: > 0 } at) continue;
            var (from, to) = (Int(m.Groups[1]), Int(m.Groups[2]));
            if (!ValidDate(at.M, from) || !ValidDate(at.M, to)) continue;
            dates.Add(Day(at.Y, at.M, from));
            dates.Add(Day(at.Y, at.M, to));
            blank(m);
        }
        foreach (Match m in KoRanks().Matches(current()))
        {
            var g = m.Groups[1].Success ? m.Groups[1] : m.Groups[2];
            if (int.TryParse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var r)) { ranks.Add(r); blank(m); }
        }
        foreach (Match m in KoUnits().Matches(current()))
        {
            static decimal Num(string v) => decimal.Parse(v.Replace(",", ""), CultureInfo.InvariantCulture);
            static decimal Step(string v, decimal unit) => v.Contains('.') ? unit / (decimal)Math.Pow(10, v.Length - v.IndexOf('.') - 1) : unit;
            var unit = m.Groups[2].Value == "억" ? 100_000_000m : 10_000m;
            var value = Num(m.Groups[1].Value) * unit;
            var step = Step(m.Groups[1].Value, unit);
            if (m.Groups[3].Success) { value += Num(m.Groups[3].Value) * 10_000m; step = 10_000m; }
            units.Add(new UnitToken(m.Value, value, step));
            places.Add(new Place(m.Index, m.Index + m.Length, m.Value, null, units[^1]));
            blank(m);
        }
    }

    // A number as JavaScript's String(n) writes it: no exponent, no trailing decimal zeros.
    private static string Plain(decimal v) => v.ToString("0.############################", CultureInfo.InvariantCulture);

    // Half rounds up, the way the answer's writer most often rounds (Math.round).
    private static decimal RoundHalfUp(decimal v) => Math.Floor(v + 0.5m);

    private static void AddNumber(decimal v, Pool pool)
    {
        pool.Values.Add(v);
        pool.Numbers.Add(Norm(Plain(v)));
        pool.Numbers.Add(Norm(Plain(RoundHalfUp(v))));
        pool.Numbers.Add(Norm(Plain(RoundHalfUp(v * 10) / 10)));
    }

    // Text in the evidence is read the way the answer is: codes, dates (a year or a month alone gives only its key; a date gives every key), numbers.
    private static void AddText(string s, Pool pool, EvidenceLanguage language)
    {
        var t = Tokenize(s, language);
        foreach (var c in t.Codes) pool.Codes.Add(c);
        foreach (var d in t.Dates)
        {
            if (d.Y > 0 && d.M > 0) pool.AddDate(d.Y, d.M, d.D);
            else pool.Dates.Add(d.Key);
        }
        foreach (var n in t.Numbers) pool.Numbers.Add(n);
        foreach (var u in t.Units) pool.Values.Add(u.Value);
        foreach (var r in t.Ranks) pool.Numbers.Add(r.ToString(CultureInfo.InvariantCulture));
    }

    private static void Add(object? v, Pool pool, int depth, EvidenceLanguage language)
    {
        if (v is null || depth > MaxDepth) return;
        switch (v)
        {
            case string s: AddText(s, pool, language); return;
            case decimal d: AddNumber(d, pool); return;
            case int or long or short or byte: AddNumber(Convert.ToDecimal(v, CultureInfo.InvariantCulture), pool); return;
            case double or float:
                var dbl = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (double.IsFinite(dbl) && Math.Abs(dbl) < 7.9e27) AddNumber((decimal)dbl, pool);
                return;
            case DateOnly date: pool.AddDate(date.Year, date.Month, date.Day); return;
            case DateTime dt: pool.AddDate(dt.Year, dt.Month, dt.Day); return;
            case DateTimeOffset dto: pool.AddDate(dto.Year, dto.Month, dto.Day); return;
            case bool or Guid: return;
            case CountedValues counted:
                foreach (var n in counted.Values) AddNumber(n, pool);
                return;
            case PartialList partial:
                foreach (var x in partial.Items) Add(x, pool, depth + 1, language);
                return;
            case JsonNode node: AddJson(node, pool, depth, language); return;
            case JsonElement el: AddJson(JsonNode.Parse(el.GetRawText()), pool, depth, language); return;
            case System.Runtime.CompilerServices.ITuple tuple:
                for (var i = 0; i < tuple.Length; i++) Add(tuple[i], pool, depth + 1, language);
                return;
            case IDictionary dict:
                foreach (var x in dict.Values) Add(x, pool, depth + 1, language);
                return;
            case IEnumerable list:
                var count = 0;
                foreach (var x in list) { Add(x, pool, depth + 1, language); count++; }
                pool.AddList(count);
                return;
        }
        foreach (var p in v.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0))
            Add(p.GetValue(v), pool, depth + 1, language);
    }

    private static void AddJson(JsonNode? node, Pool pool, int depth, EvidenceLanguage language)
    {
        switch (node)
        {
            case null: return;
            case JsonObject o:
                foreach (var (_, x) in o) AddJson(x, pool, depth + 1, language);
                return;
            case JsonArray a:
                foreach (var x in a) AddJson(x, pool, depth + 1, language);
                pool.AddList(a.Count);
                return;
            case JsonValue val:
                if (val.TryGetValue<decimal>(out var d)) AddNumber(d, pool);
                else if (val.TryGetValue<string>(out var s)) AddText(s, pool, language);
                return;
        }
    }
}
