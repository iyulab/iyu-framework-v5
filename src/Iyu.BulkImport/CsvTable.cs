using System.Text;

namespace Iyu.BulkImport;

/// <summary>
/// Reads comma-separated text (RFC 4180: quoted cells, doubled quotes, line breaks inside quotes) into a table of cells for
/// <see cref="ImportStager"/>. A tab-separated paste from a spreadsheet reads the same way with <c>'\t'</c> as the separator.
/// </summary>
public static class CsvTable
{
    /// <summary>Reads the whole input.</summary>
    /// <param name="reader">The text. A byte-order mark is the reader's to strip (<see cref="StreamReader"/> does).</param>
    /// <param name="separator">The cell separator: <c>','</c> for csv, <c>'\t'</c> for a pasted range.</param>
    /// <param name="maxRows">The most rows read; one more is an <see cref="ImportInputException"/> (<see cref="ImportInputException.TooManyRows"/>).</param>
    /// <param name="maxChars">The most characters read; one more is <see cref="ImportInputException.TooLarge"/>. It bounds what a row
    /// limit cannot: one enormous row, or a quote that never closes.</param>
    /// <param name="maxColumns">The most cells in one row; one more is <see cref="ImportInputException.TooLarge"/>.</param>
    /// <exception cref="ImportInputException">The input passes a limit, or ends inside a quoted cell.</exception>
    public static IReadOnlyList<IReadOnlyList<string?>> Read(
        TextReader reader, char separator = ',', int maxRows = int.MaxValue, long maxChars = long.MaxValue, int maxColumns = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(reader);
        long read = 0;
        if (separator is '"' or '\r' or '\n')
            throw new ArgumentException("The separator cannot be a quote or a line break.", nameof(separator));

        var rows = new List<IReadOnlyList<string?>>();
        var row = new List<string?>();
        var cell = new StringBuilder();
        var quoted = false;
        var cellStarted = false;

        void EndCell()
        {
            if (row.Count == maxColumns)
                throw new ImportInputException(ImportInputException.TooLarge, $"A row has more than {maxColumns} cells.");
            row.Add(cell.ToString());
            cell.Clear();
            cellStarted = false;
        }

        void EndRow()
        {
            EndCell();
            if (rows.Count == maxRows)
                throw new ImportInputException(ImportInputException.TooManyRows, $"The input has more than {maxRows} rows.");
            rows.Add(row);
            row = [];
        }

        int c;
        while ((c = reader.Read()) != -1)
        {
            if (++read > maxChars)
                throw new ImportInputException(ImportInputException.TooLarge, $"The input has more than {maxChars} characters.");
            var ch = (char)c;
            if (quoted)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        read++;
                        cell.Append('"');
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    cell.Append(ch);
                }
                continue;
            }

            if (ch == '"' && !cellStarted && cell.Length == 0)
            {
                quoted = true;
                cellStarted = true;
            }
            else if (ch == separator)
            {
                EndCell();
            }
            else if (ch == '\r')
            {
                if (reader.Peek() == '\n')
                {
                    reader.Read();
                    read++;
                }
                EndRow();
            }
            else if (ch == '\n')
            {
                EndRow();
            }
            else
            {
                cell.Append(ch);
                cellStarted = true;
            }
        }

        if (quoted)
            throw new ImportInputException(ImportInputException.Malformed, "The input ends inside a quoted cell.");
        if (cellStarted || cell.Length > 0 || row.Count > 0)
            EndRow();
        return rows;
    }
}

/// <summary>The input cannot be read as a table at all — too large, or malformed. Nothing was staged.</summary>
public sealed class ImportInputException : Exception
{
    /// <summary>The input has more rows than the host allows.</summary>
    public const string TooManyRows = "too_many_rows";

    /// <summary>The input is larger than the host allows.</summary>
    public const string TooLarge = "too_large";

    /// <summary>The input is not well-formed in its format.</summary>
    public const string Malformed = "malformed";

    /// <summary>The input has no sheet of the name asked for, or no sheet at all.</summary>
    public const string NoSheet = "no_sheet";

    /// <summary>Creates the exception.</summary>
    /// <param name="code">One of the codes above, or a reader's own.</param>
    /// <param name="message">What a person reads.</param>
    public ImportInputException(string code, string message) : base(message) => Code = code;

    /// <summary>A stable code.</summary>
    public string Code { get; }
}
