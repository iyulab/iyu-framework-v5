using Iyu.BulkImport;
using Xunit;

namespace Iyu.Tests.BulkImport;

public class ImportStagerTests
{
    private static readonly ImportTemplate Template = new("t", "items",
    [
        new("code", "Code", ImportValueKind.Text, Required: true) { Aliases = ["Item code"], MaxLength = 5 },
        new("qty", "Quantity", ImportValueKind.Integer),
        new("price", "Price", ImportValueKind.Decimal),
        new("active", "Active", ImportValueKind.Boolean),
        new("day", "Day", ImportValueKind.Date),
        new("at", "At", ImportValueKind.Time),
        new("stamp", "Stamp", ImportValueKind.DateTime),
        new("shift", "Shift", ImportValueKind.Code) { Codes = ["DAY", "NIGHT"] },
    ]);

    private static IReadOnlyList<IReadOnlyList<string?>> Table(params string?[][] rows) => rows;

    [Fact]
    public void Header_is_matched_by_header_or_alias_ignoring_case_and_spaces_in_any_order()
    {
        var result = ImportStager.Stage(Template, Table(["quantity", " ITEM  CODE "], ["3", "A1"]));

        var row = Assert.Single(result.Rows);
        Assert.Equal("A1", row.Get<string>("code"));
        Assert.Equal(3L, row.Get<long>("qty"));
        Assert.Empty(result.InputIssues);
    }

    [Fact]
    public void Missing_required_column_is_an_input_error_and_unknown_header_a_warning()
    {
        var result = ImportStager.Stage(Template, Table(["Quantity", "Colour"], ["3", "red"]));

        Assert.True(result.InputHasErrors);
        Assert.Contains(result.InputIssues, i => i.Code == ImportIssueCodes.MissingColumn && i.Column == "code");
        Assert.Contains(result.InputIssues, i => i.Code == ImportIssueCodes.UnknownColumn && i.Severity == ImportIssueSeverity.Warning);
    }

    [Fact]
    public void Duplicate_header_is_an_input_error()
    {
        var result = ImportStager.Stage(Template, Table(["Code", "Item code"], ["A", "B"]));

        Assert.Contains(result.InputIssues, i => i.Code == ImportIssueCodes.DuplicateColumn);
    }

    [Fact]
    public void Empty_rows_are_skipped_and_numbers_are_the_input_rows()
    {
        var result = ImportStager.Stage(Template, Table(["Code"], ["A"], ["", " "], ["B"]));

        Assert.Equal([2, 4], result.Rows.Select(r => r.Number));
    }

    [Fact]
    public void No_header_and_no_rows_are_input_errors()
    {
        Assert.Contains(ImportStager.Stage(Template, Table()).InputIssues, i => i.Code == ImportIssueCodes.NoHeader);
        Assert.Contains(ImportStager.Stage(Template, Table(["Code"])).InputIssues, i => i.Code == ImportIssueCodes.NoRows);
    }

    [Fact]
    public void Header_row_can_be_below_a_title()
    {
        var template = new ImportTemplate("t2", "items", [new("code", "Code", Required: true)]) { HeaderRow = 2 };

        var row = Assert.Single(ImportStager.Stage(template, Table(["Monthly upload"], ["Code"], ["A"])).Rows);
        Assert.Equal(3, row.Number);
    }

    [Theory]
    [InlineData("qty", "1,200", 1200L)]
    [InlineData("qty", "12.0", 12L)]
    [InlineData("price", "1,234.50", 1234.50)]
    [InlineData("active", "Yes", true)]
    [InlineData("active", "0", false)]
    [InlineData("shift", "night", "NIGHT")]
    public void Cells_convert_to_their_kind(string column, string text, object expected)
    {
        var row = Single(column, text);

        Assert.Empty(row.Issues);
        Assert.Equal(expected is double d ? (decimal)d : expected, row.Values[column]);
    }

