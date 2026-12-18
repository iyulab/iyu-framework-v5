using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Iyu.AI;
using Iyu.AI.Conversations;
using Iyu.AI.Conversations.DataQuery;
using Iyu.DataQuery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Iyu.Tests.AI;

/// <summary>
/// A conversation answered from the application's data, through the routes and the store, with a scripted model, the real guard and an
/// executor double.
/// </summary>
public sealed class DataQueryConversationTests
{
    private const string Sql = "SELECT category, sum(amount) AS total FROM q_invoice GROUP BY category";

    private readonly List<(string Connection, string Purpose, string Said)> _calls = [];

    private Func<string, string> _followUp = said => said;
    private string _sql = $"```sql\n{Sql}\n```";
    private string _answer = "Travel came to 1350000.";
    private string _split = "{\"questions\": []}";
    private DataQueryResult _result = new(["category", "total"], [new Dictionary<string, object?> { ["category"] = "TRV", ["total"] = 1_350_000m }], Truncated: false);

    private Task<ConversationTestHost> StartAsync(
        Action<DataQueryEngineOptions>? engine = null, Action<DataQueryOptions>? queries = null, Action<IServiceCollection>? more = null, Action<IyuAIConversationsBuilder>? layer = null) =>
        ConversationTestHost.StartAsync(
            services: s =>
            {
                s.AddIyuAI().UseScripted(turn => Reply("", turn));
                s.AddIyuAI("outside").UseScripted(turn => Reply("outside", turn));
                var registry = new PostgreSqlGuardOptions { ViewPrefix = "q_" };
                registry.Views.UnionWith(["q_invoice", "q_payroll"]);
                s.AddSingleton<ISqlGuard>(new PostgreSqlGuard(registry));
                s.AddSingleton<IDataQueryExecutor>(new Executor(this));
                s.AddSingleton<IDataViewAccess>(new Access());
                s.AddIyuDataQuery(o => { o.StatementConnection = "outside"; queries?.Invoke(o); });
                more?.Invoke(s);
            },
            engine: b =>
            {
                b.AddDataQueryEngine(engine);
                layer?.Invoke(b);
            });

    private string Reply(string connection, ScriptedTurn turn)
    {
        lock (_calls) _calls.Add((connection, turn.Purpose ?? "", string.Join("\n", turn.Messages.Select(m => m.Text))));
        return turn.Purpose switch
        {
            FollowUpReader.Purpose => _followUp(turn.Messages[^1].Text) is var said && said.StartsWith("raw:", StringComparison.Ordinal)
                ? said[4..]
                : System.Text.Json.JsonSerializer.Serialize(new { question = said }),
            DataQueryService.SqlPurpose => _sql,
            DataQueryService.SplitPurpose => _split,
            _ => _answer,
        };
    }

    private sealed class Executor(DataQueryConversationTests test) : IDataQueryExecutor
    {
        public Task<DataQueryResult> RunAsync(DataQueryStatement statement, ClaimsPrincipal caller, CancellationToken cancellationToken)
        {
            Assert.Equal("ada", caller.FindFirst("sub")?.Value);
            return Task.FromResult(test._result);
        }
    }

    private sealed class Access : IDataViewAccess
    {
        public ValueTask<IReadOnlyList<DataView>> ViewsForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<DataView>>([new("q_invoice", "Expenses", "One ledger line.", [new("category", "text", "Category"), new("amount", "number", "Amount")])]);
    }

