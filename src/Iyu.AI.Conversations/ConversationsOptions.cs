namespace Iyu.AI.Conversations;

/// <summary>Settings of the conversation layer.</summary>
public sealed class ConversationsOptions
{
    /// <summary>The authorization policy the routes require; unset, any signed-in caller.</summary>
    public string? Policy { get; set; }

    /// <summary>
    /// The claim that says whose a conversation is. Unset, the caller's subject: <c>ClaimTypes.NameIdentifier</c>, or <c>sub</c>. A
    /// caller without it is refused — there is no conversation that belongs to nobody in particular.
    /// </summary>
    public string? OwnerClaimType { get; set; }

    /// <summary>
    /// The authorization policy that opens the operator's routes — every owner's questions, answers and what ran to make them. Unset,
    /// those routes are not mapped: what people asked may be personal, so who reads it is for the host to name.
    /// </summary>
    public string? OperatorPolicy { get; set; }

    /// <summary>The longest reason a rating may carry, in characters.</summary>
    public int MaxRatingReasonLength { get; set; } = 1000;

    /// <summary>The longest one turn may take before it ends as failed. A turn still unfinished after this was lost with its host.</summary>
    public TimeSpan TurnTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The longest question, in characters.</summary>
    public int MaxQuestionLength { get; set; } = 4000;

    /// <summary>The most turns one conversation holds; the next question needs a new one.</summary>
    public int MaxTurns { get; set; } = 200;

    /// <summary>How many earlier turns an engine is given. Zero gives none.</summary>
    public int HistoryTurns { get; set; } = 10;

    /// <summary>
    /// How long a conversation its owner deleted is kept before it is removed. It is out of the owner's sight at once; until it is
    /// removed, what was asked and answered is still in the tables. Zero removes it at once.
    /// </summary>
    public TimeSpan KeepDeleted { get; set; } = TimeSpan.FromDays(30);
}
