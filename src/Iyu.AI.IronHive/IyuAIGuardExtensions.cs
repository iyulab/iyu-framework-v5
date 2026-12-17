using System.Runtime.CompilerServices;
using FluxGuard;
using FluxGuard.Core;
using IronProw.Core;
using IronProw.FluxGuard;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Iyu.AI.IronHive;

/// <summary>Puts a guard in front of a model connection, whichever provider it uses.</summary>
public static class IyuAIGuardExtensions
{
    /// <summary>
    /// Runs FluxGuard on every request of this connection before it reaches the provider and on every answer before it returns — the
    /// Standard preset (in-process pattern rules, no network), adjusted by <paramref name="configure"/>. A refusal is
    /// <see cref="AIAnswerException"/> <see cref="AIAnswerException.Blocked"/>.
    /// </summary>
    /// <remarks>
    /// The guard belongs to the connection, not to its provider: a scripted model or a client of the host's own is judged as a model
    /// service is, so what the guard refuses can be tested without one. Called again, it adjusts the same guard; a request is judged once.
    /// </remarks>
    public static IyuAIBuilder UseGuard(this IyuAIBuilder builder, Action<IronHiveGuardOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var name = builder.Name;
        if (configure is not null)
            builder.Services.Configure(name, configure);
        return builder.Wrap("guard", (sp, provider) => new GuardedConnection(provider, sp.GetRequiredService<IOptionsMonitor<IronHiveGuardOptions>>().Get(name)));
    }
}

// The gateway's own guarded client in front of the provider, its refusal read as AIAnswerException.
internal sealed class GuardedConnection(IChatClient provider, IronHiveGuardOptions options) : DelegatingChatClient(Guard(provider, options))
{
    private static GuardedChatClient Guard(IChatClient provider, IronHiveGuardOptions options)
    {
        var rules = FluxGuardBuilder.Create().WithPreset(GuardPreset.Standard);
        options.Configure?.Invoke(rules);
        return new GuardedChatClient(provider, new FluxGuardGuard(rules.Build(), options.FailMode, options.FlaggedAction, options.InputScope), options.StreamingOutput);
    }

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        }
        catch (GuardException ex)
        {
            throw Blocked(ex);
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var updates = base.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            try
            {
                if (!await updates.MoveNextAsync().ConfigureAwait(false))
                    yield break;
            }
            catch (GuardException ex)
            {
                throw Blocked(ex);
            }

            yield return updates.Current;
        }
    }

    // The reason names what the guard matched — possibly the text it exists to keep out — so it stays on the inner exception.
    private static AIAnswerException Blocked(GuardException ex) =>
        new(AIAnswerException.Blocked, null, null, "The connection's guard refused the call.", ex);
}
