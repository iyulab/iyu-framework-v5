namespace Iyu.AI.Conversations.EntityFrameworkCore;

/// <summary>
/// One conversation, as the application's own table holds it. The table needs a key on <see cref="Id"/> and an index over
/// (<see cref="OwnerId"/>, <see cref="LastAskedAt"/>) for the list.
/// </summary>
/// <remarks>
/// A generated entity keyed by a <c>Guid</c> named <c>Id</c> implements this as it is. One that keeps its users' ids as something other
/// than text implements <see cref="OwnerId"/> over its own column —
/// <c>string IConversationRow.OwnerId { get => OwnerId.ToString("N"); set => OwnerId = Guid.Parse(value); }</c> — and the store compares
/// it in the type of the column (<c>string</c>, <c>Guid</c>, <c>int</c> or <c>long</c>). Every other member is mapped as the type it has
/// here; the host does not start when one is not.
/// </remarks>
public interface IConversationRow
{
    /// <summary>The conversation's id; the table's key.</summary>
    Guid Id { get; set; }

    /// <summary>Whose it is.</summary>
    string OwnerId { get; set; }

    /// <summary>What a list calls it. At most 80 characters.</summary>
    string Title { get; set; }

    /// <summary>When its last question was asked.</summary>
    DateTimeOffset LastAskedAt { get; set; }

    /// <summary>When its owner deleted it; null while it stands.</summary>
    DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>
/// One question and its answer, as the application's own table holds it. The table needs a key on <see cref="Id"/> and an index over
/// (<see cref="ConversationId"/>, <see cref="AskedAt"/>). A host that opens the operator's routes
/// (<see cref="ConversationsOptions.OperatorPolicy"/>) reads the turns of every conversation by when they were asked, which an index
/// over <see cref="AskedAt"/> alone serves.
/// </summary>
public interface IConversationTurnRow
{
    /// <summary>The turn's id; the table's key.</summary>
    Guid Id { get; set; }

    /// <summary>The conversation it belongs to. The store removes the turns before their conversation, so a foreign key needs no cascade.</summary>
    Guid ConversationId { get; set; }

    /// <summary>What was asked; at most <see cref="ConversationsOptions.MaxQuestionLength"/> characters.</summary>
    string Question { get; set; }

    /// <summary>When it was asked.</summary>
    DateTimeOffset AskedAt { get; set; }

    /// <summary>How the turn stands: one of <see cref="ConversationTurnState"/>, at most 16 characters.</summary>
    string State { get; set; }

    /// <summary>The question as it was understood, when that is not how it was written; at most <see cref="ConversationsOptions.MaxQuestionLength"/> characters.</summary>
    string? ReadAs { get; set; }

    /// <summary>The engine that answered.</summary>
    string? Engine { get; set; }

    /// <summary>The answer's text; no limit.</summary>
    string? Text { get; set; }

    /// <summary>The name of the shape of <see cref="Data"/>.</summary>
    string? Kind { get; set; }

    /// <summary>The structured part of the answer, as JSON text; no limit.</summary>
    string? Data { get; set; }

    /// <summary>The engine's word for how it went, or why the turn failed.</summary>
    string? Outcome { get; set; }

    /// <summary>What only an operator may see, as JSON text; no limit.</summary>
    string? Diagnostics { get; set; }

    /// <summary>When the turn ended; null while it runs.</summary>
    DateTimeOffset? EndedAt { get; set; }

    /// <summary>What the person who asked thought of the answer: one of <see cref="ConversationRating"/>, at most 8 characters; null when they did not say.</summary>
    string? Rating { get; set; }

    /// <summary>Why they rated it so; at most <see cref="ConversationsOptions.MaxRatingReasonLength"/> characters.</summary>
    string? RatingReason { get; set; }
}
