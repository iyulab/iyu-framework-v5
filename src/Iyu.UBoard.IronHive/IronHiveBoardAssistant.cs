using System.Text.Json;
using IronHive.Agent.ErrorRecovery;
using IronHive.Agent.Loop;
using Iyu.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Iyu.UBoard.IronHive;

/// <summary>
/// <see cref="IBoardAssistant"/> over <c>IronHive.Agent</c>: the loop runs here, the model is the host's <c>Iyu.AI</c> connection, and
/// the tools the caller declared are offered to the model as tools only the caller can run — so an answer is either the model's words
/// or the tool calls the screen now has to make.
/// </summary>
/// <remarks>
/// The output limit, reasoning effort and time limit are the connection's policy, the same for every feature of the host. Each call is
/// marked with the purpose <c>"board-assistant"</c>.
/// </remarks>
internal sealed class IronHiveBoardAssistant([FromKeyedServices(IyuAI.ServiceKey)] IChatClient chat) : IBoardAssistant
{
    /// <summary>The purpose every call of the board assistant carries.</summary>
    internal const string Purpose = "board-assistant";

    // The conversation travels as the messages of Microsoft.Extensions.AI in the wire shape that library gives them.
    private static readonly JsonSerializerOptions Wire = AIJsonUtilities.DefaultOptions;

    // Marks the board's message: given to the model first on every call, written fresh by the route, never returned in the history.
    private const string ContextMark = "iyu.uboard.board";

    public async Task<BoardAssistantAnswer> TakeTurnAsync(BoardAssistantTurn turn, CancellationToken cancellationToken = default)
    {
        var agent = new AgentOptions
        {
            SystemPrompt = turn.System,
            Tools = [.. turn.Tools.Select(t => AIFunctionFactory.CreateDeclaration(t.Name, t.Description, t.Schema))],
        };
        var loop = new AgentLoop(new Purposed(chat).AsBuilder().UseFunctionInvocation().Build(), agent);

        List<ChatMessage> history;
        try
        {
            history = [.. turn.History.Select(m => m.Deserialize<ChatMessage>(Wire) ?? throw new JsonException("an empty message"))];
        }
        catch (JsonException ex)
        {
            throw new BoardAssistantException(BoardAssistantException.BadRequest, "the history is not a conversation this assistant gave", ex);
        }

        if (HistoryProblem(history, turn) is { } problem)
            throw new BoardAssistantException(BoardAssistantException.BadRequest, $"the history is not a conversation this assistant gave: {problem}");

        // The board goes first, as a message the connection's guard reads: people who may edit the board wrote it.
        var context = new ChatMessage(ChatRole.User, turn.Context) { AdditionalProperties = new() { [ContextMark] = true } };
        loop.InitializeHistory([context, .. history]);
        try
        {
            if (turn.Results is not null)
                loop.InitializeHistory([.. loop.History, new ChatMessage(ChatRole.Tool, [.. turn.Results.Select(r => new FunctionResultContent(r.CallId, r.Output))])]);

            // The screen ended the turn itself: the results it owes are recorded with the words it said, and the model is not asked again.
            if (turn.Final is not null)
            {
                loop.InitializeHistory([.. loop.History, new ChatMessage(ChatRole.Assistant, turn.Final)]);
                return new BoardAssistantAnswer(BoardAssistantAnswer.Completed, turn.Final, [], Conversation(loop));
            }

            TurnRecord? record = null;
            await foreach (var chunk in turn.Message is { } message ? loop.RunStreamingAsync(message, cancellationToken) : loop.ContinueStreamingAsync(cancellationToken))
                record = chunk.Turn ?? record;

            return new BoardAssistantAnswer(
                record?.StopReason.ToString() ?? BoardAssistantAnswer.Completed,
                record?.Content,
                [.. (record?.ToolCalls ?? []).Select(c => new BoardToolCall(c.CallId ?? throw new InvalidOperationException("the model asked for a tool without an id for the call"), c.ToolName, c.Arguments))],
                Conversation(loop),
                record?.Usage is { } usage ? JsonSerializer.SerializeToElement(usage, Wire) : null);
        }
        catch (AIAnswerException ex)
        {
            // The connection's own reading: blocked by its guard, empty, cut off at the limit, or past the time limit.
            throw new BoardAssistantException(ex.Code switch
            {
                AIAnswerException.Blocked => "guard",
                AIAnswerException.TimedOut => "timeout",
                AIAnswerException.Truncated => "contextlimit",
                _ => ex.Code,
            }, "the model could not answer a turn", ex);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or BoardAssistantException))
        {
            // The kind the agent's own classifier found; what the service said (it may name the service) stays with the host.
            var kind = new ErrorRecoveryService(new ErrorRecoveryConfig(), []).AnalyzeException(ex, "turn").Error.Category.ToString().ToLowerInvariant();
            throw new BoardAssistantException(kind, "the model could not answer a turn", ex);
        }
    }

    // Marks every call the loop makes with the board assistant's purpose, for the connection's refusals and a scripted model.
    private sealed class Purposed(IChatClient inner) : DelegatingChatClient(inner)
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            base.GetResponseAsync(messages, Mark(options), cancellationToken);

        public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            base.GetStreamingResponseAsync(messages, Mark(options), cancellationToken);

        private static ChatOptions Mark(ChatOptions? options) => (options?.Clone() ?? new ChatOptions()).WithPurpose(Purpose);

        // The connection is the host's; the assistant does not dispose it.
        protected override void Dispose(bool disposing)
        {
        }
    }

    // The page hands the conversation back, so it is read as untrusted: the instructions are the route's alone, every tool call is answered
    // once and right after it, nothing answers a call that was not made, and only the turn that carries results may find calls still open
    // at the end — exactly the ones it answers.
    private static string? HistoryProblem(IReadOnlyList<ChatMessage> history, BoardAssistantTurn turn)
    {
        var open = new List<string>();
        foreach (var message in history)
        {
            if (message.Role == ChatRole.System) return "it holds instructions";
            if (message.Role == ChatRole.Tool)
            {
                foreach (var result in message.Contents.OfType<FunctionResultContent>())
                    if (!open.Remove(result.CallId)) return "a result answers no open call";
                continue;
            }

            if (open.Count > 0) return "a call is left without its result";
            if (message.Role == ChatRole.Assistant)
            {
                foreach (var call in message.Contents.OfType<FunctionCallContent>())
                {
                    if (open.Contains(call.CallId)) return "a call is made twice";
                    open.Add(call.CallId);
                }
            }
            else if (message.Role != ChatRole.User) return "a message has a role this conversation does not have";
        }

        if (turn.Results is null) return open.Count == 0 ? null : "a call is left without its result";
        var answered = turn.Results.Select(r => r.CallId).ToList();
        return answered.Count == open.Count && answered.Distinct(StringComparer.Ordinal).Count() == open.Count && answered.All(open.Contains)
            ? null
            : "the results do not answer exactly the open calls";
    }

    private static List<JsonElement> Conversation(IAgentLoop loop) =>
        [.. loop.History.Where(m => m.Role != ChatRole.System && m.AdditionalProperties?.ContainsKey(ContextMark) != true).Select(m => JsonSerializer.SerializeToElement(m, Wire))];
}