    [Theory]
    [InlineData("2026-12-13")]
    [InlineData("2026/12/13")]
    [InlineData("2026.12.13")]
    [InlineData("20261213")]
    [InlineData("46369")] // the spreadsheet serial of 2026-12-13
    public void Dates_read_in_the_usual_forms_and_as_a_serial(string text) =>
        Assert.Equal(new DateOnly(2026, 12, 13), Single("day", text).Get<DateOnly>("day"));

    [Fact]
    public void Times_and_date_times_read_as_text_and_as_serials()
    {
        Assert.Equal(new TimeOnly(8, 30), Single("at", "08:30").Get<TimeOnly>("at"));
        Assert.Equal(new TimeOnly(8, 30), Single("at", "0.3541666666666667").Get<TimeOnly>("at"));
        Assert.Equal(new DateTime(2026, 12, 13, 8, 30, 0), Single("stamp", "2026-12-13 08:30").Get<DateTime>("stamp"));
        Assert.Equal(new DateTime(2026, 12, 13, 8, 30, 0), Single("stamp", "2026-12-13T08:30:00").Get<DateTime>("stamp"));
        Assert.Equal(new DateTime(2026, 12, 13, 8, 30, 0), Single("stamp", "46369.354166666664").Get<DateTime>("stamp"));
    }

    [Fact]
    public void A_date_alone_is_midnight_in_a_date_time_column_and_a_midnight_date_time_is_a_date()
    {
        Assert.Equal(new DateTime(2026, 12, 13), Single("stamp", "2026-12-13").Get<DateTime>("stamp"));
        Assert.Equal(new DateOnly(2026, 12, 13), Single("day", "2026-12-13 00:00:00").Get<DateOnly>("day"));
        Assert.Contains(Single("day", "2026-12-13 08:30").Issues, i => i.Code == ImportIssueCodes.InvalidValue);
    }

    [Theory]
    [InlineData("qty", "12.5", ImportIssueCodes.InvalidValue)]
    [InlineData("qty", "abc", ImportIssueCodes.InvalidValue)]
    [InlineData("active", "maybe", ImportIssueCodes.InvalidValue)]
    [InlineData("day", "13/12/2026", ImportIssueCodes.InvalidValue)]
    [InlineData("day", "46369.5", ImportIssueCodes.InvalidValue)] // a serial with a time is not a date
    [InlineData("day", "0", ImportIssueCodes.InvalidValue)]
    [InlineData("shift", "EVENING", ImportIssueCodes.UnknownCode)]
    [InlineData("code", "ABCDEF", ImportIssueCodes.TooLong)]
    public void Cells_that_do_not_convert_are_row_errors_on_their_column(string column, string text, string code)
    {
        var row = Single(column, text);

        var issue = Assert.Single(row.Issues);
        Assert.Equal((code, column, ImportIssueSeverity.Error), (issue.Code, issue.Column, issue.Severity));
        Assert.False(row.Values.ContainsKey(column));
    }

    [Fact]
    public void Empty_required_cell_is_a_row_error()
    {
        var row = Assert.Single(ImportStager.Stage(Template, Table(["Code", "Quantity"], ["", "3"])).Rows);

        Assert.Contains(row.Issues, i => i.Code == ImportIssueCodes.Required && i.Column == "code");
    }

    [Fact]
    public void Value_rules_replace_the_cell_before_conversion_and_raw_keeps_the_original()
    {
        var rules = new[] { new ImportValueRule("active", "예", "true"), new ImportValueRule("SHIFT", " 주간 ", "DAY") };

        var row = Assert.Single(ImportStager.Stage(Template, Table(["Code", "Active", "Shift"], ["A", "예", "주간"]), rules).Rows);

        Assert.Empty(row.Issues);
        Assert.True(row.Get<bool>("active"));
        Assert.Equal("DAY", row.Get<string>("shift"));
        Assert.Equal("예", row.Raw["active"]);
    }

    [Fact]
    public void Restage_converts_corrected_text_and_refuses_an_unknown_column()
    {
        var row = ImportStager.Restage(Template, 7, new Dictionary<string, string?> { ["code"] = "A", ["qty"] = "4" });

        Assert.Equal(7, row.Number);
        Assert.Equal(4L, row.Get<long>("qty"));
        Assert.Throws<ArgumentException>(() => ImportStager.Restage(Template, 7, new Dictionary<string, string?> { ["colour"] = "red" }));
    }

