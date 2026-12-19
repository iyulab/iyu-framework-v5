using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using ExcelDataReader;
using ExcelDataReader.Exceptions;

namespace Iyu.BulkImport.Excel;

/// <summary>
/// Reads one sheet of a workbook (<c>.xlsx</c> or <c>.xls</c>) into a table of cells for <see cref="ImportStager"/>, the same shape
/// <see cref="CsvTable"/> gives. A spreadsheet stores typed values; each becomes text the template's conversion reads:
/// <list type="bullet">
/// <item>a number as invariant text — a whole number without a decimal point, any other the shortest text that reads back the same;</item>
/// <item>a date as <c>yyyy-MM-dd</c>, a time alone as <c>HH:mm:ss</c>, a date with a time as <c>yyyy-MM-dd HH:mm:ss</c>;</item>
/// <item>true/false as <c>TRUE</c>/<c>FALSE</c>;</item>
/// <item>an error cell (<c>#DIV/0!</c> and the like) as its error text, so a typed column refuses it rather than reading it as empty;</item>
/// <item>a formula as the value it last calculated to.</item>
/// </list>
/// Empty rows after the last filled one, and empty cells after a row's last filled one, are left out.
/// </summary>
public static class ExcelTable
{
    static ExcelTable() =>
        // .xls stores some text in a Windows code page, which .NET reads only once the code-page encodings are registered.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Reads a sheet.</summary>
    /// <param name="workbook">The file. It is read to the end; a stream that cannot seek is copied first, up to <paramref name="maxBytes"/>.</param>
    /// <param name="sheet">The sheet's name (case ignored); null for the first sheet.</param>
    /// <param name="maxRows">The most rows read; one more is <see cref="ImportInputException.TooManyRows"/>.</param>
    /// <param name="maxBytes">The most bytes in the file; for <c>.xlsx</c>, a zip, the most bytes it unpacks to, counted as it unpacks
    /// rather than taken from the sizes the file declares; and the most characters of cell text the sheet yields (a string stored
    /// once can fill many cells). One more is <see cref="ImportInputException.TooLarge"/>.</param>
    /// <param name="maxColumns">The most filled cells in one row; one more is <see cref="ImportInputException.TooLarge"/>.</param>
    /// <exception cref="ImportInputException">A limit is passed; the file is not a workbook this reads, or is encrypted — with a
    /// password or with the spreadsheet's default one (<see cref="ImportInputException.Malformed"/>); no sheet has the name asked for (<see cref="ImportInputException.NoSheet"/>).</exception>
    public static IReadOnlyList<IReadOnlyList<string?>> Read(
        Stream workbook, string? sheet = null, int maxRows = int.MaxValue, long maxBytes = long.MaxValue, int maxColumns = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        var stream = Seekable(workbook, maxBytes);
        try
        {
            if (stream.Length > maxBytes)
                throw new ImportInputException(ImportInputException.TooLarge, $"The file is larger than {maxBytes} bytes.");
            if (IsZip(stream))
                CheckUnpackedSize(stream, maxBytes);

            using var reader = Open(stream);
            SelectSheet(reader, sheet);
            return ReadRows(reader, maxRows, maxColumns, maxBytes);
        }
        finally
        {
            if (!ReferenceEquals(stream, workbook))
                stream.Dispose();
        }
    }

    /// <summary>The names of the workbook's sheets, in order — for a host that lets the person choose one.</summary>
    /// <param name="workbook">The file. It is read; a stream that cannot seek is copied first, up to <paramref name="maxBytes"/>.</param>
    /// <param name="maxBytes">As for <see cref="Read"/>.</param>
    /// <exception cref="ImportInputException">As for <see cref="Read"/>.</exception>
    public static IReadOnlyList<string> SheetNames(Stream workbook, long maxBytes = long.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        var stream = Seekable(workbook, maxBytes);
        try
        {
            if (stream.Length > maxBytes)
                throw new ImportInputException(ImportInputException.TooLarge, $"The file is larger than {maxBytes} bytes.");
            if (IsZip(stream))
                CheckUnpackedSize(stream, maxBytes);
            using var reader = Open(stream);
            var names = new List<string>();
            do names.Add(reader.Name); while (reader.NextResult());
            return names;
        }
        finally
        {
            if (!ReferenceEquals(stream, workbook))
                stream.Dispose();
        }
    }

