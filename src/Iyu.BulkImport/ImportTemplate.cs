namespace Iyu.BulkImport;

/// <summary>The closed list of value kinds a column converts its cells to.</summary>
public enum ImportValueKind
{
    /// <summary>Text, trimmed; an empty cell is no value. Converts to <see cref="string"/>.</summary>
    Text,

    /// <summary>A whole number; group separators (<c>,</c>) are allowed. Converts to <see cref="long"/>.</summary>
    Integer,

    /// <summary>A decimal number; group separators (<c>,</c>) are allowed. Converts to <see cref="decimal"/>.</summary>
    Decimal,

    /// <summary><c>true</c>/<c>false</c>, <c>yes</c>/<c>no</c>, <c>y</c>/<c>n</c>, <c>1</c>/<c>0</c>. Converts to <see cref="bool"/>.</summary>
    Boolean,

    /// <summary>A calendar date — <c>yyyy-MM-dd</c>, <c>yyyy/MM/dd</c>, <c>yyyy.MM.dd</c>, <c>yyyyMMdd</c> or a spreadsheet serial number. Converts to <see cref="DateOnly"/>.</summary>
    Date,

    /// <summary>A time of day — <c>HH:mm</c>, <c>HH:mm:ss</c> or a spreadsheet day fraction. Converts to <see cref="TimeOnly"/>.</summary>
    Time,

    /// <summary>A date with a time — a date form above followed by a time form, ISO 8601, or a spreadsheet serial number. Converts to <see cref="DateTime"/> (unspecified kind).</summary>
    DateTime,

    /// <summary>One of the column's <see cref="ImportColumn.Codes"/>, matched without regard to case. Converts to the code as declared.</summary>
    Code,
}

/// <summary>One column of a template: what the cell is called, what it converts to, and whether it must be there.</summary>
/// <param name="Key">The name the target reads the value by. Unique in its template.</param>
/// <param name="Header">The header text a person sees in the sheet.</param>
/// <param name="Kind">What the cell converts to.</param>
/// <param name="Required">Whether the column must be in the header row and every row must give it a value.</param>
public sealed record ImportColumn(string Key, string Header, ImportValueKind Kind = ImportValueKind.Text, bool Required = false)
{
    /// <summary>Other header texts that mean this column (an older sheet, another wording).</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>The allowed values of a <see cref="ImportValueKind.Code"/> column. Ignored for other kinds.</summary>
    public IReadOnlyList<string> Codes { get; init; } = [];

    /// <summary>The longest <see cref="ImportValueKind.Text"/> value accepted; null for no limit.</summary>
    public int? MaxLength { get; init; }
}

/// <summary>
/// A replacement applied to a cell before it is converted: a cell of <see cref="Column"/> whose trimmed text equals
/// <see cref="From"/> (case ignored) is read as <see cref="To"/>. Rules are data — an application keeps them in its own table so a
/// person can add «예 → true» or «주간 → DAY» without a release.
/// </summary>
/// <param name="Column">The column key the rule applies to.</param>
/// <param name="From">The text found in the sheet.</param>
/// <param name="To">The text it stands for.</param>
public sealed record ImportValueRule(string Column, string From, string To);

/// <summary>
/// What a sheet must look like to be imported into one target: its columns and the row the header is on. A template is declared
/// in code; <see cref="Target"/> names the <see cref="IImportTarget"/> that writes its rows.
/// </summary>
public sealed class ImportTemplate
{
    /// <summary>Declares a template.</summary>
    /// <param name="key">The template's name, unique in the host.</param>
    /// <param name="target">The <see cref="IImportTarget.Key"/> of the target that writes its rows.</param>
    /// <param name="columns">The columns, in no particular order — the header row decides where each one is.</param>
    public ImportTemplate(string key, string target, IReadOnlyList<ImportColumn> columns)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
            throw new ArgumentException($"Template '{key}' declares no column.", nameof(columns));

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var headers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in columns)
        {
            ArgumentNullException.ThrowIfNull(column, nameof(columns));
            if (string.IsNullOrWhiteSpace(column.Key) || string.IsNullOrWhiteSpace(column.Header))
                throw new ArgumentException($"Template '{key}' has a column with a blank key or header.", nameof(columns));
            if (!keys.Add(column.Key))
                throw new ArgumentException($"Template '{key}' declares the column key '{column.Key}' twice.", nameof(columns));
            foreach (var header in column.Aliases.Prepend(column.Header))
            {
                if (!headers.Add(HeaderText.Normalize(header)))
                    throw new ArgumentException($"Template '{key}' uses the header '{header}' for two columns.", nameof(columns));
            }
            if (column.Kind == ImportValueKind.Code && column.Codes.Count == 0)
                throw new ArgumentException($"Template '{key}' column '{column.Key}' is a code column with no code.", nameof(columns));
            if (column.MaxLength is <= 0)
                throw new ArgumentException($"Template '{key}' column '{column.Key}' has a maximum length below 1.", nameof(columns));
        }

        Key = key;
        Target = target;
        Columns = columns;
    }

    /// <summary>The template's name.</summary>
    public string Key { get; }

    /// <summary>The key of the target that writes the rows.</summary>
    public string Target { get; }

    /// <summary>The columns.</summary>
    public IReadOnlyList<ImportColumn> Columns { get; }

    /// <summary>
    /// The 1-based number of the row that usually holds the headers; the rows after it are data. Default 1. When that row does not
    /// link every required column, the first rows of the input are searched for one that does.
    /// </summary>
    public int HeaderRow { get; init; } = 1;

    /// <summary>
    /// The template's version. A job remembers it and is validated and committed with that version. An
    /// <see cref="IImportTemplateSource"/> sets it on every template it gives; a template declared in code needs none.
    /// </summary>
    public string? Version { get; init; }
}

/// <summary>Where a template's columns are in one input.</summary>
/// <param name="HeaderRow">The 1-based number of the row that holds the headers, the rows after it being data; 0 when the input has none.</param>
/// <param name="Columns">The 1-based number of the input's column, by the template's column key. A column left out is empty in every row.</param>
public sealed record ImportLayout(int HeaderRow, IReadOnlyDictionary<string, int> Columns);

/// <summary>How header texts are compared: trimmed, inner whitespace removed, case ignored.</summary>
internal static class HeaderText
{
    public static string Normalize(string? text) =>
        string.Concat((text ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
}
