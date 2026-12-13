using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Iyu.AI;

/// <summary>One call as the scripted client sees it.</summary>
/// <param name="Purpose">What the call is for, as marked with <see cref="IyuAI.WithPurpose"/>; <see langword="null"/> when unmarked.</param>
/// <param name="Messages">The conversation sent.</param>
/// <param name="Options">The options the call runs under, the host's policy applied.</param>
public sealed record ScriptedTurn(string? Purpose, IReadOnlyList<ChatMessage> Messages, ChatOptions? Options)
{
    /// <summary>The text of the last user message, or an empty string.</summary>
    public string LastUserText => Messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";
}

/// <summary>
/// A model that answers by script, for tests and for running an application without a model service. The same turn always gets
/// the same answer; a <see langword="null"/> answer is an empty one, so the empty-answer path can be tested too.
/// </summary>
internal sealed class ScriptedChatClient(Func<ScriptedTurn, string?> answer) : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = answer(new ScriptedTurn(IyuAI.PurposeOf(options), [.. messages], options));
        var reply = new ChatMessage(ChatRole.Assistant, text ?? "");
        return Task.FromResult(new ChatResponse(reply) { FinishReason = ChatFinishReason.Stop, ModelId = "scripted" });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        foreach (var update in response.ToChatResponseUpdates())
            yield return update;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}