    private static Stream Seekable(Stream workbook, long maxBytes)
    {
        if (workbook.CanSeek)
            return workbook;
        var copy = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = workbook.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (copy.Length + n > maxBytes)
                throw new ImportInputException(ImportInputException.TooLarge, $"The file is larger than {maxBytes} bytes.");
            copy.Write(buffer, 0, n);
        }
        copy.Position = 0;
        return copy;
    }

    /// <summary>
    /// The stream itself when it can seek, otherwise a copy of at most <paramref name="maxBytes"/> read without holding a thread:
    /// the reader underneath works on a stream it can seek, and a request body may not be read synchronously.
    /// </summary>
    internal static async Task<Stream> SeekableAsync(Stream workbook, long maxBytes, CancellationToken cancellationToken)
    {
        if (workbook.CanSeek)
            return workbook;
        var copy = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = await workbook.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (copy.Length + n > maxBytes)
                throw new ImportInputException(ImportInputException.TooLarge, $"The file is larger than {maxBytes} bytes.");
            copy.Write(buffer, 0, n);
        }
        copy.Position = 0;
        return copy;
    }

    private static bool IsZip(Stream stream)
    {
        var start = stream.Position;
        Span<byte> head = stackalloc byte[2];
        var read = stream.ReadAtLeast(head, 2, throwOnEndOfStream: false);
        stream.Position = start;
        return read == 2 && head[0] == (byte)'P' && head[1] == (byte)'K';
    }

    // A zip states each entry's unpacked size, but the statement is the file's own; a few kilobytes can claim little and unpack to
    // gigabytes. So every entry is unpacked here and the bytes it actually yields are counted against the limit.
    private static void CheckUnpackedSize(Stream stream, long maxBytes)
    {
        var start = stream.Position;
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            long total = 0;
            var buffer = new byte[81920];
            foreach (var entry in zip.Entries)
            {
                using var content = entry.Open();
                int n;
                while ((n = content.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += n;
                    if (total > maxBytes)
                        throw new ImportInputException(ImportInputException.TooLarge, $"The file unpacks to more than {maxBytes} bytes.");
                }
            }
        }
        catch (InvalidDataException)
        {
            throw new ImportInputException(ImportInputException.Malformed, "The file is not a workbook this can read.");
        }
        finally
        {
            stream.Position = start;
        }
    }

    private static IExcelDataReader Open(Stream stream)
    {
        try
        {
            // An encrypted workbook is not a zip, so the unpacked-size check above does not see inside it — and the reader would
            // decrypt one saved with the spreadsheet's built-in default password without being asked. A password no file can have
            // turns every encrypted workbook into a refusal instead.
            return ExcelReaderFactory.CreateReader(stream, new ExcelReaderConfiguration { LeaveOpen = true, Password = Guid.NewGuid().ToString("N") });
        }
        catch (InvalidPasswordException)
        {
            throw new ImportInputException(ImportInputException.Malformed, "The workbook is password-protected.");
        }
        catch (Exception e) when (e is HeaderException or InvalidDataException or NotSupportedException or ExcelReaderException)
        {
            throw new ImportInputException(ImportInputException.Malformed, "The file is not a workbook this can read.");
        }
    }

    private static void SelectSheet(IExcelDataReader reader, string? sheet)
    {
        if (reader.ResultsCount == 0)
            throw new ImportInputException(ImportInputException.NoSheet, "The workbook has no sheet.");
        if (sheet is null)
            return;
        do
        {
            if (string.Equals(reader.Name, sheet, StringComparison.OrdinalIgnoreCase))
                return;
        }
        while (reader.NextResult());
        throw new ImportInputException(ImportInputException.NoSheet, $"The workbook has no sheet named '{sheet}'.");
    }

    private static List<IReadOnlyList<string?>> ReadRows(IExcelDataReader reader, int maxRows, int maxColumns, long maxChars)
    {
        var rows = new List<IReadOnlyList<string?>>();
        var lastFilled = -1;
        // A shared string is stored once and may fill any number of cells, so what the sheet yields can far exceed what it unpacks
        // to. The text produced is counted against the same limit.
        long produced = 0;
        while (reader.Read())
        {
            var cells = new List<string?>();
            var lastCell = -1;
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var text = Text(reader, i);
                if (text is null)
                    continue;
                produced += text.Length;
                if (produced > maxChars)
                    throw new ImportInputException(ImportInputException.TooLarge, $"The sheet holds more than {maxChars} characters of text.");
                if (i >= maxColumns)
                    throw new ImportInputException(ImportInputException.TooLarge, $"A row has more than {maxColumns} cells.");
                while (cells.Count < i) cells.Add(null);
                cells.Add(text);
                lastCell = i;
            }
            if (lastCell >= 0)
            {
                // Empty rows count against the limit only when a filled row follows them.
                if (rows.Count + 1 > maxRows)
                    throw new ImportInputException(ImportInputException.TooManyRows, $"The sheet has more than {maxRows} rows.");
                lastFilled = rows.Count;
            }
            else if (rows.Count - lastFilled > maxRows)
            {
                // A sheet formatted far below its data: stop reading empty rows once they could not be followed within the limit.
                break;
            }
            rows.Add(cells);
        }
        rows.RemoveRange(lastFilled + 1, rows.Count - lastFilled - 1);
        return rows;
    }

    private static string? Text(IExcelDataReader reader, int i)
    {
        var value = reader.GetValue(i);
        if (value is null)
        {
            var error = reader.GetCellError(i);
            return error is null ? null : ErrorText(error.Value);
        }
        return value switch
        {
            string s => s.Length == 0 ? null : s,
            double d => Number(d),
            int n => n.ToString(CultureInfo.InvariantCulture),
            bool b => b ? "TRUE" : "FALSE",
            DateTime t => Moment(t),
            TimeSpan t => TimeOnly.FromTimeSpan(t).ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };
    }

    // A whole number short enough to be exact in a double is written without a decimal point, so an integer column reads it; any
    // other number is the shortest text that reads back as the same double.
    private static string Number(double d) =>
        double.IsFinite(d) && d == Math.Floor(d) && Math.Abs(d) < 1e15
            ? d.ToString("0", CultureInfo.InvariantCulture)
            : d.ToString("R", CultureInfo.InvariantCulture);

    // A spreadsheet's first date is 1900-01-01 (day 1); a time with no date is day 0, which a reader places on 1899-12-30 or
    // 1899-12-31 depending on how it counts. Nothing before 1900 is a date a sheet can hold, so it is a time alone.
    private static string Moment(DateTime t) =>
        t < new DateTime(1900, 1, 1) ? t.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
        : t.TimeOfDay == TimeSpan.Zero ? t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        : t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string ErrorText(CellError error) => error switch
    {
        CellError.NULL => "#NULL!",
        CellError.DIV0 => "#DIV/0!",
        CellError.VALUE => "#VALUE!",
        CellError.REF => "#REF!",
        CellError.NAME => "#NAME?",
        CellError.NUM => "#NUM!",
        CellError.NA => "#N/A",
        _ => "#ERROR",
    };
}
