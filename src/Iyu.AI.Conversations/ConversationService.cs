using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.Extensions.Options;

namespace Iyu.AI.Conversations;

/// <summary>Why a question was not taken.</summary>
internal enum AskRefusal
{
    /// <summary>The conversation is someone else's, or deleted.</summary>
    NotFound,

    /// <summary>The turn id was used for another question.</summary>
    TurnIdUsed,

    /// <summary>The conversation's last question is still being answered.</summary>
    TurnRunning,

    /// <summary>The conversation holds as many turns as it may.</summary>
    Full,
}

/// <summary>What the routes do, for one owner at a time.</summary>
internal sealed class ConversationService(IConversationStore store, ConversationTurnRunner runner, IOptions<ConversationsOptions> options, TimeProvider time)
{
    internal const int TitleLength = 80;

    // A turn is given up at its limit by the process that runs it. One that still reads as running a while after that has no process.
    private static readonly TimeSpan LostAfter = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    internal async Task<(IReadOnlyList<Conversation> Items, bool More)> ListAsync(string owner, string? search, int skip, int take, CancellationToken ct)
    {
        var found = await store.ListAsync(owner, string.IsNullOrWhiteSpace(search) ? null : search.Trim(), skip, take + 1, ct);
        return ([.. found.Take(take)], found.Count > take);
    }

    internal async Task<(Conversation Conversation, IReadOnlyList<ConversationTurn> Turns)?> OpenAsync(string owner, Guid id, CancellationToken ct) =>
        await store.FindAsync(id, owner, ct) is { } conversation ? (conversation, await TurnsAsync(id, ct)) : null;

    internal async Task<bool> DeleteAsync(string owner, Guid id, CancellationToken ct)
    {
        if (await store.FindAsync(id, owner, ct) is null) return false;
        var turns = await store.TurnsAsync(id, ct);
        var now = time.Now();
        if (!await store.DeleteAsync(id, owner, now, ct)) return false;
        foreach (var turn in turns)
            if (ConversationTurnState.IsUnderWay(turn.State)) await StopAsync(turn, ct);
        if (options.Value.KeepDeleted <= TimeSpan.Zero) await store.PurgeAsync(now, ct);
        return true;
    }

    /// <summary>
    /// Takes the question and answers what its turn says, or why it was not taken. The same turn sent again is followed, or told as it
    /// ended — never answered twice.
    /// </summary>
    internal async Task<(IAsyncEnumerable<ConversationEvent>? Events, AskRefusal? Refused)> AskAsync(
        ClaimsPrincipal caller, string owner, Guid conversationId, Guid turnId, string question, CancellationToken ct)
    {
        var known = await store.FindAsync(conversationId, owner, ct);
        var turns = known is null ? [] : await TurnsAsync(conversationId, ct);
        if (turns.FirstOrDefault(t => t.Id == turnId) is { } asked) return Again(asked, question);
        if (turns.Any(t => ConversationTurnState.IsUnderWay(t.State))) return (null, AskRefusal.TurnRunning);
        if (turns.Count >= options.Value.MaxTurns) return (null, AskRefusal.Full);

        var now = time.Now();
        var conversation = known is null ? new Conversation(conversationId, owner, TitleOf(question), now) : known with { LastAskedAt = now };
        var turn = new ConversationTurn(turnId, conversationId, question, now, ConversationTurnState.Running);
        // Not cancelled with the request: a question that is recorded has a turn that runs.
        var begun = await store.BeginAsync(conversation, known is null, turn, CancellationToken.None);
        if (begun == ConversationBegin.Begun)
        {
            ConversationTurn[] earlier = [.. turns.Where(t => t.State == ConversationTurnState.Completed).TakeLast(options.Value.HistoryTurns)];
            return (runner.Start(turn, caller, earlier).FollowAsync(), null);
        }

        // Something was recorded between the look and the question: this very question, sent twice at once; this person's other one; or
        // an id is somebody else's.
        if (await store.FindAsync(conversationId, owner, ct) is null) return (null, AskRefusal.NotFound);
        if (await store.FindTurnAsync(conversationId, turnId, ct) is { } first) return Again(first, question);
        // The conversation was made by another first question: this one stands behind it like any other.
        return (null, begun == ConversationBegin.TurnRunning || known is null ? AskRefusal.TurnRunning : AskRefusal.TurnIdUsed);
    }

    /// <summary>Stops the turn. One that has ended stays as it ended. <see langword="false"/> when there is no such turn.</summary>
    internal async Task<bool> StopAsync(string owner, Guid conversationId, Guid turnId, CancellationToken ct)
    {
        if (await store.FindAsync(conversationId, owner, ct) is null) return false;
        if (await store.FindTurnAsync(conversationId, turnId, ct) is not { } turn) return false;
        if (ConversationTurnState.IsUnderWay(turn.State)) await StopAsync(turn, ct);
        return true;
    }

