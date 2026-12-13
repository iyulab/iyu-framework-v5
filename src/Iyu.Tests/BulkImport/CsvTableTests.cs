using Iyu.BulkImport;
using Xunit;

namespace Iyu.Tests.BulkImport;

public class CsvTableTests
{
    private static IReadOnlyList<IReadOnlyList<string?>> Read(string text, char separator = ',', int maxRows = int.MaxValue) =>
        CsvTable.Read(new StringReader(text), separator, maxRows);

    [Fact]
    public void Reads_quoted_cells_doubled_quotes_and_line_breaks_inside_quotes()
    {
        var rows = Read("a,\"b,c\",\"say \"\"hi\"\"\"\r\n\"two\nlines\",,x\n");

        Assert.Equal(2, rows.Count);
        Assert.Equal(["a", "b,c", "say \"hi\""], rows[0]);
        Assert.Equal(["two\nlines", "", "x"], rows[1]);
    }

    [Fact]
    public void Last_row_without_a_line_break_and_a_trailing_empty_cell_are_kept()
    {
        var rows = Read("a,b\nc,");

        Assert.Equal(["c", ""], rows[1]);
    }

    [Fact]
    public void Tab_separated_paste_reads_with_a_tab()
    {
        Assert.Equal(["a,b", "c"], Read("a,b\tc", '\t')[0]);
    }

    [Fact]
    public void More_rows_than_allowed_and_an_open_quote_are_refused()
    {
        Assert.Equal(ImportInputException.TooManyRows, Assert.Throws<ImportInputException>(() => Read("a\nb\nc", maxRows: 2)).Code);
        Assert.Equal(ImportInputException.Malformed, Assert.Throws<ImportInputException>(() => Read("a,\"b")).Code);
    }

    [Fact]
    public void One_huge_row_or_a_quote_that_never_closes_is_stopped_by_the_character_limit_while_reading()
    {
        var reader = new CountingReader(new string('x', 1_000_000));
        Assert.Equal(ImportInputException.TooLarge,
            Assert.Throws<ImportInputException>(() => CsvTable.Read(reader, maxChars: 1000)).Code);
        Assert.Equal(1001, reader.Consumed); // stopped at the limit, not after reading everything

        Assert.Equal(ImportInputException.TooLarge,
            Assert.Throws<ImportInputException>(() => CsvTable.Read(new StringReader("\"" + new string('x', 5000)), maxChars: 1000)).Code);
    }

    [Fact]
    public void Too_many_cells_in_a_row_is_refused()
    {
        Assert.Equal(ImportInputException.TooLarge,
            Assert.Throws<ImportInputException>(() => CsvTable.Read(new StringReader("a,b,c,d"), maxColumns: 3)).Code);
        Assert.Equal(3, CsvTable.Read(new StringReader("a,b,c"), maxColumns: 3)[0].Count);
    }

    private sealed class CountingReader(string text) : TextReader
    {
        private int _at;
        public int Consumed { get; private set; }
        public override int Peek() => _at < text.Length ? text[_at] : -1;
        public override int Read()
        {
            if (_at >= text.Length) return -1;
            Consumed++;
            return text[_at++];
        }
    }

    [Fact]
    public void Empty_input_is_no_row()
    {
        Assert.Empty(Read(""));
    }
}
