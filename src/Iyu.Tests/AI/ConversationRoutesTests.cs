using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Iyu.AI;
using Iyu.AI.Conversations;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Iyu.Tests.AI;

/// <summary>
/// <c>MapIyuAIConversations</c>: a question makes its conversation and is answered in a stream, every turn ends and is stored as it ended,
/// the page may go away and come back, and nobody reaches a conversation that is not theirs.
/// </summary>
public sealed class ConversationRoutesTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    private static string[] Members(JsonNode node) => [.. node.AsObject().Select(m => m.Key)];

    private static async Task<JsonNode> Last(HttpResponseMessage response) => (await ConversationTestHost.EventsAsync(response))[^1].Data;

    private static async Task<string?> Code(HttpResponseMessage response) =>
        (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["code"];

    /// <summary>Waits until the turn is stored with an end.</summary>
    private static async Task<ConversationTurnEntity> Ended(ConversationTestHost host, Guid turn)
    {
        using var limit = new CancellationTokenSource(Patience);
        while (true)
        {
            var row = await host.DbAsync(db => db.Turns.AsNoTracking().FirstAsync(t => t.Id == turn, limit.Token));
            if (row.State != ConversationTurnState.Running) return row;
            await Task.Delay(20, limit.Token);
        }
    }

    [Fact]
    public async Task A_question_makes_the_conversation_and_streams_its_answer_to_the_stored_turn()
    {
        await using var host = await ConversationTestHost.StartAsync();
        host.Engine.Answer = (_, progress, _) =>
        {
            progress.Stage("searching", "orders");
            progress.Delta("Twelve ");
            progress.Delta("orders.");
            return Task.FromResult(new ConversationAnswer("Twelve orders.")
            {
                Kind = "table", Data = Json(new { rows = new[] { 12 } }), Outcome = "answered", Diagnostics = Json(new { sql = "select 12" }),
            });
        };
        var (conversation, turn) = (Guid.NewGuid(), Guid.NewGuid());

        using var response = await host.AskAsync(conversation, turn, "How many\n orders?");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var events = await ConversationTestHost.EventsAsync(response);
        Assert.Equal(["stage", "delta", "delta", "answer"], events.Select(e => e.Name));
        Assert.Equal("""{"name":"searching","detail":"orders"}""", events[0].Data.ToJsonString());
        Assert.Equal("""{"text":"Twelve "}""", events[1].Data.ToJsonString());
        var answer = events[3].Data;
        Assert.Equal(["id", "question", "readAs", "askedAt", "state", "text", "kind", "data", "outcome", "endedAt"], Members(answer));
        Assert.Equal("completed", (string?)answer["state"]);
        Assert.Equal("""{"rows":[12]}""", answer["data"]!.ToJsonString());

        // The conversation opened again says the same, member for member; what an operator may see is stored and not among them.
        var opened = await host.GetAsync($"/{conversation}");
        Assert.Equal(["id", "title", "lastAskedAt", "turns"], Members(opened));
        Assert.Equal("How many orders?", (string?)opened["title"]);
        Assert.Equal(answer.ToJsonString(), Assert.Single(opened["turns"]!.AsArray())!.ToJsonString());
        var row = await host.DbAsync(db => db.Turns.SingleAsync());
        Assert.Equal("""{"sql":"select 12"}""", row.Diagnostics);
        Assert.Equal("scripted", row.Engine);
        Assert.NotEqual(default, row.CreatedAt);
    }

    [Fact]
    public async Task The_engine_is_told_who_asks_and_the_completed_turns_before()
    {
        await using var host = await ConversationTestHost.StartAsync(o => o.HistoryTurns = 2);
        var conversation = Guid.NewGuid();
        foreach (var question in new[] { "one", "two", "fails", "three", "four" })
        {
            host.Engine.Answer = question == "fails"
                ? (_, _, _) => throw new InvalidOperationException("the connection string is secret")
                : (q, _, _) => Task.FromResult(new ConversationAnswer("re: " + q.Text));
            using var response = await host.AskAsync(conversation, Guid.NewGuid(), question);
            await ConversationTestHost.EventsAsync(response);
        }

        var last = host.Engine.Asked[^1];
        Assert.Equal("ada", last.Caller.FindFirst("sub")?.Value);
        Assert.Equal([("two", "re: two"), ("three", "re: three")], last.Earlier.Select(t => (t.Question, t.Text!)));
    }

    [Fact]
    public async Task The_turn_does_not_run_inside_the_request_that_asked()
    {
        await using var host = await ConversationTestHost.StartAsync(services: s => s.AddHttpContextAccessor());
        var accessor = host.App.Services.GetRequiredService<IHttpContextAccessor>();
        HttpContext? seen = new DefaultHttpContext();
        host.Engine.Answer = (_, _, _) =>
        {
            seen = accessor.HttpContext;
            return Task.FromResult(new ConversationAnswer("ok"));
        };

        using var response = await host.AskAsync(Guid.NewGuid(), Guid.NewGuid(), "q");
        await ConversationTestHost.EventsAsync(response);

        Assert.Null(seen);
    }

    [Fact]
    public async Task A_failed_turn_says_why_and_keeps_neither_what_was_streamed_nor_the_exceptions_words()
    {
        await using var host = await ConversationTestHost.StartAsync();
        host.Engine.Answer = (_, progress, _) =>
        {
            progress.Delta("half an ans");
            throw new InvalidOperationException("the connection string is secret");
        };
        var conversation = Guid.NewGuid();

        using var response = await host.AskAsync(conversation, Guid.NewGuid(), "q");
        var events = await ConversationTestHost.EventsAsync(response);

        Assert.Equal(["delta", "error"], events.Select(e => e.Name));
        Assert.Equal(("failed", "error", null), ((string?)events[1].Data["state"], (string?)events[1].Data["outcome"], (string?)events[1].Data["text"]));
        Assert.DoesNotContain("secret", (await host.GetAsync($"/{conversation}")).ToJsonString());
    }

    [Fact]
    public async Task An_answer_the_model_layer_refused_keeps_its_code()
    {
        await using var host = await ConversationTestHost.StartAsync();
        host.Engine.Answer = (_, _, _) => throw new AIAnswerException(AIAnswerException.Empty, null, null, "nothing");

        using var response = await host.AskAsync(Guid.NewGuid(), Guid.NewGuid(), "q");

        Assert.Equal(AIAnswerException.Empty, (string?)(await Last(response))["outcome"]);
    }

    // The engine does not heed its token: the turn ends all the same.
    [Fact]
    public async Task A_turn_that_takes_too_long_ends_as_failed()
    {
        await using var host = await ConversationTestHost.StartAsync(o => o.TurnTimeout = TimeSpan.FromMilliseconds(200));
        host.Engine.Answer = (_, _, _) => new TaskCompletionSource<ConversationAnswer>().Task;

        using var response = await host.AskAsync(Guid.NewGuid(), Guid.NewGuid(), "q").WaitAsync(Patience);

        Assert.Equal("timed_out", (string?)(await Last(response).WaitAsync(Patience))["outcome"]);
    }

    [Fact]
    public async Task A_page_that_goes_away_loses_nothing_and_the_same_turn_sent_again_is_followed_not_answered_twice()
    {
        await using var host = await ConversationTestHost.StartAsync();
        var finish = new TaskCompletionSource();
        host.Engine.Answer = async (_, progress, ct) =>
        {
            progress.Delta("a");
            await finish.Task.WaitAsync(ct);
            progress.Delta("b");
            return new ConversationAnswer("ab");
        };
        var (conversation, turn) = (Guid.NewGuid(), Guid.NewGuid());

        using (var gone = new CancellationTokenSource())
        {
            var first = await host.AskAsync(conversation, turn, "q", ct: gone.Token);
            using (var reader = new StreamReader(await first.Content.ReadAsStreamAsync()))
                Assert.Equal("delta", (await ConversationTestHost.NextAsync(reader))?.Name);
            gone.Cancel();
            first.Dispose();
        }

        // Back while it runs: the conversation says so, another question waits its turn, and the same one is followed from its beginning.
        Assert.Equal("running", (string?)(await host.GetAsync($"/{conversation}"))["turns"]![0]!["state"]);
        using (var other = await host.AskAsync(conversation, Guid.NewGuid(), "another"))
        {
            Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
            Assert.Equal("turn_running", await Code(other));
        }
        using var again = await host.AskAsync(conversation, turn, "q");
        finish.SetResult();
        Assert.Equal(["delta", "delta", "answer"], (await ConversationTestHost.EventsAsync(again).WaitAsync(Patience)).Select(e => e.Name));

        // And after it ended, it is told as it ended.
        using var after = await host.AskAsync(conversation, turn, "q");
        var told = Assert.Single(await ConversationTestHost.EventsAsync(after));
        Assert.Equal(("answer", "ab"), (told.Name, (string?)told.Data["text"]));
        Assert.Single(host.Engine.Asked);

        using var different = await host.AskAsync(conversation, turn, "not q");
        Assert.Equal("turn_id_used", await Code(different));
    }

    [Fact]
    public async Task The_same_question_sent_twice_at_once_is_answered_once()
    {
        await using var host = await ConversationTestHost.StartAsync();
        var (conversation, turn) = (Guid.NewGuid(), Guid.NewGuid());

        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            using var response = await host.AskAsync(conversation, turn, "q");
            return (string?)(await Last(response))["text"];
        })).WaitAsync(Patience);

        Assert.All(both, text => Assert.Equal("re: q", text));
        Assert.Single(host.Engine.Asked);
    }

    // A model may think for a long while before its first word; the page must know by then that its question was taken.
    [Fact]
    public async Task The_answer_begins_before_the_engine_has_said_anything()
    {
        await using var host = await ConversationTestHost.StartAsync();
        var finish = new TaskCompletionSource();
        host.Engine.Answer = async (_, _, ct) =>
        {
            await finish.Task.WaitAsync(ct);
            return new ConversationAnswer("ok");
        };

        using var response = await host.AskAsync(Guid.NewGuid(), Guid.NewGuid(), "q").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        finish.SetResult();
        Assert.Equal("answer", Assert.Single(await ConversationTestHost.EventsAsync(response)).Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Of_two_questions_asked_at_once_in_one_conversation_one_is_answered_and_the_other_told_to_wait(bool isNew)
    {
        await using var host = await ConversationTestHost.StartAsync();
        var conversation = Guid.NewGuid();
        if (!isNew)
            using (var before = await host.AskAsync(conversation, Guid.NewGuid(), "before")) await ConversationTestHost.EventsAsync(before);
        var finish = new TaskCompletionSource();
        host.Engine.Answer = async (_, _, ct) =>
        {
            await finish.Task.WaitAsync(ct);
            return new ConversationAnswer("ok");
        };
        var asked = host.Engine.Asked.Count;

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => host.AskAsync(conversation, Guid.NewGuid(), $"q{i}"))).WaitAsync(Patience);
        finish.SetResult();

        var taken = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        await ConversationTestHost.EventsAsync(taken).WaitAsync(Patience);
        foreach (var other in responses.Where(r => r != taken))
        {
            Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
            Assert.Equal("turn_running", await Code(other));
        }
        Assert.Equal(asked + 1, host.Engine.Asked.Count);
        foreach (var response in responses) response.Dispose();
    }

    [Fact]
    public async Task A_stopped_turn_keeps_what_had_been_written()
    {
        await using var host = await ConversationTestHost.StartAsync();
        host.Engine.Answer = async (_, progress, ct) =>
        {
            progress.Delta("so far");
            await Task.Delay(Timeout.Infinite, ct);
            return new ConversationAnswer("never");
        };
        var (conversation, turn) = (Guid.NewGuid(), Guid.NewGuid());
        using var response = await host.AskAsync(conversation, turn, "q");
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        await ConversationTestHost.NextAsync(reader);

        using (var notTheirs = await host.SendAsync(HttpMethod.Post, $"/{conversation}/turns/{turn}/stop", user: "eve"))
            Assert.Equal(HttpStatusCode.NotFound, notTheirs.StatusCode);
        using (var stop = await host.SendAsync(HttpMethod.Post, $"/{conversation}/turns/{turn}/stop"))
            Assert.Equal(HttpStatusCode.NoContent, stop.StatusCode);

        var end = (await ConversationTestHost.NextAsync(reader).WaitAsync(Patience))!.Value;
        Assert.Equal(("answer", "stopped", "so far"), (end.Name, (string?)end.Data["state"], (string?)end.Data["text"]));
        Assert.Equal("so far", (await Ended(host, turn)).Text);

        // Stopping what has ended changes nothing.
        using var late = await host.SendAsync(HttpMethod.Post, $"/{conversation}/turns/{turn}/stop");
        Assert.Equal(HttpStatusCode.NoContent, late.StatusCode);
    }

    // Two processes of one host over one database: each knows only the turns it runs itself.
    [Fact]
    public async Task Another_process_of_the_host_follows_and_stops_a_turn_through_the_store()
    {
        using var database = new SharedMemorySqlite();
        await using var runs = await ConversationTestHost.StartAsync(database: database);
        await using var other = await ConversationTestHost.StartAsync(database: database);
        runs.Engine.Answer = async (_, progress, ct) =>
        {
            progress.Delta("so far");
            await Task.Delay(Timeout.Infinite, ct);
            return new ConversationAnswer("never");
        };
        var (conversation, turn) = (Guid.NewGuid(), Guid.NewGuid());
        using var asked = await runs.AskAsync(conversation, turn, "q");

        using var followed = await other.AskAsync(conversation, turn, "q");
        using (var stop = await other.SendAsync(HttpMethod.Post, $"/{conversation}/turns/{turn}/stop"))
            Assert.Equal(HttpStatusCode.NoContent, stop.StatusCode);

        // The process that runs the turn hears of it, stops its engine and keeps what had been written; both tell the same end.
        foreach (var response in new[] { asked, followed })
        {
            var end = await Last(response).WaitAsync(Patience);
            Assert.Equal(("stopped", "so far"), ((string?)end["state"], (string?)end["text"]));
        }
        Assert.Empty(other.Engine.Asked);
    }

    [Fact]
    public async Task A_host_that_stops_ends_its_turns_as_interrupted()
    {
        using var database = new SharedMemorySqlite();
        var turn = Guid.NewGuid();
        await using (var host = await ConversationTestHost.StartAsync(database: database))
        {
            host.Engine.Answer = async (_, _, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new ConversationAnswer("never");
            };
            using var response = await host.AskAsync(Guid.NewGuid(), turn, "q");
            await host.App.StopAsync().WaitAsync(Patience);
            var row = await host.DbAsync(db => db.Turns.SingleAsync());
            Assert.Equal(("failed", "interrupted"), (row.State, row.Outcome));
        }
    }

    [Fact]
    public async Task A_turn_whose_host_was_lost_reads_as_interrupted_and_does_not_hold_the_conversation()
    {
        await using var host = await ConversationTestHost.StartAsync();
        var conversation = Guid.NewGuid();
        await host.DbAsync(async db =>
        {
            var longAgo = DateTimeOffset.UtcNow.AddHours(-1);
            db.Add(new ConversationEntity { Id = conversation, OwnerId = "ada", Title = "q", LastAskedAt = longAgo });
            db.Add(new ConversationTurnEntity { Id = Guid.NewGuid(), ConversationId = conversation, Question = "q", AskedAt = longAgo, State = "running" });
            return await db.SaveChangesAsync();
        });

        var turn = (await host.GetAsync($"/{conversation}"))["turns"]![0]!;
        Assert.Equal(("failed", "interrupted"), ((string?)turn["state"], (string?)turn["outcome"]));
        using var next = await host.AskAsync(conversation, Guid.NewGuid(), "next");
        Assert.Equal("completed", (string?)(await Last(next))["state"]);
        Assert.Equal(1, await host.DbAsync(db => db.Turns.CountAsync(t => t.State == "failed" && t.Outcome == "interrupted")));
    }

    [Fact]
    public async Task Someone_elses_a_deleted_and_an_unknown_conversation_answer_alike()
    {
        await using var host = await ConversationTestHost.StartAsync();
        var (hers, gone) = (Guid.NewGuid(), Guid.NewGuid());
        var turn = Guid.NewGuid();
        using (var one = await host.AskAsync(hers, turn, "private words")) await ConversationTestHost.EventsAsync(one);
        using (var two = await host.AskAsync(gone, Guid.NewGuid(), "q", "eve")) await ConversationTestHost.EventsAsync(two);
        using (var delete = await host.SendAsync(HttpMethod.Delete, $"/{gone}", user: "eve")) Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var answers = new List<string>();
        foreach (var id in new[] { hers, gone, Guid.NewGuid() })
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Delete })
            {
                using var response = await host.SendAsync(method, $"/{id}", user: "eve");
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
                body.AsObject().Remove("traceId");
                answers.Add(body.ToJsonString());
            }
        Assert.Single(answers.Distinct());

        // Asking in either is refused too, and leaves nothing in hers.
        foreach (var id in new[] { hers, gone })
        {
            using var asked = await host.AskAsync(id, Guid.NewGuid(), "let me in", "eve");
            Assert.Equal(HttpStatusCode.NotFound, asked.StatusCode);
        }
        Assert.Single((await host.GetAsync($"/{hers}"))["turns"]!.AsArray());

        // A turn id that is hers tells eve only that it is taken, and the conversation she asked in is not made.
        var mine = Guid.NewGuid();
        using var taken = await host.AskAsync(mine, turn, "private words", "eve");
        Assert.NotEqual(HttpStatusCode.OK, taken.StatusCode);
        Assert.DoesNotContain("private words", await taken.Content.ReadAsStringAsync());
        Assert.Equal(0, await host.DbAsync(db => db.Conversations.CountAsync(c => c.Id == mine)));
    }

    [Fact]
    public async Task The_list_is_the_callers_own_the_last_asked_first_searched_and_in_pages()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await ConversationTestHost.StartAsync(services: s => s.AddSingleton<TimeProvider>(time));
        var ids = new Dictionary<string, Guid>();
        foreach (var (question, user) in new[] { ("Alpha 50%", "ada"), ("beta", "ada"), ("ALPHABET", "ada"), ("alpha of eve", "eve") })
        {
            time.Advance(TimeSpan.FromMinutes(1));
            using var response = await host.AskAsync(ids[question] = Guid.NewGuid(), Guid.NewGuid(), question, user);
            await ConversationTestHost.EventsAsync(response);
        }
        time.Advance(TimeSpan.FromMinutes(1));
        using (var more = await host.AskAsync(ids["Alpha 50%"], Guid.NewGuid(), "more")) await ConversationTestHost.EventsAsync(more);

        static string[] Titles(JsonNode list) => [.. list["items"]!.AsArray().Select(i => (string)i!["title"]!)];
        var all = await host.GetAsync("");
        Assert.Equal(["Alpha 50%", "ALPHABET", "beta"], Titles(all));
        Assert.Equal(["id", "title", "lastAskedAt"], Members(all["items"]![0]!));
        Assert.False((bool)all["more"]!);
        Assert.Equal(["Alpha 50%", "ALPHABET"], Titles(await host.GetAsync("?search=alpha")));
        Assert.Equal(["Alpha 50%"], Titles(await host.GetAsync("?search=" + Uri.EscapeDataString("0%"))));
        var page = await host.GetAsync("?skip=1&take=1");
        Assert.Equal(["ALPHABET"], Titles(page));
        Assert.True((bool)page["more"]!);
    }

    [Fact]
    public async Task A_deleted_conversation_stops_its_turn_and_is_removed_when_its_time_has_passed()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await ConversationTestHost.StartAsync(o => o.KeepDeleted = TimeSpan.FromMinutes(90), s => s.AddSingleton<TimeProvider>(time));
        host.Engine.Answer = async (_, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new ConversationAnswer("never");
        };
        var (conversation, turn) = (Guid.NewGuid(), Guid.NewGuid());
        using var response = await host.AskAsync(conversation, turn, "q");
        using (var delete = await host.SendAsync(HttpMethod.Delete, $"/{conversation}")) Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal("stopped", (await Ended(host, turn)).State);

        Assert.Empty((await host.GetAsync(""))["items"]!.AsArray());
        Assert.Equal(1, await host.DbAsync(db => db.Conversations.CountAsync()));

        using var limit = new CancellationTokenSource(Patience);
        while (await host.DbAsync(db => db.Conversations.CountAsync()) + await host.DbAsync(db => db.Turns.CountAsync()) > 0)
        {
            time.Advance(TimeSpan.FromHours(1));
            await Task.Delay(20, limit.Token);
        }
    }

    [Fact]
    public async Task A_conversation_not_kept_after_deletion_is_removed_at_once()
    {
        await using var host = await ConversationTestHost.StartAsync(o => o.KeepDeleted = TimeSpan.Zero);
        var conversation = Guid.NewGuid();
        using (var asked = await host.AskAsync(conversation, Guid.NewGuid(), "q")) await ConversationTestHost.EventsAsync(asked);

        using var delete = await host.SendAsync(HttpMethod.Delete, $"/{conversation}");

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(0, await host.DbAsync(db => db.Conversations.CountAsync()));
        Assert.Equal(0, await host.DbAsync(db => db.Turns.CountAsync()));
    }

    [Fact]
    public async Task A_question_that_cannot_be_taken_says_why()
    {
        await using var host = await ConversationTestHost.StartAsync(o => { o.MaxQuestionLength = 10; o.MaxTurns = 1; });
        var conversation = Guid.NewGuid();
        var path = $"/{conversation}/turns";

        async Task Refused(HttpStatusCode status, string? code, object body, string contentType = "application/json")
        {
            using var response = await host.SendAsync(HttpMethod.Post, path, body, contentType: contentType);
            Assert.Equal(status, response.StatusCode);
            if (code is not null) Assert.Equal(code, await Code(response));
        }

        await Refused(HttpStatusCode.UnsupportedMediaType, null, "question=q", "application/x-www-form-urlencoded");
        await Refused(HttpStatusCode.BadRequest, "invalid_body", "{");
        await Refused(HttpStatusCode.BadRequest, "invalid_body", "null");
        await Refused(HttpStatusCode.BadRequest, "invalid_body", new { id = "not-a-uuid", question = "q" });
        await Refused(HttpStatusCode.BadRequest, "invalid_body", new { question = "q" });
        await Refused(HttpStatusCode.BadRequest, "invalid_body", new { id = Guid.NewGuid(), question = "  " });
        await Refused(HttpStatusCode.BadRequest, "question_too_long", new { id = Guid.NewGuid(), question = "01234567890" });
        Assert.Equal(0, await host.DbAsync(db => db.Conversations.CountAsync()));

        using (var first = await host.AskAsync(conversation, Guid.NewGuid(), "q")) await ConversationTestHost.EventsAsync(first);
        await Refused(HttpStatusCode.Conflict, "conversation_full", new { id = Guid.NewGuid(), question = "q" });
        using var notAnId = await host.SendAsync(HttpMethod.Get, "/not-a-uuid");
        Assert.Equal(HttpStatusCode.NotFound, notAnId.StatusCode);
    }

    [Fact]
    public async Task A_caller_who_is_nobody_in_particular_is_refused_and_so_is_another_site()
    {
        await using var host = await ConversationTestHost.StartAsync();
        using (var anonymous = await host.SendAsync(HttpMethod.Get, "", user: null)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        // Signed in, but with no claim that says who: never a conversation shared by all such callers.
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, "", null), (HttpMethod.Get, $"/{Guid.NewGuid()}", null), (HttpMethod.Delete, $"/{Guid.NewGuid()}", null),
                     (HttpMethod.Post, $"/{Guid.NewGuid()}/turns", new { id = Guid.NewGuid(), question = "q" }),
                     (HttpMethod.Post, $"/{Guid.NewGuid()}/turns/{Guid.NewGuid()}/stop", null),
                 })
        {
            using var request = new HttpRequestMessage(method, "/ai/conversations" + path);
            request.Headers.Add("X-Test-Perm", "ask");
            if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
            using var response = await host.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("no_owner", await Code(response));
        }

        using var foreign = new HttpRequestMessage(HttpMethod.Delete, $"/ai/conversations/{Guid.NewGuid()}");
        foreign.Headers.Add("X-Test-Sub", "ada");
        foreign.Headers.Add("Sec-Fetch-Site", "cross-site");
        using var refused = await host.Client.SendAsync(foreign);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task The_routes_require_the_policy_and_read_the_owner_claim_the_host_names()
    {
        await using var host = await ConversationTestHost.StartAsync(o => { o.Policy = "ask"; o.OwnerClaimType = "perm"; });
        using (var without = await host.SendAsync(HttpMethod.Get, "")) Assert.Equal(HttpStatusCode.Forbidden, without.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/ai/conversations/{Guid.NewGuid()}/turns")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { id = Guid.NewGuid(), question = "q" }), System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Test-Perm", "ask");
        using var response = await host.Client.SendAsync(request);
        await ConversationTestHost.EventsAsync(response);

        Assert.Equal("ask", (await host.DbAsync(db => db.Conversations.SingleAsync())).OwnerId);
    }

    [Fact]
    public async Task The_chat_engine_talks_through_the_hosts_model_connection_with_the_turns_before()
    {
        var calls = new List<string>();
        await using var host = await ConversationTestHost.StartAsync(
            services: s => s.AddIyuAI().UseScripted(turn =>
            {
                calls.Add(string.Join(" | ", turn.Messages.Select(m => $"{m.Role}: {m.Text}")));
                return "answer " + calls.Count;
            }),
            engine: b => b.AddChatEngine(o => o.Instructions = "Be brief."));
        var conversation = Guid.NewGuid();

        using (var one = await host.AskAsync(conversation, Guid.NewGuid(), "first"))
        {
            var events = await ConversationTestHost.EventsAsync(one);
            Assert.Equal("answer 1", string.Concat(events.Where(e => e.Name == "delta").Select(e => (string?)e.Data["text"])));
            Assert.Equal("answer 1", (string?)events[^1].Data["text"]);
        }
        using (var two = await host.AskAsync(conversation, Guid.NewGuid(), "second")) await ConversationTestHost.EventsAsync(two);

        Assert.Equal(["system: Be brief. | user: first", "system: Be brief. | user: first | assistant: answer 1 | user: second"], calls);
    }

    [Fact]
    public async Task The_host_does_not_start_without_one_engine_and_its_connection()
    {
        static async Task<string> Refusal(Action<IyuAIConversationsBuilder> engine)
        {
            var ex = await Assert.ThrowsAnyAsync<Exception>(() => ConversationTestHost.StartAsync(engine: engine));
            return ex.Message;
        }

        Assert.Contains("an engine that answers", await Refusal(_ => { }));
        Assert.Contains("one engine, not 2", await Refusal(b => b.AddEngine<ScriptedEngine.Port>().AddEngine<ScriptedEngine.Port>()));
        Assert.Contains("a model connection for the chat engine", await Refusal(b => b.AddChatEngine()));
        Assert.Contains("\"small\"", await Refusal(b => b.AddChatEngine(o => o.Connection = "small")));

        var bare = new ServiceCollection();
        bare.AddIyuAIConversations().AddEngine<ScriptedEngine.Port>();
        await using var provider = bare.BuildServiceProvider();
        var options = Assert.ThrowsAny<Exception>(() => provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ConversationsOptions>>().Value);
        Assert.Contains(nameof(IConversationStore), options.Message);
    }

    [Theory]
    [InlineData("short", "short")]
    [InlineData("  two\r\n lines\t ", "two lines")]
    public void A_title_is_the_question_on_one_line(string question, string title) => Assert.Equal(title, ConversationService.TitleOf(question));

    [Fact]
    public void A_long_title_is_cut_without_splitting_a_character()
    {
        Assert.Equal(new string('x', 79) + "…", ConversationService.TitleOf(new string('x', 81)));
        var emoji = ConversationService.TitleOf(new string('x', 78) + "😀😀");
        Assert.Equal(new string('x', 78) + "…", emoji);
        Assert.True(emoji.Length <= ConversationService.TitleLength);
    }
}
