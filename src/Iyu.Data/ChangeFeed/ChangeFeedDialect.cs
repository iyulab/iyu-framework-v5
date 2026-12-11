using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Iyu.Data.ChangeFeed;

/// <summary>
/// How one database reads the change record: the rows below the safe bound after a position, the bound, the time measured
/// before it, and whether any committed row already sits at or above it.
/// </summary>
/// <remarks>
/// The safe bound is the lowest sequence a transaction still open may hold; every row below it is committed or gone. A
/// dialect that cannot say so would let a reader step past a row that commits later, so a database without one is refused
/// rather than read by sequence alone.
/// </remarks>
public abstract class ChangeFeedDialect
{
    /// <summary>Reads up to <paramref name="limit"/> rows of <paramref name="dataset"/> after <paramref name="after"/>.</summary>
    public abstract Task<ChangeFeedRead> ReadAsync(
        DbContext context, ChangeFeedTable table, string dataset, ChangeFeedPosition? after, int limit,
        CancellationToken cancellationToken);

    private protected static List<(string Name, object? Value)> Parameters(int limit, string dataset, ChangeFeedPosition? after)
    {
        List<(string, object?)> list = [("@limit", limit), ("@dataset", dataset), ("@floor", ChangeFeedFloor.Dataset(dataset))];
        if (after is { } p) list.AddRange([("@seq", p.Seq), ("@id", p.Id)]);
        return list;
    }

    internal static ChangeFeedDialect? ForProvider(string? provider) => provider switch
    {
        "Microsoft.EntityFrameworkCore.SqlServer" => new SqlServerChangeFeedDialect(),
        "Npgsql.EntityFrameworkCore.PostgreSQL" => new PostgresChangeFeedDialect(),
        _ => null,
    };

