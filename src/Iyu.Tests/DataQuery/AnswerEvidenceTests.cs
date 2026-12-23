using Iyu.DataQuery;
using Xunit;

namespace Iyu.Tests.DataQuery;

/// <summary>
/// Every number, date and code an answer states must come from its evidence (the result rows, the period, totals, counts). The shared forms
/// are read in every language; Korean dates, day ranges, ranks and 만 · 억 amounts only with <see cref="EvidenceLanguage.Korean"/>.
/// </summary>
public sealed class AnswerEvidenceTests
{
    private static readonly EvidenceLanguage Ko = EvidenceLanguage.Korean;

    private static List<Dictionary<string, object?>> Rows(params (string Key, object? Value)[][] rows) =>
        [.. rows.Select(r => r.ToDictionary(c => c.Key, c => c.Value))];

    [Fact]
    public void Values_from_the_result_pass_and_an_invented_number_is_named()
    {
        var rows = new List<Dictionary<string, object?>> { new() { ["category"] = "travel", ["total"] = 1350000m }, new() { ["category"] = "operations", ["total"] = 1200000m } };
        var ok = AnswerEvidence.Check("Found 2 rows: travel 1,350,000, operations 1,200,000", new { rows, count = 2 });
        Assert.True(ok.Ok);
        Assert.Empty(ok.Unknown);
        var bad = AnswerEvidence.Check("2026-10 total is 2,550,000", new { rows, count = 2, period = new { from = "2026-10-01", to = "2026-10-31" } });
        Assert.False(bad.Ok);
        Assert.Equal(["2550000"], bad.Unknown);
        // Trailing decimal zeros are the same value (numeric(14,2) 12.50 = 12.5), on either side.
        Assert.True(AnswerEvidence.Check("12.5 on hand", new { rows = new[] { new Dictionary<string, object?> { ["on_hand"] = 12.50m } } }).Ok);
        Assert.True(AnswerEvidence.Check("12.50 on hand", new { rows = new[] { new Dictionary<string, object?> { ["on_hand"] = 12.5m } } }).Ok);
    }

    [Fact]
    public void A_floating_point_column_is_read_as_the_number_it_shows()
    {
        var rows = Rows([("item", "a"), ("price", 49.97), ("rate", 1.1f)], [("item", "b"), ("price", 0.1), ("rate", 2.2f)]);
        var totals = AnswerEvidence.TotalsOf(rows);
        Assert.Equal(50.07m, totals["price"]);
        Assert.Equal(3.3m, totals["rate"]);
        Assert.True(AnswerEvidence.Check("a costs 49.97 at 1.1, b 0.1 at 2.2.", new { rows, count = rows.Count }).Ok);
    }

    [Fact]
    public void Group_counts_in_the_evidence_let_a_summary_state_them_but_not_invented_counts_or_sums()
    {
        var rows = Enumerable.Range(0, 5).Select(i => new Dictionary<string, object?> { ["kind"] = "trip", ["status"] = i == 0 ? "APPROVED" : "DONE", ["amount"] = 100m })
            .Concat(Enumerable.Range(0, 4).Select(_ => new Dictionary<string, object?> { ["kind"] = "follow-up", ["status"] = "OPEN", ["amount"] = 100m })).ToList();
        object Evidence() => new { rows, count = rows.Count, counted = AnswerEvidence.CountsOf(rows) };
        Assert.True(AnswerEvidence.Check("Of 9 items, 5 are trips and 4 follow-ups; 1 trip is approved and 4 are done.", Evidence()).Ok);
        Assert.Equal(["6"], AnswerEvidence.Check("There are 6 trips.", Evidence()).Unknown);
        Assert.Equal(["900"], AnswerEvidence.Check("The amounts add up to 900.", Evidence()).Unknown);
        // Counts count only when they are in the evidence.
        Assert.False(AnswerEvidence.Check("5 trips", new { rows, count = rows.Count }).Ok);
    }

