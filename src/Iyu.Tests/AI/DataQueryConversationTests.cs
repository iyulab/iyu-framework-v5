using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Iyu.AI;
using Iyu.AI.Conversations;
using Iyu.AI.Conversations.DataQuery;
using Iyu.DataQuery;
using Iyu.DataQuery.PostgreSql;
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
    private Func<string, string> _engine = _ => "{\"engine\": \"chat\"}";
    private string _sql = $"```sql\n{Sql}\n```";
    private string _answer = "Travel came to 1350000.";
    private readonly Queue<string> _answers = new();
    private string _split = "{\"questions\": []}";
    private string _fromDocuments = "{\"answered\": false}";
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
            ModelEngineSelector.Purpose => _engine(turn.Messages[^1].Text),
            DataQueryService.SqlPurpose => _sql,
            DataQueryService.SplitPurpose => _split,
            Iyu.AI.Conversations.DocumentQuery.DocumentQueryConversationEngine.Purpose => _fromDocuments,
            DataQueryService.AnswerPurpose when _answers.Count > 0 => _answers.Dequeue(),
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
    public async Task A_model_asked_which_engine_answers_is_sent_the_question_and_the_descriptions_and_no_answer()
    {
        // No question here leans on the one before it, so none is rewritten.
        _followUp = _ => "";
        _engine = said => said.StartsWith("Spending", StringComparison.Ordinal) ? "Sure: {\"engine\": \"data-query\"}"
            : said.StartsWith("Hello", StringComparison.Ordinal) ? "{\"engine\": \"chat\"}"
            : said.StartsWith("Nobody", StringComparison.Ordinal) ? "{\"engine\": \"documents\"}"
            : said.StartsWith("Broken", StringComparison.Ordinal) ? throw new InvalidOperationException("the model is away")
            : "I would rather not say.";
        await using var host = await StartAsync(layer: b => b
            .AddChatEngine()
            .SelectEngineByModel(o =>
            {
                o.Connection = "outside";
                o.Engine("data-query", "Figures from the ledger:\nspending by category.").Engine("chat", "Greetings and small talk.");
                o.Otherwise = "data-query";
            }));
        var conversation = Guid.NewGuid();

        var counted = (await AskAsync(host, conversation, "Spending by category?"))[^1].Data;
        _answer = "Hello to you.";
        var talked = (await AskAsync(host, conversation, "Hello there"))[^1].Data;
        _answer = "Travel came to 1350000.";
        // A name that is no engine's, a reply that names none, and a model that cannot be asked all go to the engine named for that.
        await AskAsync(host, conversation, "Nobody answers this");
        await AskAsync(host, conversation, "Unclear");
        await AskAsync(host, conversation, "Broken line");

        Assert.Equal(("data-query", "Hello to you."), ((string?)counted["kind"], (string?)talked["text"]));
        Assert.Equal(["data-query", "chat", "data-query", "data-query", "data-query"], await host.DbAsync(db => db.Turns.OrderBy(t => t.AskedAt).Select(t => t.Engine).ToListAsync()));
        List<(string Connection, string Purpose, string Said)> asked;
        lock (_calls) asked = [.. _calls.Where(c => c.Purpose == ModelEngineSelector.Purpose)];
        Assert.Equal(5, asked.Count);
        Assert.All(asked, call => Assert.Equal("outside", call.Connection));
        Assert.Contains("- data-query: Figures from the ledger: spending by category.\n- chat: Greetings and small talk.\n", asked[1].Said);
        Assert.EndsWith("\nHello there", asked[1].Said);
        // The turn before was answered from the data: neither its answer nor its question goes to the model that chooses.
        Assert.All(asked.Skip(1), call => Assert.DoesNotContain("1350000", call.Said));
        Assert.All(asked.Skip(1), call => Assert.DoesNotContain("Spending by category?", call.Said));
    }

    [Fact]
    public async Task Three_engines_under_a_model_that_chooses_each_see_only_what_is_theirs()
    {
        _followUp = _ => "";
        _engine = said => said.StartsWith("Lodging", StringComparison.Ordinal) ? "{\"engine\": \"document-query\"}"
            : said.StartsWith("Hello", StringComparison.Ordinal) ? "{\"engine\": \"chat\"}"
            : "{\"engine\": \"data-query\"}";
        _fromDocuments = """{"answered": true, "answer": "A night away is paid up to 120,000 a night [1]."}""";
        var source = new Iyu.Tests.DocumentQuery.MemoryDocumentSource();
        await using var host = await StartAsync(
            more: s =>
            {
                s.AddSingleton<Iyu.DocumentQuery.IDocumentIndex>(new Iyu.Tests.DocumentQuery.MemoryDocumentIndex());
                s.AddSingleton(source);
                Iyu.DocumentQuery.IyuDocumentQueryServiceCollectionExtensions.AddIyuDocumentQuery<Iyu.Tests.DocumentQuery.MemoryDocumentSource>(s, o => o.BackgroundReconcile = false);
                s.AddScoped<Iyu.DocumentQuery.IDocumentSource>(sp => sp.GetRequiredService<Iyu.Tests.DocumentQuery.MemoryDocumentSource>());
            },
            layer: b =>
            {
                Iyu.AI.Conversations.DocumentQuery.IyuAIConversationsDocumentQueryExtensions.AddDocumentQueryEngine(b, o => o.Scopes = (_, _, _) => new(["staff"]));
                b.AddChatEngine().SelectEngineByModel(o =>
                {
                    o.Engine("data-query", "Figures from the ledger.").Engine("document-query", "What the company's rules say.").Engine("chat", "Greetings and small talk.");
                    o.Otherwise = "chat";
                });
            });
        source.Put(new Iyu.DocumentQuery.SourceDocument("travel", "Travel rules", "staff", "# Lodging\n\nA night away is paid up to 120,000 a night."));
        await host.ScopeAsync(sp => sp.GetRequiredService<Iyu.DocumentQuery.DocumentQueryService>().SyncAsync("travel"));
        var conversation = Guid.NewGuid();

        var ruled = (await AskAsync(host, conversation, "Lodging a night?"))[^1].Data;
        _answer = "Hello to you.";
        var talked = (await AskAsync(host, conversation, "Hello there"))[^1].Data;
        _answer = "Travel came to 1350000.";
        var counted = (await AskAsync(host, conversation, "Spending by category?"))[^1].Data;

        Assert.Equal(("document-query", "answered", "Hello to you.", "data-query"), ((string?)ruled["kind"], (string?)ruled["outcome"], (string?)talked["text"], (string?)counted["kind"]));
        Assert.Equal(["document-query", "chat", "data-query"], await host.DbAsync(db => db.Turns.OrderBy(t => t.AskedAt).Select(t => t.Engine).ToListAsync()));
        List<(string Connection, string Purpose, string Said)> calls;
        lock (_calls) calls = [.. _calls];
        // The passage reached the model that answers from the documents, once, and no other call: not the one that chooses the engine,
        // not the conversation engine's, not the statement's.
        Assert.Single(calls, c => c.Said.Contains("120,000", StringComparison.Ordinal));
        Assert.Contains("120,000", Assert.Single(calls, c => c.Purpose == Iyu.AI.Conversations.DocumentQuery.DocumentQueryConversationEngine.Purpose).Said);
        // Nor did the figures of the data reach the two that came before them, or the conversation engine an answer that is not its own.
        Assert.Equal(3, calls.Count(c => c.Purpose == ModelEngineSelector.Purpose));
        Assert.DoesNotContain(calls, c => c.Purpose == ModelEngineSelector.Purpose && c.Said.Contains("A night away", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_follow_up_is_judged_by_the_model_as_it_was_rewritten()
    {
        _followUp = said => said.EndsWith("And travel?", StringComparison.Ordinal) ? "Spending on travel?" : "";
        _engine = said => said == "Spending on travel?" || said == "Spending by category?" ? "{\"engine\": \"data-query\"}" : "{\"engine\": \"chat\"}";
        await using var host = await StartAsync(layer: b => b.AddChatEngine().SelectEngineByModel(o =>
        {
            o.Engine("data-query", "Figures.").Engine("chat", "Talk.");
            o.Otherwise = "chat";
        }));
        var conversation = Guid.NewGuid();

        await AskAsync(host, conversation, "Spending by category?");
        var second = (await AskAsync(host, conversation, "And travel?"))[^1].Data;

        Assert.Equal(("Spending on travel?", "data-query"), ((string?)second["readAs"], (string?)second["kind"]));
    }

    [Fact]
    public async Task A_host_that_asks_a_model_which_engine_answers_does_not_start_unless_every_engine_is_described()
    {
        async Task<string> Refusal(Action<ModelEngineSelectorOptions> configure) =>
            (await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(layer: b => b.AddChatEngine().SelectEngineByModel(configure)))).Message;

        Assert.Contains("Otherwise, the engine that answers when the model names none", await Refusal(o => o.Engine("data-query", "Figures.").Engine("chat", "Talk.")));
        Assert.Contains("what \"chat\" answers", await Refusal(o => { o.Engine("data-query", "Figures."); o.Otherwise = "chat"; }));
        Assert.Contains("an engine of the host for \"documents\"", await Refusal(o => { o.Engine("data-query", "Figures.").Engine("chat", "Talk.").Engine("documents", "Papers."); o.Otherwise = "chat"; }));
        Assert.Contains("as Otherwise, not \"nobody\"", await Refusal(o => { o.Engine("data-query", "Figures.").Engine("chat", "Talk."); o.Otherwise = "nobody"; }));
        Assert.Contains("\"small\"", await Refusal(o => { o.Engine("data-query", "Figures.").Engine("chat", "Talk."); o.Otherwise = "chat"; o.Connection = "small"; }));

        // A rule named after it takes its place: the host's engines are then no business of the model's.
        await using var ruled = await StartAsync(layer: b => b.AddChatEngine().SelectEngineByModel(o => { o.Engine("chat", "Talk."); o.Otherwise = "chat"; }).SelectEngine(_ => "chat"));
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
    public async Task An_answer_written_a_second_time_is_the_one_shown_and_the_page_sees_it_being_written()
    {
        _answers.Enqueue("Travel came to 987654321 more than the rest.");
        _answers.Enqueue("Travel came to 1350000.");
        await using var host = await StartAsync();

        var events = await AskAsync(host, Guid.NewGuid(), "Spending by category?");

        // The page is not told why: it sees the answer being written and checked a second time.
        Assert.Equal(["sql", "guard", "run", "answer", "check", "answer", "check", "answer"], events.Select(e => e.Name == "stage" ? (string?)e.Data["name"] : e.Name));
        var turn = events[^1].Data;
        Assert.Equal(("completed", "answered", "Travel came to 1350000."), ((string?)turn["state"], (string?)turn["outcome"], (string?)turn["text"]));
        // A number this long: a short one turns up by chance in the turn's random ids.
        Assert.DoesNotContain("987654321", turn.ToJsonString());
    }

    [Fact]
    public async Task A_withheld_answer_shows_the_rows_and_says_so()
    {
        _answer = "Travel came to 987654321.";
        await using var host = await StartAsync();

        var turn = (await AskAsync(host, Guid.NewGuid(), "Spending by category?"))[^1].Data;

        Assert.Equal(("completed", "unverified"), ((string?)turn["state"], (string?)turn["outcome"]));
        Assert.DoesNotContain("987654321", turn.ToJsonString());
        Assert.Equal(1_350_000, (int)turn["data"]!["rows"]![0]!["total"]!);
        Assert.Contains("987654321", (await host.DbAsync(db => db.Turns.SingleAsync())).Diagnostics);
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
