using System.Globalization;

namespace Iyu.BulkImport;

/// <summary>How serious an issue is.</summary>
public enum ImportIssueSeverity
{
    /// <summary>The row can still be committed; a person may want to look.</summary>
    Warning,

    /// <summary>The row cannot be committed until it is fixed or the issue is approved; the job only without it.</summary>
    Error,
}

/// <summary>The codes this package gives its own issues. A target gives its own issues codes of its own.</summary>
public static class ImportIssueCodes
{
    /// <summary>A required column is not in the header row.</summary>
    public const string MissingColumn = "missing_column";

    /// <summary>Two header cells name the same column.</summary>
    public const string DuplicateColumn = "duplicate_column";

    /// <summary>A header cell names no column of the template; its cells are ignored.</summary>
    public const string UnknownColumn = "unknown_column";

    /// <summary>A required value is empty.</summary>
    public const string Required = "required";

    /// <summary>A cell does not convert to its column's kind.</summary>
    public const string InvalidValue = "invalid_value";

    /// <summary>A text cell is longer than its column allows.</summary>
    public const string TooLong = "too_long";

    /// <summary>A code cell is none of the column's codes.</summary>
    public const string UnknownCode = "unknown_code";

    /// <summary>The input has no header row.</summary>
    public const string NoHeader = "no_header";

    /// <summary>The headers were found in another row than the template's; the rows above it were not read as data.</summary>
    public const string HeaderMoved = "header_moved";

    /// <summary>The template, or the version of it the job was staged against, is not there any more.</summary>
    public const string TemplateMissing = "template_missing";

    /// <summary>The input has a header but no data row.</summary>
    public const string NoRows = "no_rows";

    /// <summary>A revert met a row another write changed after the commit.</summary>
    public const string ChangedSinceCommit = "changed_since_commit";

    /// <summary>The commit or revert failed for a reason outside the rows (the message says which).</summary>
    public const string Failed = "failed";

    /// <summary>The validation did not finish: the target, the value rules or the templates failed. The job waits until it is validated again.</summary>
    public const string ValidationFailed = "validation_failed";

    /// <summary>The target wrote something a revert could not undo, so the commit was refused (the message says what).</summary>
    public const string NotRevertible = "not_revertible";

    /// <summary>Whether the code is about the input's layout, and so lasts as long as the layout does.</summary>
    internal static bool IsOfLayout(string code) =>
        code is MissingColumn or DuplicateColumn or UnknownColumn or NoHeader or NoRows or HeaderMoved;
}

/// <summary>Something about the input or one of its rows a person should see.</summary>
/// <param name="Row">The 1-based row number in the input; 0 for the input as a whole (its header, a failed commit).</param>
/// <param name="Column">The column key, or null when the issue is about the row (or input) as a whole.</param>
/// <param name="Severity">Whether it blocks the commit.</param>
/// <param name="Code">A stable code (<see cref="ImportIssueCodes"/>, or the target's own).</param>
/// <param name="Message">What a person reads.</param>
public sealed record ImportIssue(int Row, string? Column, ImportIssueSeverity Severity, string Code, string Message)
{
    /// <summary>
    /// Whether a person may let the row through in spite of this error, with a reason (<see cref="IyuImportService.ApproveAsync"/>).
    /// Set by the target on an error that is a rule of the business rather than a value it could not write. On a warning it means that
    /// somebody has to have looked: the approval keeps who, when and why, and the row is committed with it or without it.
    /// </summary>
    public bool Approvable { get; init; }

    /// <summary>Who let it through, when and why; null while nobody has. Kept by the import: one a target sets is dropped.</summary>
    public ImportApproval? Approval { get; init; }

    /// <summary>Whether it stands in the way of a commit: an error nobody approved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Blocks => Severity == ImportIssueSeverity.Error && Approval is null;

    /// <summary>Whether both say the same about the same place — what a person who approved one has read of the other.</summary>
    internal bool SaysWhat(ImportIssue other) =>
        Row == other.Row && Column == other.Column && Severity == other.Severity && Code == other.Code && Message == other.Message;
}

/// <summary>A person's decision to let a row through in spite of an error, or that a warning is in order.</summary>
/// <param name="By">Who; null when the host did not say.</param>
/// <param name="At">When.</param>
/// <param name="Reason">Why.</param>
public sealed record ImportApproval(string? By, DateTimeOffset At, string Reason);

