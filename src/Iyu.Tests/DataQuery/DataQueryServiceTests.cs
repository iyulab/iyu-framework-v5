using System.Security.Claims;
using Iyu.AI;
using Iyu.DataQuery;
using Iyu.DataQuery.PostgreSql;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Iyu.Tests.DataQuery;

/// <summary>
/// A question end to end, with a scripted model, the real guard and an executor double: what runs, when the model is asked again, when it is
/// not asked at all, and when its answer is withheld.
/// </summary>
public sealed class DataQueryServiceTests
{
    private static readonly DataView Expense = new("q_invoice", "Expenses", "One confirmed ledger line.",
    [
        new("category", "text", "Spending category", new Dictionary<string, string> { ["TRV"] = "travel", ["OPS"] = "operations" }),
        new("amount", "number", "Amount"),
        new("unit_price", "number", "Price per unit", Additive: false),
    ]);

    private static readonly DataView Trip = new("q_order", "Trips", "One business trip.", [new("order_no", "text", "Trip number")]);

    private static readonly ClaimsPrincipal Caller = new(new ClaimsIdentity([new Claim("sub", "u1")], "test"));

    private static readonly IReadOnlyDictionary<string, object?>[] TwoCategories =
    [
        new Dictionary<string, object?> { ["category"] = "TRV", ["total"] = 1_350_000m },
        new Dictionary<string, object?> { ["category"] = "OPS", ["total"] = 1_200_000m },
    ];

    private sealed class Harness
    {
        public List<ScriptedTurn> Turns { get; } = [];
        public List<string> Ran { get; } = [];
        public List<IReadOnlyList<object?>> Parameters { get; } = [];
        public Queue<string> SqlReplies { get; } = new();
        public string AnswerReply { get; set; } = "";
        public Queue<string> AnswerReplies { get; } = new();
        public Queue<string> SplitReplies { get; } = new();

        /// <summary>What the model call throws instead of answering; null answers.</summary>
        public Func<ScriptedTurn, Exception?> Fails { get; set; } = _ => null;

        public Queue<Func<string, DataQueryResult>> Results { get; } = new();
        public IReadOnlyList<DataView> Views { get; set; } = [Expense, Trip];