    private static async Task<List<(string Name, JsonNode Data)>> AskAsync(ConversationTestHost host, Guid conversation, string question)
    {
        using var response = await host.AskAsync(conversation, Guid.NewGuid(), question);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ConversationTestHost.EventsAsync(response);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Beside_an_engine_that_talks_an_answer_from_the_data_reaches_its_model_only_when_the_host_says_so(bool include)
    {
        await using var host = await StartAsync(layer: b => b
            .AddChatEngine(o => o.IncludeOtherEngines = include)
            .SelectEngine(question => question.Text.StartsWith("Spending", StringComparison.Ordinal) ? "data-query" : "chat"));
        var conversation = Guid.NewGuid();

        var counted = (await AskAsync(host, conversation, "Spending by category?"))[^1].Data;
        _answer = "Hello to you.";
        var talked = (await AskAsync(host, conversation, "Thanks, and hello"))[^1].Data;
        var again = (await AskAsync(host, conversation, "Still there?"))[^1].Data;

        Assert.Equal(("data-query", "Travel came to 1350000."), ((string?)counted["kind"], (string?)counted["text"]));
        Assert.Equal((null, "Hello to you."), ((string?)talked["kind"], (string?)talked["text"]));
        Assert.Equal(["data-query", "chat", "chat"], await host.DbAsync(db => db.Turns.OrderBy(t => t.AskedAt).Select(t => t.Engine).ToListAsync()));
        List<(string Connection, string Purpose, string Said)> talks;
        lock (_calls) talks = [.. _calls.Where(c => c.Purpose == ChatConversationEngine.Purpose)];
        Assert.Equal(2, talks.Count);
        // What the talking engine said before is the conversation its model is given; what the data engine read is, only when the host says so.
        Assert.Contains("Thanks, and hello\nHello to you.\nStill there?", talks[1].Said);
        Assert.All(talks, talk => Assert.Equal(include, talk.Said.Contains("1350000", StringComparison.Ordinal)));
        Assert.All(talks, talk => Assert.Equal(include, talk.Said.Contains("Spending by category?", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_answer_carries_its_rows_and_the_statement_reaches_only_the_table()
    {
        await using var host = await StartAsync();
        var conversation = Guid.NewGuid();

        var events = await AskAsync(host, conversation, "Spending by category?");

        Assert.Equal(["sql", "guard", "run", "answer", "check", "answer"], events.Select(e => e.Name == "stage" ? (string?)e.Data["name"] : e.Name));
        Assert.Equal("1", (string?)events[2].Data["detail"]);
        var turn = events[^1].Data;
        Assert.Equal(("completed", "data-query", "answered"), ((string?)turn["state"], (string?)turn["kind"], (string?)turn["outcome"]));
        Assert.Equal("Travel came to 1350000.", (string?)turn["text"]);
        // The shape a page is written against, member by member.
        Assert.Equal(
            """{"outcome":"answered","columns":["category","total"],"rows":[{"category":"TRV","total":1350000}],"truncated":false,"period":null,"periodIsNow":false,"periodIgnored":false,"followUps":[],"parts":[]}""",
            turn["data"]!.ToJsonString());

        var opened = await host.GetAsync($"/{conversation}");
        foreach (var given in events.Select(e => e.Data.ToJsonString()).Append(opened.ToJsonString()))
        {
            Assert.DoesNotContain("q_invoice", given);
            Assert.DoesNotContain("SELECT", given);
        }
        var stored = await host.DbAsync(db => db.Turns.SingleAsync());
        Assert.Equal(Sql, (string?)JsonNode.Parse(stored.Diagnostics!)!["statement"]);
        Assert.Equal("data-query", stored.Engine);
        Assert.Null(stored.ReadAs);
    }

    [Fact]
    public async Task A_follow_up_is_made_to_stand_on_its_own_from_the_questions_alone()
    {
        await using var host = await StartAsync();
        var conversation = Guid.NewGuid();
        await AskAsync(host, conversation, "Spending on travel this month?");
        Assert.DoesNotContain(_calls, c => c.Purpose == FollowUpReader.Purpose);   // nothing comes before the first question

        _followUp = _ => "Spending on travel last month?";
        var events = await AskAsync(host, conversation, "And last month?");
        Assert.Equal(("question", "Spending on travel last month?"), ((string?)events[0].Data["name"], (string?)events[0].Data["detail"]));
        Assert.Equal(("And last month?", "Spending on travel last month?"), ((string?)events[^1].Data["question"], (string?)events[^1].Data["readAs"]));
        Assert.Contains("Spending on travel last month?", _calls.Last(c => c.Purpose == DataQueryService.SqlPurpose).Said);

        // The next one leans on the question as it was understood, not as it was written.
        _followUp = _ => "Spending on meals last month?";
        await AskAsync(host, conversation, "Meals?");
        var asked = _calls.Last(c => c.Purpose == FollowUpReader.Purpose);
        Assert.Contains("Spending on travel last month?", asked.Said);
        Assert.DoesNotContain("And last month?", asked.Said);
        Assert.EndsWith("The question just before:\nSpending on travel last month?\n\nLast question:\nMeals?", asked.Said);

        // The connection that writes statements may be outside: it is never sent an answer, or a value of one.
        Assert.Equal("outside", asked.Connection);
        Assert.All(_calls.Where(c => c.Connection == "outside"), c => Assert.DoesNotContain("1350000", c.Said));
        Assert.Equal("Spending on travel last month?", (string?)(await host.GetAsync($"/{conversation}"))["turns"]![1]!["readAs"]);
    }

    [Theory]
    [InlineData("Spending on travel in November 2025?")]   // a year nobody wrote
    [InlineData("")]
    [InlineData("And last month?")]
    [InlineData("Spending on travel this month?")]         // the question before, again
    [InlineData("raw:The last question changes the subject, so: Spending on travel last month?")]   // not in the form
    public async Task A_rewriting_that_cannot_be_used_leaves_the_question_as_it_was_written(string rewritten)
    {
        await using var host = await StartAsync();
        var conversation = Guid.NewGuid();
        await AskAsync(host, conversation, "Spending on travel this month?");
        _followUp = _ => rewritten;

        var turn = (await AskAsync(host, conversation, "And last month?"))[^1].Data;

        Assert.Equal("completed", (string?)turn["state"]);
        Assert.Null(turn["readAs"]);
        Assert.Contains("And last month?", _calls.Last(c => c.Purpose == DataQueryService.SqlPurpose).Said);
    }

    [Fact]
    public async Task A_rewriting_that_fails_does_not_fail_the_turn()
    {
        await using var host = await StartAsync();
        var conversation = Guid.NewGuid();
        await AskAsync(host, conversation, "Spending on travel this month?");
        _followUp = _ => throw new HttpRequestException("the model service is away");

        var turn = (await AskAsync(host, conversation, "And last month?"))[^1].Data;

        Assert.Equal(("completed", null), ((string?)turn["state"], (string?)turn["readAs"]));
    }

    [Fact]
    public async Task A_withheld_answer_shows_the_rows_and_says_so()
    {
        _answer = "Travel came to 999.";
        await using var host = await StartAsync();

        var turn = (await AskAsync(host, Guid.NewGuid(), "Spending by category?"))[^1].Data;

        Assert.Equal(("completed", "unverified"), ((string?)turn["state"], (string?)turn["outcome"]));
        Assert.DoesNotContain("999", turn.ToJsonString());
        Assert.Equal(1_350_000, (int)turn["data"]!["rows"]![0]!["total"]!);
        Assert.Contains("999", (await host.DbAsync(db => db.Turns.SingleAsync())).Diagnostics);
    }

    [Fact]
    public async Task A_question_the_data_cannot_answer_offers_others_in_the_hosts_own_words()
    {
        _sql = "CANNOT_ANSWER";
        await using var host = await StartAsync(o => o.Reply = a => a.Outcome == DataQueryOutcome.CannotAnswer ? "답할 수 있는 자료가 없습니다." : null);

        var turn = (await AskAsync(host, Guid.NewGuid(), "How is the weather?"))[^1].Data;

        Assert.Equal(("completed", "cannot_answer", "답할 수 있는 자료가 없습니다."), ((string?)turn["state"], (string?)turn["outcome"], (string?)turn["text"]));
        Assert.Equal("Expenses", (string?)turn["data"]!["followUps"]![0]);
    }

    [Fact]
    public async Task A_question_asking_several_things_carries_each_part_without_its_statement()
    {
        _split = "{\"questions\": [\"Travel?\", \"Meals?\"]}";
        await using var host = await StartAsync(more: s => s.Replace(ServiceDescriptor.Singleton<DataQueryPrompts>(new Compound())));

        var events = await AskAsync(host, Guid.NewGuid(), "Travel and meals?");

        var data = events[^1].Data["data"]!;
        Assert.Equal("branched", (string?)data["outcome"]);
        Assert.Equal(["Travel?", "Meals?"], data["parts"]!.AsArray().Select(p => (string?)p!["question"]));
        Assert.All(data["parts"]!.AsArray(), p => Assert.Equal("Travel came to 1350000.", (string?)p!["text"]));
        Assert.All(events, e => Assert.DoesNotContain("q_invoice", e.Data.ToJsonString()));
        Assert.Equal(Sql, (string?)JsonNode.Parse((await host.DbAsync(db => db.Turns.SingleAsync())).Diagnostics!)!["parts"]![1]!["statement"]);
    }

    private sealed class Compound : DataQueryPrompts
    {
        public override bool LooksCompound(string question) => question.Contains(" and ", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rewriting_can_be_left_out_or_given_a_connection_of_its_own()
    {
        await using (var without = await StartAsync(o => o.RewriteFollowUps = false))
        {
            var conversation = Guid.NewGuid();
            await AskAsync(without, conversation, "Travel?");
            await AskAsync(without, conversation, "Meals?");
            Assert.DoesNotContain(_calls, c => c.Purpose == FollowUpReader.Purpose);
        }
        await using var inside = await StartAsync(layer: b => b.RewriteFollowUps(o => o.Connection = ""));
        var other = Guid.NewGuid();
        await AskAsync(inside, other, "Travel?");
        await AskAsync(inside, other, "Meals?");
        Assert.Equal("", _calls.Single(c => c.Purpose == FollowUpReader.Purpose).Connection);
    }

    [Fact]
    public async Task The_host_does_not_start_without_what_the_engine_needs()
    {
        var bare = await Assert.ThrowsAnyAsync<Exception>(() => ConversationTestHost.StartAsync(engine: b => b.AddDataQueryEngine(o => o.RewriteFollowUps = false)));
        Assert.Contains("AddIyuDataQuery", bare.Message);
        var unnamed = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(layer: b => b.RewriteFollowUps(o => o.Connection = "nowhere")));
        Assert.Contains("\"nowhere\"", unnamed.Message);
    }
}
