using System.Security.Claims;
using System.Text.Json;

namespace Iyu.AI.Conversations;

/// <summary>What came of recording a question.</summary>
public enum ConversationBegin
{
    /// <summary>It is recorded, and its turn is to be run.</summary>
    Begun,

    /// <summary>Nothing was recorded: another turn of the conversation is under way.</summary>
    TurnRunning,

    /// <summary>
    /// Nothing was recorded: an id is already held — by anybody, deleted or not — or the conversation that was to have the turn is gone.
    /// </summary>
    IdHeld,
}

/// <summary>
/// Where conversations are kept. <c>Iyu.AI.Conversations.EntityFrameworkCore</c> keeps them in tables of the application's own
/// context; an application that keeps them elsewhere implements this.
/// </summary>
/// <remarks>
/// The store is registered scoped. The end of a turn is written from a scope of its own, after the request that asked may be over, so
/// a store cannot depend on the current request.
/// </remarks>
public interface IConversationStore
{
    /// <summary>The conversations of <paramref name="ownerId"/> that are not deleted and whose title contains <paramref name="search"/> (whatever its case), the last asked first.</summary>
    Task<IReadOnlyList<Conversation>> ListAsync(string ownerId, string? search, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>The conversation, or <see langword="null"/> when there is none, it is deleted, or it is someone else's.</summary>
    Task<Conversation?> FindAsync(Guid id, string ownerId, CancellationToken cancellationToken = default);

    /// <summary>The turns of a conversation, in the order they were asked. The caller has found the conversation first, as its owner's.</summary>
    Task<IReadOnlyList<ConversationTurn>> TurnsAsync(Guid conversationId, CancellationToken cancellationToken = default);

    /// <summary>One turn of a conversation, or <see langword="null"/>.</summary>
    Task<ConversationTurn?> FindTurnAsync(Guid conversationId, Guid turnId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a question. <paramref name="isNew"/> says the conversation is to be made with it, in one step; otherwise its
    /// <see cref="Conversation.LastAskedAt"/> is moved. Of two questions asked in one conversation at once, one is recorded: a store decides
    /// this itself, since the two may reach it through different processes.
    /// </summary>
    Task<ConversationBegin> BeginAsync(Conversation conversation, bool isNew, ConversationTurn turn, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the end of a turn, only if it has none — it is <see cref="ConversationTurnState.Running"/> or
    /// <see cref="ConversationTurnState.Stopping"/> — in one statement, so that of two ends one is kept. Answers whether this one was.
    /// </summary>
    Task<bool> EndAsync(ConversationTurn turn, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes a <see cref="ConversationTurnState.Running"/> turn <see cref="ConversationTurnState.Stopping"/>; one in any other state stays
    /// as it is. The process that runs the turn sees it and ends the turn, with what had been written.
    /// </summary>
    Task RequestStopAsync(Guid conversationId, Guid turnId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes what the person who asked thinks of an answer, or takes it back (<paramref name="rating"/> <see langword="null"/>), only if
    /// the turn has ended. Answers whether it was written. The caller has found the conversation first, as its owner's.
    /// </summary>
    Task<bool> RateAsync(Guid conversationId, Guid turnId, string? rating, string? reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// The turns of every owner that <paramref name="filter"/> lets through, the last asked first — those of conversations their owners
    /// deleted included, until they are removed. For an operator: the routes give it only under <see cref="ConversationsOptions.OperatorPolicy"/>.
    /// </summary>
    Task<IReadOnlyList<ConversationLogEntry>> LogAsync(ConversationLogFilter filter, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>One turn as an operator sees it, whoever asked; <see langword="null"/> when there is none.</summary>
    Task<ConversationLogEntry?> FindLogEntryAsync(Guid turnId, CancellationToken cancellationToken = default);

    /// <summary>Marks the conversation deleted; <see langword="false"/> when there is none, it already is, or it is someone else's.</summary>
    Task<bool> DeleteAsync(Guid id, string ownerId, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Removes the conversations deleted at or before <paramref name="cutoff"/>, with their turns. Answers how many conversations went.</summary>
    Task<int> PurgeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default);
}

/// <summary>What an engine is asked.</summary>
/// <param name="ConversationId">The conversation.</param>
/// <param name="TurnId">The turn being answered.</param>
/// <param name="Text">The question, as the person wrote it.</param>
/// <param name="Caller">
/// Who asks. An engine answers from what this person may see; it runs outside the request, so it cannot read the caller from one.
/// </param>
/// <param name="Earlier">The completed turns before this one, the oldest first, at most <see cref="ConversationsOptions.HistoryTurns"/>.</param>
public sealed record ConversationQuestion(Guid ConversationId, Guid TurnId, string Text, ClaimsPrincipal Caller, IReadOnlyList<ConversationTurn> Earlier)
{
    /// <summary>
    /// The question made to stand on its own, when it leaned on the ones before it and the host rewrites those
    /// (<see cref="IyuAIConversationsBuilder.RewriteFollowUps"/>); otherwise <see langword="null"/>. An engine that does not read
    /// <see cref="Earlier"/> answers this one where there is one.
    /// </summary>
    public string? ReadAs { get; init; }
}

/// <summary>An engine's answer.</summary>
/// <param name="Text">The answer as text. It replaces whatever was streamed on the way.</param>
public sealed record ConversationAnswer(string Text)
{
    /// <summary>The name of the shape of <see cref="Data"/>; <see langword="null"/> for an answer that is only text.</summary>
    public string? Kind { get; init; }

    /// <summary>The structured part, given to the page as it is.</summary>
    public JsonElement? Data { get; init; }

    /// <summary>The engine's word for how it went, for a page or an operator to tell answers apart.</summary>
    public string? Outcome { get; init; }

    /// <summary>What only an operator may see. Stored; never given to the person who asked.</summary>
    public JsonElement? Diagnostics { get; init; }
}

/// <summary>
/// Says which engine answers a question, in a host that has more than one: a rule of the application's («a question about figures goes to
/// the data»), or a call to a model. A host with one engine has no use for it and it is never asked. Resolved in the scope of the turn.
/// </summary>
public interface IConversationEngineSelector
{
    /// <summary>
    /// Answers the name of the engine that is to answer <paramref name="question"/>: one of <paramref name="engines"/>. Any other name ends
    /// the turn as failed with <see cref="ConversationFailure.Error"/>, as an exception does (an <see cref="AIAnswerException"/> with its
    /// code). The question carries <see cref="ConversationQuestion.ReadAs"/> when it was rewritten: that is the one to judge.
    /// </summary>
    ValueTask<string> SelectAsync(ConversationQuestion question, IReadOnlyList<string> engines, CancellationToken cancellationToken);
}

/// <summary>How an engine shows its work while it answers.</summary>
public interface IConversationProgress
{
    /// <summary>The engine has come to a step.</summary>
    /// <param name="name">A name the page has words for (<c>"searching"</c>).</param>
    /// <param name="detail">What the step is about, if there is something to say to the person who asked.</param>
    void Stage(string name, string? detail = null);

    /// <summary>
    /// A piece of the answer's text, as it is written. An engine that may withdraw its answer — because a check runs on the whole of
    /// it — reports stages and gives the text only at the end.
    /// </summary>
    void Delta(string text);
}

/// <summary>
/// Answers questions. One engine answers from the application's data, another from its documents, a third just talks; the layer does
/// not tell them apart. Resolved in a scope of the turn's own. A host may have several, each under a name of its own, and then says
/// which answers a question (<see cref="IConversationEngineSelector"/>).
/// </summary>
public interface IConversationEngine
{
    /// <summary>The engine's name, kept with every answer it gives.</summary>
    string Name { get; }

    /// <summary>
    /// Answers <paramref name="question"/>. An <see cref="AIAnswerException"/> ends the turn as failed with its code, any other exception
    /// with <see cref="ConversationFailure.Error"/>. The token is cancelled when the person stops the turn, when it takes too long and
    /// when the host stops — not when the page goes away.
    /// </summary>
    Task<ConversationAnswer> AnswerAsync(ConversationQuestion question, IConversationProgress progress, CancellationToken cancellationToken);
}