    [Fact]
    public void Exact_totals_and_grouped_counts_pass_but_wrong_ones_do_not()
    {
        var rows = Rows([("project", "P-1"), ("status", "preparing"), ("amount", 1_000_000m)], [("project", "P-2"), ("status", "running"), ("amount", 700_000m)]);
        object Evidence() => new { rows, count = rows.Count, totals = AnswerEvidence.TotalsOf(rows) };
        Assert.True(AnswerEvidence.Check("The two projects spent 1,700,000 in total.", Evidence()).Ok);
        Assert.Equal(["1800000"], AnswerEvidence.Check("In total 1,800,000.", Evidence()).Unknown);
        Assert.Empty(AnswerEvidence.TotalsOf(rows.Take(1)));   // one row: its value is the total

        var statuses = Enumerable.Repeat("preparing", 3).Concat(Enumerable.Repeat("running", 8)).Concat(Enumerable.Repeat("done", 3))
            .Select(st => new Dictionary<string, object?> { ["status"] = st }).ToList();
        object Counts() => new { rows = statuses, count = statuses.Count, counted = AnswerEvidence.CountsOf(statuses) };
        Assert.True(AnswerEvidence.Check("Of 14, 11 are in progress (preparing and running) and 3 are done.", Counts()).Ok);
        Assert.Equal(["12"], AnswerEvidence.Check("12 in progress", Counts()).Unknown);
        var names = new[] { "Ana", "Bo", "Cy", "Di", "Ed" }.Select(n => new Dictionary<string, object?> { ["staff"] = n }).ToList();
        // A column whose every value appears once (names) gives no sums.
        Assert.Equal(["3"], AnswerEvidence.Check("3 people", new { rows = names, counted = AnswerEvidence.CountsOf(names) }).Unknown);
    }

    [Fact]
    public void A_total_given_to_one_row_is_named_though_every_number_is_the_results()
    {
        var rows = Rows([("category", "비품"), ("total", 120_000m)], [("category", "출장"), ("total", 420_000m)], [("category", "회의"), ("total", 65_000m)]);
        const string wrong = "지난달 회의비 지출은 총 605,000원이며, 분류별로는 비품 120,000원, 출장 420,000원, 회의 65,000원입니다.";

        // The numbers are all in the evidence, which is all the check of numbers asks.
        Assert.True(AnswerEvidence.Check(wrong, new { rows, count = rows.Count, totals = AnswerEvidence.TotalsOf(rows), counted = AnswerEvidence.CountsOf(rows) }, Ko).Ok);
        Assert.Equal(["605,000"], AnswerEvidence.TotalsGivenToOneRow(wrong, rows, Ko));
        Assert.Equal(["61만"], AnswerEvidence.TotalsGivenToOneRow("회의비는 약 61만원입니다.", rows, Ko));
        // Without the Korean forms the amount in units is not read; the plain number is.
        Assert.Equal(["605000"], AnswerEvidence.TotalsGivenToOneRow("회의: 605000", rows));

        var english = Rows([("category", "supplies"), ("total", 120_000m)], [("category", "travel"), ("total", 420_000m)], [("category", "meeting"), ("total", 65_000m)]);
        Assert.Equal(["605,000"], AnswerEvidence.TotalsGivenToOneRow("Meetings came to 605,000 last month.", english));
    }

    [Theory]
    [InlineData("지난달 지출은 총 605,000원입니다. 회의 65,000원, 출장 420,000원, 비품 120,000원입니다.")]
    [InlineData("비품, 출장, 회의를 합쳐 605,000원입니다.")]
    [InlineData("회의 65,000원을 포함해 모두 605,000원입니다.")]
    [InlineData("출장이 420,000원으로 가장 많고 전체는 605,000원입니다.")]
    [InlineData("회의는 65,000원입니다.\n합계: 605,000원")]
    [InlineData("회의비는 6.5만원, 전체는 60.5만원입니다.")]
    [InlineData("영업 부서의 지난달 지출은 총 605,000원입니다.")]
    public void A_total_said_of_all_the_rows_passes(string answer)
    {
        var rows = Rows(
            [("dept", "영업"), ("category", "비품"), ("total", 120_000m)], [("dept", "영업"), ("category", "출장"), ("total", 420_000m)],
            [("dept", "영업"), ("category", "회의"), ("total", 65_000m)]);

        Assert.Empty(AnswerEvidence.TotalsGivenToOneRow(answer, rows, Ko));
    }

