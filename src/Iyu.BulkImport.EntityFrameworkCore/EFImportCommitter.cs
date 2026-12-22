using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Iyu.BulkImport.EntityFrameworkCore;

/// <summary>
/// Commits and reverts through the application's own context, in one transaction each. The target writes through the same context
/// (both are scoped to the worker's step), so the application's entity rules and write policies apply as anywhere else; this class
/// records what those writes changed by watching the context save, so a target never records how to undo itself.
/// </summary>
/// <typeparam name="TContext">The application's context.</typeparam>
/// <remarks>
/// What is recorded is every entity the context adds, changes or deletes while the target writes — its key, its values before and
/// after, and its concurrency token when it has one. The values after are read back from the database before the transaction
/// commits: a column may keep less than it was given (a decimal's scale, a timestamp's precision, a trigger's own value), and a
/// revert compares with what is stored. Writes that bypass the change tracker (raw SQL, <c>ExecuteUpdate</c>) are not
/// seen, and a revert cannot undo them: a target writes through tracked entities.
/// </remarks>
public sealed class EFImportCommitter<TContext>(TContext db) : IImportCommitter
    where TContext : DbContext
{
    /// <inheritdoc />
    public async Task<ImportWorkOutcome> CommitAsync(
        ImportJob claimed, ImportJob committed, IReadOnlyList<ImportRow> rows, IImportTarget target, ImportTargetContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        ArgumentNullException.ThrowIfNull(committed);
        ArgumentNullException.ThrowIfNull(target);

        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        using var recorder = new ChangeRecorder(db);
        try
        {
            var issues = await target.WriteAsync(context, rows, cancellationToken);
            if (issues.Any(i => i.Severity == ImportIssueSeverity.Error))
                return new(ImportWorkResult.Refused, issues);

            await db.SaveChangesAsync(cancellationToken); // what the target changed and left unsaved
            recorder.Stop();
            var effects = await StoredValues.ReadAsync(db, recorder.Effects, cancellationToken);

            if (!await ImportRows.TryWriteJobAsync(db, committed, claimed.Version, cancellationToken))
                return ImportWorkOutcome.Lost;

            db.Set<IyuImportEffectRow>().AddRange(effects.Select(e => new IyuImportEffectRow
            {
                JobId = claimed.Id,
                Sequence = e.Sequence,
                Model = e.Model,
                Key = e.Key,
                Action = e.Action,
                Before = e.Before,
                After = e.After,
                TokenAfter = e.TokenAfter,
            }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ImportWorkOutcome.Done;
        }
        finally
        {
            // Committed or rolled back (disposing an uncommitted transaction rolls it back), the context keeps nothing of this step.
            db.ChangeTracker.Clear();
        }
    }

    /// <inheritdoc />
    public async Task<ImportWorkOutcome> RevertAsync(
        ImportJob claimed, ImportJob reverted, IReadOnlyList<ImportEffect> effects, IImportTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        ArgumentNullException.ThrowIfNull(reverted);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(target);

        db.ChangeTracker.Clear();
        // Serializable: the check below reads each record (or its absence) and the undo writes it, so nothing may change in
        // between. A token is in the UPDATE's WHERE anyway; a record without one, or one the commit deleted, is protected only by
        // the isolation — another writer waits, or one of the two fails and the revert is tried again. A revert is rare and
        // deliberate, so the stronger locks cost little.
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
        try
        {
            // The target reads through this context; what it tracked must not stand in for the records read below.
            var objections = await target.CheckRevertAsync(new(claimed, effects), cancellationToken);
            db.ChangeTracker.Clear();
            if (objections.Any(i => i.Severity == ImportIssueSeverity.Error))
                return new(ImportWorkResult.Refused, objections);

            // Check first, against the last thing the commit did to each record; undo only when nothing moved.
            var current = new Dictionary<(string, string), object?>();
            var moved = new List<ImportIssue>();
            await StoredValues.TrackAsync(db, effects, cancellationToken);   // so that the look-ups below find them without a query each
            foreach (var last in effects.GroupBy(e => (e.Model, e.Key)).Select(g => g.MaxBy(e => e.Sequence)!))
            {
                var type = EntityType(last.Model);
                var entity = await db.FindAsync(type.ClrType, RecordValues.ReadKey(type, last.Key));
                current[(last.Model, last.Key)] = entity;
                if (!RecordValues.IsAsCommitted(db, type, entity, last))
                {
                    moved.Add(new(0, null, ImportIssueSeverity.Error, ImportIssueCodes.ChangedSinceCommit,
                        $"{type.ShortName()} {last.Key} was changed after the commit; the revert would overwrite that change."));
                }
            }
            if (moved.Count > 0)
                return new(ImportWorkResult.Refused, moved);

            foreach (var effect in effects.OrderByDescending(e => e.Sequence))
            {
                var type = EntityType(effect.Model);
                var entity = current[(effect.Model, effect.Key)];
                switch (effect.Action)
                {
                    case ImportEffectAction.Created:
                        db.Remove(entity!);
                        current[(effect.Model, effect.Key)] = null;
                        break;
                    case ImportEffectAction.Updated:
                        RecordValues.Restore(db.Entry(entity!), type, effect.Before);
                        break;
                    case ImportEffectAction.Deleted:
                        current[(effect.Model, effect.Key)] = RecordValues.Recreate(db, type, effect.Before);
                        break;
                }
            }
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // A token moved between the check and the save: the same refusal the check gives, for the records the save named.
                return new(ImportWorkResult.Refused, ex.Entries.Select(e => new ImportIssue(0, null, ImportIssueSeverity.Error,
                    ImportIssueCodes.ChangedSinceCommit, $"{e.Metadata.ShortName()} was changed while the revert ran; the revert would overwrite that change.")).ToList());
            }

            if (!await ImportRows.TryWriteJobAsync(db, reverted, claimed.Version, cancellationToken))
                return ImportWorkOutcome.Lost;
            await transaction.CommitAsync(cancellationToken);
            return ImportWorkOutcome.Done;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private IEntityType EntityType(string name) =>
        db.Model.FindEntityType(name)
        ?? throw new InvalidOperationException($"The import recorded a change to '{name}', which the context's model no longer has.");
}

/// <summary>Watches the context save while a target writes, and records each added, changed or deleted entity.</summary>
internal sealed class ChangeRecorder : IDisposable
{
    private readonly DbContext _db;
    private readonly List<(EntityEntry Entry, ImportEffectAction Action, string? Key, string? Before)> _pending = [];
    private bool _stopped;

    public ChangeRecorder(DbContext db)
    {
        _db = db;
        _db.SavingChanges += OnSaving;
        _db.SavedChanges += OnSaved;
        _db.SaveChangesFailed += OnFailed;
    }

    public List<ImportEffect> Effects { get; } = [];

    public void Stop() => _stopped = true;

    public void Dispose()
    {
        _db.SavingChanges -= OnSaving;
        _db.SavedChanges -= OnSaved;
        _db.SaveChangesFailed -= OnFailed;
    }

    private void OnSaving(object? sender, SavingChangesEventArgs e)
    {
        if (_stopped)
            return;
        _db.ChangeTracker.DetectChanges();
        foreach (var entry in _db.ChangeTracker.Entries())
        {
            if (entry.Metadata.ClrType.Namespace == typeof(IyuImportJobRow).Namespace)
                continue;
            switch (entry.State)
            {
                case EntityState.Added:
                    _pending.Add((entry, ImportEffectAction.Created, null, null));
                    break;
                case EntityState.Modified:
                    _pending.Add((entry, ImportEffectAction.Updated, RecordValues.WriteKey(entry), RecordValues.Write(entry, original: true)));
                    break;
                case EntityState.Deleted:
                    _pending.Add((entry, ImportEffectAction.Deleted, RecordValues.WriteKey(entry), RecordValues.Write(entry, original: true)));
                    break;
            }
        }
    }

    private void OnSaved(object? sender, SavedChangesEventArgs e)
    {
        if (_stopped)
            return;
        foreach (var (entry, action, key, before) in _pending)
        {
            // A key the database made is known only now; an entity that was deleted keeps the key read before the save.
            Effects.Add(new(entry.Metadata.Name, key ?? RecordValues.WriteKey(entry), action)
            {
                Before = before,
                After = action == ImportEffectAction.Deleted ? null : RecordValues.Write(entry, original: false),
                TokenAfter = action == ImportEffectAction.Deleted ? null : RecordValues.WriteToken(entry),
                Sequence = Effects.Count,
            });
        }
        _pending.Clear();
    }

    private void OnFailed(object? sender, SaveChangesFailedEventArgs e) => _pending.Clear();
}

/// <summary>Replaces the values a commit recorded from the entities in memory with the ones the database holds for them.</summary>
internal static class StoredValues
{
    private const int KeysPerQuery = 500;

    /// <summary>
    /// The effects, the last one on each record carrying the values and token as stored. Nothing of the context's tracked state
    /// survives. A record the context cannot see any more (a query filter hides it) keeps what was recorded.
    /// </summary>
    public static async Task<IReadOnlyList<ImportEffect>> ReadAsync(DbContext db, IReadOnlyList<ImportEffect> effects, CancellationToken cancellationToken)
    {
        var result = effects.ToArray();
        var last = result.Select((effect, index) => (effect, index)).GroupBy(e => (e.effect.Model, e.effect.Key)).Select(g => g.Last())
            .Where(e => e.effect.Action != ImportEffectAction.Deleted).GroupBy(e => e.effect.Model);

        db.ChangeTracker.Clear();
        foreach (var records in last)
        {
            var type = db.Model.FindEntityType(records.Key)!;
            if (type.IsOwned())
                continue;
            foreach (var chunk in records.Chunk(KeysPerQuery))
            {
                var keys = chunk.Select(r => RecordValues.ReadKey(type, r.effect.Key)).ToList();
                await LoadAsync(db, type, keys, cancellationToken);
                var stored = db.ChangeTracker.Entries().Where(e => e.Metadata == type).ToDictionary(RecordValues.WriteKey);
                foreach (var (effect, index) in chunk)
                {
                    if (stored.TryGetValue(effect.Key, out var entry))
                        result[index] = effect with { After = RecordValues.Write(entry, original: false), TokenAfter = RecordValues.WriteToken(entry) };
                }
                db.ChangeTracker.Clear();
            }
        }
        return result;
    }

    /// <summary>Tracks the records the effects name, as they are now; one that is gone is not tracked.</summary>
    public static async Task TrackAsync(DbContext db, IReadOnlyList<ImportEffect> effects, CancellationToken cancellationToken)
    {
        foreach (var records in effects.GroupBy(e => e.Model))
        {
            if (db.Model.FindEntityType(records.Key) is not { } type || type.IsOwned())
                continue;
            foreach (var keys in records.Select(e => e.Key).Distinct().Chunk(KeysPerQuery))
                await LoadAsync(db, type, [.. keys.Select(k => RecordValues.ReadKey(type, k))], cancellationToken);
        }
    }

    /// <summary>Tracks the records of the keys: in one query when the key is one column, otherwise one at a time.</summary>
    private static async Task LoadAsync(DbContext db, IEntityType type, List<object?[]> keys, CancellationToken cancellationToken)
    {
        var key = type.FindPrimaryKey()!.Properties;
        if (key.Count > 1 || type.HasSharedClrType)
        {
            foreach (var values in keys)
                await db.FindAsync(type.ClrType, values, cancellationToken);
            return;
        }
        var query = typeof(StoredValues).GetMethod(nameof(LoadByKeyAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(type.ClrType, key[0].ClrType);
        await (Task)query.Invoke(null, [db, key[0].Name, keys.Select(k => k[0]).ToList(), cancellationToken])!;
    }

    private static Task LoadByKeyAsync<TEntity, TKey>(DbContext db, string key, List<object?> values, CancellationToken cancellationToken)
        where TEntity : class
    {
        var wanted = values.Select(v => (TKey)v!).ToList();
        return db.Set<TEntity>().IgnoreAutoIncludes().Where(e => wanted.Contains(EF.Property<TKey>(e, key))).LoadAsync(cancellationToken);
    }
}

/// <summary>An entity's values as JSON, by property name, and back.</summary>
internal static class RecordValues
{
    public static string WriteKey(EntityEntry entry) =>
        JsonSerializer.Serialize(entry.Metadata.FindPrimaryKey()!.Properties.Select(p => entry.Property(p.Name).CurrentValue).ToList(), ImportRows.Json);

    public static object?[] ReadKey(IEntityType type, string key)
    {
        var elements = JsonSerializer.Deserialize<List<JsonElement>>(key, ImportRows.Json)!;
        var properties = type.FindPrimaryKey()!.Properties;
        return properties.Select((p, i) => elements[i].Deserialize(p.ClrType, ImportRows.Json)).ToArray();
    }

    public static string Write(EntityEntry entry, bool original) =>
        JsonSerializer.Serialize(
            entry.Metadata.GetProperties().ToDictionary(p => p.Name, p => original ? entry.Property(p.Name).OriginalValue : entry.Property(p.Name).CurrentValue),
            ImportRows.Json);

    public static string? WriteToken(EntityEntry entry)
    {
        var tokens = entry.Metadata.GetProperties().Where(p => p.IsConcurrencyToken).ToList();
        return tokens.Count == 0 ? null : JsonSerializer.Serialize(tokens.ToDictionary(p => p.Name, p => entry.Property(p.Name).CurrentValue), ImportRows.Json);
    }

    /// <summary>
    /// Whether the record is as the commit left it: by its concurrency token when it has one, otherwise by every value. A record the
    /// commit deleted is as it left it when it is still gone.
    /// </summary>
    public static bool IsAsCommitted(DbContext db, IEntityType type, object? entity, ImportEffect last)
    {
        if (last.Action == ImportEffectAction.Deleted)
            return entity is null;
        if (entity is null)
            return false;

        var entry = db.Entry(entity);
        var expected = Read(last.TokenAfter ?? last.After);
        foreach (var (name, element) in expected)
        {
            var property = type.FindProperty(name);
            if (property is null)
                return false; // the model lost a column the commit wrote: nothing can be said to be unchanged
            var want = element.Deserialize(property.ClrType, ImportRows.Json);
            if (!property.GetValueComparer().Equals(want, entry.Property(name).CurrentValue))
                return false;
        }
        return true;
    }

    public static void Restore(EntityEntry entry, IEntityType type, string? before)
    {
        foreach (var (name, element) in Read(before))
        {
            var property = type.FindProperty(name);
            if (property is null || property.IsPrimaryKey() || property.ValueGenerated.HasFlag(ValueGenerated.OnUpdate))
                continue;
            entry.Property(name).CurrentValue = element.Deserialize(property.ClrType, ImportRows.Json);
        }
    }

    public static object Recreate(DbContext db, IEntityType type, string? before)
    {
        var entity = Activator.CreateInstance(type.ClrType)
            ?? throw new InvalidOperationException($"{type.ShortName()} cannot be created to put a deleted record back.");
        var entry = db.Entry(entity);
        foreach (var (name, element) in Read(before))
        {
            var property = type.FindProperty(name);
            if (property is null || property.ValueGenerated.HasFlag(ValueGenerated.OnUpdate))
                continue;
            entry.Property(name).CurrentValue = element.Deserialize(property.ClrType, ImportRows.Json);
        }
        entry.State = EntityState.Added;
        return entity;
    }

    private static Dictionary<string, JsonElement> Read(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, ImportRows.Json) ?? [];
}