/// <summary>One data row of a job: the text as it came, the converted values, and what is wrong with it.</summary>
/// <param name="Number">The 1-based row number in the input — what a person finds in the sheet.</param>
/// <param name="Raw">The cell text by column key, as it came (before value rules).</param>
/// <param name="Values">The converted values by column key; a column whose cell was empty or did not convert has no entry.</param>
/// <param name="Issues">The row's issues, from conversion and from the target's validation.</param>
public sealed record ImportRow(
    int Number,
    IReadOnlyDictionary<string, string?> Raw,
    IReadOnlyDictionary<string, object?> Values,
    IReadOnlyList<ImportIssue> Issues)
{
    /// <summary>Whether the row has an issue of <see cref="ImportIssueSeverity.Error"/> that nobody approved.</summary>
    public bool HasErrors => Issues.Any(i => i.Blocks);

    /// <summary>
    /// Whether a person approved this very issue: one of the row that says the same — row, column, severity, code and message. A target
    /// that checks again while it writes asks this of what it finds; one that reads differently by then was approved by nobody. An
    /// error returned from the write refuses the commit, approved before or not.
    /// </summary>
    /// <param name="issue">The issue as the target finds it now.</param>
    public bool IsApproved(ImportIssue issue) => Issues.Any(i => i.Approval is not null && i.SaysWhat(issue));

    /// <summary>The converted value of <paramref name="column"/>, or the default when the cell was empty.</summary>
    /// <typeparam name="T">The type the column's kind converts to (<see cref="ImportValueKind"/>).</typeparam>
    /// <param name="column">The column key.</param>
    /// <exception cref="InvalidCastException">The column converts to another type.</exception>
    public T? Get<T>(string column) =>
        Values.TryGetValue(column, out var value) && value is not null ? (T)value : default;
}

/// <summary>The result of staging an input against a template: the rows, and the issues of the input as a whole.</summary>
/// <param name="Rows">The data rows, empty rows left out.</param>
/// <param name="InputIssues">Issues of the header (row 0 is not used: they carry the header's row number).</param>
public sealed record ImportStageResult(IReadOnlyList<ImportRow> Rows, IReadOnlyList<ImportIssue> InputIssues)
{
    /// <summary>Where the headers and columns were found; with <see cref="InputHasErrors"/>, the best guess for a person to correct.</summary>
    public required ImportLayout Layout { get; init; }

    /// <summary>Whether the input itself is unusable (a missing required column, no header) — no row can be committed.</summary>
    public bool InputHasErrors => InputIssues.Any(i => i.Severity == ImportIssueSeverity.Error);
}

/// <summary>
/// Turns a table of cells (a header row, then data rows) into staged rows: maps the header to the template's columns, applies the
/// value rules and converts each cell to its column's kind. It knows no file format — csv is read by <see cref="CsvTable"/>, a
/// sheet by a reader package — and writes nothing.
/// </summary>
public static class ImportStager
{
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyy/MM/dd", "yyyy.MM.dd", "yyyyMMdd", "yyyy-M-d", "yyyy/M/d", "yyyy.M.d"];
    private static readonly string[] TimeFormats = ["HH:mm", "HH:mm:ss", "H:mm", "H:mm:ss", "HH:mm:ss.FFFFFFF"];

    /// <summary>How many of an input's first rows are searched for the headers.</summary>
    public const int HeaderSearchRows = 20;

    /// <summary>
    /// Stages <paramref name="table"/> against <paramref name="template"/>. Without a <paramref name="layout"/> the headers are looked
    /// for: in the template's <see cref="ImportTemplate.HeaderRow"/>, then — when that row does not link every required column — in the
    /// first <see cref="HeaderSearchRows"/> rows.
    /// </summary>
    /// <param name="template">The template.</param>
    /// <param name="table">The cells, row by row, the first row being row 1.</param>
    /// <param name="rules">The value rules; null for none.</param>
    /// <param name="layout">Where a person says the headers and columns are; null to look for them.</param>
    /// <param name="reader">Reads the forms of the application's own; null for none.</param>
    /// <exception cref="ArgumentException">The layout names a column the template does not have, or a row or column the input does not have.</exception>
    public static ImportStageResult Stage(
        ImportTemplate template, IReadOnlyList<IReadOnlyList<string?>> table, IReadOnlyList<ImportValueRule>? rules = null, ImportLayout? layout = null,
        IImportValueReader? reader = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(table);

        var header = layout is null ? FindHeader(template, table) : GivenHeader(template, table, layout);
        var issues = header.Issues;
        var ruleMap = BuildRules(rules);

        var rows = new List<ImportRow>();
        if (!issues.Any(i => i.Code == ImportIssueCodes.NoHeader))
        {
            for (var i = header.Row; i < table.Count; i++)
            {
                if (IsEmpty(table[i]))
                    continue;
                rows.Add(StageRow(template, header.Positions, table[i], i + 1, ruleMap, reader));
            }
            if (rows.Count == 0)
                issues.Add(new(header.Row, null, ImportIssueSeverity.Error, ImportIssueCodes.NoRows, "The input has no data row under the header."));
        }
        return new(rows, issues)
        {
            Layout = new(header.Row, header.Positions.ToDictionary(p => p.Key, p => p.Value + 1, StringComparer.OrdinalIgnoreCase)),
        };
    }

