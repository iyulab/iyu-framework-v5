using System.Net;
using System.Text.Json.Nodes;
using Iyu.AI;
using Iyu.AI.Conversations;
using Iyu.AI.Conversations.DocumentQuery;
using Iyu.DocumentQuery;
using Iyu.DocumentQuery.FluxIndex;
using Iyu.Tests.DataQuery;
using Iyu.Tests.DocumentQuery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.AI;

/// <summary>
/// A conversation answered from the application's documents, through the routes and the store, with a scripted model, the real document
/// service and an index in memory.
/// </summary>
public sealed class DocumentQueryConversationTests
{
    private readonly List<(string Connection, string Purpose, string Said)> _calls = [];
    private readonly MemoryDocumentSource _source = new();
    private readonly MemoryDocumentIndex _index = new();
    private string _reply = """{"answered": true, "answer": "A night away is paid up to 120,000 a night [1]."}""";
    private string? _first;

    private async Task<ConversationTestHost> StartAsync(Action<DocumentQueryEngineOptions>? engine = null, Action<IyuAIConversationsBuilder>? layer = null, bool documents = true)
    {
        var host = await ConversationTestHost.StartAsync(
            services: s =>
            {
                s.AddIyuAI().UseScripted(turn => Reply("", turn));
                s.AddIyuAI("reader").UseScripted(turn => Reply("reader", turn));
                if (!documents) return;
                s.AddSingleton<IDocumentIndex>(_index);
                s.AddSingleton(_source);
                s.AddIyuDocumentQuery<MemoryDocumentSource>(o => o.BackgroundReconcile = false);
                s.AddScoped<IDocumentSource>(sp => sp.GetRequiredService<MemoryDocumentSource>());
            },
            engine: b =>
            {
                b.AddDocumentQueryEngine(o =>
                {
                    // «ada» reads the staff handbook; nobody here reads what the board keeps.
                    o.Scopes = (caller, _, _) => new(caller.FindFirst("sub")?.Value == "ada" ? ["staff"] : []);
                    o.Connection = "reader";
                    engine?.Invoke(o);
                });
                layer?.Invoke(b);
            });
        if (documents)
        {
            _source.Put(new SourceDocument("travel", "Travel rules", "staff", "# Lodging\n\nA night away is paid up to 120,000 a night.\n\n# Meals\n\nMeals on the road are paid up to 30,000 a day."));
            _source.Put(new SourceDocument("board", "Board minutes", "board", "# Lodging\n\nThe board stays at 500,000 a night."));
            await host.ScopeAsync(async sp =>
            {
                var service = sp.GetRequiredService<DocumentQueryService>();
                await service.SyncAsync("travel");
                await service.SyncAsync("board");
            });
        }
        return host;
    }

    private string Reply(string connection, ScriptedTurn turn)
    {
        lock (_calls) _calls.Add((connection, turn.Purpose ?? "", string.Join("\n", turn.Messages.Select(m => m.Text))));
        return turn.Purpose == FollowUpReader.Purpose ? "{\"question\": \"\"}" : Interlocked.Exchange(ref _first, null) ?? _reply;
    }

