using System.Text;
using Microsoft.Extensions.AI;

namespace Iyu.AI.Conversations;

/// <summary>Settings of the engine that just talks.</summary>
public sealed class ChatEngineOptions
{
    /// <summary>What the model is told before the conversation: who it is for, what it should and should not answer. Unset, nothing.</summary>
    public string? Instructions { get; set; }

    /// <summary>The <c>AddIyuAI(name, …)</c> connection it talks through; unset, the host's own.</summary>
    public string? Connection { get; set; }

    /// <summary>
    /// Whether the model is also given the turns another engine answered. Off unless set: in a host with several engines, another
    /// engine's answer may hold what it read from the application's data, and this engine's connection may not be one that is to see it.
    /// Off, the model is given the turns this engine answered, and nothing of the others — not their questions either.
    /// </summary>
    public bool IncludeOtherEngines { get; set; }
}

/// <summary>Talks: what it has said in the conversation so far and the question go to the model, and its answer is streamed as it is written.</summary>
internal sealed class ChatConversationEngine(IChatClient client, ChatEngineOptions options) : IConversationEngine
{
    /// <summary>The purpose its calls are marked with (<see cref="IyuAI.WithPurpose"/>).</summary>
    internal const string Purpose = "conversation";

    public string Name => "chat";

    public async Task<ConversationAnswer> AnswerAsync(ConversationQuestion question, IConversationProgress progress, CancellationToken cancellationToken)
    {
        var messages = new List<ChatMessage>();
        if (!string.IsNullOrWhiteSpace(options.Instructions)) messages.Add(new(ChatRole.System, options.Instructions));
        foreach (var turn in question.Earlier.Where(t => options.IncludeOtherEngines || t.Engine == Name))
        {
            messages.Add(new(ChatRole.User, turn.Question));
            messages.Add(new(ChatRole.Assistant, turn.Text));
        }
        messages.Add(new(ChatRole.User, question.Text));

        var said = new StringBuilder();
        await foreach (var update in client.GetStreamingResponseAsync(messages, new ChatOptions().WithPurpose(Purpose), cancellationToken))
        {
            if (update.Text is not { Length: > 0 } text) continue;
            said.Append(text);
            progress.Delta(text);
        }
        return new ConversationAnswer(said.ToString());
    }
}
