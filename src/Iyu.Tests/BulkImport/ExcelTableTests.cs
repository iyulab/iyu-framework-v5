using System.IO.Compression;
using System.Text;
using Iyu.BulkImport;
using Iyu.BulkImport.Excel;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Iyu.Tests.BulkImport;

public class ExcelTableTests
{
    // A minimal .xlsx written by hand: one or more sheets of inline-string, number, boolean, error and date cells. Style 1 is a date
    // format (14) and style 2 a time format (21), which is how a spreadsheet marks a number as a date or a time.
    internal static MemoryStream Workbook(params (string Name, string[][] Rows)[] sheets) => Workbook([], sheets);

    internal static MemoryStream Workbook(string[] shared, params (string Name, string[][] Rows)[] sheets)
    {
        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Put(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            var ct = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
                + "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            var wb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
            var rels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rS\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            for (var i = 0; i < sheets.Length; i++)
            {
                ct.Append($"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
                wb.Append($"<sheet name=\"{sheets[i].Name}\" sheetId=\"{i + 1}\" r:id=\"r{i + 1}\"/>");
                rels.Append($"<Relationship Id=\"r{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>");
                var sd = new StringBuilder();
                for (var r = 0; r < sheets[i].Rows.Length; r++)
                {
                    sd.Append($"<row r=\"{r + 1}\">");
                    for (var c = 0; c < sheets[i].Rows[r].Length; c++)
                    {
                        var cell = sheets[i].Rows[r][c];
                        if (cell is null) continue;
                        var at = $"{(char)('A' + c)}{r + 1}";
                        sd.Append(cell switch
                        {
                            _ when cell.StartsWith("n:") => $"<c r=\"{at}\"><v>{cell[2..]}</v></c>",
                            _ when cell.StartsWith("d:") => $"<c r=\"{at}\" s=\"1\"><v>{cell[2..]}</v></c>",
                            _ when cell.StartsWith("t:") => $"<c r=\"{at}\" s=\"2\"><v>{cell[2..]}</v></c>",
                            _ when cell.StartsWith("b:") => $"<c r=\"{at}\" t=\"b\"><v>{cell[2..]}</v></c>",
                            _ when cell.StartsWith("e:") => $"<c r=\"{at}\" t=\"e\"><v>{cell[2..]}</v></c>",
                            _ when cell.StartsWith("s:") => $"<c r=\"{at}\" t=\"s\"><v>{cell[2..]}</v></c>",
                            _ => $"<c r=\"{at}\" t=\"inlineStr\"><is><t>{System.Security.SecurityElement.Escape(cell)}</t></is></c>",
                        });
                    }
                    sd.Append("</row>");
                }
                Put($"xl/worksheets/sheet{i + 1}.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>"
                    + sd + "</sheetData></worksheet>");
            }
            if (shared.Length > 0)
            {
                ct.Append("<Override PartName=\"/xl/sharedStrings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml\"/>");
                rels.Append("<Relationship Id=\"rSS\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings\" Target=\"sharedStrings.xml\"/>");
                Put("xl/sharedStrings.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">"
                    + string.Concat(shared.Select(t => $"<si><t>{t}</t></si>")) + "</sst>");
            }
            Put("[Content_Types].xml", ct + "</Types>");
            Put("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Put("xl/workbook.xml", wb + "</sheets></workbook>");
            Put("xl/_rels/workbook.xml.rels", rels + "</Relationships>");
            Put("xl/styles.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">"
                + "<cellXfs count=\"3\"><xf numFmtId=\"0\"/><xf numFmtId=\"14\" applyNumberFormat=\"1\"/><xf numFmtId=\"21\" applyNumberFormat=\"1\"/></cellXfs></styleSheet>");
        }
        file.Position = 0;
        return file;
    }

    [Fact]
    public void Typed_cells_become_the_text_the_template_reads()
    {
        using var file = Workbook(("Items", [
            ["Code", "Qty", "Price", "Day", "At", "Stamp", "Active", "Bad"],
            ["A-1", "n:12", "n:0.1", "d:46369", "t:0.5", "d:46369.354166666664", "b:1", "e:#DIV/0!"],
        ]));

        var table = ExcelTable.Read(file);

        Assert.Equal(["A-1", "12", "0.1", "2026-12-13", "12:00:00", "2026-12-13 08:30:00", "TRUE", "#DIV/0!"], table[1]);
    }

    [Fact]
    public void A_sheet_is_chosen_by_name_and_the_names_are_listed()
    {
        using var file = Workbook(("First", [["a"]]), ("Second", [["b"]]));

        Assert.Equal(["First", "Second"], ExcelTable.SheetNames(file));
        file.Position = 0;
        Assert.Equal("b", ExcelTable.Read(file, "second")[0][0]);
        file.Position = 0;
        Assert.Equal(ImportInputException.NoSheet, Assert.Throws<ImportInputException>(() => ExcelTable.Read(file, "Third")).Code);
    }

    [Fact]
    public void Empty_rows_and_cells_at_the_end_are_left_out_and_gaps_inside_are_kept()
    {
        using var file = Workbook(("S", [["a", null!, "c"], [], ["d"], [], []]));

        var table = ExcelTable.Read(file);

        Assert.Equal(3, table.Count);
        Assert.Equal(["a", null, "c"], table[0]);
        Assert.Empty(table[1]);
    }

    [Fact]
    public void Limits_refuse_too_many_rows_and_too_many_cells()
    {
        using var rows = Workbook(("S", [["a"], ["b"], ["c"]]));
        Assert.Equal(ImportInputException.TooManyRows, Assert.Throws<ImportInputException>(() => ExcelTable.Read(rows, maxRows: 2)).Code);

        using var wide = Workbook(("S", [["a", "b", "c"]]));
        Assert.Equal(ImportInputException.TooLarge, Assert.Throws<ImportInputException>(() => ExcelTable.Read(wide, maxColumns: 2)).Code);
    }

    [Fact]
    public void A_zip_that_unpacks_past_the_limit_is_refused_by_what_it_yields()
    {
        // 8 MB of one repeated byte packs to a few kilobytes: the file is small, what it unpacks to is not.
        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("xl/sharedStrings.xml", CompressionLevel.SmallestSize).Open())
            entry.Write(new byte[8 * 1024 * 1024]);
        file.Position = 0;
        Assert.True(file.Length < 64 * 1024);

        var refused = Assert.Throws<ImportInputException>(() => ExcelTable.Read(file, maxBytes: 1024 * 1024));

        Assert.Equal(ImportInputException.TooLarge, refused.Code);
    }

    [Fact]
    public void A_string_stored_once_and_used_in_many_cells_counts_every_time_it_is_produced()
    {
        // 10,000 characters stored once, placed in 200 cells: a small unpacked file that yields two million characters.
        var row = Enumerable.Repeat("s:0", 20).ToArray();
        using var file = Workbook([new string('x', 10_000)], ("S", Enumerable.Repeat(row, 10).ToArray()));

        var refused = Assert.Throws<ImportInputException>(() => ExcelTable.Read(file, maxBytes: 200_000));

        Assert.Equal(ImportInputException.TooLarge, refused.Code);
        Assert.Contains("characters", refused.Message);
    }

    [Fact]
    public void A_file_that_is_not_a_workbook_is_malformed()
    {
        using var file = new MemoryStream(Encoding.UTF8.GetBytes("Code,Name\nA,a\n"));

        Assert.Equal(ImportInputException.Malformed, Assert.Throws<ImportInputException>(() => ExcelTable.Read(file)).Code);
    }

    [Fact]
    public void A_stream_that_cannot_seek_is_read()
    {
        using var file = Workbook(("S", [["a"]]));

        Assert.Equal("a", ExcelTable.Read(new ForwardOnly(file))[0][0]);
    }

    [Fact]
    public async Task A_sheet_stages_through_the_service_with_its_typed_values()
    {
        var store = new MemoryJobStore();
        var data = new MemoryData();
        var template = new ImportTemplate("items-upload", "items", [new("code", "Code", Required: true), new("name", "Name"), new("qty", "Qty", ImportValueKind.Integer)]);
        var service = new IyuImportService(store, new MemoryCommitter(store, data), [new ItemTarget(data)],
            Options.Create(new IyuBulkImportOptions().AddTemplate(template)), TimeProvider.System, NullLogger<IyuImportService>.Instance);
        using var file = Workbook(("Items", [["Code", "Name", "Qty"], ["A", "Apple", "n:3"], ["B", "Banana", "n:2.5"]]));

        var job = await service.StageExcelAsync("items-upload", file, source: "items.xlsx");
        var rows = await service.RowsAsync(job.Id);

        Assert.Equal(2, job.RowCount);
        Assert.Equal(3L, rows[0].Get<long>("qty"));
        Assert.Contains(rows[1].Issues, i => i.Column == "qty" && i.Code == ImportIssueCodes.InvalidValue);
    }

    [Fact]
    public async Task A_request_body_is_staged_without_a_synchronous_read_and_within_the_limit()
    {
        var store = new MemoryJobStore();
        var data = new MemoryData();
        var template = new ImportTemplate("items-upload", "items", [new("code", "Code", Required: true)]);
        IyuImportService Service(long maxChars) => new(store, new MemoryCommitter(store, data), [new ItemTarget(data)],
            Options.Create(new IyuBulkImportOptions { MaxInputChars = maxChars }.AddTemplate(template)), TimeProvider.System, NullLogger<IyuImportService>.Instance);
        using var file = Workbook(("Items", [["Code"], ["A"]]));
        var bytes = file.ToArray();

        var job = await Service(1_000_000).StageExcelAsync("items-upload", new RequestBody(bytes, 1000));

        Assert.Equal("A", Assert.Single(await store.RowsAsync(job.Id)).Raw["code"]);
        Assert.Equal(ImportInputException.TooLarge, (await Assert.ThrowsAsync<ImportInputException>(() =>
            Service(bytes.Length - 1).StageExcelAsync("items-upload", new RequestBody(bytes, 1000)))).Code);
    }

    private sealed class ForwardOnly(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