    [Fact]
    public void A_total_is_not_looked_for_where_there_is_none_or_where_the_number_may_be_something_else()
    {
        // One row: its value is the total.
        Assert.Empty(AnswerEvidence.TotalsGivenToOneRow("Meetings came to 65,000.", Rows([("category", "meeting"), ("total", 65_000m)])));
        // No text that tells the rows apart.
        Assert.Empty(AnswerEvidence.TotalsGivenToOneRow("Day 2 came to 30.", Rows([("day", 1), ("total", 10m)], [("day", 2), ("total", 20m)])));
        // The total is also one row's value, and the number of rows.
        var same = Rows([("kind", "open"), ("n", 0m)], [("kind", "done"), ("n", 3m)], [("kind", "late"), ("n", 0m)]);
        Assert.Empty(AnswerEvidence.TotalsGivenToOneRow("Done: 3.", same));
        // A word that only holds the label («tee» in «committee») does not name it; a short code is not a label.
        var codes = Rows([("team", "tee"), ("unit", "IT"), ("n", 4m)], [("team", "fairway"), ("unit", "HR"), ("n", 5m)]);
        Assert.Empty(AnswerEvidence.TotalsGivenToOneRow("The committee counted 9; it is 9.", codes));
        Assert.Equal(["9"], AnswerEvidence.TotalsGivenToOneRow("Tee has 9.", codes));
    }

    [Fact]
    public void A_sentence_that_names_one_row_on_the_way_to_the_total_is_taken_for_a_total_given_to_it()
    {
        var rows = Rows([("category", "비품"), ("total", 120_000m)], [("category", "출장"), ("total", 420_000m)], [("category", "회의"), ("total", 65_000m)]);

        // The price of the rule: the rows are shown instead of a sentence that was right.
        Assert.Equal(["605,000"], AnswerEvidence.TotalsGivenToOneRow("회의를 포함한 총 지출은 605,000원입니다.", rows, Ko));
    }

    [Theory]
    [InlineData("지난달에 가장 많이 쓴 분류는 회의로, 총 420,000원입니다.", "420,000")]
    [InlineData("비품 120,000원, 회의 420,000원, 출장 65,000원입니다.", "420,000|65,000")]
    [InlineData("회의비는 약 42만원입니다.", "42만")]
    [InlineData("비품: 65000", "65000")]
    public void A_rows_value_given_to_another_row_is_named_though_every_number_is_the_results(string answer, string given)
    {
        var rows = Rows([("category", "비품"), ("total", 120_000m)], [("category", "출장"), ("total", 420_000m)], [("category", "회의"), ("total", 65_000m)]);

        Assert.True(AnswerEvidence.Check(answer, new { rows, count = rows.Count, totals = AnswerEvidence.TotalsOf(rows), counted = AnswerEvidence.CountsOf(rows) }, Ko).Ok);
        Assert.Equal(given.Split('|'), AnswerEvidence.ValuesGivenToAnotherRow(answer, rows, Ko));
    }

    [Theory]
    [InlineData("지난달에 가장 많이 쓴 분류는 출장으로, 총 420,000원입니다.")]
    [InlineData("비품 120,000원, 출장 420,000원, 회의 65,000원입니다.")]
    [InlineData("출장이 420,000원으로 가장 많고, 회의가 65,000원으로 가장 적습니다.")]
    [InlineData("회의와 비품을 합친 것보다 많은 420,000원을 출장에 썼습니다.")]
    [InlineData("가장 큰 금액은 420,000원입니다.")]
    [InlineData("회의비는 6.5만원, 출장비는 42만원입니다.")]
    [InlineData("영업 부서는 출장에 420,000원을 썼습니다.")]
    [InlineData("회의를 포함한 3개 분류 가운데 출장이 420,000원입니다.")]
    public void A_value_said_of_its_own_row_passes(string answer)
    {
        var rows = Rows(
            [("dept", "영업"), ("category", "비품"), ("total", 120_000m)], [("dept", "영업"), ("category", "출장"), ("total", 420_000m)],
            [("dept", "영업"), ("category", "회의"), ("total", 65_000m)]);

        Assert.Empty(AnswerEvidence.ValuesGivenToAnotherRow(answer, rows, Ko));
    }

