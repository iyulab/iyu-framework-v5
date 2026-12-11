using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Iyu.Data.ChangeFeed;

/// <summary>
/// Adds a change-record row for every tracked dataset row a save adds, changes or removes, so the record commits or rolls
/// back with the rows it describes.
/// </summary>
/// <remarks>
/// Attach it after any interceptor that changes what is saved (the write-rule interceptor), so the record describes the save
/// as it reaches the database. The rows it adds leave the change tracker once the save ends, whether it succeeded or failed:
/// the application never sees them, and a save that is tried again records once.
/// Writes that do not pass through <c>SaveChanges</c> — <c>ExecuteUpdate</c>, <c>ExecuteDelete</c>, raw SQL, a database
/// cascade — are not recorded.
/// </remarks>
public sealed class IyuChangeFeedInterceptor : SaveChangesInterceptor
{
    private readonly ChangeFeedRegistration _registration;
    private readonly TimeProvider _clock;
    private readonly ConditionalWeakTable<DbContext, List<object>> _pending = new();

    /// <summary>Creates the interceptor for one registration.</summary>
    public IyuChangeFeedInterceptor(ChangeFeedRegistration registration, TimeProvider? clock = null)
    {
        _registration = registration;
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Record(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Record(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    /// <inheritdoc />
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Release(eventData.Context);
        return base.SavedChanges(eventData, result);
    }

    /// <inheritdoc />
    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Release(eventData.Context);
        return base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    /// <inheritdoc />
    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        Release(eventData.Context);
        base.SaveChangesFailed(eventData);
    }

    /// <inheritdoc />
    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Release(eventData.Context);
        return base.SaveChangesFailedAsync(eventData, cancellationToken);
    }

    /// <inheritdoc />
    public override void SaveChangesCanceled(DbContextEventData eventData)
    {
        Release(eventData.Context);
        base.SaveChangesCanceled(eventData);
    }

    /// <inheritdoc />
    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        Release(eventData.Context);
        return base.SaveChangesCanceledAsync(eventData, cancellationToken);
    }

    private void Record(DbContext? context)
    {
        if (context is null || context.Model.FindEntityType(_registration.Record) is null) return;

        // A save that failed before Release ran (an exception thrown by another interceptor) leaves rows behind; they are
        // dropped here rather than written twice.
        Release(context);

        var now = _clock.GetUtcNow();
        // One row per changed dataset row. A change to an owned part only (OwnsOne / OwnsMany) leaves its owner Unchanged,
        // so it is recorded as a change of the root owner; the owner's own removal wins over that.
        var changes = new Dictionary<(string Dataset, string Key), bool>();
        foreach (var entry in context.ChangeTracker.Entries().ToList())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;

            if (entry.Metadata.IsOwned())
            {
                var type = entry.Metadata;
                object? ownerKey = null;
                while (type.FindOwnership() is { } ownership)
                {
                    ownerKey ??= entry.Property(ownership.Properties[0].Name).CurrentValue;
                    type = ownership.PrincipalEntityType;
                }

                if (_registration.Options.ForType(type.ClrType) is { } owner && ownerKey is not null)
                    changes.TryAdd((owner.Name, KeyText(ownerKey)), false);
                continue;
            }

            if (_registration.Options.ForType(entry.Entity.GetType()) is not { } dataset) continue;

            var key = entry.Metadata.FindPrimaryKey()!.Properties[0];
            var value = entry.Property(key.Name);
            if (value.IsTemporary)
                throw new InvalidOperationException(
                    $"{entry.Metadata.ClrType.Name} records its changes, so its key must be known before it is saved; " +
                    "this one is generated by the database.");

            changes[(dataset.Name, KeyText(value.CurrentValue ?? value.OriginalValue))] = entry.State == EntityState.Deleted;
        }

        var added = new List<object>();
        foreach (var ((name, key), removed) in changes)
        {
            var record = (IIyuChangeRecord)Activator.CreateInstance(_registration.Record)!;
            record.Id = Guid.NewGuid();
            record.Dataset = name;
            record.Key = key;
            record.Removed = removed;
            record.At = now;
            added.Add(record);
        }

        if (added.Count == 0) return;
        foreach (var record in added) context.Add(record);
        _pending.AddOrUpdate(context, added);
    }

    private static string KeyText(object? key) => Convert.ToString(key, CultureInfo.InvariantCulture) ?? "";

    private void Release(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var rows)) return;
        _pending.Remove(context);
        foreach (var row in rows) context.Entry(row).State = EntityState.Detached;
    }
}

/// <summary>The record entity and the options of one <c>AddIyuChangeFeed</c> call.</summary>
public sealed class ChangeFeedRegistration
{
    internal ChangeFeedRegistration(Type context, Type record, IyuChangeFeedOptions options)
    {
        Context = context;
        Record = record;
        Options = options;
    }

    /// <summary>How long a change stays readable; null keeps every change.</summary>
    public TimeSpan? Retention => Options.Retention;

    /// <summary>The record entity.</summary>
    public Type RecordType => Record;

    /// <summary>The context the record lives in.</summary>
    public Type ContextType => Context;

    internal Type Context { get; }

    internal Type Record { get; }

    internal IyuChangeFeedOptions Options { get; }
}
