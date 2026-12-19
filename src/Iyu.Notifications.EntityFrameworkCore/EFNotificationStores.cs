using System.Linq.Expressions;
using Iyu.Shared;
using Microsoft.EntityFrameworkCore;

namespace Iyu.Notifications.EntityFrameworkCore;

/// <summary>
/// The inbox over the application's own table. Each call saves what it changed, so inside a transaction the host began on the
/// same context (the same scope) an item is committed or rolled back with the change that raised its event.
/// </summary>
/// <typeparam name="TContext">The application's <c>DbContext</c>.</typeparam>
/// <typeparam name="TRow">The entity of the inbox table.</typeparam>
public sealed class EFNotificationInbox<TContext, TRow>(TContext context) : INotificationInbox
    where TContext : DbContext
    where TRow : class, INotificationInboxRow, new()
{
    /// <inheritdoc />
    /// <remarks>
    /// The standing items of each occurrence are read and their recipients compared through the row's contract members, so a key
    /// mapped to another type (a Guid column) compares as it reads, never through a parameter of the wrong type.
    /// </remarks>
    public async Task<IReadOnlyList<NotificationItem>> AddAsync(IReadOnlyList<NotificationItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return items;

        var written = new List<NotificationItem>(items.Count);
        foreach (var occurrence in items.GroupBy(i => (i.EventKey, i.Correlation)))
        {
            if (occurrence.Key.Correlation is not { } correlation)
            {
                written.AddRange(occurrence);
                continue;
            }

            var eventKey = occurrence.Key.EventKey;
            var standing = (await context.Set<TRow>().AsNoTracking()
                    .Where(r => r.EventKey == eventKey && r.Correlation == correlation && r.WithdrawnAt == null)
                    .ToListAsync(cancellationToken))
                .Where(r => r.Correlation == correlation) // a database may compare text without regard to case
                .Select(r => r.RecipientId).ToHashSet(StringComparer.Ordinal);
            written.AddRange(occurrence.Where(i => standing.Add(AsRowWrites(i.RecipientId))));
        }
        if (written.Count == 0) return written;

        context.Set<TRow>().AddRange(written.Select(item => new TRow
        {
            Id = item.Id,
            RecipientId = item.RecipientId,
            EventKey = item.EventKey,
            Kind = item.Kind,
            Payload = item.Payload,
            CreatedAt = item.CreatedAt,
            ReadAt = item.ReadAt,
            HandledAt = item.HandledAt,
            Correlation = item.Correlation,
            WithdrawnAt = item.WithdrawnAt,
        }));
        await context.SaveChangesAsync(cancellationToken);
        return written;
    }

    // A user id as the row's contract member gives it back once written — a Guid column reads the same user named in any format.
    private static string AsRowWrites(string recipientId) => new TRow { RecipientId = recipientId }.RecipientId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<NotificationItem>> ListAsync(
        string recipientId, NotificationInboxFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        ArgumentNullException.ThrowIfNull(filter);

        var query = context.Set<TRow>().AsNoTracking().WhereKey(context, nameof(INotificationInboxRow.RecipientId), recipientId);
        if (filter.UnreadOnly) query = query.Where(r => r.ReadAt == null);
        if (filter.OpenActionRequestsOnly)
            query = query.Where(RowValues.Is<TRow>(context, nameof(INotificationInboxRow.Kind), NotificationKind.ActionRequest))
                .Where(r => r.HandledAt == null && r.WithdrawnAt == null);

        var rows = await query.OrderByDescending(r => r.CreatedAt).Take(Math.Max(filter.Take, 0)).ToListAsync(cancellationToken);
        return rows.Select(ToItem).ToList();
    }

    /// <inheritdoc />
    public async Task<NotificationItem?> FindAsync(string itemId, string recipientId, CancellationToken cancellationToken = default)
    {
        var row = await Mine(context.Set<TRow>().AsNoTracking(), itemId, recipientId).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : ToItem(row);
    }

    /// <inheritdoc />
    public async Task<bool> MarkReadAsync(string itemId, string recipientId, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        var row = await Mine(context.Set<TRow>(), itemId, recipientId).FirstOrDefaultAsync(cancellationToken);
        if (row is null) return false;
        if (row.ReadAt is null)
        {
            row.ReadAt = at;
            await context.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    /// <inheritdoc />
    public async Task<bool> MarkHandledAsync(string itemId, string recipientId, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        var row = await Mine(context.Set<TRow>(), itemId, recipientId).FirstOrDefaultAsync(cancellationToken);
        if (row is null) return false;
        if (row.HandledAt is null || row.ReadAt is null)
        {
            row.ReadAt ??= at;
            row.HandledAt ??= at;
            await context.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Tracked rows are changed and saved, so inside a transaction the host began on the same context the withdrawal is committed
    /// or rolled back with the change that made it — and it finds the items the same unit of work raised.
    /// </remarks>
    public async Task<int> WithdrawAsync(
        string eventKey, string correlation, IReadOnlyCollection<string>? except, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlation);

        // The recipients that stay are compared on the loaded rows, through the contract member, for the reason AddAsync gives.
        var keep = except is null ? null : new HashSet<string>(except.Select(AsRowWrites), StringComparer.Ordinal);
        var rows = (await context.Set<TRow>()
                .Where(r => r.EventKey == eventKey && r.Correlation == correlation && r.WithdrawnAt == null)
                .ToListAsync(cancellationToken))
            .Where(r => r.Correlation == correlation && (keep is null || !keep.Contains(r.RecipientId)))
            .ToList();
        if (rows.Count == 0) return 0;
        foreach (var row in rows) row.WithdrawnAt = at;
        await context.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }

    /// <inheritdoc />
    /// <remarks>
    /// A notice goes by its creation time and an action request by the time it was handled, else withdrawn; a request with neither is
    /// open and matches no condition, so no cut-off can reach it.
    /// </remarks>
    public Task<int> PurgeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default) =>
        context.Set<TRow>()
            .Where(Notice.And(r => r.CreatedAt < cutoff)
                .Or(ActionRequest.And(r => r.HandledAt != null && r.HandledAt < cutoff))
                .Or(ActionRequest.And(r => r.HandledAt == null && r.WithdrawnAt != null && r.WithdrawnAt < cutoff)))
            .ExecuteDeleteAsync(cancellationToken);

    // The kind is compared as the mapped property holds it: an application whose rows keep a kind of their own implements the
    // contract's member over it, and a comparison through that member would compare one enum with a column of another.
    private Expression<Func<TRow, bool>> Notice => RowValues.Is<TRow>(context, nameof(INotificationInboxRow.Kind), NotificationKind.Notice);

    private Expression<Func<TRow, bool>> ActionRequest =>
        RowValues.Is<TRow>(context, nameof(INotificationInboxRow.Kind), NotificationKind.ActionRequest);

    // The item and the user are compared as the mapped properties hold them: an application whose rows keep Guid keys implements the
    // string members over them, and a comparison through those members would send a string to a Guid column.
    private IQueryable<TRow> Mine(IQueryable<TRow> rows, string itemId, string recipientId) =>
        rows.WhereKey(context, nameof(INotificationInboxRow.Id), itemId)
            .WhereKey(context, nameof(INotificationInboxRow.RecipientId), recipientId);

    private static NotificationItem ToItem(TRow row) =>
        new(row.Id, row.RecipientId, row.EventKey, row.Kind, row.Payload, row.CreatedAt, row.ReadAt, row.HandledAt,
            row.Correlation, row.WithdrawnAt);
}

/// <summary>The record of events that reached nobody, over the application's own table.</summary>
/// <typeparam name="TContext">The application's <c>DbContext</c>.</typeparam>
/// <typeparam name="TRow">The entity of the table.</typeparam>
public sealed class EFNotificationUnreachedLog<TContext, TRow>(TContext context) : INotificationUnreachedLog
    where TContext : DbContext
    where TRow : class, INotificationUnreachedRow, new()
{
    /// <inheritdoc />
    public async Task AddAsync(IReadOnlyList<UnreachedNotification> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0) return;

        context.Set<TRow>().AddRange(entries.Select(entry => new TRow
        {
            Id = Guid.CreateVersion7(entry.OccurredAt).ToString("N"),
            EventKey = entry.EventKey,
            Reason = entry.Reason,
            Detail = entry.Detail,
            Payload = entry.Payload,
            OccurredAt = entry.OccurredAt,
        }));
        await context.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UnreachedNotification>> ListAsync(int take, CancellationToken cancellationToken = default)
    {
        var rows = await context.Set<TRow>().AsNoTracking().OrderByDescending(r => r.OccurredAt)
            .Take(Math.Max(take, 0)).ToListAsync(cancellationToken);
        return rows.Select(r => new UnreachedNotification(r.EventKey, r.Reason, r.Detail, r.OccurredAt) { Payload = r.Payload }).ToList();
    }
}

/// <summary>The administrators' target table, read from the application's own table, with no switches: every event is on.</summary>
/// <typeparam name="TContext">The application's <c>DbContext</c>.</typeparam>
/// <typeparam name="TRow">The entity of the table.</typeparam>
public sealed class EFNotificationTargetSource<TContext, TRow>(TContext context) : INotificationTargetSource
    where TContext : DbContext
    where TRow : class, INotificationTargetRow, new()
{
    /// <inheritdoc />
    public Task<bool> IsEnabledAsync(string eventKey, CancellationToken cancellationToken = default) => Task.FromResult(true);

    /// <inheritdoc />
    public async Task<IReadOnlyList<NotificationTarget>> TargetsAsync(string eventKey, CancellationToken cancellationToken = default)
    {
        var rows = await context.Set<TRow>().AsNoTracking().Where(r => r.EventKey == eventKey).ToListAsync(cancellationToken);
        return rows.Select(r => new NotificationTarget(r.TargetKind, r.TargetValue)).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> EventKeysAsync(CancellationToken cancellationToken = default) =>
        await context.Set<TRow>().AsNoTracking().Select(r => r.EventKey).Distinct().ToListAsync(cancellationToken);
}

/// <summary>
/// The administrators' target table and their per-event switches, read from the application's own tables. An event with no switch
/// row is on.
/// </summary>
/// <typeparam name="TContext">The application's <c>DbContext</c>.</typeparam>
/// <typeparam name="TRow">The entity of the target table.</typeparam>
/// <typeparam name="TSwitch">The entity of the switch table.</typeparam>
public sealed class EFNotificationTargetSource<TContext, TRow, TSwitch>(TContext context) : INotificationTargetSource
    where TContext : DbContext
    where TRow : class, INotificationTargetRow, new()
    where TSwitch : class, INotificationEventSwitchRow, new()
{
    private readonly EFNotificationTargetSource<TContext, TRow> _targets = new(context);

    /// <inheritdoc />
    public Task<IReadOnlyList<NotificationTarget>> TargetsAsync(string eventKey, CancellationToken cancellationToken = default) =>
        _targets.TargetsAsync(eventKey, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> IsEnabledAsync(string eventKey, CancellationToken cancellationToken = default) =>
        !await context.Set<TSwitch>().AsNoTracking().AnyAsync(s => s.EventKey == eventKey && !s.Enabled, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> EventKeysAsync(CancellationToken cancellationToken = default)
    {
        var switched = await context.Set<TSwitch>().AsNoTracking().Select(s => s.EventKey).ToListAsync(cancellationToken);
        return (await _targets.EventKeysAsync(cancellationToken)).Concat(switched).Distinct(StringComparer.Ordinal).ToList();
    }
}
