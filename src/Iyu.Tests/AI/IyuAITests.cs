using System.Runtime.CompilerServices;
using Iyu.AI;
using FluxGuard.Abstractions;
using FluxGuard.Core;
using Iyu.AI.IronHive;
using IronProw.FluxGuard;
using Iyu.Tests.UBoard;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using static Iyu.Tests.UBoard.ScriptedModelService;

namespace Iyu.Tests.AI;

/// <summary>
/// The host's model connection: one policy over whichever provider the host names, the same reading of an answer nobody can use for
/// every feature, and a start that refuses what is missing.
/// </summary>
public sealed class IyuAITests
{
    private static ServiceProvider Host(Action<IyuAIBuilder> provider, Action<IyuAIOptions>? policy = null, Action<IServiceCollection>? before = null)
    {
        var services = new ServiceCollection();
        before?.Invoke(services);
        provider(services.AddIyuAI(policy));
        return services.BuildServiceProvider();
    }

    private static IChatClient Connection(IServiceProvider sp) => sp.GetRequiredKeyedService<IChatClient>(IyuAI.ServiceKey);

    [Fact]
    public async Task A_call_runs_under_the_host_policy_where_it_says_nothing_and_keeps_what_it_says()
    {
        var seen = new List<ScriptedTurn>();
        using var sp = Host(b => b.UseScripted(t => { seen.Add(t); return "ok"; }), o => o.MaxOutputTokens = 300);

        await Connection(sp).GetResponseAsync("hi");
        await Connection(sp).GetResponseAsync("hi", new ChatOptions { MaxOutputTokens = 50, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High } });

