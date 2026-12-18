using Iyu.Shared;
using Microsoft.EntityFrameworkCore;

namespace Iyu.AI.Conversations.EntityFrameworkCore;

/// <summary>Conversations and their turns, in two tables of the application's own context.</summary>
/// <typeparam name="TContext">The application's <c>DbContext</c>.</typeparam>
/// <typeparam name="TConversation">The entity of the conversation table.</typeparam>
/// <typeparam name="TTurn">The entity of the turn table.</typeparam>
public sealed class EFConversationStore<TContext, TConversation, TTurn>(TContext context) : IConversationStore
    where TContext : DbContext
    where TConversation : class, IConversationRow, new()
    where TTurn : class, IConversationTurnRow, new()
{
    private IQueryable<TConversation> Standing(string ownerId) =>
        context.Set<TConversation>().AsNoTracking().WhereKey(context, nameof(IConversationRow.OwnerId), ownerId).Where(c => c.DeletedAt == null);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Conversation>> ListAsync(string ownerId, string? search, int skip, int take, CancellationToken cancellationToken = default)
    {
        var query = Standing(ownerId);
        if (search is { Length: > 0 })
        {
            var lowered = search.ToLowerInvariant();
            query = query.Where(c => c.Title.ToLower().Contains(lowered));
        }
        var rows = await query.OrderByDescending(c => c.LastAskedAt).ThenBy(c => c.Id).Skip(skip).Take(take).ToListAsync(cancellationToken);
        return [.. rows.Select(Read)];
    }

    /// <inheritdoc />
    public async Task<Conversation?> FindAsync(Guid id, string ownerId, CancellationToken cancellationToken = default) =>
        await Standing(ownerId).FirstOrDefaultAsync(c => c.Id == id, cancellationToken) is { } row ? Read(row) : null;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ConversationTurn>> TurnsAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        [.. (await context.Set<TTurn>().AsNoTracking().Where(t => t.ConversationId == conversationId)
            .OrderBy(t => t.AskedAt).ThenBy(t => t.Id).ToListAsync(cancellationToken)).Select(Read)];

    /// <inheritdoc />
    public async Task<ConversationTurn?> FindTurnAsync(Guid conversationId, Guid turnId, CancellationToken cancellationToken = default) =>
        await context.Set<TTurn>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == turnId && t.ConversationId == conversationId, cancellationToken) is { } row
            ? Read(row) : null;

    /// <inheritdoc />
    public async Task<ConversationBegin> BeginAsync(Conversation conversation, bool isNew, ConversationTurn turn, CancellationToken cancellationToken = default)
    {
        var made = isNew ? Make(conversation) : null;
        var asked = new TTurn
        {
            Id = turn.Id, ConversationId = turn.ConversationId, Question = turn.Question, AskedAt = turn.AskedAt, State = turn.State,
        };
        // The conversation is saved before its turn, in one transaction, whether or not the model says that one refers to the other.
        var strategy = context.Database.CreateExecutionStrategy();
        try
        {
            var begun = await strategy.ExecuteAsync(async ct =>
            {
                await using var transaction = await context.Database.BeginTransactionAsync(ct);
                if (made is not null)
                {
                    context.Add(made);
                    await context.SaveChangesAsync(ct);
                }
                else
                {
                    // The update holds the conversation's row to the end of the transaction: a question asked at the same time waits
                    // here, and then finds this one's turn.
                    var moved = await context.Set<TConversation>().Where(c => c.Id == conversation.Id && c.DeletedAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastAskedAt, conversation.LastAskedAt), ct);
                    if (moved == 0) return ConversationBegin.IdHeld;
                    if (await UnderWay(conversation.Id).AnyAsync(ct)) return ConversationBegin.TurnRunning;
                }
                context.Add(asked);
                await context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return ConversationBegin.Begun;
            }, cancellationToken);
            Forget();
            return begun;
        }
        catch (DbUpdateException)
        {
            Forget();
            // Which failure it was is not the same in two databases, so the ids are looked for: one that is held is the answer, and
            // anything else is the failure it is.
            if (made is not null && await context.Set<TConversation>().IgnoreQueryFilters().AnyAsync(c => c.Id == conversation.Id, cancellationToken)) return ConversationBegin.IdHeld;
            if (await context.Set<TTurn>().IgnoreQueryFilters().AnyAsync(t => t.Id == turn.Id, cancellationToken)) return ConversationBegin.IdHeld;
            throw;
        }

        // What is tracked goes stale: the end of the turn and a deletion are written past the context.
        void Forget()
        {
            if (made is not null) context.Entry(made).State = EntityState.Detached;
            context.Entry(asked).State = EntityState.Detached;
        }
    }

    /// <inheritdoc />
    public async Task<bool> EndAsync(ConversationTurn turn, CancellationToken cancellationToken = default) =>
        await UnderWay(turn.ConversationId).Where(t => t.Id == turn.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.State, turn.State)
                .SetProperty(t => t.ReadAs, turn.ReadAs)
                .SetProperty(t => t.Engine, turn.Engine)
                .SetProperty(t => t.Text, turn.Text)
                .SetProperty(t => t.Kind, turn.Kind)
                .SetProperty(t => t.Data, turn.Data)
                .SetProperty(t => t.Outcome, turn.Outcome)
                .SetProperty(t => t.Diagnostics, turn.Diagnostics)
                .SetProperty(t => t.EndedAt, turn.EndedAt), cancellationToken) > 0;

    /// <inheritdoc />
    public async Task RequestStopAsync(Guid conversationId, Guid turnId, CancellationToken cancellationToken = default) =>
        await context.Set<TTurn>().IgnoreQueryFilters()
            .Where(t => t.Id == turnId && t.ConversationId == conversationId && t.State == ConversationTurnState.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, ConversationTurnState.Stopping), cancellationToken);

    /// <inheritdoc />
    public async Task<bool> RateAsync(Guid conversationId, Guid turnId, string? rating, string? reason, CancellationToken cancellationToken = default) =>
        await context.Set<TTurn>().IgnoreQueryFilters()
            .Where(t => t.Id == turnId && t.ConversationId == conversationId
                        && t.State != ConversationTurnState.Running && t.State != ConversationTurnState.Stopping)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Rating, rating).SetProperty(t => t.RatingReason, reason), cancellationToken) > 0;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ConversationLogEntry>> LogAsync(ConversationLogFilter filter, int skip, int take, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var turns = context.Set<TTurn>().AsNoTracking();
        // Compared in one offset: a database may refuse a time written in another (PostgreSQL does).
        if (filter.From?.ToUniversalTime() is { } from) turns = turns.Where(t => t.AskedAt >= from);
        if (filter.To?.ToUniversalTime() is { } to) turns = turns.Where(t => t.AskedAt < to);
        if (filter.Engine is { } engine) turns = turns.Where(t => t.Engine == engine);
        if (filter.Outcome is { } outcome) turns = turns.Where(t => t.Outcome == outcome);
        turns = filter.State switch
        {
            null => turns,
            ConversationTurnState.Running or ConversationTurnState.Stopping =>
                turns.Where(t => t.State == ConversationTurnState.Running || t.State == ConversationTurnState.Stopping),
            var state => turns.Where(t => t.State == state),
        };
        turns = filter.Rating switch
        {
            null => turns,
            ConversationLogFilter.AnyRating => turns.Where(t => t.Rating != null),
            ConversationLogFilter.NoRating => turns.Where(t => t.Rating == null),
            var rating => turns.Where(t => t.Rating == rating),
        };
        return [.. (await WithConversation(turns, filter.OwnerId).OrderByDescending(e => e.Turn.AskedAt).ThenBy(e => e.Turn.Id)
            .Skip(skip).Take(take).ToListAsync(cancellationToken)).Select(Read)];
    }

    /// <inheritdoc />
    public async Task<ConversationLogEntry?> FindLogEntryAsync(Guid turnId, CancellationToken cancellationToken = default) =>
        await WithConversation(context.Set<TTurn>().AsNoTracking().Where(t => t.Id == turnId), null).FirstOrDefaultAsync(cancellationToken) is { } row ? Read(row) : null;

    /// <summary>
    /// Turns with the conversation each belongs to — joined by id, since the model need not say that one refers to the other, and past
    /// any filter of the application's own: a conversation its owner deleted is still what was asked and answered.
    /// </summary>
    private IQueryable<Logged> WithConversation(IQueryable<TTurn> turns, string? ownerId)
    {
        var conversations = context.Set<TConversation>().AsNoTracking();
        if (ownerId is not null) conversations = conversations.WhereKey(context, nameof(IConversationRow.OwnerId), ownerId);
        return turns.Join(conversations, t => t.ConversationId, c => c.Id, (t, c) => new Logged { Turn = t, Conversation = c }).IgnoreQueryFilters();
    }

    // The conversation is read as the row it is: its owner may be kept in another type than the contract's text.
    private static ConversationLogEntry Read(Logged row) => new(Read(row.Turn), row.Conversation.OwnerId, row.Conversation.DeletedAt is not null);

    private sealed class Logged
    {
        public required TTurn Turn { get; init; }

        public required TConversation Conversation { get; init; }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid id, string ownerId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        await Standing(ownerId).Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.DeletedAt, at), cancellationToken) > 0;

    /// <inheritdoc />
    public async Task<int> PurgeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default)
    {
        // An application may keep deleted rows out of its queries with a filter of its own; those are the rows this is for.
        var gone = context.Set<TConversation>().IgnoreQueryFilters().Where(c => c.DeletedAt != null && c.DeletedAt <= cutoff);
        await context.Set<TTurn>().IgnoreQueryFilters().Where(t => gone.Any(c => c.Id == t.ConversationId)).ExecuteDeleteAsync(cancellationToken);
        return await gone.ExecuteDeleteAsync(cancellationToken);
    }

    private IQueryable<TTurn> UnderWay(Guid conversationId) => context.Set<TTurn>().IgnoreQueryFilters()
        .Where(t => t.ConversationId == conversationId && (t.State == ConversationTurnState.Running || t.State == ConversationTurnState.Stopping));

    private static TConversation Make(Conversation conversation)
    {
        try
        {
            return new() { Id = conversation.Id, OwnerId = conversation.OwnerId, Title = conversation.Title, LastAskedAt = conversation.LastAskedAt };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new InvalidOperationException(
                $"{typeof(TConversation).Name}.OwnerId cannot hold the caller's owner id. {nameof(ConversationsOptions)}.{nameof(ConversationsOptions.OwnerClaimType)} names the claim it is read from.", ex);
        }
    }

    private static Conversation Read(TConversation row) => new(row.Id, row.OwnerId, row.Title, row.LastAskedAt);

    private static ConversationTurn Read(TTurn row) => new(row.Id, row.ConversationId, row.Question, row.AskedAt, row.State)
    {
        ReadAs = row.ReadAs, Engine = row.Engine, Text = row.Text, Kind = row.Kind, Data = row.Data, Outcome = row.Outcome, Diagnostics = row.Diagnostics, EndedAt = row.EndedAt,
        Rating = row.Rating, RatingReason = row.RatingReason,
    };
}