    [Fact]
    public void Template_refuses_what_cannot_work()
    {
        Assert.Throws<ArgumentException>(() => new ImportTemplate("t", "x", []));
        Assert.Throws<ArgumentException>(() => new ImportTemplate("t", "x", [new("a", "A"), new("A", "B")]));
        Assert.Throws<ArgumentException>(() => new ImportTemplate("t", "x", [new("a", "A"), new("b", "B") { Aliases = ["a"] }]));
        Assert.Throws<ArgumentException>(() => new ImportTemplate("t", "x", [new("a", "A", ImportValueKind.Code)]));
        Assert.Throws<ArgumentException>(() => new ImportTemplate("t", "x", [new("a", "A") { MaxLength = 0 }]));
    }

    private static ImportRow Single(string column, string text)
    {
        var header = Template.Columns.First(c => c.Key == column).Header;
        string?[] head = column == "code" ? ["Code"] : ["Code", header];
        string?[] cells = column == "code" ? [text] : ["A", text];
        return Assert.Single(ImportStager.Stage(Template, Table(head, cells)).Rows);
    }

    private static readonly ImportTemplate Listed = new("listed", "t", [new("code", "Code", Required: true), new("name", "Name")]);

    [Fact]
    public void Headers_under_title_rows_are_found_and_said_so()
    {
        var result = ImportStager.Stage(Listed, [["Monthly list"], [], ["Name", "Code"], ["Apple", "A"]]);

        Assert.False(result.InputHasErrors);
        Assert.Equal((3, 2), (result.Layout.HeaderRow, result.Layout.Columns["code"]));
        Assert.Equal((3, ImportIssueSeverity.Warning), result.InputIssues.Where(i => i.Code == ImportIssueCodes.HeaderMoved).Select(i => (i.Row, i.Severity)).Single());
        Assert.Equal((4, "A"), (Assert.Single(result.Rows).Number, result.Rows[0].Get<string>("code")));
    }

    [Fact]
    public void The_templates_own_header_row_goes_first()
    {
        var result = ImportStager.Stage(Listed, [["Code"], ["A"], ["Code", "Name"], ["B", "Banana"]]);

        Assert.Equal(1, result.Layout.HeaderRow);
        Assert.Equal(3, result.Rows.Count);
        Assert.DoesNotContain(result.InputIssues, i => i.Code == ImportIssueCodes.HeaderMoved);
    }

    [Fact]
    public void Headers_are_not_looked_for_below_the_first_rows()
    {
        List<string?[]> table = [.. Enumerable.Repeat<string?[]>(["note"], ImportStager.HeaderSearchRows), ["Code"], ["A"]];

        Assert.True(ImportStager.Stage(Listed, table).InputHasErrors);
        Assert.False(ImportStager.Stage(Listed, table[1..]).InputHasErrors);
    }

    [Fact]
    public void An_input_without_a_header_row_is_read_by_position()
    {
        var result = ImportStager.Stage(Listed, [["Apple", "A"], ["Banana", "B"]], layout: new(0, new Dictionary<string, int> { ["code"] = 2 }));

        Assert.False(result.InputHasErrors);
        Assert.Equal([1, 2], result.Rows.Select(r => r.Number));
        Assert.Equal(["A", "B"], result.Rows.Select(r => r.Get<string>("code")));
        Assert.All(result.Rows, r => Assert.Null(r.Raw["name"]));
    }

    [Fact]
    public void A_row_that_names_no_column_is_no_header_even_when_nothing_is_required()
    {
        var optional = new ImportTemplate("optional", "t", [new("code", "Code"), new("name", "Name")]);

        var result = ImportStager.Stage(optional, [["x", "y"], ["1", "2"]]);

        Assert.Contains(result.InputIssues, i => i is { Code: ImportIssueCodes.NoHeader, Severity: ImportIssueSeverity.Error });
        Assert.Empty(result.Rows);
    }
}
