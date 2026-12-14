using Microsoft.Extensions.AI;

namespace Iyu.AI;

/// <summary>
/// The model service answered, but not with something a caller can use. Thrown by the host's model connection, so every feature
/// reads an empty or a cut-off answer the same way instead of each deciding what an empty string means.
/// </summary>
/// <remarks>The message names the purpose and what went wrong, never the service's address or the text of the conversation.</remarks>
public sealed class AIAnswerException : Exception
{
    /// <summary>The answer held no text and asked for no tool.</summary>
    public const string Empty = "empty";

    /// <summary>The answer stopped at the output limit, so what it holds is cut off.</summary>
    public const string Truncated = "truncated";

    /// <summary>The call took longer than <see cref="IyuAIOptions.Timeout"/>.</summary>
    public const string TimedOut = "timed_out";

    /// <summary>
    /// The provider's guard refused the request or the answer. What it matched stays on the inner exception, for the host's log: it
    /// may be the very text the guard exists to keep out.
    /// </summary>
    public const string Blocked = "blocked";

    /// <summary>
    /// The connection has no model service to reach: the endpoint the host reads when the call is made is missing, or is one the
    /// provider does not accept. Nothing was sent. The message names which, never the address or the key.
    /// </summary>
    public const string NotConfigured = "not_configured";

    /// <summary>Creates the exception.</summary>
    public AIAnswerException(string code, string? purpose, ChatFinishReason? finishReason, string message, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        Purpose = purpose;
        FinishReason = finishReason;
    }

    /// <summary><see cref="Empty"/>, <see cref="Truncated"/>, <see cref="TimedOut"/>, <see cref="Blocked"/> or <see cref="NotConfigured"/>.</summary>
    public string Code { get; }

    /// <summary>What the call was for, as the caller marked it with <see cref="IyuAI.WithPurpose"/>; <see langword="null"/> when unmarked.</summary>
    public string? Purpose { get; }

    /// <summary>Why the service says it stopped, when it said.</summary>
    public ChatFinishReason? FinishReason { get; }
}
