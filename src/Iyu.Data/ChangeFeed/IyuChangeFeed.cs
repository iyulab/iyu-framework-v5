using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Iyu.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Iyu.Data.ChangeFeed;

/// <summary>Reads a dataset's changes from where a reader last stood.</summary>
public interface IIyuChangeFeed
{
    /// <summary>
    /// Reads up to <paramref name="pageSize"/> changes of <paramref name="dataset"/> after <paramref name="token"/> (from the
    /// start of the record when it is <see langword="null"/>).
    /// </summary>
    /// <exception cref="ArgumentException">The dataset is not tracked, or the token is not one this feed issued for it.</exception>
    /// <exception cref="ChangeFeedTokenExpiredException">The token stands before changes that are no longer kept; read the dataset from the start.</exception>
    Task<ChangeFeedPage> ReadAsync(string dataset, string? token, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// A token that stands at now, with no rows: what a reader takes before reading the whole dataset, so the changes made
    /// while it reads come in its next read.
    /// </summary>
    Task<string> StartFromNowAsync(string dataset, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the changes older than <see cref="IyuChangeFeedOptions.Retention"/> from every tracked dataset, and raises
    /// each dataset's floor first so a token that stood before them is refused rather than read past a gap. Does nothing
    /// when no retention is set.
    /// </summary>
    Task PurgeAsync(CancellationToken cancellationToken = default);

    /// <summary>The dataset <paramref name="entity"/> (or an entity it derives from) is tracked under; null when none.</summary>
    ChangeFeedDatasetInfo? FindDataset(Type entity);
}

/// <summary>A tracked dataset: the name readers ask for, and whether every reader may learn any of its keys.</summary>
public sealed record ChangeFeedDatasetInfo(string Name, bool KeysVisibleToEveryReader);

/// <summary>
/// The token stands before changes a purge has removed: its reader reads the whole dataset again and takes a new token.
/// </summary>
public sealed class ChangeFeedTokenExpiredException(string dataset)
    : Exception($"The token of the dataset '{dataset}' stands before changes that are no longer kept; read the dataset again.")
{
    /// <summary>The dataset the token was for.</summary>
    public string Dataset { get; } = dataset;
}

/// <summary>One read of the change record.</summary>
/// <param name="Changes">The changes in commit order. A row may appear more than once; the last one is its current kind.</param>
/// <param name="Token">Where the next read starts.</param>
/// <param name="More">Whether more changes are already readable; read again with <paramref name="Token"/> at once.</param>
/// <param name="CaughtUpTo">
/// Every change committed before this time has now been read. It moves only on a read that reaches the end of what is
/// readable while no transaction older than the read holds a change back; while one does, it stays where the token had it.
/// <see langword="null"/> until the first such read.
/// </param>
public sealed record ChangeFeedPage(IReadOnlyList<ChangeFeedChange> Changes, string Token, bool More, DateTimeOffset? CaughtUpTo);

/// <summary>One change: the row's key, whether it was removed, and when the change was saved.</summary>
public sealed record ChangeFeedChange(string Key, bool Removed, DateTimeOffset At);

internal sealed class IyuChangeFeed<TContext, TRecord>(TContext context, ChangeFeedRegistration registration, TimeProvider? clock = null)
    : IIyuChangeFeed
    where TContext : DbContext
    where TRecord : class, IIyuChangeRecord, new()
{
    public ChangeFeedDatasetInfo? FindDataset(Type entity) =>
        registration.Options.ForType(entity) is { } d ? new ChangeFeedDatasetInfo(d.Name, d.KeysVisibleToEveryReader) : null;

    public async Task PurgeAsync(CancellationToken cancellationToken = default)
    {
        if (registration.Options.Retention is not { } retention) return;
        var cutoff = (clock ?? TimeProvider.System).GetUtcNow() - retention;
        var dialect = Dialect();
        var table = Table();
        foreach (var dataset in registration.Options.Datasets)
        {
            // Only committed rows: those below the bound.
            var bound = (await dialect.ReadAsync(context, table, dataset.Name, null, 0, cancellationToken).ConfigureAwait(false)).Bound;
            if (await RaiseFloorAsync(dataset.Name, cutoff, bound, cancellationToken).ConfigureAwait(false) is not { } floor)
                continue;

            // Below the floor only: the rows of one transaction share a sequence on PostgreSQL, and a reader may stand
            // between them — the floor's own sequence is kept whole. In batches, so no one statement locks the table.
            while (await Records().Where(r => r.Dataset == dataset.Name && r.Seq < floor)
                       .OrderBy(r => r.Seq).Take(PurgeBatch)
                       .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) == PurgeBatch)
            {
            }

            // Floors below this one tell a reader nothing more; the highest stays.
            var stale = (await Records().Where(r => r.Dataset == ChangeFeedFloor.Dataset(dataset.Name))
                    .Select(r => new { r.Id, r.Key }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Where(m => ChangeFeedFloor.Parse(m.Key) < floor).Select(m => m.Id).ToList();
            if (stale.Count > 0)
                await Records().Where(r => stale.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private const int PurgeBatch = 1000;

    private IQueryable<TRecord> Records() => context.Set<TRecord>();

    /// <summary>
    /// Raises the dataset's floor — every change below it is removed — to the newest change past the retention, and
    /// commits it before anything is removed. A floor is a row of its own, never updated, and readers take the highest:
    /// two hosts purging at once cannot lower it, and a reader skipping a locked row never misses the floor in force.
    /// </summary>
    /// <returns>The floor now in force; null when nothing is past the retention.</returns>
    private async Task<long?> RaiseFloorAsync(string dataset, DateTimeOffset cutoff, long bound, CancellationToken cancellationToken)
    {
        var last = await Records()
            .Where(r => r.Dataset == dataset && r.At < cutoff && r.Seq < bound)
            .OrderByDescending(r => r.Seq).Select(r => (long?)r.Seq)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (last is null) return null;

        var floorName = ChangeFeedFloor.Dataset(dataset);
        var inForce = (await Records().Where(r => r.Dataset == floorName).Select(r => r.Key)
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(k => (long?)ChangeFeedFloor.Parse(k)).Max();
        if (inForce >= last) return inForce;

        var marker = new TRecord { Id = Guid.NewGuid(), Dataset = floorName, Key = ChangeFeedFloor.Format(last.Value), At = cutoff };
        context.Add(marker);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        context.Entry(marker).State = EntityState.Detached;
        return last;
    }

    public async Task<ChangeFeedPage> ReadAsync(
        string dataset, string? token, int pageSize, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        var name = Dataset(dataset);
        var at = token is null ? default : ChangeFeedToken.Parse(token, name);

        var read = await Dialect().ReadAsync(context, Table(), name, at.Position, pageSize + 1, cancellationToken)
            .ConfigureAwait(false);
        // Taken after the rows: a purge that removed any of them had raised and committed the floor first.
        if (read.Floor is { } floor && (at.Position is not { } from || from.Seq < floor))
            throw new ChangeFeedTokenExpiredException(name);
        var more = read.Rows.Count > pageSize;
        var rows = more ? read.Rows.Take(pageSize).ToList() : read.Rows;

        var position = rows.Count > 0 ? new ChangeFeedPosition(rows[^1].Seq, rows[^1].Id) : at.Position;
        // Everything below the bound has been read once the read is not cut short; and when no committed row sits at or
        // above it, everything committed by the time measured before it is below it. Otherwise the bound is held back by an
        // older open transaction, and the time stays where it was — late, never early.
        var caughtUp = !more && !read.CommittedAtOrAboveBound ? read.MeasuredAt : at.CaughtUpTo;

        return new ChangeFeedPage(
            rows.Select(r => new ChangeFeedChange(r.Key, r.Removed, r.At)).ToList(),
            new ChangeFeedToken(name, position, caughtUp).ToString(),
            more,
            caughtUp);
    }

    public async Task<string> StartFromNowAsync(string dataset, CancellationToken cancellationToken = default)
    {
        var name = Dataset(dataset);
        var read = await Dialect().ReadAsync(context, Table(), name, null, 0, cancellationToken).ConfigureAwait(false);
        // Below the bound everything is committed and is the "before" a full read sees; a row at or above it — committed
        // or not yet — comes after this token.
        return new ChangeFeedToken(name, new ChangeFeedPosition(read.Bound - 1, MaxGuid), null).ToString();
    }

    private static readonly Guid MaxGuid = new("ffffffff-ffff-ffff-ffff-ffffffffffff");

    private string Dataset(string dataset) =>
        registration.Options.ForName(dataset)?.Name
        ?? throw new ArgumentException($"No dataset named '{dataset}' records its changes.", nameof(dataset));

    private ChangeFeedDialect Dialect() =>
        registration.Options.Dialect ?? ChangeFeedDialect.ForProvider(context.Database.ProviderName)
        ?? throw new InvalidOperationException(
            $"The change record cannot be read on {context.Database.ProviderName}: it has no safe bound for it.");

    private ChangeFeedTable Table() =>
        new(context.Model.FindEntityType(registration.Record)!, context.GetService<ISqlGenerationHelper>());
}

internal static class ChangeFeedModel
{
    /// <summary>The problems that keep <paramref name="context"/> from recording and reading changes; empty when none.</summary>
    internal static IReadOnlyList<string> Problems(DbContext context, ChangeFeedRegistration registration)
    {
        var problems = new List<string>();
        var model = context.Model;
        var options = registration.Options;

        if (options.Dialect is null && ChangeFeedDialect.ForProvider(context.Database.ProviderName) is null)
            problems.Add($"use SQL Server or PostgreSQL, or set a dialect for {context.Database.ProviderName}");

        var record = model.FindEntityType(registration.Record);
        if (record is null)
            problems.Add($"map {registration.Record.Name} in {context.GetType().Name}");
        else
            CheckRecord(record, problems);

        foreach (var dataset in options.Datasets)
        {
            var entity = model.FindEntityType(dataset.Entity);
            if (entity is null)
            {
                problems.Add($"map {dataset.Entity.Name}, which records its changes");
                continue;
            }

            var key = entity.FindPrimaryKey();
            if (key is null || key.Properties.Count != 1)
                problems.Add($"give {entity.ClrType.Name} a single-column key, which its change rows carry");
            else if (key.Properties[0].ValueGenerated != ValueGenerated.Never && key.Properties[0].ClrType != typeof(Guid))
                problems.Add($"give {entity.ClrType.Name} a key the application sets (a Guid), not one the database generates");

            // A filter is declared on the root of a hierarchy and applies to every type in it.
            if (entity.GetRootType().GetDeclaredQueryFilters().Count > 0 && !dataset.KeysVisibleToEveryReader)
                problems.Add(
                    $"say that every reader may learn {entity.ClrType.Name}'s keys past its query filter " +
                    "(Track(keysVisibleToEveryReader: true)), or not record its changes");
        }

        return problems;
    }

    private static void CheckRecord(IEntityType record, List<string> problems)
    {
        var name = record.ClrType.Name;
        var key = record.FindPrimaryKey();
        if (key is null || key.Properties.Count != 1 || key.Properties[0].Name != nameof(IIyuChangeRecord.Id))
            problems.Add($"give {name} a single-column key on Id");

        foreach (var member in typeof(IIyuChangeRecord).GetProperties())
        {
            var property = record.FindProperty(member.Name);
            if (property is null) problems.Add($"map {name}.{member.Name}");
            else if (property.ClrType != member.PropertyType)
                problems.Add($"map {name}.{member.Name} as {member.PropertyType.Name}, not {property.ClrType.Name}");
        }

        if (record.FindProperty(nameof(IIyuChangeRecord.Seq)) is { } seq)
        {
            if (seq.ValueGenerated != ValueGenerated.OnAddOrUpdate)
                problems.Add($"map {name}.Seq as computed by the database ([DatabaseGenerated(DatabaseGeneratedOption.Computed)])");

            var indexed = record.GetIndexes().Select(IndexColumns.Of).Any(columns =>
                columns[0] == seq
                || (columns.Count > 1 && columns[0].Name == nameof(IIyuChangeRecord.Dataset) && columns[1] == seq));
            if (!indexed)
                problems.Add($"index {name}.Seq (alone, or after Dataset), or every read scans the whole record");
        }
    }
}

/// <summary>A reader's place, carried between reads as opaque text.</summary>
/// <remarks>
/// It is not signed: a reader that makes up a token skips or repeats changes it may read anyway, and the rows a change points
/// at are read under the dataset's own policies.
/// </remarks>
internal readonly record struct ChangeFeedToken(string Dataset, ChangeFeedPosition? Position, DateTimeOffset? CaughtUpTo)
{
    private const string Version = "1";

    public override string ToString()
    {
        var text = string.Join('|',
            Version,
            Dataset,
            Position is { } p ? p.Seq.ToString(CultureInfo.InvariantCulture) : "",
            Position is { } q ? q.Id.ToString("N") : "",
            CaughtUpTo is { } c ? c.UtcTicks.ToString(CultureInfo.InvariantCulture) : "");
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));
    }

    public static ChangeFeedToken Parse(string token, string dataset)
    {
        string[] parts;
        try
        {
            parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(token)).Split('|');
        }
        catch (FormatException)
        {
            throw Invalid();
        }

        if (parts.Length != 5 || parts[0] != Version || parts[1] != dataset) throw Invalid();

        ChangeFeedPosition? position = null;
        if (parts[2].Length > 0)
        {
            if (!long.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seq)
                || !Guid.TryParseExact(parts[3], "N", out var id))
                throw Invalid();
            position = new ChangeFeedPosition(seq, id);
        }

        DateTimeOffset? caughtUp = null;
        if (parts[4].Length > 0)
        {
            if (!long.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)) throw Invalid();
            caughtUp = new DateTimeOffset(ticks, TimeSpan.Zero);
        }

        return new ChangeFeedToken(dataset, position, caughtUp);

        ArgumentException Invalid() => new($"The token was not issued for the dataset '{dataset}'.", nameof(token));
    }
}