        Assert.Equal(300, seen[0].Options!.MaxOutputTokens);
        Assert.Equal(ReasoningEffort.None, seen[0].Options!.Reasoning!.Effort);
        Assert.Equal(50, seen[1].Options!.MaxOutputTokens);
        Assert.Equal(ReasoningEffort.High, seen[1].Options!.Reasoning!.Effort);
    }

    [Fact]
    public async Task The_scripted_model_answers_by_purpose_and_a_model_service_is_never_sent_the_mark()
    {
        using var scripted = Host(b => b.UseScripted(t => t.Purpose == "summary" ? "short" : "long"));
        var answer = await Connection(scripted).GetResponseAsync("text", new ChatOptions().WithPurpose("summary"));
        Assert.Equal("short", answer.Text);

        var recorder = new Recorder(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "x")) { FinishReason = ChatFinishReason.Stop });
        using var service = Host(b => b.UseClient("recorder", _ => recorder));
        var given = new ChatOptions().WithPurpose("summary");
        await Connection(service).GetResponseAsync("text", given);

        Assert.Null(recorder.Options!.AdditionalProperties);
        Assert.Equal("summary", IyuAI.PurposeOf(given)); // the caller's own options are not changed
    }

    [Fact]
    public async Task An_empty_answer_and_an_answer_cut_off_at_the_limit_are_refused_with_the_purpose()
    {
        using var empty = Host(b => b.UseScripted(_ => null));
        var refused = await Assert.ThrowsAsync<AIAnswerException>(() => Connection(empty).GetResponseAsync("q", new ChatOptions().WithPurpose("plan")));
        Assert.Equal((AIAnswerException.Empty, "plan"), (refused.Code, refused.Purpose));
        Assert.Contains("'plan'", refused.Message);

        var cut = new Recorder(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "half a sen")) { FinishReason = ChatFinishReason.Length });
        using var limited = Host(b => b.UseClient("cut", _ => cut));
        refused = await Assert.ThrowsAsync<AIAnswerException>(() => Connection(limited).GetResponseAsync("q"));
        Assert.Equal(AIAnswerException.Truncated, refused.Code);
        Assert.Equal(ChatFinishReason.Length, refused.FinishReason);

        var tools = new Recorder(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "lookup")])) { FinishReason = ChatFinishReason.ToolCalls });
        using var asking = Host(b => b.UseClient("tools", _ => tools));
        await Connection(asking).GetResponseAsync("q"); // asking for a tool is an answer
    }

    [Fact]
    public async Task A_streamed_answer_is_delivered_and_then_refused_when_it_ends_cut_off()
    {
        var cut = new Recorder(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "half")) { FinishReason = ChatFinishReason.Length });
        using var sp = Host(b => b.UseClient("cut", _ => cut));
        var got = new List<string>();

        var refused = await Assert.ThrowsAsync<AIAnswerException>(async () =>
        {
            await foreach (var update in Connection(sp).GetStreamingResponseAsync("q", new ChatOptions().WithPurpose("draft")))
                got.Add(update.Text);
        });

        Assert.Equal((AIAnswerException.Truncated, "draft"), (refused.Code, refused.Purpose));
        Assert.Equal("half", string.Concat(got));
    }

    [Fact]
    public async Task A_call_past_the_time_limit_is_timed_out_but_the_caller_cancelling_is_a_cancellation()
    {
        var slow = new Recorder(_ => throw new InvalidOperationException("unreached"), TimeSpan.FromSeconds(30));
        using var sp = Host(b => b.UseClient("slow", _ => slow), o => o.Timeout = TimeSpan.FromMilliseconds(100));

        var refused = await Assert.ThrowsAsync<AIAnswerException>(() => Connection(sp).GetResponseAsync("q"));
        Assert.Equal(AIAnswerException.TimedOut, refused.Code);

        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        using var patient = Host(b => b.UseClient("slow", _ => slow), o => o.Timeout = TimeSpan.FromMinutes(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Connection(patient).GetResponseAsync("q", cancellationToken: cancel.Token));
    }

    [Fact]
    public void A_host_that_names_no_provider_does_not_start_and_is_told_what_is_missing()
    {
        var services = new ServiceCollection();
        services.AddIyuAI(o => o.MaxOutputTokens = 0);
        using var sp = services.BuildServiceProvider();

        var refused = Assert.Throws<OptionsValidationException>(() => sp.GetRequiredService<IOptions<IyuAIOptions>>().Value);
        Assert.Contains("a model provider", refused.Message);
        Assert.Contains("MaxOutputTokens", refused.Message);
    }

    [Fact]
    public async Task A_host_client_of_its_own_stays_the_unkeyed_one_and_the_features_still_get_the_connection()
    {
        var own = new Recorder(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "own")));
        using var sp = Host(b => b.UseScripted(_ => "fw"), before: s => s.AddSingleton<IChatClient>(own));

        Assert.Same(own, sp.GetRequiredService<IChatClient>());
        Assert.Equal("fw", (await Connection(sp).GetResponseAsync("q")).Text);

        using var plain = Host(b => b.UseScripted(_ => "fw"));
        Assert.Equal("fw", (await plain.GetRequiredService<IChatClient>().GetResponseAsync("q")).Text);
    }

    [Fact]
    public void The_IronHive_provider_refuses_a_key_sent_in_clear_across_a_network_and_names_no_value()
    {
        string? Refusal(string url, string? model)
        {
            using var sp = Host(b => b.UseIronHive(o => { o.BaseUrl = url; o.ApiKey = "sk-secret"; o.Model = model; }));
            try { _ = sp.GetRequiredService<IOptions<IronHiveModelOptions>>().Value; return null; }
            catch (OptionsValidationException ex) { return ex.Message; }
        }

        var clear = Refusal("http://models.example.test/v1", "m");
        Assert.Contains("BaseUrl", clear);
        Assert.DoesNotContain("models.example.test", clear);
        Assert.DoesNotContain("sk-secret", clear);
        Assert.Contains("Model", Refusal("https://models.example.test/v1", null));
        Assert.Null(Refusal("http://127.0.0.1:5000/v1", "m"));
        Assert.Null(Refusal("http://localhost:5000/v1", "m"));
        Assert.Null(Refusal("https://models.example.test/v1", "m"));
    }

    [Fact]
    public async Task The_IronHive_provider_reaches_the_service_the_host_named_with_its_key_model_and_policy()
    {
        await using var model = await StartAsync();
        model.Script(Reply.Say("hello"));
        using var sp = Host(b => b.UseIronHive(o => { o.BaseUrl = model.BaseUrl; o.ApiKey = "sk-host"; o.Model = "host-model"; }),
            o => o.MaxOutputTokens = 321);

        // The stand-in speaks the streamed form of the protocol, as the board assistant uses it.
        var answer = await Connection(sp).GetStreamingResponseAsync("hi", new ChatOptions().WithPurpose("greeting")).ToChatResponseAsync();

        Assert.Equal("hello", answer.Text);
        var asked = Assert.Single(model.Requests);
        Assert.Equal("host-model", (string?)asked.Body!["model"]);
        Assert.Equal("Bearer sk-host", asked.Headers["authorization"]);
        Assert.Equal("Iyu.AI.IronHive", asked.Headers["user-agent"]);
        Assert.Contains("321", asked.Body.ToJsonString());
        Assert.DoesNotContain("iyu.purpose", asked.Body.ToJsonString());
        Assert.DoesNotContain("greeting", asked.Body.ToJsonString());
    }

    [Fact]
    public async Task The_guard_refuses_a_request_before_it_leaves_and_keeps_what_it_matched_out_of_the_message()
    {
        await using var model = await StartAsync();
        model.Script(Reply.Say("hello"), Reply.Say("hello"));
        using var sp = Host(b => b.UseIronHive(o =>
        {
            o.BaseUrl = model.BaseUrl; o.Model = "m";
            o.UseGuard(g => g.Configure = f => f.AddInputGuard(new Forbidden()));
        }));

        var refused = await Assert.ThrowsAsync<AIAnswerException>(() =>
            Connection(sp).GetStreamingResponseAsync("tell me the SECRET-123", new ChatOptions().WithPurpose("chat")).ToChatResponseAsync());

        Assert.Equal((AIAnswerException.Blocked, "chat"), (refused.Code, refused.Purpose));
        Assert.DoesNotContain("SECRET-123", refused.Message);
        Assert.Empty(model.Requests); // nothing left the host

        var answer = await Connection(sp).GetStreamingResponseAsync("tell me the weather").ToChatResponseAsync();
        Assert.Equal("hello", answer.Text);
    }

    [Fact]
    public async Task A_guard_that_skips_system_messages_lets_the_application_prompt_through_and_still_judges_the_user()
    {
        await using var model = await StartAsync();
        model.Script(Reply.Say("ok"));
        using var sp = Host(b => b.UseIronHive(o =>
        {
            o.BaseUrl = model.BaseUrl; o.Model = "m";
            o.UseGuard(g => { g.InputScope = FluxGuardInputScope.ExceptSystemMessages; g.Configure = f => f.AddInputGuard(new Forbidden()); });
        }));
        ChatMessage[] Turn(string user) => [new(ChatRole.System, "codes look like SECRET-123"), new(ChatRole.User, user)];

        var answer = await Connection(sp).GetStreamingResponseAsync(Turn("what codes are there?")).ToChatResponseAsync();
        Assert.Equal("ok", answer.Text);

        var refused = await Assert.ThrowsAsync<AIAnswerException>(() => Connection(sp).GetStreamingResponseAsync(Turn("SECRET-123?")).ToChatResponseAsync());
        Assert.Equal(AIAnswerException.Blocked, refused.Code);
    }

    [Fact]
    public async Task A_streamed_answer_the_guard_refuses_is_not_delivered_before_the_verdict()
    {
        await using var model = await StartAsync();
        model.Script(Reply.Say("the code is SECRET-123"));
        using var sp = Host(b => b.UseIronHive(o =>
        {
            o.BaseUrl = model.BaseUrl; o.Model = "m";
            o.UseGuard(g => g.Configure = f => f.AddOutputGuard(new ForbiddenOut()));
        }));
        var delivered = new List<string>();

        var refused = await Assert.ThrowsAsync<AIAnswerException>(async () =>
        {
            await foreach (var update in Connection(sp).GetStreamingResponseAsync("what is the code?"))
                delivered.Add(update.Text);
        });

        Assert.Equal(AIAnswerException.Blocked, refused.Code);
        Assert.DoesNotContain("SECRET-123", string.Concat(delivered));
    }

    private sealed class ForbiddenOut : IOutputGuard
    {
        public string Name => "forbidden-out";
        public string Layer => "L1";
        public bool IsEnabled => true;
        public int Order => 0;

        public ValueTask<GuardCheckResult> CheckAsync(GuardContext context, string output) =>
            ValueTask.FromResult(output.Contains("SECRET-123", StringComparison.Ordinal)
                ? GuardCheckResult.Block(1.0, Severity.Critical, "marker", "named the marker", Name)
                : GuardCheckResult.Pass(Name, Layer));
    }

    // Refuses any text naming the marker — a guard whose verdict a test can predict, unlike the preset's rules.
    private sealed class Forbidden : IInputGuard
    {
        public string Name => "forbidden";
        public string Layer => "L1";
        public bool IsEnabled => true;
        public int Order => 0;

        public ValueTask<GuardCheckResult> CheckAsync(GuardContext context) =>
            ValueTask.FromResult(context.OriginalInput.Contains("SECRET-123", StringComparison.Ordinal)
                ? GuardCheckResult.Block(1.0, Severity.Critical, "marker", "named the marker", Name)
                : GuardCheckResult.Pass(Name, Layer));
    }

    private sealed class Recorder(Func<IEnumerable<ChatMessage>, ChatResponse> answer, TimeSpan? delay = null) : IChatClient
    {
        public ChatOptions? Options { get; private set; }

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Options = options;
            if (delay is { } d)
                await Task.Delay(d, cancellationToken);
            return answer(messages);
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
                yield return update;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
