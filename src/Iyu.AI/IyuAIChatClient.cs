using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Iyu.AI;

/// <summary>
/// The host's model connection: the provider's client under the host's policy. It fills what a call leaves unset (output limit,
/// reasoning effort), gives every call the same time limit, takes the purpose mark off before the provider sees it, and turns an
/// answer nobody can use into an <see cref="AIAnswerException"/>.
/// </summary>
internal sealed class IyuAIChatClient(IChatClient provider, IyuAIOptions options) : DelegatingChatClient(provider)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var purpose = IyuAI.PurposeOf(chatOptions);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.Timeout);

        ChatResponse response;
        try
        {
            response = await base.GetResponseAsync(messages, Apply(chatOptions), limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw TimedOut(purpose, ex);
        }
        catch (AIAnswerException ex) when (ex.Purpose is null && purpose is not null)
        {
            throw WithPurpose(ex, purpose);
        }

        Check(purpose, response.FinishReason, Said(response.Messages.SelectMany(m => m.Contents)));
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var purpose = IyuAI.PurposeOf(chatOptions);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.Timeout);

        var said = false;
        ChatFinishReason? finish = null;
        await using var updates = base.GetStreamingResponseAsync(messages, Apply(chatOptions), limit.Token).GetAsyncEnumerator(limit.Token);
        while (true)
        {
            try
            {
                if (!await updates.MoveNextAsync().ConfigureAwait(false))
                    break;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw TimedOut(purpose, ex);
            }
            catch (AIAnswerException ex) when (ex.Purpose is null && purpose is not null)
            {
                throw WithPurpose(ex, purpose);
            }

            var update = updates.Current;
            said |= Said(update.Contents);
            finish = update.FinishReason ?? finish;
            yield return update;
        }

        // A streamed answer is judged when it ends: the caller has what came, and learns here that it was cut off or empty.
        Check(purpose, finish, said);
    }

    private ChatOptions Apply(ChatOptions? given)
    {
        var applied = given?.Clone() ?? new ChatOptions();
        applied.MaxOutputTokens ??= options.MaxOutputTokens;
        if (applied.Reasoning is null && options.ReasoningEffort is { } effort)
            applied.Reasoning = new ReasoningOptions { Effort = effort };
        // The scripted client is the one provider that reads the mark (it answers by purpose); no model service is sent it.
        if (InnerClient is not ScriptedChatClient && applied.AdditionalProperties is { } extra && extra.Remove(IyuAI.PurposeKey) && extra.Count == 0)
            applied.AdditionalProperties = null;
        return applied;
    }

    private static bool Said(IEnumerable<AIContent> contents) =>
        contents.Any(c => c is FunctionCallContent || c is TextContent { Text.Length: > 0 } text && !string.IsNullOrWhiteSpace(text.Text));

    private static void Check(string? purpose, ChatFinishReason? finish, bool said)
    {
        if (finish == ChatFinishReason.Length)
            throw new AIAnswerException(AIAnswerException.Truncated, purpose, finish, $"The answer{For(purpose)} stopped at the output limit.");
        if (!said)
            throw new AIAnswerException(AIAnswerException.Empty, purpose, finish, $"The answer{For(purpose)} was empty (finish reason: {finish?.Value ?? "none"}).");
    }

    private AIAnswerException TimedOut(string? purpose, Exception inner) =>
        new(AIAnswerException.TimedOut, purpose, null, $"The answer{For(purpose)} took longer than {options.Timeout}.", inner);

    // A provider raises its refusal without the purpose, which is taken off before the call reaches it; it is put back here.
    private static AIAnswerException WithPurpose(AIAnswerException ex, string purpose) =>
        new(ex.Code, purpose, ex.FinishReason, $"{ex.Message.TrimEnd('.')} (for '{purpose}').", ex.InnerException ?? ex);

    private static string For(string? purpose) => purpose is null ? "" : $" for '{purpose}'";
}