    [Fact]
    public void A_value_is_not_looked_for_where_the_number_may_be_something_else_or_two_rows_share_it()
    {
        // One row; no text that tells the rows apart.
        Assert.Empty(AnswerEvidence.ValuesGivenToAnotherRow("Meetings came to 65,000.", Rows([("category", "meeting"), ("total", 65_000m)])));
        Assert.Empty(AnswerEvidence.ValuesGivenToAnotherRow("Day 2 came to 10.", Rows([("day", 1), ("total", 10m)], [("day", 2), ("total", 20m)])));
        // The number is one row's value, and also the number of rows: «3» may be said of anything.
        var counted = Rows([("kind", "open"), ("n", 1m)], [("kind", "done"), ("n", 3m)], [("kind", "late"), ("n", 2m)]);
        Assert.Empty(AnswerEvidence.ValuesGivenToAnotherRow("Open: 3 kinds.", counted));
        Assert.Equal(["2"], AnswerEvidence.ValuesGivenToAnotherRow("Open: 2.", counted));
        // Two rows hold the number; the one named is one of them.
        var same = Rows([("kind", "open"), ("n", 7m)], [("kind", "done"), ("n", 7m)], [("kind", "late"), ("n", 9m)]);
        Assert.Empty(AnswerEvidence.ValuesGivenToAnotherRow("Done: 7.", same));
        // A name the result does not hold is not a label: what it is said of is not known.
        Assert.Empty(AnswerEvidence.ValuesGivenToAnotherRow("Dining came to 9.", same));
    }

    [Fact]
    public void A_sentence_that_names_one_row_on_the_way_to_anothers_value_is_taken_for_a_value_given_to_it()
    {
        var rows = Rows([("category", "비품"), ("total", 120_000m)], [("category", "출장"), ("total", 420_000m)], [("category", "회의"), ("total", 65_000m)]);

        // The price of the rule: the rows are shown instead of a sentence that was right.
        Assert.Equal(["420,000"], AnswerEvidence.ValuesGivenToAnotherRow("회의보다 훨씬 많은 420,000원이 출장에 쓰였습니다.", rows, Ko));
    }

    [Fact]
    public void The_numbers_of_a_list_the_answer_counts_itself_are_not_the_results()
    {
        var rows = Rows([("category", "출장"), ("total", 420_000m)], [("category", "비품"), ("total", 120_000m)], [("category", "회의"), ("total", 65_000m)], [("category", "교육"), ("total", 40_000m)]);
        var evidence = new { rows };

        Assert.True(AnswerEvidence.Check("큰 순서입니다:\n\n1. **출장** — 420,000원\n2. **비품** — 120,000원\n3. **회의** — 65,000원\n4) 교육 40,000원", evidence, Ko).Ok);
        // A figure inside the list is still read, and so is a number that only looks like the start of one.
        Assert.Equal(["130000"], AnswerEvidence.Check("1. 출장 420,000원\n2. 비품 130,000원", evidence, Ko).Unknown);
        Assert.Equal(["2"], AnswerEvidence.Check("출장이 가장 많습니다.\n2. 비품 120,000원", evidence, Ko).Unknown);
        Assert.Equal(["1", "7"], AnswerEvidence.Check("1. 출장 420,000원\n7. 비품 120,000원", evidence, Ko).Unknown);
    }

    [Fact]
    public void Counts_of_a_yes_no_column_count()
    {
        var rows = Enumerable.Range(0, 5).Select(i => new Dictionary<string, object?> { ["kind"] = i < 4 ? "follow-up" : "trip", ["overdue"] = i < 3 }).ToList();
        object Evidence() => new { rows, count = rows.Count, counted = AnswerEvidence.CountsOf(rows) };
        Assert.True(AnswerEvidence.Check("Of 5, 3 are overdue and 2 are on time.", Evidence()).Ok);
        Assert.Equal(["6"], AnswerEvidence.Check("6 are overdue", Evidence()).Unknown);
    }

    [Fact]
    public void Iso_dates_and_months_are_compared_as_dates_not_split_into_numbers()
    {
        var rows = Rows([("category", "transport"), ("total", 50_000m)]);
        var period = new { from = "2026-11-01", to = "2026-11-30" };
        Assert.True(AnswerEvidence.Check("Transport in 2026-11 was 50,000.", new { rows, period }).Ok);
        var trips = Rows([("order_no", "T-1"), ("start_date", new DateOnly(2026, 11, 3)), ("end_date", "2026-11-05")]);
        var dated = AnswerEvidence.Check("T-1 runs from 2026-11-03 to 2026-11-05.", new { rows = trips });
        Assert.True(dated.Ok, string.Join(",", dated.Unknown));
        Assert.Equal(["2026-10"], AnswerEvidence.Check("2026-10 total is 50,000", new { rows }).Unknown);
        // «2026.11» is a decimal; a full YYYY.MM.DD is a date.
        Assert.Equal(["2026.11"], AnswerEvidence.Check("The average is 2026.11.", new { rows, period }).Unknown);
        Assert.True(AnswerEvidence.Check("As of 2026.11.03, 50,000.", new { rows, period = new { from = "2026-11-03", to = "2026-11-03" } }).Ok);
    }