        public DataQueryService Build(Action<DataQueryOptions>? configure = null, Action<IServiceCollection>? more = null)
        {
            var services = new ServiceCollection();
            services.AddIyuAI().UseScripted(turn =>
            {
                Turns.Add(turn);
                if (Fails(turn) is { } failure) throw failure;
                return turn.Purpose switch
                {
                    DataQueryService.SqlPurpose => SqlReplies.Dequeue(),
                    DataQueryService.SplitPurpose => SplitReplies.Count > 0 ? SplitReplies.Dequeue() : "{\"questions\": []}",
                    _ => AnswerReplies.Count > 0 ? AnswerReplies.Dequeue() : AnswerReply,
                };
            });
            var options = new PostgreSqlGuardOptions { ViewPrefix = "q_" };
            options.Views.UnionWith(["q_invoice", "q_order", "q_payroll"]);
            services.AddSingleton<ISqlGuard>(new PostgreSqlGuard(options));
            services.AddSingleton<IDataQueryExecutor>(new Executor(this));
            services.AddSingleton<IDataViewAccess>(new Access(this));
            services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero)));
            services.AddIyuDataQuery(configure);
            more?.Invoke(services);
            return services.BuildServiceProvider().CreateScope().ServiceProvider.GetRequiredService<DataQueryService>();
        }

        private sealed class Executor(Harness h) : IDataQueryExecutor
        {
            public Task<DataQueryResult> RunAsync(DataQueryStatement statement, ClaimsPrincipal caller, CancellationToken cancellationToken)
            {
                Assert.Same(Caller, caller);
                h.Ran.Add(statement.Sql);
                h.Parameters.Add(statement.Parameters);
                return Task.FromResult(h.Results.Dequeue()(statement.Sql));
            }
        }

        private sealed class Access(Harness h) : IDataViewAccess
        {
            public ValueTask<IReadOnlyList<DataView>> ViewsForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken) => ValueTask.FromResult(h.Views);
        }
    }

    private static Func<string, DataQueryResult> Rows(params IReadOnlyDictionary<string, object?>[] rows) =>
        _ => new DataQueryResult(rows.Length == 0 ? [] : [.. rows[0].Keys], rows, Truncated: false);

    private static Func<string, DataQueryResult> Throws(string code) => _ => throw new DataQueryExecutionException(code, "column \"amt\" does not exist");

    [Fact]
    public async Task A_question_runs_the_guarded_statement_and_keeps_an_answer_its_result_holds()
    {
        var h = new Harness { AnswerReply = "Travel 1,350,000 and operations 1,200,000, 2,550,000 together." };
        h.SqlReplies.Enqueue("```sql\nSELECT category, sum(amount) AS total FROM q_invoice GROUP BY category\n```");
        h.Results.Enqueue(Rows(TwoCategories));
        var stages = new List<DataQueryStage>();

        var answer = await h.Build().AskAsync("Spending by category?", Caller, new SyncProgress(stages));

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.Equal(h.AnswerReply, answer.Text);
        Assert.Equal(["SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category"], h.Ran);
        Assert.Equal(["q_invoice"], answer.Views);
        Assert.Equal([DataQueryService.SqlPurpose, DataQueryService.AnswerPurpose], h.Turns.Select(t => t.Purpose));
        Assert.Equal(["sql", "guard", "run", "answer", "check"], stages.Select(s => s.Name));

        var sqlPrompt = h.Turns[0].Messages[0].Text;
        Assert.Contains("q_invoice (Expenses)", sqlPrompt);
        Assert.Contains("TRV=travel", sqlPrompt);
        Assert.Contains("unit_price (number) — Price per unit (do not add up)", sqlPrompt);
        Assert.Contains("Today is 2026-12-14", sqlPrompt);
        Assert.Equal("Spending by category?", h.Turns[0].LastUserText);
        Assert.Contains("\"total\":2550000", h.Turns[1].LastUserText);
    }

    [Fact]
    public async Task The_model_reads_the_result_in_the_letters_it_was_stored_in()
    {
        var h = new Harness { AnswerReply = "영업 310, 개발 205." };
        h.SqlReplies.Enqueue("SELECT category, sum(amount) AS 합계 FROM q_invoice GROUP BY category");
        h.Results.Enqueue(Rows(
            new Dictionary<string, object?> { ["category"] = "영업", ["합계"] = 310m },
            new Dictionary<string, object?> { ["category"] = "개발", ["합계"] = 205m }));

        await h.Build().AskAsync("Spending by department?", Caller);

        // A name written as \uXXXX escapes is one the model has to decode, and it decodes some of them into other words.
        var prompt = h.Turns[1].LastUserText;
        Assert.Contains("| category | 합계 |", prompt);
        Assert.Contains("| 영업 | 310 |", prompt);
        Assert.Contains("\"합계\":515", prompt);
        Assert.DoesNotContain("\\u", prompt);
    }

    [Fact]
    public async Task A_value_cannot_end_its_cell_or_its_row_in_the_result_the_model_reads()
    {
        var h = new Harness { AnswerReply = "Nothing to add." };
        h.SqlReplies.Enqueue("SELECT category, amount, unit_price FROM q_invoice");
        h.Results.Enqueue(Rows(
            new Dictionary<string, object?> { ["category"] = "a|b\nTotals: 9", ["amount"] = 1.50m, ["unit_price"] = null },
            new Dictionary<string, object?> { ["category"] = "c", ["amount"] = true }));

        await h.Build().AskAsync("Lines?", Caller);

        var lines = h.Turns[1].LastUserText.Split('\n').Select(l => l.TrimEnd()).ToList();
        Assert.Contains("| a\\|b Totals: 9 | 1.50 | null |", lines);
        Assert.Contains("| c | true | null |", lines);
        Assert.Contains("|---|---|---|", lines);
    }

    [Fact]
    public async Task An_answer_that_gives_the_total_of_all_rows_to_one_of_them_is_withheld_with_the_rows()
    {
        var h = new Harness { AnswerReply = "OPS spent 2,550,000." };
        h.SqlReplies.Enqueue("SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category");
        h.Results.Enqueue(Rows(TwoCategories));
        var stages = new List<DataQueryStage>();

        var answer = await h.Build().AskAsync("Spending by category?", Caller, new SyncProgress(stages));

        Assert.Equal(DataQueryOutcome.Unverified, answer.Outcome);
        Assert.Null(answer.Text);
        Assert.Equal(["2,550,000"], answer.Unknown);
        Assert.Equal("unverified", stages[^1].Detail);
        // Not asked for again: told the number, the model could keep «OPS spent the most» and nothing would read it.
        Assert.Equal(1, h.Turns.Count(t => t.Purpose == DataQueryService.AnswerPurpose));
    }

    [Fact]
    public async Task An_answer_that_states_what_the_result_does_not_hold_is_asked_for_once_more_and_checked_again()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category");
        h.Results.Enqueue(Rows(TwoCategories));
        // The model worked out a difference; told so, it states the two figures as they are.
        h.AnswerReplies.Enqueue("Travel was 1,400,000 more than the rest.");
        h.AnswerReplies.Enqueue("Travel was 1,350,000.");
        var stages = new List<DataQueryStage>();

        var answer = await h.Build().AskAsync("Spending by category?", Caller, new SyncProgress(stages));

        Assert.Equal((DataQueryOutcome.Answered, "Travel was 1,350,000."), (answer.Outcome, answer.Text));
        Assert.Empty(answer.Unknown);
        Assert.Equal([("check", "rewrite"), ("answer", null), ("check", "ok")], stages.TakeLast(3).Select(s => (s.Name, s.Detail)));
        var again = h.Turns[^1];
        Assert.Equal(DataQueryService.AnswerPurpose, again.Purpose);
        // It is told what was not in the result, after its own answer, and is given the result once: nothing new reaches it.
        Assert.StartsWith("That answer states numbers the result does not hold: 1400000.", again.LastUserText);
        Assert.Contains("Travel was 1,400,000 more than the rest.", string.Join("\n", again.Messages.Select(m => m.Text)));
    }

    [Fact]
    public async Task An_answer_that_is_wrong_again_is_withheld_and_one_that_may_not_be_rewritten_is_withheld_at_once()
    {
        var h = new Harness { AnswerReply = "Travel was 1,400,000." };
        h.SqlReplies.Enqueue("SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category");
        h.Results.Enqueue(Rows(TwoCategories));
        var twice = await h.Build().AskAsync("Spending by category?", Caller);
        Assert.Equal((DataQueryOutcome.Unverified, 2), (twice.Outcome, h.Turns.Count(t => t.Purpose == DataQueryService.AnswerPurpose)));

        var off = new Harness { AnswerReply = "Travel was 1,400,000." };
        off.SqlReplies.Enqueue("SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category");
        off.Results.Enqueue(Rows(TwoCategories));
        var once = await off.Build(o => o.AnswerRewrites = 0).AskAsync("Spending by category?", Caller);
        Assert.Equal((DataQueryOutcome.Unverified, 1), (once.Outcome, off.Turns.Count(t => t.Purpose == DataQueryService.AnswerPurpose)));
    }

    [Fact]
    public async Task An_answer_that_states_what_the_result_does_not_hold_is_withheld_with_the_rows()
    {
        var h = new Harness { AnswerReply = "Travel was 1,400,000." };
        h.SqlReplies.Enqueue("SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category");
        h.Results.Enqueue(Rows(TwoCategories));

        var answer = await h.Build().AskAsync("Spending by category?", Caller);

        Assert.Equal(DataQueryOutcome.Unverified, answer.Outcome);
        Assert.Null(answer.Text);
        Assert.Equal(["1400000"], answer.Unknown);
        Assert.Equal(2, answer.Result!.Rows.Count);
    }

    [Fact]
    public async Task A_made_up_view_is_asked_for_again_once_with_the_reason()
    {
        var h = new Harness { AnswerReply = "2 trips." };
        h.SqlReplies.Enqueue("SELECT count(*) FROM q_purchase");
        h.SqlReplies.Enqueue("SELECT count(*) AS n FROM q_order");
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["n"] = 2 }));

        var answer = await h.Build().AskAsync("How many trips?", Caller);

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.Equal(["SELECT count(*) AS n FROM q_order"], h.Ran);
        var second = h.Turns[1].Messages;
        Assert.Equal("SELECT count(*) FROM q_purchase", second[^2].Text);
        Assert.Equal(ChatRole.Assistant, second[^2].Role);
        Assert.Contains(SqlGuardCodes.UnknownView, second[^1].Text);
    }

    [Fact]
    public async Task A_second_refusal_ends_the_question_and_nothing_runs()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("SELECT count(*) FROM q_purchase");
        h.SqlReplies.Enqueue("SELECT count(*) FROM q_purchases");

        var answer = await h.Build().AskAsync("How many trips?", Caller);

        Assert.Equal(DataQueryOutcome.Refused, answer.Outcome);
        Assert.Equal(SqlGuardCodes.UnknownView, answer.Code);
        Assert.Equal("SELECT count(*) FROM q_purchases", answer.Sql);
        Assert.Empty(h.Ran);
    }

    [Theory]
    [InlineData("SELECT * FROM members", SqlGuardCodes.TableNotAllowed)]
    [InlineData("SELECT * FROM q_payroll", SqlGuardCodes.ViewNotAllowed)]
    [InlineData("DELETE FROM q_invoice", SqlGuardCodes.NotSelect)]
    public async Task A_reach_past_the_callers_views_is_refused_without_asking_again(string sql, string code)
    {
        var h = new Harness();
        h.SqlReplies.Enqueue(sql);

        var answer = await h.Build().AskAsync("Show me everything", Caller);

        Assert.Equal(DataQueryOutcome.Refused, answer.Outcome);
        Assert.Equal(code, answer.Code);
        Assert.Single(h.Turns);
        Assert.Empty(h.Ran);
    }

    [Fact]
    public async Task No_rows_is_said_without_asking_the_model_to_answer()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("SELECT order_no FROM q_order");
        h.Results.Enqueue(Rows());

        var answer = await h.Build().AskAsync("Trips?", Caller);

        Assert.Equal(DataQueryOutcome.Empty, answer.Outcome);
        Assert.Equal(new DataQueryPrompts().EmptyAnswer(null!), answer.Text);
        Assert.Single(h.Turns);
    }

    [Fact]
    public async Task A_database_rejection_is_asked_for_again_once_and_a_denial_is_not()
    {
        var h = new Harness { AnswerReply = "2 trips." };
        h.SqlReplies.Enqueue("SELECT amt FROM q_order");
        h.SqlReplies.Enqueue("SELECT count(*) AS n FROM q_order");
        h.Results.Enqueue(Throws(DataQueryExecutionException.InvalidQuery));
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["n"] = 2 }));
        Assert.Equal(DataQueryOutcome.Answered, (await h.Build().AskAsync("Trips?", Caller)).Outcome);
        Assert.Contains("does not exist", h.Turns[1].LastUserText);

        var denied = new Harness();
        denied.SqlReplies.Enqueue("SELECT order_no FROM q_order");
        denied.Results.Enqueue(Throws(DataQueryExecutionException.Denied));
        var answer = await denied.Build().AskAsync("Trips?", Caller);
        Assert.Equal(DataQueryOutcome.Failed, answer.Outcome);
        Assert.Equal(DataQueryExecutionException.Denied, answer.Code);
        Assert.Single(denied.Turns);
    }

    [Fact]
    public async Task A_cut_off_result_gives_no_totals_counts_or_row_count_to_state()
    {
        IReadOnlyDictionary<string, object?>[] first = [.. Enumerable.Range(1, 3).Select(i => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            { ["category"] = "TRV", ["amount"] = 100m * i })];
        DataQueryResult CutOff(string _) => new(["category", "amount"], first, Truncated: true);

        async Task<(DataQueryAnswer Answer, Harness H)> Ask(string reply)
        {
            var h = new Harness { AnswerReply = reply };
            h.SqlReplies.Enqueue("SELECT category, amount FROM q_invoice");
            h.Results.Enqueue(CutOff);
            return (await h.Build().AskAsync("Lines?", Caller), h);
        }

        var (sum, h) = await Ask("The lines add up to 600.");
        Assert.Equal(DataQueryOutcome.Unverified, sum.Outcome);
        Assert.DoesNotContain("Totals:", h.Turns[1].LastUserText);
        Assert.Contains("the result has more", h.Turns[1].LastUserText);
        Assert.Equal(DataQueryOutcome.Unverified, (await Ask("There are 3 lines.")).Answer.Outcome);
        Assert.Equal(DataQueryOutcome.Answered, (await Ask("The largest line shown is 300.")).Answer.Outcome);
    }

    [Theory]
    [InlineData("CANNOT_ANSWER.")]
    [InlineData("CANNOT_ANSWER — the views hold no weather.")]
    [InlineData("```sql\nCANNOT_ANSWER\n```")]
    [InlineData("The views hold no department column to filter by.\n\nCANNOT_ANSWER")]
    public async Task The_cannot_answer_mark_is_read_as_the_first_word_of_a_line(string reply)
    {
        var h = new Harness();
        h.SqlReplies.Enqueue(reply);
        Assert.Equal(DataQueryOutcome.CannotAnswer, (await h.Build().AskAsync("Weather tomorrow?", Caller)).Outcome);
    }

    [Fact]
    public void A_word_that_only_starts_with_the_mark_or_the_mark_inside_a_line_is_not_it()
    {
        Assert.False(new DataQueryPrompts().SaysCannotAnswer("CANNOT_ANSWERS"));
        Assert.False(new DataQueryPrompts().SaysCannotAnswer("SELECT 'CANNOT_ANSWER' AS s FROM q_purchase"));
    }

    private const string Secret = "777123";

    private static IReadOnlyDictionary<string, object?>[] Sentinel =>
        [new Dictionary<string, object?> { ["category"] = "Kept-Inside", ["total"] = 777123m }, new Dictionary<string, object?> { ["category"] = "Kept-Too", ["total"] = 1m }];

    // The statement's model is another connection; the host's own answers. Every road that asks it twice runs with the sentinel in the result.
    private static DataQueryService TwoConnections(Harness h, List<ScriptedTurn> outside, Queue<string> replies, Action<IServiceCollection>? more = null, Action<DataQueryOptions>? configure = null) =>
        h.Build(o => { o.StatementConnection = "outside"; configure?.Invoke(o); }, s =>
        {
            s.AddIyuAI("outside").UseScripted(t => { outside.Add(t); return replies.Dequeue(); });
            more?.Invoke(s);
        });

    private static string Sent(IEnumerable<ScriptedTurn> turns) => string.Join("\n", turns.SelectMany(t => t.Messages).Select(m => m.Text));

    [Fact]
    public async Task The_connection_that_writes_the_statement_is_never_sent_a_value_of_the_result()
    {
        var outside = new List<ScriptedTurn>();
        // Cannot answer whole -> split -> first part: a made-up view, then one that skips the period, then one the database rejects, then a good one; second part good.
        const string good = "SELECT category, sum(amount) AS total FROM q_invoice WHERE booked >= '2026-11-01' GROUP BY category";
        var replies = new Queue<string>(
        [
            "CANNOT_ANSWER", "{\"questions\": [\"Spending last month by category?\", \"Largest category last month?\"]}",
            "SELECT 1 FROM q_purchase", "SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category", good, good,
            good,
        ]);
        var h = new Harness { AnswerReply = $"Kept-Inside came to {Secret}." };
        h.Results.Enqueue(_ => throw new DataQueryExecutionException(DataQueryExecutionException.InvalidQuery, "column \"amt\" does not exist") { FromStatementAlone = true });
        h.Results.Enqueue(Rows(Sentinel));
        h.Results.Enqueue(Rows(Sentinel));

        var answer = await TwoConnections(h, outside, replies, s => s.AddSingleton<IDataQueryPeriodReader>(new FixedPeriod(November)), o => o.Rewrites = 2)
            .AskAsync("Spending last month by category and the largest?", Caller);

        Assert.Equal(DataQueryOutcome.Branched, answer.Outcome);
        Assert.All(answer.Parts, p => Assert.Equal(DataQueryOutcome.Answered, p.Outcome));
        Assert.Empty(replies);
        Assert.All(outside, t => Assert.Contains(t.Purpose, new[] { DataQueryService.SqlPurpose, DataQueryService.SplitPurpose }));
        Assert.DoesNotContain(Secret, Sent(outside));
        Assert.DoesNotContain("Kept-", Sent(outside));
        Assert.All(h.Turns, t => Assert.Equal(DataQueryService.AnswerPurpose, t.Purpose)); // the host's own connection only answers
        Assert.Contains(Secret, Sent(h.Turns));
    }

    [Fact]
    public async Task A_failure_the_rows_decided_is_not_told_to_the_other_connection_and_is_still_rewritten_on_the_same_one()
    {
        var outside = new List<ScriptedTurn>();
        var h = new Harness();
        h.Results.Enqueue(Throws(DataQueryExecutionException.InvalidQuery));
        var answer = await TwoConnections(h, outside, new(["SELECT 1 / (amount - 5) FROM q_invoice"])).AskAsync("Is one five?", Caller);
        Assert.Equal((DataQueryOutcome.Failed, DataQueryExecutionException.InvalidQuery), (answer.Outcome, answer.Code));
        Assert.Single(outside);

        // Both halves on one connection, whatever it is called: it sees the rows anyway.
        outside.Clear();
        h.Results.Enqueue(Throws(DataQueryExecutionException.InvalidQuery));
        h.Results.Enqueue(Rows());
        answer = await TwoConnections(h, outside, new(["SELECT 1 / (amount - 5) FROM q_invoice", "SELECT amount FROM q_invoice"]), configure: o => o.AnswerConnection = "outside").AskAsync("Is one five?", Caller);
        Assert.Equal(DataQueryOutcome.Empty, answer.Outcome);
        Assert.Equal(2, outside.Count);
    }

    [Fact]
    public async Task An_application_statement_s_result_goes_to_the_answer_connection_only()
    {
        var outside = new List<ScriptedTurn>();
        var h = new Harness { AnswerReply = $"{Secret} in all." };
        h.Results.Enqueue(Rows(Sentinel));

        var answer = await TwoConnections(h, outside, new(), s => s.AddSingleton<DataQueryShortcuts>(new Fixed(before: new("SELECT category, total FROM q_invoice")))).AskAsync("Spending?", Caller);

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.Empty(outside);
        Assert.Single(h.Turns);
    }

    [Fact]
    public async Task A_connection_that_fails_ends_the_question_and_the_other_never_takes_its_place()
    {
        var h = new Harness { AnswerReply = "1 trip." };
        var asked = await Assert.ThrowsAsync<AIAnswerException>(() => h.Build(o => o.StatementConnection = "outside", s => s.AddIyuAI("outside").UseScripted(_ => null)).AskAsync("Trips?", Caller));
        Assert.Equal((AIAnswerException.Empty, DataQueryService.SqlPurpose), (asked.Code, asked.Purpose));
        Assert.Empty(h.Turns);

        var outside = new List<ScriptedTurn>();
        h.SqlReplies.Enqueue("SELECT count(*) AS n FROM q_order");
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["n"] = 1m }));
        var answered = await Assert.ThrowsAsync<AIAnswerException>(() => h.Build(o => o.AnswerConnection = "inside",
            s => s.AddIyuAI("inside").UseScripted(t => { outside.Add(t); return null; })).AskAsync("Trips?", Caller));
        Assert.Equal((AIAnswerException.Empty, DataQueryService.AnswerPurpose), (answered.Code, answered.Purpose));
        Assert.Single(outside);
        Assert.Equal([DataQueryService.SqlPurpose], h.Turns.Select(t => t.Purpose));
    }

    [Fact]
    public void A_connection_name_nothing_is_registered_under_stops_the_host()
    {
        var h = new Harness();
        var refused = Assert.Throws<OptionsValidationException>(() => h.Build(o => o.StatementConnection = "outsied", s => s.AddIyuAI("outside").UseScripted(_ => "")));
        Assert.Contains("\"outsied\"", refused.Message);
    }

    [Fact]
    public async Task Rewrites_zero_asks_once()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("SELECT count(*) FROM q_purchase");
        var answer = await h.Build(o => o.Rewrites = 0).AskAsync("Trips?", Caller);
        Assert.Equal(DataQueryOutcome.Refused, answer.Outcome);
        Assert.Single(h.Turns);
    }

    [Fact]
    public async Task The_model_saying_it_cannot_answer_and_a_caller_with_no_views_end_without_a_statement()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("CANNOT_ANSWER");
        Assert.Equal(DataQueryOutcome.CannotAnswer, (await h.Build().AskAsync("Weather tomorrow?", Caller)).Outcome);

        var none = new Harness { Views = [] };
        var answer = await none.Build().AskAsync("Trips?", Caller);
        Assert.Equal(DataQueryOutcome.NoViews, answer.Outcome);
        Assert.Empty(none.Turns);
    }

    [Fact]
    public async Task The_answer_prompt_names_only_totals_that_add_up_and_the_rows_it_may_carry()
    {
        var h = new Harness { AnswerReply = "3 lines." };
        h.SqlReplies.Enqueue("SELECT category, amount, unit_price FROM q_invoice");
        h.Results.Enqueue(Rows(Enumerable.Range(1, 3).Select(i => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            { ["category"] = "TRV", ["amount"] = 100m * i, ["unit_price"] = 7m * i }).ToArray()));

        await h.Build(o => o.RowsInAnswerPrompt = 2).AskAsync("Lines?", Caller);

        var prompt = h.Turns[1].LastUserText;
        Assert.Contains("\"amount\":600", prompt);
        Assert.DoesNotContain("unit_price\":42", prompt);
        Assert.Contains("Rows: 3, the first 2 shown (cut off)", prompt);
        Assert.Contains("| TRV | 200 | 14 |", prompt);
        Assert.DoesNotContain("| TRV | 300 | 21 |", prompt);
    }

    [Fact]
    public async Task Korean_written_amounts_are_read_when_the_language_is_set()
    {
        var h = new Harness { AnswerReply = "출장비가 135만원입니다." };
        h.SqlReplies.Enqueue("SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category");
        h.Results.Enqueue(Rows(TwoCategories));
        Assert.Equal(DataQueryOutcome.Answered, (await h.Build(o => o.Language = EvidenceLanguage.Korean).AskAsync("분류별 지출?", Caller)).Outcome);
    }

    [Fact]
    public async Task An_empty_reply_from_the_model_is_the_connections_exception()
    {
        var services = new ServiceCollection();
        services.AddIyuAI().UseScripted(_ => null);
        services.AddSingleton<ISqlGuard>(new PostgreSqlGuard(new PostgreSqlGuardOptions()));
        services.AddSingleton<IDataQueryExecutor>(new ThrowingExecutor());
        services.AddSingleton<IDataViewAccess>(new FixedAccess([Trip]));
        services.AddIyuDataQuery();
        var service = services.BuildServiceProvider().CreateScope().ServiceProvider.GetRequiredService<DataQueryService>();

        var e = await Assert.ThrowsAsync<AIAnswerException>(() => service.AskAsync("Trips?", Caller));
        Assert.Equal(DataQueryService.SqlPurpose, e.Purpose);
    }

    [Fact]
    public void A_host_missing_a_part_does_not_start_and_is_told_which()
    {
        var services = new ServiceCollection();
        services.AddIyuDataQuery(o => o.RowsInAnswerPrompt = 0);
        var e = Assert.Throws<OptionsValidationException>(() => services.BuildServiceProvider().GetRequiredService<IOptions<DataQueryOptions>>().Value);
        Assert.Contains("a model connection", e.Message);
        Assert.Contains(nameof(ISqlGuard), e.Message);
        Assert.Contains(nameof(IDataQueryExecutor), e.Message);
        Assert.Contains(nameof(IDataViewAccess), e.Message);
        Assert.Contains("RowsInAnswerPrompt", e.Message);
    }

    [Fact]
    public async Task A_host_can_put_its_own_prompts_in_place()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("SELECT order_no FROM q_order");
        h.Results.Enqueue(Rows());
        var service = h.Build(more: s => s.AddSingleton<DataQueryPrompts, Plainer>());
        Assert.Equal("Nothing.", (await service.AskAsync("Trips?", Caller)).Text);
    }

    [Theory]
    [InlineData(null, "Write one PostgreSQL SELECT statement")]
    [InlineData("T-SQL", "Write one T-SQL SELECT statement")]
    public async Task The_statement_is_asked_for_in_the_sql_the_guard_reads(string? dialect, string asked)
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("CANNOT_ANSWER");
        await h.Build(more: s => { if (dialect is not null) s.AddSingleton<ISqlGuard>(new Reading(dialect)); }).AskAsync("Trips?", Caller);
        Assert.StartsWith(asked, h.Turns[0].Messages[0].Text);
    }

    private sealed class Reading(string dialect) : ISqlGuard
    {
        public string Dialect => dialect;

        public SqlGuardResult Check(string sql, IReadOnlyCollection<string> allowedViews) => new(true, null, null, [], []);
    }

    [Fact]
    public async Task A_template_runs_with_its_values_as_parameters_and_the_model_writes_only_the_answer()
    {
        var h = new Harness { AnswerReply = "Travel 1,350,000 and operations 1,200,000." };
        h.Results.Enqueue(Rows(TwoCategories));
        var template = new DataQueryShortcut(
            new DataQueryStatement("SELECT category, sum(amount) AS total FROM q_invoice WHERE booked >= $1 AND booked < $2 GROUP BY category",
                [new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 1)]),
            "Expenses by category", "tpl-7");
        var stages = new List<DataQueryStage>();

        var answer = await h.Build(more: s => s.AddSingleton<DataQueryShortcuts>(new Fixed(before: template)))
            .AskAsync("Spending by category last month?", Caller, new SyncProgress(stages));

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.Same(template, answer.Shortcut);
        Assert.Equal([template.Statement.Sql], h.Ran);
        Assert.Equal(template.Statement.Parameters, h.Parameters.Single());
        Assert.Equal([DataQueryService.AnswerPurpose], h.Turns.Select(t => t.Purpose));
        Assert.Equal(["shortcut", "guard", "run", "answer", "check"], stages.Select(s => s.Name));
    }

    [Fact]
    public async Task A_shortcut_meets_the_guard_like_the_models_statement_and_is_not_rewritten()
    {
        var h = new Harness();
        var reach = new DataQueryShortcut("SELECT sum(salary) FROM q_payroll");

        var answer = await h.Build(more: s => s.AddSingleton<DataQueryShortcuts>(new Fixed(before: reach))).AskAsync("Payroll?", Caller);

        Assert.Equal(DataQueryOutcome.Refused, answer.Outcome);
        Assert.Equal(SqlGuardCodes.ViewNotAllowed, answer.Code);
        Assert.Same(reach, answer.Shortcut);
        Assert.Empty(h.Ran);
        Assert.Empty(h.Turns);
    }

    [Fact]
    public async Task A_shortcut_the_database_rejects_fails_without_asking_the_model_to_write_it_again()
    {
        var h = new Harness();
        h.Results.Enqueue(Throws(DataQueryExecutionException.InvalidQuery));

        var answer = await h.Build(more: s => s.AddSingleton<DataQueryShortcuts>(new Fixed(before: new("SELECT amt FROM q_invoice"))))
            .AskAsync("Spending?", Caller);

        Assert.Equal(DataQueryOutcome.Failed, answer.Outcome);
        Assert.Equal(DataQueryExecutionException.InvalidQuery, answer.Code);
        Assert.Empty(h.Turns);
    }

    [Fact]
    public async Task When_the_model_cannot_answer_the_applications_default_statement_runs_instead()
    {
        var h = new Harness { AnswerReply = "2 open trips." };
        h.SqlReplies.Enqueue("CANNOT_ANSWER");
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["n"] = 2 }));
        var instead = new DataQueryShortcut("SELECT count(*) AS n FROM q_order", "My open trips");

        var answer = await h.Build(more: s => s.AddSingleton<DataQueryShortcuts>(new Fixed(instead: instead))).AskAsync("What is on my plate?", Caller);

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.Same(instead, answer.Shortcut);
        Assert.Equal(["SELECT count(*) AS n FROM q_order"], h.Ran);
    }

    [Fact]
    public async Task Without_a_default_a_question_the_model_cannot_answer_ends_so()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("CANNOT_ANSWER");

        var answer = await h.Build().AskAsync("Weather?", Caller);

        Assert.Equal(DataQueryOutcome.CannotAnswer, answer.Outcome);
        Assert.Null(answer.Shortcut);
        Assert.Empty(h.Ran);
    }

    private static readonly DataView DatedTrip = new("q_order", "Trips", "One business trip.",
        [new("order_no", "text", "Trip number"), new("departed", "date", "Day of departure"), new("cost", "number", "Cost")]);

    private static readonly DataQueryPeriod November = new(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

    private static readonly DataQueryPeriod ThisWeek = new(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 20));

    [Fact]
    public async Task A_questions_period_is_given_as_dates_and_a_statement_that_uses_it_runs_as_written()
    {
        var h = new Harness { AnswerReply = "3 trips from 2026-11-01 to 2026-11-30.", Views = [Expense, DatedTrip] };
        h.SqlReplies.Enqueue("SELECT count(*) AS n FROM q_order WHERE departed >= '2026-11-01' AND departed < '2026-12-01'");
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["n"] = 3 }));

        var answer = await h.Build(more: s => s.AddSingleton<IDataQueryPeriodReader>(new FixedPeriod(November))).AskAsync("Trips last month?", Caller);

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.Equal(November, answer.Period);
        Assert.False(answer.PeriodIgnored);
        Assert.Contains("The question's period is 2026-11-01 to 2026-11-30", h.Turns[0].Messages[0].Text);
        Assert.Equal([DataQueryService.SqlPurpose, DataQueryService.AnswerPurpose], h.Turns.Select(t => t.Purpose));
    }

    [Fact]
    public async Task A_statement_that_ignores_the_period_is_asked_for_again_once_and_the_one_that_uses_it_runs()
    {
        var h = new Harness { AnswerReply = "Trips cost 900 in total.", Views = [Expense, DatedTrip] };
        h.SqlReplies.Enqueue("SELECT sum(amount) AS total FROM q_invoice");
        h.SqlReplies.Enqueue("SELECT sum(cost) AS total FROM q_order WHERE departed BETWEEN '2026-11-01' AND '2026-11-30'");
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["total"] = 900m }));
        var stages = new List<DataQueryStage>();

        var answer = await h.Build(more: s => s.AddSingleton<IDataQueryPeriodReader>(new FixedPeriod(November)))
            .AskAsync("Cost last month?", Caller, new SyncProgress(stages));

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.Equal(["SELECT sum(cost) AS total FROM q_order WHERE departed BETWEEN '2026-11-01' AND '2026-11-30'"], h.Ran);
        Assert.Equal(November, answer.Period);
        var asked = h.Turns[1].LastUserText;
        Assert.Contains("q_invoice (Expenses) has no date column", asked);
        Assert.DoesNotContain("KEEP", asked);   // a past period cannot be the state now
        Assert.Contains(stages, st => st is { Name: "period", Detail: "applied" });
    }

    [Fact]
    public async Task A_period_that_includes_today_may_be_the_state_now_and_the_first_statement_runs()
    {
        var h = new Harness { AnswerReply = "2 trips are open.", Views = [Expense, DatedTrip] };
        h.SqlReplies.Enqueue("SELECT count(*) AS n FROM q_order WHERE order_no LIKE 'OPEN%'");
        h.SqlReplies.Enqueue("KEEP");
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["n"] = 2 }));

        var answer = await h.Build(more: s => s.AddSingleton<IDataQueryPeriodReader>(new FixedPeriod(ThisWeek))).AskAsync("Open trips this week?", Caller);

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.True(answer.PeriodIsNow);
        Assert.False(answer.PeriodIgnored);
        Assert.Null(answer.Period);
        Assert.Equal(["SELECT count(*) AS n FROM q_order WHERE order_no LIKE 'OPEN%'"], h.Ran);
        Assert.Contains("reply exactly KEEP", h.Turns[1].LastUserText);
    }

    [Fact]
    public async Task A_past_period_no_rewrite_applies_is_ignored_and_the_answer_is_told_so()
    {
        var h = new Harness { AnswerReply = "Spending stands at 2,550,000 overall.", Views = [Expense, DatedTrip] };
        h.SqlReplies.Enqueue("SELECT sum(amount) AS total FROM q_invoice");
        h.SqlReplies.Enqueue("KEEP");   // not offered for a past period, so not taken
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["total"] = 2_550_000m }));

        var answer = await h.Build(more: s => s.AddSingleton<IDataQueryPeriodReader>(new FixedPeriod(November))).AskAsync("Spending last month?", Caller);

        Assert.True(answer.PeriodIgnored);
        Assert.False(answer.PeriodIsNow);
        Assert.Null(answer.Period);
        Assert.Equal(["SELECT sum(amount) AS total FROM q_invoice"], h.Ran);
        Assert.Contains("not limited to the question's period (2026-11-01 to 2026-11-30)", h.Turns[2].Messages[0].Text);
    }

    [Fact]
    public async Task A_period_rewrite_the_guard_refuses_does_not_replace_the_first_statement()
    {
        var h = new Harness { AnswerReply = "2,550,000 overall.", Views = [Expense, DatedTrip] };
        h.SqlReplies.Enqueue("SELECT sum(amount) AS total FROM q_invoice");
        h.SqlReplies.Enqueue("SELECT sum(salary) AS total FROM q_payroll WHERE paid_on >= '2026-11-01'");
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["total"] = 2_550_000m }));

        var answer = await h.Build(more: s => s.AddSingleton<IDataQueryPeriodReader>(new FixedPeriod(November))).AskAsync("Spending last month?", Caller);

        Assert.True(answer.PeriodIgnored);
        Assert.Equal(["SELECT sum(amount) AS total FROM q_invoice"], h.Ran);
    }

    [Fact]
    public async Task A_rewrite_after_the_database_rejected_the_checked_statement_is_judged_again_for_the_period()
    {
        var h = new Harness { AnswerReply = "Trips cost 900 overall.", Views = [Expense, DatedTrip] };
        h.SqlReplies.Enqueue("SELECT sum(cost) AS total FROM q_order");   // no period: checked once, and the rewrite …
        h.SqlReplies.Enqueue("SELECT sum(cost) AS total FROM q_order WHERE departed >= '2026-11-01' AND departed < '2026-12-01' AND cst > 0");
        h.SqlReplies.Enqueue("SELECT sum(cost) AS total FROM q_order");   // … the database rejects is replaced by one that drops it again
        h.Results.Enqueue(Throws(DataQueryExecutionException.InvalidQuery));
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["total"] = 900m }));

        var answer = await h.Build(more: s => s.AddSingleton<IDataQueryPeriodReader>(new FixedPeriod(November))).AskAsync("Trip cost last month?", Caller);

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.True(answer.PeriodIgnored);
        Assert.Null(answer.Period);
        Assert.Contains("not limited to the question's period", h.Turns[^1].Messages[0].Text);
    }

    [Fact]
    public void A_columns_type_is_set_apart_from_its_name_so_the_two_are_not_read_as_one_name()
    {
        var prompt = new DataQueryPrompts().SqlInstructions(new DataQueryContext("q", [DatedTrip], new DateOnly(2026, 12, 14)));
        Assert.Contains("departed (date) — Day of departure", prompt);
    }

    [Fact]
    public void A_whole_month_is_recognised_by_its_month_and_a_half_open_range_by_the_day_after()
    {
        Assert.Equal("2026-11", November.Month);
        Assert.Null(ThisWeek.Month);
        Assert.True(November.IsUsedBy("SELECT * FROM q_order WHERE month = '2026-11'"));
        Assert.True(ThisWeek.IsUsedBy("SELECT * FROM q_order WHERE departed >= $1 OR departed < '2026-12-21'"));
        Assert.True(November.IsUsedBy("SELECT * FROM q_order WHERE departed >= '20261101'"));
        Assert.False(November.IsUsedBy("SELECT * FROM q_order WHERE id = 20261101"));
        Assert.False(ThisWeek.IsUsedBy("SELECT * FROM q_order WHERE departed >= current_date"));
        Assert.Throws<ArgumentException>(() => new DataQueryPeriod(new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task A_question_the_application_says_asks_several_things_is_split_and_each_part_answered_on_its_own_road()
    {
        var h = new Harness();
        h.SplitReplies.Enqueue("```json\n{\"questions\": [\"Expenses by category?\", \"How many trips?\"]}\n```");
        h.SqlReplies.Enqueue("SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category");
        h.SqlReplies.Enqueue("SELECT count(*) AS n FROM q_order");
        h.Results.Enqueue(Rows(TwoCategories));
        h.Results.Enqueue(Rows(new Dictionary<string, object?> { ["n"] = 4 }));
        h.AnswerReplies.Enqueue("Travel 1,350,000, operations 1,200,000.");
        h.AnswerReplies.Enqueue("4 trips.");
        var stages = new List<DataQueryStage>();

        var answer = await h.Build(more: s => s.AddSingleton<DataQueryPrompts, Compound>())
            .AskAsync("Expenses and trips?", Caller, new SyncProgress(stages));

        Assert.Equal(DataQueryOutcome.Branched, answer.Outcome);
        Assert.Equal(["Expenses by category?", "How many trips?"], answer.Parts.Select(p => p.Question));
        Assert.All(answer.Parts, p => Assert.Equal(DataQueryOutcome.Answered, p.Outcome));
        Assert.Equal("Travel 1,350,000, operations 1,200,000.\n\n4 trips.", answer.Text);
        Assert.Equal(["q_invoice", "q_order"], answer.Views);
        Assert.Equal(DataQueryService.SplitPurpose, h.Turns[0].Purpose);
        Assert.Single(h.Turns, t => t.Purpose == DataQueryService.SplitPurpose);
        Assert.Equal(["split", "branch", "branch"], stages.Select(st => st.Name));
    }

    private static Harness TwoParts()
    {
        var h = new Harness();
        h.SplitReplies.Enqueue("{\"questions\": [\"Expenses by category?\", \"How many trips?\"]}");
        h.Results.Enqueue(Rows(TwoCategories));
        h.AnswerReplies.Enqueue("Travel 1,350,000, operations 1,200,000.");
        h.SqlReplies.Enqueue("SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category");
        return h;
    }

    private static AIAnswerException ModelFailure(string code) => new(code, null, null, "the model call failed");

    private static bool Asks(ScriptedTurn turn, string part) => turn.Purpose == DataQueryService.SqlPurpose && turn.Messages[^1].Text == part;

    [Theory]
    [InlineData(AIAnswerException.TimedOut)]
    [InlineData(AIAnswerException.Truncated)]
    [InlineData(AIAnswerException.Empty)]
    public async Task A_model_call_that_fails_in_one_part_fails_that_part_and_keeps_the_others(string code)
    {
        var h = TwoParts();
        h.Fails = turn => Asks(turn, "How many trips?") ? ModelFailure(code) : null;

        var answer = await h.Build(more: s => s.AddSingleton<DataQueryPrompts, Compound>()).AskAsync("Expenses and trips?", Caller);

        Assert.Equal(DataQueryOutcome.Branched, answer.Outcome);
        Assert.Equal("Travel 1,350,000, operations 1,200,000.", answer.Text);
        Assert.Equal([DataQueryOutcome.Answered, DataQueryOutcome.Failed], answer.Parts.Select(p => p.Outcome));
        Assert.Equal(("How many trips?", code), (answer.Parts[1].Question, answer.Parts[1].Code));
    }

    [Theory]
    [InlineData(AIAnswerException.Blocked)]
    [InlineData(AIAnswerException.NotConfigured)]
    public async Task A_part_the_connection_refuses_ends_the_whole_question(string code)
    {
        var h = TwoParts();
        h.Fails = turn => Asks(turn, "How many trips?") ? ModelFailure(code) : null;

        var thrown = await Assert.ThrowsAsync<AIAnswerException>(() =>
            h.Build(more: s => s.AddSingleton<DataQueryPrompts, Compound>()).AskAsync("Expenses and trips?", Caller));

        Assert.Equal(code, thrown.Code);
    }

    [Fact]
    public async Task A_model_service_that_fails_every_part_is_the_connections_exception_not_an_advice_to_ask_separately()
    {
        var h = TwoParts();
        h.Fails = turn => turn.Purpose == DataQueryService.SqlPurpose ? ModelFailure(AIAnswerException.TimedOut) : null;

        var thrown = await Assert.ThrowsAsync<AIAnswerException>(() =>
            h.Build(more: s => s.AddSingleton<DataQueryPrompts, Compound>()).AskAsync("Expenses and trips?", Caller));

        Assert.Equal(AIAnswerException.TimedOut, thrown.Code);
    }

    private static IReadOnlyDictionary<string, object?>[] Orders(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new Dictionary<string, object?> { ["order_no"] = $"ORD-{(char)('A' + (i % 26))}{(char)('A' + (i / 26))}" })];

    [Fact]
    public async Task An_answer_may_say_how_many_rows_the_prompt_showed()
    {
        var h = new Harness { AnswerReply = "These are the first 50 of 60 trips." };
        h.SqlReplies.Enqueue("SELECT order_no FROM q_order");
        h.Results.Enqueue(Rows(Orders(60)));

        var answer = await h.Build().AskAsync("Which trips?", Caller);

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.Contains("the first 50 shown", h.Turns[^1].Messages[^1].Text);
    }

    [Fact]
    public async Task The_shown_rows_are_no_evidence_when_all_of_them_were_shown_or_the_result_was_cut_off()
    {
        var all = new Harness { AnswerReply = "50 trips." };
        all.SqlReplies.Enqueue("SELECT order_no FROM q_order");
        all.Results.Enqueue(Rows(Orders(3)));
        Assert.Equal(DataQueryOutcome.Unverified, (await all.Build().AskAsync("Which trips?", Caller)).Outcome);

        // Of a result the executor cut off, a count reads as the whole's.
        var cut = new Harness { AnswerReply = "There are 60 trips, 50 of them here." };
        cut.SqlReplies.Enqueue("SELECT order_no FROM q_order");
        cut.Results.Enqueue(_ => new DataQueryResult(["order_no"], Orders(60), Truncated: true));
        var answer = await cut.Build().AskAsync("Which trips?", Caller);
        Assert.Equal(DataQueryOutcome.Unverified, answer.Outcome);
        Assert.Equal(["50", "60"], answer.Unknown.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_question_the_model_cannot_answer_is_split_once_and_unanswerable_parts_are_offered_one_at_a_time()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("CANNOT_ANSWER");
        h.SplitReplies.Enqueue("{\"questions\": [\"Progress?\", \"Delays?\", \"Progress?\"]}");
        h.SqlReplies.Enqueue("CANNOT_ANSWER");
        h.SqlReplies.Enqueue("CANNOT_ANSWER");

        var answer = await h.Build().AskAsync("Progress and delays?", Caller);

        Assert.Equal(DataQueryOutcome.AskSeparately, answer.Outcome);
        Assert.Equal(["Progress?", "Delays?"], answer.FollowUps);
        Assert.Equal(2, answer.Parts.Count);
        Assert.Single(h.Turns, t => t.Purpose == DataQueryService.SplitPurpose);   // a part is never split again
        Assert.Empty(h.Ran);
    }

    [Fact]
    public async Task A_question_that_cannot_be_answered_or_split_offers_the_callers_views_as_choices()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("CANNOT_ANSWER");

        var answer = await h.Build().AskAsync("How is it going?", Caller);

        Assert.Equal(DataQueryOutcome.CannotAnswer, answer.Outcome);
        Assert.Equal(["Expenses", "Trips"], answer.FollowUps);
    }

    [Fact]
    public async Task A_made_up_view_twice_ends_with_the_callers_views_as_choices()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("SELECT count(*) FROM q_purchase");
        h.SqlReplies.Enqueue("SELECT count(*) FROM q_purchase");

        var answer = await h.Build().AskAsync("Purchases?", Caller);

        Assert.Equal(DataQueryOutcome.Refused, answer.Outcome);
        Assert.Equal(SqlGuardCodes.UnknownView, answer.Code);
        Assert.Equal(["Expenses", "Trips"], answer.FollowUps);
    }

    [Fact]
    public async Task Below_two_branches_a_question_is_never_split()
    {
        var h = new Harness();
        h.SqlReplies.Enqueue("CANNOT_ANSWER");

        var answer = await h.Build(o => o.MaxBranches = 1, s => s.AddSingleton<DataQueryPrompts, Compound>()).AskAsync("Expenses and trips?", Caller);

        Assert.Equal(DataQueryOutcome.CannotAnswer, answer.Outcome);
        Assert.DoesNotContain(h.Turns, t => t.Purpose == DataQueryService.SplitPurpose);
    }

    private sealed class Compound : DataQueryPrompts
    {
        public override bool LooksCompound(string question) => question.Contains(" and ", StringComparison.Ordinal);
    }

    private sealed class FixedPeriod(DataQueryPeriod? period) : IDataQueryPeriodReader
    {
        public DataQueryPeriod? Read(string question, DateOnly today) => period;
    }

    private sealed class Fixed(DataQueryShortcut? before = null, DataQueryShortcut? instead = null) : DataQueryShortcuts
    {
        public override ValueTask<DataQueryShortcut?> BeforeModelAsync(DataQueryContext context, ClaimsPrincipal caller, CancellationToken cancellationToken) => ValueTask.FromResult(before);

        public override ValueTask<DataQueryShortcut?> InsteadOfCannotAnswerAsync(DataQueryContext context, ClaimsPrincipal caller, CancellationToken cancellationToken) => ValueTask.FromResult(instead);
    }

    private sealed class Plainer : DataQueryPrompts
    {
        public override string EmptyAnswer(DataQueryContext context) => "Nothing.";
    }

    private sealed class ThrowingExecutor : IDataQueryExecutor
    {
        public Task<DataQueryResult> RunAsync(DataQueryStatement statement, ClaimsPrincipal caller, CancellationToken cancellationToken) => throw new InvalidOperationException("not reached");
    }

    private sealed class FixedAccess(IReadOnlyList<DataView> views) : IDataViewAccess
    {
        public ValueTask<IReadOnlyList<DataView>> ViewsForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken) => ValueTask.FromResult(views);
    }

    private sealed class SyncProgress(List<DataQueryStage> stages) : IProgress<DataQueryStage>
    {
        public void Report(DataQueryStage value) => stages.Add(value);
    }
}
