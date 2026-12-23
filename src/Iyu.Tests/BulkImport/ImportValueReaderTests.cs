using System.Globalization;
using System.Text.RegularExpressions;
using Iyu.BulkImport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Iyu.Tests.BulkImport;

/// <summary>Written forms the conversion does not know, read by the application's <see cref="IImportValueReader"/>.</summary>
public partial class ImportValueReaderTests
{
    /// <summary>Korean dates and amounts, as people type them — the example the README gives.</summary>
    internal sealed partial class KoreanForms : IImportValueReader
    {
        [GeneratedRegex(@"^(\d{4})\s*[년.]\s*(\d{1,2})\s*[월.]\s*(\d{1,2})\s*[일.]?$")]
        private static partial Regex Date();

        [GeneratedRegex(@"^(\()?\s*₩?\s*([\d,]+(?:\.\d+)?)\s*원?\s*(\))?$")]
        private static partial Regex Amount();

        public string? Read(ImportTemplate template, ImportColumn column, string text) => column.Kind switch
        {
            ImportValueKind.Date when Date().Match(text) is { Success: true } d =>
                string.Create(CultureInfo.InvariantCulture, $"{d.Groups[1].Value}-{int.Parse(d.Groups[2].Value):00}-{int.Parse(d.Groups[3].Value):00}"),
            ImportValueKind.Integer or ImportValueKind.Decimal when Amount().Match(text) is { Success: true } a && a.Groups[1].Success == a.Groups[3].Success =>
                (a.Groups[1].Success ? "-" : "") + a.Groups[2].Value,
            _ => null,
        };
    }

    private static readonly ImportTemplate Template = new("sales", "items",
    [
        new("code", "Code", Required: true) { MaxLength = 5 },
        new("day", "Day", ImportValueKind.Date),
        new("amount", "Amount", ImportValueKind.Decimal),
        new("count", "Count", ImportValueKind.Integer),
    ]);

    private static ImportRow Single(string column, string text, params ImportValueRule[] rules) => ImportStager.Restage(
        Template, 2, new Dictionary<string, string?> { ["code"] = "A", [column] = text }, rules, new KoreanForms());

    [Theory]
    [InlineData("2026년 10월 13일")]
    [InlineData("2026년 10월 3일", 3)]
    [InlineData("2026. 10. 13.")]
    [InlineData("2026-10-13")] // left alone, and read as before
    [InlineData("46308")]
    public void A_date_the_reader_knows_is_a_date_of_the_column(string text, int day = 13) =>
        Assert.Equal(new DateOnly(2026, 10, day), Single("day", text).Get<DateOnly>("day"));

    [Theory]
    [InlineData("1,200원", 1200)]
    [InlineData("₩1,200", 1200)]
    [InlineData("(1,200)", -1200)]
    [InlineData("-1,200", -1200)]
    [InlineData("₩1,200.50", 1200.5)]
    public void An_amount_the_reader_knows_is_a_number_of_the_column(string text, double amount) =>
        Assert.Equal((decimal)amount, Single("amount", text).Get<decimal>("amount"));

    [Fact]
    public void What_the_reader_gives_is_converted_like_any_cell_and_the_issue_names_what_was_written()
    {
        var day = Assert.Single(Single("day", "2026년 13월 40일").Issues);
        Assert.Equal(ImportIssueCodes.InvalidValue, day.Code);
        Assert.Contains("2026년 13월 40일", day.Message);

        Assert.Equal(ImportIssueCodes.InvalidValue, Assert.Single(Single("count", "1,200.5원").Issues).Code);
        Assert.Equal(ImportIssueCodes.InvalidValue, Assert.Single(Single("amount", "(1,200").Issues).Code);
    }

    [Fact]
    public void A_value_rule_is_applied_first_and_the_raw_text_stays()
    {
        var row = Single("amount", "무료", new ImportValueRule("amount", "무료", "0원"));

        Assert.Equal(0m, row.Get<decimal>("amount"));
        Assert.True(row.Values.ContainsKey("amount"));
        Assert.Equal("무료", row.Raw["amount"]);
    }

    [Fact]
    public async Task The_service_reads_with_it_when_it_stages_validates_links_columns_and_takes_a_correction()
    {
        var store = new MemoryJobStore();
        var data = new MemoryData();
        var service = new IyuImportService(store, new MemoryCommitter(store, data), [new ItemTarget(data)],
            Options.Create(new IyuBulkImportOptions().AddTemplate(Template)), new FakeTimeProvider(), NullLogger<IyuImportService>.Instance,
            reader: new KoreanForms());
        async Task<ImportRow> Row(string id) => Assert.Single(await service.RowsAsync(id));

        var id = (await service.StageAsync("sales", [["Code", "Day", "Amount"], ["A", "2026년 10월 13일", "(1,200)"]])).Id;
        Assert.Equal(-1200m, (await Row(id)).Get<decimal>("amount"));

        while (await service.ProcessNextAsync()) { }
        Assert.Empty((await Row(id)).Issues);

        await service.MapAsync(id, new(1, new Dictionary<string, int> { ["code"] = 1, ["day"] = 2, ["amount"] = 3 }));
        while (await service.ProcessNextAsync()) { }
        Assert.Equal(new DateOnly(2026, 10, 13), (await Row(id)).Get<DateOnly>("day"));

        await service.EditRowAsync(id, 2, new Dictionary<string, string?> { ["amount"] = "₩3,000" });
        Assert.Equal(3000m, (await Row(id)).Get<decimal>("amount"));
    }
}