    /// <summary>
    /// Rates the answer of a turn, or takes the rating back (<paramref name="rating"/> null). Answers the turn as it then stands;
    /// <see cref="AskRefusal.NotFound"/> when there is no such turn of the caller's, <see cref="AskRefusal.TurnRunning"/> while it has no answer.
    /// </summary>
    internal async Task<(ConversationTurn? Turn, AskRefusal? Refused)> RateAsync(
        string owner, Guid conversationId, Guid turnId, string? rating, string? reason, CancellationToken ct)
    {
        if (await store.FindAsync(conversationId, owner, ct) is null) return (null, AskRefusal.NotFound);
        if (await store.FindTurnAsync(conversationId, turnId, ct) is not { } found) return (null, AskRefusal.NotFound);
        var turn = await AsItStandsAsync(found, ct);
        if (ConversationTurnState.IsUnderWay(turn.State)) return (null, AskRefusal.TurnRunning);
        // Not written: the conversation was removed meanwhile.
        if (!await store.RateAsync(conversationId, turnId, rating, reason, ct)) return (null, AskRefusal.NotFound);
        return (turn with { Rating = rating, RatingReason = reason }, null);
    }

    /// <summary>The turns of every owner an operator asked for, the last asked first.</summary>
    internal async Task<(IReadOnlyList<ConversationLogEntry> Items, bool More)> LogAsync(ConversationLogFilter filter, int skip, int take, CancellationToken ct)
    {
        var found = await store.LogAsync(filter, skip, take + 1, ct);
        var items = new List<ConversationLogEntry>();
        foreach (var entry in found.Take(take))
        {
            var turn = await AsItStandsAsync(entry.Turn, ct);
            // A turn found as running whose host was lost has just been ended: it is not what was asked for.
            if (filter.State is not null && ConversationTurnState.IsUnderWay(entry.Turn.State) && !ConversationTurnState.IsUnderWay(turn.State)) continue;
            items.Add(entry with { Turn = turn });
        }
        return (items, found.Count > take);
    }

    internal async Task<ConversationLogEntry?> LogEntryAsync(Guid turnId, CancellationToken ct) =>
        await store.FindLogEntryAsync(turnId, ct) is { } entry ? entry with { Turn = await AsItStandsAsync(entry.Turn, ct) } : null;

    /// <summary>Here, if it runs here; otherwise the process that runs it is left word.</summary>
    private async Task StopAsync(ConversationTurn turn, CancellationToken ct)
    {
        if (runner.Find(turn.Id) is { } live) live.Stop();
        else await store.RequestStopAsync(turn.ConversationId, turn.Id, ct);
    }

    private (IAsyncEnumerable<ConversationEvent>?, AskRefusal?) Again(ConversationTurn asked, string question)
    {
        if (asked.Question != question) return (null, AskRefusal.TurnIdUsed);
        return (ConversationTurnState.IsUnderWay(asked.State) && runner.Find(asked.Id) is { } live ? live.FollowAsync() : WaitAsync(asked), null);
    }

    /// <summary>A turn this process does not run: told when the store says it ended.</summary>
    private async IAsyncEnumerable<ConversationEvent> WaitAsync(ConversationTurn turn, [EnumeratorCancellation] CancellationToken ct = default)
    {
        while (ConversationTurnState.IsUnderWay(turn.State))
        {
            await Task.Delay(PollInterval, time, ct);
            turn = await store.FindTurnAsync(turn.ConversationId, turn.Id, ct) is { } now ? await AsItStandsAsync(now, ct) : ConversationTurnRunner.Interrupted(turn, null);
        }
        yield return new ConversationEvent.Ended(turn);
    }

    private async Task<IReadOnlyList<ConversationTurn>> TurnsAsync(Guid conversationId, CancellationToken ct)
    {
        var turns = new List<ConversationTurn>();
        foreach (var turn in await store.TurnsAsync(conversationId, ct)) turns.Add(await AsItStandsAsync(turn, ct));
        return turns;
    }

    /// <summary>The turn; one left under way by a process that is gone is ended here, by whoever comes upon it.</summary>
    private async Task<ConversationTurn> AsItStandsAsync(ConversationTurn turn, CancellationToken ct)
    {
        if (!ConversationTurnState.IsUnderWay(turn.State) || turn.AskedAt + options.Value.TurnTimeout + LostAfter >= time.GetUtcNow()) return turn;
        var lost = ConversationTurnRunner.Interrupted(turn, turn.AskedAt + options.Value.TurnTimeout);
        if (await store.EndAsync(lost, ct)) return lost;
        return await store.FindTurnAsync(turn.ConversationId, turn.Id, ct) ?? lost;
    }

    /// <summary>The question on one line, cut at a length a list can show.</summary>
    internal static string TitleOf(string question)
    {
        var line = string.Join(' ', question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= TitleLength) return line;
        var cut = TitleLength - 1;
        if (char.IsHighSurrogate(line[cut - 1])) cut--;
        return line[..cut].TrimEnd() + "…";
    }
}
