namespace Iyu.AI.Conversations;

/// <summary>One person's conversation.</summary>
/// <param name="Id">The conversation; the page makes the id, with the first question.</param>
/// <param name="OwnerId">Whose it is. Nobody else is shown it.</param>
/// <param name="Title">What a list calls it: the beginning of the first question.</param>
/// <param name="LastAskedAt">When its last question was asked; a list is in this order, the latest first.</param>
public sealed record Conversation(Guid Id, string OwnerId, string Title, DateTimeOffset LastAskedAt);

/// <summary>How a turn is stored. Every turn ends in one of the three ends, whatever happens to the page or the host.</summary>
public static class ConversationTurnState
{
    /// <summary>The answer is being made.</summary>
    public const string Running = "running";

    /// <summary>
    /// The answer is being made by another process than the one the person told to stop, which has yet to hear of it. The routes call
    /// it <see cref="Running"/>.
    /// </summary>
    public const string Stopping = "stopping";

    /// <summary>The engine answered.</summary>
    public const string Completed = "completed";

    /// <summary>The person stopped it. What had been written by then is the answer's text.</summary>
    public const string Stopped = "stopped";

    /// <summary>It ended without an answer; <see cref="ConversationTurn.Outcome"/> says why.</summary>
    public const string Failed = "failed";

    internal static bool IsUnderWay(string state) => state is Running or Stopping;
}

/// <summary>Why a turn failed, beside the codes of <see cref="AIAnswerException"/>.</summary>
public static class ConversationFailure
{
    /// <summary>The turn took longer than <see cref="ConversationsOptions.TurnTimeout"/>.</summary>
    public const string TimedOut = AIAnswerException.TimedOut;

    /// <summary>The host stopped, or was lost, while the answer was being made.</summary>
    public const string Interrupted = "interrupted";

    /// <summary>The engine failed. What happened is in the host's log, not in the answer.</summary>
    public const string Error = "error";
}

/// <summary>A question and its answer: one turn of a conversation.</summary>
/// <param name="Id">The turn; the page makes the id, so a question sent again after a lost connection is answered once.</param>
/// <param name="ConversationId">The conversation it belongs to.</param>
/// <param name="Question">What the person asked, as they wrote it.</param>
/// <param name="AskedAt">When.</param>
/// <param name="State">One of <see cref="ConversationTurnState"/>.</param>
public sealed record ConversationTurn(Guid Id, Guid ConversationId, string Question, DateTimeOffset AskedAt, string State)
{
    /// <summary>
    /// The question as it was understood, when that is not how the person wrote it: a follow-up made to stand on its own
    /// (<see cref="IyuAIConversationsBuilder.RewriteFollowUps"/>). A page shows it, so that a misreading can be seen.
    /// </summary>
    public string? ReadAs { get; init; }

    /// <summary>The engine that answered.</summary>
    public string? Engine { get; init; }

    /// <summary>The answer's text. A failed turn has none: what had been streamed may be what a guard refused.</summary>
    public string? Text { get; init; }

    /// <summary>The name of the shape of <see cref="Data"/>, by which a page picks how to show it; a page that does not know the name shows the text.</summary>
    public string? Kind { get; init; }

    /// <summary>The structured part of the answer, as JSON. The layer stores it and hands it on unread.</summary>
    public string? Data { get; init; }

    /// <summary>The engine's word for how it went, or why the turn failed (<see cref="ConversationFailure"/>, <see cref="AIAnswerException.Code"/>).</summary>
    public string? Outcome { get; init; }

    /// <summary>
    /// What an operator needs to see why the answer is what it is (the statement that ran), as JSON. It is never part of what the
    /// routes give the person who asked.
    /// </summary>
    public string? Diagnostics { get; init; }

    /// <summary>When the turn ended; <see langword="null"/> while it runs.</summary>
    public DateTimeOffset? EndedAt { get; init; }
}