    private static async Task<JsonNode> AskAsync(ConversationTestHost host, Guid conversation, string question, string user = "ada")
    {
        using var response = await host.AskAsync(conversation, Guid.NewGuid(), question, user);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ConversationTestHost.EventsAsync(response))[^1].Data;
    }

    [Fact]
    public async Task An_answer_from_the_documents_cites_the_passages_it_was_written_from()
    {
        await using var host = await StartAsync();
        var conversation = Guid.NewGuid();

        using var response = await host.AskAsync(conversation, Guid.NewGuid(), "How much is paid for lodging a night?");
        var events = await ConversationTestHost.EventsAsync(response);

        Assert.Equal(["search", "answer", "check", "answer"], events.Select(e => e.Name == "stage" ? (string?)e.Data["name"] : e.Name));
        var turn = events[^1].Data;
        Assert.Equal(("completed", "document-query", "answered"), ((string?)turn["state"], (string?)turn["kind"], (string?)turn["outcome"]));
        Assert.Equal("A night away is paid up to 120,000 a night [1].", (string?)turn["text"]);
        var data = turn["data"]!;
        // The shape a page is written against, member by member.
        Assert.Equal(["outcome", "citations", "cited"], data.AsObject().Select(m => m.Key));
        Assert.Equal(["n", "documentId", "title", "heading", "content"], data["citations"]![0]!.AsObject().Select(m => m.Key));
        Assert.Equal((1, "travel", "Travel rules", "Lodging"), ((int)data["citations"]![0]!["n"]!, (string?)data["citations"]![0]!["documentId"], (string?)data["citations"]![0]!["title"], (string?)data["citations"]![0]!["heading"]));
        Assert.Equal("[1]", data["cited"]!.ToJsonString());
        // The person is given neither the key their access was decided by nor how close a passage came; an operator is.
        Assert.DoesNotContain("staff", turn.ToJsonString());
        Assert.DoesNotContain("score", turn.ToJsonString());
        var kept = await host.DbAsync(db => db.Turns.Select(t => t.Diagnostics).SingleAsync());
        Assert.Contains("\"scopes\":[\"staff\"]", kept);
        Assert.Contains("\"scope\":\"staff\"", kept);

        // The model that writes is the one named, and is given the passages the person may read — not the board's.
        var (connection, _, said) = Assert.Single(_calls, c => c.Purpose == DocumentQueryConversationEngine.Purpose);
        Assert.Equal("reader", connection);
        Assert.Contains("[1] Travel rules — Lodging\nA night away is paid up to 120,000 a night.", said);
        Assert.EndsWith("Question:\nHow much is paid for lodging a night?", said);
        Assert.DoesNotContain("500,000", said);
    }

    [Fact]
    public async Task A_person_who_may_read_nothing_close_is_told_so_and_no_model_is_asked()
    {
        await using var host = await StartAsync();

        var none = await AskAsync(host, Guid.NewGuid(), "How much is paid for lodging a night?", user: "eve");
        var far = await AskAsync(host, Guid.NewGuid(), "Zebras?");

        Assert.All([none, far], turn =>
        {
            Assert.Equal(("completed", "no_passages"), ((string?)turn["state"], (string?)turn["outcome"]));
            Assert.Equal("Nothing in the documents you may read is close to this question.", (string?)turn["text"]);
            Assert.Equal("[]", turn["data"]!["citations"]!.ToJsonString());
        });
        Assert.DoesNotContain(_calls, c => c.Purpose == DocumentQueryConversationEngine.Purpose);
    }

    [Theory]
    [InlineData("""{"answered": false}""", "not_answered", "The documents found do not answer this question. The closest passages are shown.")]
    [InlineData("""{"answered": true, "answer": "Up to 120,000 a night."}""", "unverified", null)]
    [InlineData("""{"answered": true, "answer": "Up to 120,000 a night [7]."}""", "unverified", null)]
    [InlineData("""{"answered": true, "answer": "Up to 150,000 a night [1]."}""", "unverified", null)]
    [InlineData("""{"answered": true, "answer": "Up to 30,000 a night [1]."}""", "unverified", null)]
    [InlineData("It is 120,000 a night [1].", "unverified", null)]
    // The numbers of the answer's own list are not figures; a figure inside the list still is.
    [InlineData("""{"answered": true, "answer": "1. Lodging: up to 120,000 a night [1].\n2. Meals: up to 30,000 a day [2]."}""", "answered", "1. Lodging: up to 120,000 a night [1].\n2. Meals: up to 30,000 a day [2].")]
    [InlineData("""{"answered": true, "answer": "1) Lodging: up to 120,000 a night [1]. 2) Meals: up to 30,000 a day [2]."}""", "answered", "1) Lodging: up to 120,000 a night [1]. 2) Meals: up to 30,000 a day [2].")]
    [InlineData("""{"answered": true, "answer": "1. Lodging: up to 150,000 a night [1].\n2. Meals: up to 30,000 a day [2]."}""", "unverified", null)]
    [InlineData("""{"answered": true, "answer": "Lodging is 120,000 [1]. Meals are 30,000 for 2. [2]"}""", "unverified", null)]
    [InlineData("""{"answered": true, "answer": "Up to 120000 a night [1], and meals up to 30,000 a day [2]."}""", "answered", "Up to 120000 a night [1], and meals up to 30,000 a day [2].")]
    public async Task An_answer_that_does_not_keep_to_its_passages_is_withheld_and_the_passages_are_given(string reply, string outcome, string? text)
    {
        _reply = reply;
        await using var host = await StartAsync(o => o.Top = 2);

        var turn = await AskAsync(host, Guid.NewGuid(), "How much is paid for lodging a night and meals a day?");

        Assert.Equal(("completed", outcome), ((string?)turn["state"], (string?)turn["outcome"]));
        Assert.Equal((text ?? "The answer could not be checked against the documents. The passages found are shown.").Replace("\\n", "\n"), (string?)turn["text"]);
        Assert.Equal(2, turn["data"]!["citations"]!.AsArray().Count);
        // What the model wrote and was not let through reaches nobody but the operator's note of why.
        if (outcome == "unverified") Assert.DoesNotContain("150,000", turn.ToJsonString());
    }

    [Fact]
    public async Task An_answer_that_does_not_keep_to_its_passages_is_written_once_more_with_the_reason()
    {
        _first = """{"answered": true, "answer": "Two nights come to 240,000 [1]."}""";
        await using var host = await StartAsync();

        using var response = await host.AskAsync(Guid.NewGuid(), Guid.NewGuid(), "How much is paid for lodging a night?");
        var events = await ConversationTestHost.EventsAsync(response);

        var turn = events[^1].Data;
        Assert.Equal(("answered", "A night away is paid up to 120,000 a night [1]."), ((string?)turn["outcome"], (string?)turn["text"]));
        Assert.Equal(["search", "answer", "check:rewrite", "check"],
            events.Where(e => e.Name == "stage").Select(e => e.Data["name"] + (e.Data["detail"] is { } d && (string?)e.Data["name"] == "check" ? ":" + d : "")));
        var calls = _calls.Where(c => c.Purpose == DocumentQueryConversationEngine.Purpose).ToList();
        Assert.Equal(2, calls.Count);
        Assert.Contains("numbers that the cited passages do not: 240000", calls[1].Said);
        // The figure that was not let through reaches nobody.
        Assert.DoesNotContain("240,000", turn.ToJsonString());
    }

    [Fact]
    public async Task With_no_rewrites_it_is_withheld_at_once()
    {
        _first = """{"answered": true, "answer": "Two nights come to 240,000 [1]."}""";
        await using var host = await StartAsync(o => o.AnswerRewrites = 0);

        Assert.Equal("unverified", (string?)(await AskAsync(host, Guid.NewGuid(), "How much is paid for lodging a night?"))["outcome"]);
        Assert.Single(_calls, c => c.Purpose == DocumentQueryConversationEngine.Purpose);
    }

    [Fact]
    public async Task The_sentences_that_are_not_the_models_are_the_applications_to_say()
    {
        _reply = """{"answered": false}""";
        await using var host = await StartAsync(o => o.Reply = outcome => outcome == DocumentAnswerOutcome.NotAnswered ? "문서에 답이 없습니다." : null);

        Assert.Equal("문서에 답이 없습니다.", (string?)(await AskAsync(host, Guid.NewGuid(), "How much is paid for lodging a night?"))["text"]);
        Assert.Equal("Nothing in the documents you may read is close to this question.", (string?)(await AskAsync(host, Guid.NewGuid(), "Zebras?"))["text"]);
    }

    [Fact]
    public async Task The_host_does_not_start_without_the_documents_the_scopes_and_the_connection()
    {
        async Task<string> Refusal(Action<DocumentQueryEngineOptions> engine, bool documents = true) =>
            (await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(engine, documents: documents))).Message;

        Assert.Contains("the documents it searches", await Refusal(_ => { }, documents: false));
        Assert.Contains("Scopes, which says whose documents", await Refusal(o => o.Scopes = null));
        Assert.Contains("\"small\"", await Refusal(o => o.Connection = "small"));
        Assert.Contains("a Top of one or more", await Refusal(o => o.Top = 0));
    }

    /// <summary>
    /// The same routes over the index an application runs: passages embedded and kept in PostgreSQL, the scope filter applied there.
    /// </summary>
    [PostgreSqlFact]
    public async Task Over_the_stored_index_a_person_is_answered_from_what_they_may_read_as_it_is_now()
    {
        var database = new VectorDatabase();
        await database.InitializeAsync();
        try
        {
            await using var host = await ConversationTestHost.StartAsync(
                services: s =>
                {
                    s.AddIyuAI().UseScripted(turn => Reply("", turn));
                    s.AddSingleton(_source);
                    s.AddIyuDocumentQueryFluxIndex(o =>
                    {
                        o.ConnectionString = database.ConnectionString;
                        o.Embedding = b => b.UseEmbeddingGenerator(new BigramEmbeddingGenerator());
                    });
                    s.AddIyuDocumentQuery<MemoryDocumentSource>(o => (o.BackgroundReconcile, o.MinScore, o.Top) = (false, 0.3, 1));
                    s.AddScoped<IDocumentSource>(sp => sp.GetRequiredService<MemoryDocumentSource>());
                },
                engine: b => b.AddDocumentQueryEngine(o => o.Scopes = (caller, _, _) => new([caller.FindFirst("sub")!.Value == "ada" ? "staff" : "board"])));
            _source.Put(new SourceDocument("travel", "Travel rules", "staff", "# Lodging\n\nA night away is paid up to 120,000 a night.\n\n# Meals\n\nMeals on the road are paid up to 30,000 a day."));
            _source.Put(new SourceDocument("minutes", "Board minutes", "board", "# Lodging\n\nThe board stays at 500,000 a night."));
            await host.ScopeAsync(async sp => Assert.Equal(2, (await sp.GetRequiredService<DocumentQueryService>().ReconcileAsync()).Repaired));
            const string question = "How much is paid for lodging a night?";

            var staff = await AskAsync(host, Guid.NewGuid(), question);
            Assert.Equal(("answered", "travel", "Lodging"), Cited(staff));
            Assert.DoesNotContain("500,000", staff.ToJsonString());

            _reply = """{"answered": true, "answer": "500,000 a night [1]."}""";
            Assert.Equal(("answered", "minutes", "Lodging"), Cited(await AskAsync(host, Guid.NewGuid(), question, user: "bea")));

            // Saved and not indexed yet: the passage in the index is the old one, and the old one is no evidence.
            _source.Put(new SourceDocument("travel", "Travel rules", "staff", "# Lodging\n\nA night away is paid up to 150,000 a night."));
            Assert.Equal("no_passages", (string?)(await AskAsync(host, Guid.NewGuid(), question))["outcome"]);

            await host.ScopeAsync(async sp => Assert.True(await sp.GetRequiredService<DocumentQueryService>().SyncAsync("travel")));
            _reply = """{"answered": true, "answer": "150,000 a night [1]."}""";
            Assert.Equal(("answered", "travel", "Lodging"), Cited(await AskAsync(host, Guid.NewGuid(), question)));
        }
        finally
        {
            await database.DisposeAsync();
        }

        static (string?, string?, string?) Cited(JsonNode turn) =>
            ((string?)turn["outcome"], (string?)turn["data"]!["citations"]![0]!["documentId"], (string?)turn["data"]!["citations"]![0]!["heading"]);
    }
}