    /// <summary>A row read as the header: its 1-based number, the columns it links (by 0-based position) and what is wrong with it.</summary>
    private sealed record Header(int Row, Dictionary<string, int> Positions, List<ImportIssue> Issues)
    {
        public bool Usable => Positions.Count > 0 && !Issues.Any(i => i.Severity == ImportIssueSeverity.Error);
    }

    private static Header FindHeader(ImportTemplate template, IReadOnlyList<IReadOnlyList<string?>> table)
    {
        var usual = ReadHeader(template, table, template.HeaderRow);
        if (usual.Usable)
            return usual;

        var others = Enumerable.Range(1, Math.Min(HeaderSearchRows, table.Count)).Where(row => row != template.HeaderRow)
            .Select(row => ReadHeader(template, table, row)).ToList();
        if (others.Where(h => h.Usable).MaxBy(h => h.Positions.Count) is { } found)
        {
            found.Issues.Add(new(found.Row, null, ImportIssueSeverity.Warning, ImportIssueCodes.HeaderMoved,
                $"The column headers were found in row {found.Row}, not in row {template.HeaderRow}; the rows above it are not data."));
            return found;
        }
        // Nothing to go on with: the row that links the most is the guess a person starts from.
        return others.Where(h => h.Positions.Count > usual.Positions.Count).MaxBy(h => h.Positions.Count) ?? usual;
    }

    private static Header ReadHeader(ImportTemplate template, IReadOnlyList<IReadOnlyList<string?>> table, int row)
    {
        var issues = new List<ImportIssue>();
        if (row < 1 || row > table.Count || IsEmpty(table[row - 1]))
        {
            issues.Add(new(row, null, ImportIssueSeverity.Error, ImportIssueCodes.NoHeader, $"Row {row} should hold the column headers and is empty."));
            return new(row, [], issues);
        }
        var positions = MapHeader(template, table[row - 1], row, issues);
        if (positions.Count == 0 && !issues.Any(i => i.Severity == ImportIssueSeverity.Error))
            issues.Add(new(row, null, ImportIssueSeverity.Error, ImportIssueCodes.NoHeader, $"Row {row} should hold the column headers and names no column of this template."));
        return new(row, positions, issues);
    }

    private static Header GivenHeader(ImportTemplate template, IReadOnlyList<IReadOnlyList<string?>> table, ImportLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout.Columns, nameof(layout));
        if (layout.HeaderRow < 0 || layout.HeaderRow > table.Count)
            throw new ArgumentException($"The input has no row {layout.HeaderRow}.", nameof(layout));