    [Fact]
    public void Day_and_year_sized_numbers_must_be_in_the_evidence()
    {
        var rows = Rows([("category", "transport"), ("total", 50_000m), ("count", 2)]);
        var bad = AnswerEvidence.Check("Of 2 transport claims, 17 are late, a difference of 2031", new { rows, count = 1 });
        Assert.Equal(["17", "2031"], bad.Unknown);
    }

    [Fact]
    public void Digits_inside_codes_document_numbers_and_uuids_are_not_numbers_of_the_evidence()
    {
        var rows = Rows([("item_code", "KX480"), ("doc_no", "R7-QC-2"), ("on_hand", 12m)]);
        Assert.Equal(["480", "7"], AnswerEvidence.Check("There are 480 on hand and 7 approvals left.", new { rows, count = 1 }).Unknown);
        Assert.True(AnswerEvidence.Check("KX480 has 12EA on hand; document R7-QC-2.", new { rows, count = 1 }).Ok);
        Assert.Equal(["KX500"], AnswerEvidence.Check("KX500 has 12 on hand.", new { rows, count = 1 }).Unknown);

        var facts = new { docs = new[] { new { id = "00000041-0230-4000-8000-000000000041", docNo = "RQ-1" }, new { id = "5e7a3c10-230e-4b2b-9c39-0a0000000023", docNo = "RQ-2" } } };
        Assert.Equal(["41", "230", "23"], AnswerEvidence.Check("41, 230, 23", facts).Unknown);
        Assert.True(AnswerEvidence.Check("2 documents", facts).Ok);
        Assert.True(AnswerEvidence.Check("document 5e7a3c10-230e-4b2b-9c39-0a0000000023", facts).Ok);
    }

