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

    /// <summary>Pairs — a doubled quote, a CR LF — and the end of a quoted cell fall on every possible piece boundary.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public async Task Reads_the_same_however_the_input_arrives(int piece)
    {
        const string text = "a,\"b,c\",\"say \"\"hi\"\"\"\r\n\"two\r\nlines\",\"\",x\r\r\n\"end\"";

        var rows = await CsvTable.ReadAsync(new StreamReader(new RequestBody(text, piece)));

        Assert.Equal([["a", "b,c", "say \"hi\""], ["two\r\nlines", "", "x"], [""], ["end"]], rows);
        Assert.Equal(Read(text), rows);
    }
}

/// <summary>A request body as ASP.NET Core gives it: not seekable, a few bytes at a time, and never synchronously.</summary>
internal sealed class RequestBody(byte[] content, int piece) : Stream
{
    private int _at;

    public RequestBody(string text, int piece) : this(System.Text.Encoding.UTF8.GetBytes(text), piece) { }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new InvalidOperationException("Synchronous operations are disallowed.");

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        var n = Math.Min(Math.Min(piece, buffer.Length), content.Length - _at);
        content.AsMemory(_at, n).CopyTo(buffer);
        _at += n;
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