        var width = table.Count == 0 ? 0 : table.Max(r => r.Count);
        var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, number) in layout.Columns)
        {
            var column = template.Columns.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Template '{template.Key}' has no column '{key}'.", nameof(layout));
            if (number < 1 || number > width)
                throw new ArgumentException($"The input has no column {number} for '{key}'.", nameof(layout));
            if (!positions.TryAdd(column.Key, number - 1))
                throw new ArgumentException($"The layout names the column '{column.Key}' twice.", nameof(layout));
        }
        var issues = new List<ImportIssue>();
        AddMissing(template, positions, layout.HeaderRow, issues);
        return new(layout.HeaderRow, positions, issues);
    }

    /// <summary>Converts one row again from text a person corrected — the same conversion <see cref="Stage"/> applies.</summary>
    /// <param name="template">The template.</param>
    /// <param name="number">The row's number.</param>
    /// <param name="raw">The cell text by column key.</param>
    /// <param name="rules">The value rules; null for none.</param>
    /// <param name="reader">Reads the forms of the application's own; null for none.</param>
    public static ImportRow Restage(
        ImportTemplate template, int number, IReadOnlyDictionary<string, string?> raw, IReadOnlyList<ImportValueRule>? rules = null,
        IImportValueReader? reader = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(raw);
        var unknown = raw.Keys.FirstOrDefault(k => !template.Columns.Any(c => string.Equals(c.Key, k, StringComparison.OrdinalIgnoreCase)));
        if (unknown is not null)
            throw new ArgumentException($"Template '{template.Key}' has no column '{unknown}'.", nameof(raw));

        var ruleMap = BuildRules(rules);
        var cells = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in template.Columns)
            cells[column.Key] = raw.FirstOrDefault(kv => string.Equals(kv.Key, column.Key, StringComparison.OrdinalIgnoreCase)).Value;
        return Convert(template, number, cells, ruleMap, reader);
    }

    private static Dictionary<string, int> MapHeader(
        ImportTemplate template, IReadOnlyList<string?> header, int headerRow, List<ImportIssue> issues)
    {
        var byHeader = new Dictionary<string, ImportColumn>();
        foreach (var column in template.Columns)
            foreach (var text in column.Aliases.Prepend(column.Header))
                byHeader[HeaderText.Normalize(text)] = column;

        var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
        {
            var text = header[i];
            if (string.IsNullOrWhiteSpace(text))
                continue;
            if (!byHeader.TryGetValue(HeaderText.Normalize(text), out var column))
            {
                issues.Add(new(headerRow, null, ImportIssueSeverity.Warning, ImportIssueCodes.UnknownColumn,
                    $"The header '{text.Trim()}' names no column of this template; its cells are ignored."));
                continue;
            }
            if (!positions.TryAdd(column.Key, i))
            {
                issues.Add(new(headerRow, column.Key, ImportIssueSeverity.Error, ImportIssueCodes.DuplicateColumn,
                    $"The column '{column.Header}' appears twice in the header."));
            }
        }

        AddMissing(template, positions, headerRow, issues);
        return positions;
    }

    private static void AddMissing(ImportTemplate template, Dictionary<string, int> positions, int headerRow, List<ImportIssue> issues)
    {
        foreach (var column in template.Columns.Where(c => c.Required && !positions.ContainsKey(c.Key)))
        {
            issues.Add(new(headerRow, column.Key, ImportIssueSeverity.Error, ImportIssueCodes.MissingColumn,
                $"The required column '{column.Header}' is not in the header."));
        }
    }

    private static ImportRow StageRow(
        ImportTemplate template, Dictionary<string, int> positions, IReadOnlyList<string?> cells, int number,
        Dictionary<(string, string), string> rules, IImportValueReader? reader)
    {
        var raw = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in template.Columns)
            raw[column.Key] = positions.TryGetValue(column.Key, out var at) && at < cells.Count ? cells[at] : null;
        return Convert(template, number, raw, rules, reader);
    }

    private static ImportRow Convert(
        ImportTemplate template, int number, Dictionary<string, string?> raw, Dictionary<(string, string), string> rules,
        IImportValueReader? reader)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var issues = new List<ImportIssue>();
        foreach (var column in template.Columns)
        {
            var text = raw[column.Key]?.Trim();
            if (!string.IsNullOrEmpty(text) && rules.TryGetValue((column.Key.ToUpperInvariant(), text.ToUpperInvariant()), out var replaced))
                text = replaced.Trim();

            if (string.IsNullOrEmpty(text))
            {
                if (column.Required)
                    issues.Add(new(number, column.Key, ImportIssueSeverity.Error, ImportIssueCodes.Required, $"'{column.Header}' is required."));
                continue;
            }

            var issue = TryConvert(column, reader?.Read(template, column, text)?.Trim() ?? text, text, out var value);
            if (issue is null)
                values[column.Key] = value;
            else
                issues.Add(new(number, column.Key, ImportIssueSeverity.Error, issue.Value.Code, issue.Value.Message));
        }
        return new(number, raw, values, issues);
    }

    private static (string Code, string Message)? TryConvert(ImportColumn column, string text, string written, out object? value)
    {
        value = null;
        var invalid = (ImportIssueCodes.InvalidValue, $"'{column.Header}' should be {Describe(column.Kind)}; '{written}' is not.");
        switch (column.Kind)
        {
            case ImportValueKind.Text:
                if (column.MaxLength is { } max && text.Length > max)
                    return (ImportIssueCodes.TooLong, $"'{column.Header}' is {text.Length} characters; at most {max} are allowed.");
                value = text;
                return null;

            case ImportValueKind.Integer:
                if (!long.TryParse(text, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var whole))
                {
                    // A sheet stores every number as a double: 12 arrives as "12" but sometimes as "12.0".
                    if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d == decimal.Truncate(d)
                        && d >= long.MinValue && d <= long.MaxValue)
                        whole = (long)d;
                    else
                        return invalid;
                }
                value = whole;
                return null;

            case ImportValueKind.Decimal:
                if (!decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number))
                    return invalid;
                value = number;
                return null;

            case ImportValueKind.Boolean:
                switch (text.ToUpperInvariant())
                {
                    case "TRUE" or "YES" or "Y" or "1": value = true; return null;
                    case "FALSE" or "NO" or "N" or "0": value = false; return null;
                    default: return invalid;
                }

            case ImportValueKind.Date:
                if (DateOnly.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    value = date;
                    return null;
                }
                if ((TryDateTime(text, out var serialDate) || TrySerial(text, out serialDate)) && serialDate.TimeOfDay == TimeSpan.Zero)
                {
                    value = DateOnly.FromDateTime(serialDate);
                    return null;
                }
                return invalid;

            case ImportValueKind.Time:
                if (TimeOnly.TryParseExact(text, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                {
                    value = time;
                    return null;
                }
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction) && fraction is >= 0 and < 1)
                {
                    value = TimeOnly.FromTimeSpan(TimeSpan.FromSeconds(Math.Round(fraction * 86400) % 86400));
                    return null;
                }
                return invalid;

            case ImportValueKind.DateTime:
                if (TryDateTime(text, out var moment) || TrySerial(text, out moment))
                {
                    value = moment;
                    return null;
                }
                if (DateOnly.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var midnight))
                {
                    value = midnight.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
                    return null;
                }
                return invalid;

            case ImportValueKind.Code:
                var code = column.Codes.FirstOrDefault(c => string.Equals(c, text, StringComparison.OrdinalIgnoreCase));
                if (code is null)
                    return (ImportIssueCodes.UnknownCode, $"'{column.Header}' should be one of {string.Join(", ", column.Codes)}; '{written}' is not.");
                value = code;
                return null;

            default:
                throw new InvalidOperationException($"Unknown value kind {column.Kind}.");
        }
    }

    private static bool TryDateTime(string text, out DateTime value)
    {
        value = default;
        var space = text.IndexOfAny([' ', 'T']);
        if (space > 0
            && DateOnly.TryParseExact(text[..space], DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && TimeOnly.TryParseExact(text[(space + 1)..].Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            value = date.ToDateTime(time, DateTimeKind.Unspecified);
            return true;
        }
        return false;
    }

    // A spreadsheet date is a day count from 1899-12-30 with the time as the fraction. Bounded to years 1900–9999 so an amount
    // typed in a date column is not read as a date.
    private static bool TrySerial(string text, out DateTime value)
    {
        value = default;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) || serial < 1 || serial >= 2958466)
            return false;
        // A sheet keeps the time as a binary fraction, so 08:30 comes back a few ticks off; round to the second.
        var ticks = DateTime.FromOADate(serial).Ticks;
        var seconds = (ticks + TimeSpan.TicksPerSecond / 2) / TimeSpan.TicksPerSecond;
        value = new DateTime(seconds * TimeSpan.TicksPerSecond, DateTimeKind.Unspecified);
        return true;
    }

    private static string Describe(ImportValueKind kind) => kind switch
    {
        ImportValueKind.Integer => "a whole number",
        ImportValueKind.Decimal => "a number",
        ImportValueKind.Boolean => "yes or no",
        ImportValueKind.Date => "a date (yyyy-MM-dd)",
        ImportValueKind.Time => "a time (HH:mm)",
        ImportValueKind.DateTime => "a date and time (yyyy-MM-dd HH:mm)",
        _ => "text",
    };

    private static Dictionary<(string, string), string> BuildRules(IReadOnlyList<ImportValueRule>? rules)
    {
        var map = new Dictionary<(string, string), string>();
        foreach (var rule in rules ?? [])
            map[(rule.Column.ToUpperInvariant(), rule.From.Trim().ToUpperInvariant())] = rule.To;
        return map;
    }

    private static bool IsEmpty(IReadOnlyList<string?> row) => row.All(string.IsNullOrWhiteSpace);
}