    [Fact]
    public void The_length_of_a_listed_collection_is_a_number_of_the_evidence_in_objects_and_json()
    {
        var delays = Enumerable.Range(1, 38).Select(i => new { docNo = $"RQ-2026-{i:0000}", id = Guid.NewGuid(), days = 4, limit = 2 }).ToList();
        var json = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new { overdueRequests = delays }));
        Assert.True(AnswerEvidence.Check("38 requests are past their limit.", json).Ok);
        Assert.True(AnswerEvidence.Check("38 requests are past their limit.", new { overdueRequests = delays }).Ok);
        Assert.Equal(["39"], AnswerEvidence.Check("39 requests are past their limit.", json).Unknown);
    }

    [Fact]
    public void A_partial_list_gives_its_items_but_not_its_length()
    {
        var rows = Enumerable.Range(1, 3).Select(i => new Dictionary<string, object?> { ["amount"] = 1000m * i }).ToList();
        Assert.True(AnswerEvidence.Check("The largest shown is 3,000.", new { rows = new PartialList(rows) }).Ok);
        Assert.Equal(["3"], AnswerEvidence.Check("There are 3 lines.", new { rows = new PartialList(rows) }).Unknown);
        Assert.True(AnswerEvidence.Check("There are 3 lines.", new { rows }).Ok);
    }

    [Fact]
    public void Signed_rates_keep_their_sign()
    {
        var facts = new { sales = new { value = 1_000_000m, momRate = -12.5m }, ledger = new { value = 70_000m, momRate = 400m } };
        Assert.True(AnswerEvidence.Check("Sales 1,000,000 (-12.5% on the month), spending 70,000 (+400%)", facts).Ok);
        Assert.Equal(["12.5"], AnswerEvidence.Check("Sales rose 12.5%", facts).Unknown);
    }

    [Fact]
    public void Korean_dates_are_dates_only_when_the_korean_forms_are_on()
    {
        var rows = Rows([("category", "교통비"), ("total", 50_000m)]);
        var period = new { from = "2026-11-01", to = "2026-11-30" };
        Assert.True(AnswerEvidence.Check("2026년 11월 교통비는 50,000원입니다.", new { rows, period }, Ko).Ok);
        Assert.True(AnswerEvidence.Check("11월 교통비는 50,000원입니다.", new { rows, period }, Ko).Ok);
        Assert.Equal(["2025-03"], AnswerEvidence.Check("2025년 3월 교통비는 50,000원입니다.", new { rows, period }, Ko).Unknown);
        var trips = Rows([("order_no", "T-1"), ("start_date", new DateOnly(2026, 11, 3)), ("end_date", "2026-11-05")]);
        Assert.True(AnswerEvidence.Check("T-1 출장은 2026-11-03 부터 2026년 11월 5일까지(11월 3일 출발)입니다.", new { rows = trips }, Ko).Ok);

        // Without them, «2026년 11월» is two numbers the evidence does not hold.
        Assert.Equal(["2026", "11"], AnswerEvidence.Check("2026년 11월 교통비는 50,000원입니다.", new { rows }).Unknown);
    }

    [Fact]
    public void Korean_day_ranges_in_a_month_are_two_dates_and_a_range_without_a_month_takes_the_month_before_it()
    {
        var rows = Rows([("title", "inspection"), ("start_date", new DateOnly(2026, 12, 14)), ("end_date", new DateOnly(2026, 12, 16))]);
        foreach (var ok in new[] { "점검(12월 14일~16일) 1건입니다.", "12월 14~16일 점검", "2026년 12월 14일 - 16일 점검", "12월 14일부터 16일까지 점검" })
            Assert.True(AnswerEvidence.Check(ok, new { rows, count = rows.Count }, Ko).Ok, ok);
        Assert.Equal(["12월 17일"], AnswerEvidence.Check("12월 14일~17일 점검", new { rows }, Ko).Unknown);

        var two = Rows([("title", "A"), ("start_date", new DateOnly(2026, 12, 14)), ("end_date", new DateOnly(2026, 12, 16))],
            [("title", "B"), ("start_date", new DateOnly(2026, 12, 21)), ("end_date", new DateOnly(2026, 12, 23))]);
        Assert.True(AnswerEvidence.Check("2026년 12월 14일~16일과 21일~23일 기간입니다.", new { rows = two }, Ko).Ok);
        Assert.Equal(["12월 24일"], AnswerEvidence.Check("12월 14일~16일과 21일~24일", new { rows = two }, Ko).Unknown);
        Assert.False(AnswerEvidence.Check("21일~23일 투입", new { rows = two }, Ko).Ok);   // no month before it: read as numbers
    }

    [Fact]
    public void Korean_ranks_within_the_listed_rows_pass_and_a_number_before_another_word_is_not_a_rank()
    {
        var rows = Rows([("code", "P-1"), ("profit", 300m)], [("code", "P-2"), ("profit", 200m)]);
        Assert.True(AnswerEvidence.Check("손익 1위는 P-1(300원), 2위는 P-2 입니다. 상위 2개를 보였습니다.", new { rows }, Ko).Ok);
        Assert.Equal(["5"], AnswerEvidence.Check("손익 5위는 P-2 입니다.", new { rows }, Ko).Unknown);
        Assert.Equal(["7"], AnswerEvidence.Check("손익이 낮은 7 위험 과제가 있습니다.", new { rows = Rows([("code", "P-1"), ("profit", 300m)]) }, Ko).Unknown);
    }

    [Fact]
    public void Korean_man_and_eok_amounts_compare_with_the_evidence_rounded_to_the_unit_written()
    {
        object Won(decimal v) => new { rows = new[] { new Dictionary<string, object?> { ["total"] = v } } };
        Assert.True(AnswerEvidence.Check("자재비가 980만원으로 가장 많습니다.", Won(9_800_000m), Ko).Ok);
        Assert.True(AnswerEvidence.Check("약 1,235만원입니다", Won(12_345_678m), Ko).Ok);
        Assert.True(AnswerEvidence.Check("1.2억원입니다", Won(123_456_789m), Ko).Ok);
        Assert.True(AnswerEvidence.Check("2억 3,400만원입니다", Won(234_000_000m), Ko).Ok);
        Assert.Equal(["981만"], AnswerEvidence.Check("981만원입니다", Won(9_800_000m), Ko).Unknown);
        Assert.Equal(["1.3억"], AnswerEvidence.Check("1.3억원입니다", Won(123_456_789m), Ko).Unknown);
    }
}
