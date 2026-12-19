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
        var parser = new Parser(separator, maxRows, maxChars, maxColumns);
        var buffer = new char[8192];
        int n;
        while ((n = reader.Read(buffer, 0, parser.Wants(buffer.Length))) > 0)
            parser.Take(buffer.AsSpan(0, n));
        return parser.Finish();
    }

    /// <summary>
    /// <see cref="Read"/> without holding a thread while the input arrives — what a request body needs, which ASP.NET Core does not
    /// let anyone read synchronously.
    /// </summary>
    /// <param name="reader">As for <see cref="Read"/>.</param>
    /// <param name="separator">As for <see cref="Read"/>.</param>
    /// <param name="maxRows">As for <see cref="Read"/>.</param>
    /// <param name="maxChars">As for <see cref="Read"/>.</param>
    /// <param name="maxColumns">As for <see cref="Read"/>.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="ImportInputException">As for <see cref="Read"/>.</exception>
    public static async Task<IReadOnlyList<IReadOnlyList<string?>>> ReadAsync(
        TextReader reader, char separator = ',', int maxRows = int.MaxValue, long maxChars = long.MaxValue, int maxColumns = int.MaxValue,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var parser = new Parser(separator, maxRows, maxChars, maxColumns);
        var buffer = new char[8192];
        int n;
        while ((n = await reader.ReadAsync(buffer.AsMemory(0, parser.Wants(buffer.Length)), cancellationToken).ConfigureAwait(false)) > 0)
            parser.Take(buffer.AsSpan(0, n));
        return parser.Finish();
    }

    /// <summary>Takes the text a piece at a time, so a pair (a doubled quote, a CR LF) may fall on either side of a piece's end.</summary>
    private sealed class Parser
    {
        private readonly char _separator;
        private readonly int _maxRows;
        private readonly long _maxChars;
        private readonly int _maxColumns;
        private readonly List<IReadOnlyList<string?>> _rows = [];
        private readonly StringBuilder _cell = new();
        private List<string?> _row = [];
        private long _read;
        private bool _quoted;
        private bool _quoteSeen;    // inside quotes, after a quote: the end of the quoted part, or the first of a doubled quote
        private bool _returnSeen;   // after a CR that ended a row: an LF belongs to it
        private bool _cellStarted;

        public Parser(char separator, int maxRows, long maxChars, int maxColumns)
        {
            if (separator is '"' or '\r' or '\n')
                throw new ArgumentException("The separator cannot be a quote or a line break.", nameof(separator));
            (_separator, _maxRows, _maxChars, _maxColumns) = (separator, maxRows, maxChars, maxColumns);
        }

        /// <summary>How much to read next, of at most <paramref name="most"/>: never more than the one character that passes the limit.</summary>
        public int Wants(int most) => _maxChars - _read < most ? (int)(_maxChars - _read) + 1 : most;

        public void Take(ReadOnlySpan<char> text)
        {
            foreach (var ch in text)
                Take(ch);
        }

        public IReadOnlyList<IReadOnlyList<string?>> Finish()
        {
            if (_quoted && !_quoteSeen)
                throw new ImportInputException(ImportInputException.Malformed, "The input ends inside a quoted cell.");
            if (_cellStarted || _cell.Length > 0 || _row.Count > 0)
                EndRow();
            return _rows;
        }

        private void Take(char ch)
        {
            if (++_read > _maxChars)
                throw new ImportInputException(ImportInputException.TooLarge, $"The input has more than {_maxChars} characters.");

            if (_quoted)
            {
                if (_quoteSeen)
                {
                    _quoteSeen = false;
                    if (ch == '"')
                    {
                        _cell.Append('"');
                        return;
                    }
                    _quoted = false;   // the quoted part ended with the quote before this character
                }
                else
                {
                    if (ch == '"') _quoteSeen = true;
                    else _cell.Append(ch);
                    return;
                }
            }

            var pairsWithReturn = _returnSeen && ch == '\n';
            _returnSeen = false;
            if (pairsWithReturn)
                return;

            if (ch == '"' && !_cellStarted && _cell.Length == 0)
            {
                _quoted = true;
                _cellStarted = true;
            }
            else if (ch == _separator)
            {
                EndCell();
            }
            else if (ch is '\r' or '\n')
            {
                EndRow();
                _returnSeen = ch == '\r';
            }
            else
            {
                _cell.Append(ch);
                _cellStarted = true;
            }
        }

        private void EndCell()
        {
            if (_row.Count == _maxColumns)
                throw new ImportInputException(ImportInputException.TooLarge, $"A row has more than {_maxColumns} cells.");
            _row.Add(_cell.ToString());
            _cell.Clear();
            _cellStarted = false;
        }

        private void EndRow()
        {
            EndCell();
            if (_rows.Count == _maxRows)
                throw new ImportInputException(ImportInputException.TooManyRows, $"The input has more than {_maxRows} rows.");
            _rows.Add(_row);
            _row = [];
        }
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