    /// <summary>Runs <paramref name="sql"/> on the context's connection, opening it for the call when it is closed.</summary>
    protected static async Task<T> RunAsync<T>(
        DbContext context, string sql, IReadOnlyList<(string Name, object? Value)> parameters,
        Func<DbDataReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        if (context.Database.CurrentTransaction is not null
            || System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException(
                "Read the change record outside a transaction: inside one, the rows it skips or waits on depend on the " +
                "transaction's isolation, and the bound it reads stops at the transaction's own writes.");

        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return await read(reader, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>Where a reader stands: after the row with this sequence and id.</summary>
public readonly record struct ChangeFeedPosition(long Seq, Guid Id);

/// <summary>One row of the record as a dialect reads it.</summary>
public readonly record struct ChangeFeedRow(Guid Id, string Key, bool Removed, DateTimeOffset At, long Seq);

/// <summary>What one dialect read returned.</summary>
/// <param name="Rows">The rows below the bound after the position, in order.</param>
/// <param name="Bound">The safe bound the rows were read under.</param>
/// <param name="MeasuredAt">The database's time, measured before the bound.</param>
/// <param name="CommittedAtOrAboveBound">Whether a committed row of the dataset already sits at or above the bound.</param>
/// <param name="Floor">
/// The sequence every change below has been purged, read after the rows — the highest of the dataset's floor rows;
/// <see langword="null"/> when nothing has been purged.
/// </param>
public sealed record ChangeFeedRead(
    IReadOnlyList<ChangeFeedRow> Rows, long Bound, DateTimeOffset MeasuredAt, bool CommittedAtOrAboveBound, long? Floor = null);

/// <summary>The record's table and column names as the model maps them, delimited for the database.</summary>
public sealed class ChangeFeedTable
{
    internal ChangeFeedTable(IEntityType record, ISqlGenerationHelper sql)
    {
        var table = StoreObjectIdentifier.Table(record.GetTableName()!, record.GetSchema());
        string Column(string property) => sql.DelimitIdentifier(record.FindProperty(property)!.GetColumnName(table)!);

        Name = sql.DelimitIdentifier(table.Name, table.Schema);
        Id = Column(nameof(IIyuChangeRecord.Id));
        Dataset = Column(nameof(IIyuChangeRecord.Dataset));
        Key = Column(nameof(IIyuChangeRecord.Key));
        Removed = Column(nameof(IIyuChangeRecord.Removed));
        At = Column(nameof(IIyuChangeRecord.At));
        Seq = Column(nameof(IIyuChangeRecord.Seq));
    }

    /// <summary>The delimited table name, with its schema.</summary>
    public string Name { get; }

    /// <summary>The delimited column of <see cref="IIyuChangeRecord.Id"/>.</summary>
    public string Id { get; }

    /// <summary>The delimited column of <see cref="IIyuChangeRecord.Dataset"/>.</summary>
    public string Dataset { get; }

    /// <summary>The delimited column of <see cref="IIyuChangeRecord.Key"/>.</summary>
    public string Key { get; }

    /// <summary>The delimited column of <see cref="IIyuChangeRecord.Removed"/>.</summary>
    public string Removed { get; }

    /// <summary>The delimited column of <see cref="IIyuChangeRecord.At"/>.</summary>
    public string At { get; }

    /// <summary>The delimited column of <see cref="IIyuChangeRecord.Seq"/>.</summary>
    public string Seq { get; }
}

/// <summary>
/// SQL Server: the bound is <c>MIN_ACTIVE_ROWVERSION()</c>, and both reads skip locked rows (<c>READPAST</c>) — without it, a
/// database with <c>READ_COMMITTED_SNAPSHOT</c> off waits on an open write even for the rows below the bound.
/// </summary>
internal sealed class SqlServerChangeFeedDialect : ChangeFeedDialect
{
    public override Task<ChangeFeedRead> ReadAsync(
        DbContext context, ChangeFeedTable t, string dataset, ChangeFeedPosition? after, int limit,
        CancellationToken cancellationToken)
    {
        var position = after is null
            ? ""
            : $" AND ({t.Seq} > CAST(@seq AS binary(8)) OR ({t.Seq} = CAST(@seq AS binary(8)) AND {t.Id} > @id))";
        var sql = $"""
            SET NOCOUNT ON;
            DECLARE @at datetimeoffset = SYSDATETIMEOFFSET();
            DECLARE @bound binary(8) = MIN_ACTIVE_ROWVERSION();
            SELECT TOP (@limit) {t.Id}, {t.Key}, {t.Removed}, {t.At}, CAST({t.Seq} AS bigint)
              FROM {t.Name} WITH (READPAST)
             WHERE {t.Dataset} = @dataset AND {t.Seq} < @bound{position}
             ORDER BY {t.Seq}, {t.Id};
            SELECT @at, CAST(@bound AS bigint),
                   CASE WHEN EXISTS (SELECT 1 FROM {t.Name} WITH (READPAST)
                                      WHERE {t.Dataset} = @dataset AND {t.Seq} >= @bound) THEN 1 ELSE 0 END,
                   (SELECT MAX(TRY_CAST({t.Key} AS bigint)) FROM {t.Name} WITH (READPAST) WHERE {t.Dataset} = @floor);
            """;
        return RunAsync(context, sql,
            Parameters(limit, dataset, after),
            async (reader, ct) =>
            {
                var rows = new List<ChangeFeedRow>();
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    rows.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetBoolean(2),
                        reader.GetFieldValue<DateTimeOffset>(3), reader.GetInt64(4)));
                await reader.NextResultAsync(ct).ConfigureAwait(false);
                await reader.ReadAsync(ct).ConfigureAwait(false);
                return new ChangeFeedRead(rows, reader.GetInt64(1), reader.GetFieldValue<DateTimeOffset>(0), reader.GetInt32(2) == 1,
                    reader.IsDBNull(3) ? null : reader.GetInt64(3));
            }, cancellationToken);
    }
}

/// <summary>
/// PostgreSQL: the bound is <c>pg_snapshot_xmin(pg_current_snapshot())</c>, read with the rows and the check in one statement
/// so all three see the same snapshot. <c>xid8</c> has no cast to <c>bigint</c>; it goes through text both ways.
/// </summary>
internal sealed class PostgresChangeFeedDialect : ChangeFeedDialect
{
    public override Task<ChangeFeedRead> ReadAsync(
        DbContext context, ChangeFeedTable t, string dataset, ChangeFeedPosition? after, int limit,
        CancellationToken cancellationToken)
    {
        var position = after is null
            ? ""
            : $" AND ({t.Seq} > (@seq)::text::xid8 OR ({t.Seq} = (@seq)::text::xid8 AND {t.Id} > @id))";
        var sql = $"""
            WITH b AS (SELECT statement_timestamp() AS at, pg_snapshot_xmin(pg_current_snapshot()) AS bound)
            SELECT b.at, b.bound::text::bigint,
                   EXISTS (SELECT 1 FROM {t.Name} x WHERE x.{t.Dataset} = @dataset AND x.{t.Seq} >= b.bound),
                   (SELECT MAX(f.{t.Key}::bigint) FROM {t.Name} f WHERE f.{t.Dataset} = @floor),
                   r.{t.Id}, r.{t.Key}, r.{t.Removed}, r.{t.At}, r.{t.Seq}::text::bigint
              FROM b
              LEFT JOIN LATERAL (
                SELECT * FROM {t.Name}
                 WHERE {t.Dataset} = @dataset AND {t.Seq} < b.bound{position}
                 ORDER BY {t.Seq}, {t.Id}
                 LIMIT @limit) r ON true
             ORDER BY r.{t.Seq}, r.{t.Id}
            """;
        return RunAsync(context, sql,
            Parameters(limit, dataset, after),
            async (reader, ct) =>
            {
                var rows = new List<ChangeFeedRow>();
                DateTimeOffset at = default;
                long bound = 0;
                var above = false;
                long? floor = null;
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    at = reader.GetFieldValue<DateTimeOffset>(0);
                    bound = reader.GetInt64(1);
                    above = reader.GetBoolean(2);
                    floor = reader.IsDBNull(3) ? null : reader.GetInt64(3);
                    if (!reader.IsDBNull(4))
                        rows.Add(new(reader.GetGuid(4), reader.GetString(5), reader.GetBoolean(6),
                            reader.GetFieldValue<DateTimeOffset>(7), reader.GetInt64(8)));
                }
                return new ChangeFeedRead(rows, bound, at, above, floor);
            }, cancellationToken);
    }
}

/// <summary>
/// Where a purge has removed changes below: rows of the record itself, under the dataset's name with a leading <c>$</c>,
/// whose key is the sequence. A purge adds one and commits it before it removes anything, and a read takes the highest
/// after its rows, so a read that a purge's removal reaches sees the raised floor.
/// </summary>
internal static class ChangeFeedFloor
{
    public static string Dataset(string dataset) => "$" + dataset;

    public static long Parse(string key) => long.Parse(key, System.Globalization.CultureInfo.InvariantCulture);

    public static string Format(long seq) => seq.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
