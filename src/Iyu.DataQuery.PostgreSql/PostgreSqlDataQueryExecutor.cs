using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Iyu.DataQuery.PostgreSql;

/// <summary>
/// Runs a statement for a caller on PostgreSQL. The statement runs on a connection of the read role, which may read the registered views
/// and nothing else and is a member of no role it could switch to; in a read-only transaction with a time limit; with the caller's scope
/// in a table the application's connection writes, keyed by the read connection's process id, which the views read through the scope view
/// with their owner's privileges. Whatever the statement says — <c>set_config</c>, <c>SET ROLE</c>, a reach for a table — it sees what the
/// caller may see and nothing else.
/// </summary>
/// <remarks>
/// Every run checks, on the read connection itself, that the role is bounded (<see cref="PostgreSqlDataQuerySetup"/>) and refuses to run
/// when it is not. A read connection is opened for one run and closed after it, so that session state a statement leaves behind (an
/// advisory lock) does not outlive it. The statement is sent as one command, wrapped on lines of its own to cap the rows.
/// </remarks>
public sealed class PostgreSqlDataQueryExecutor : IDataQueryExecutor, IAsyncDisposable
{
    private readonly PostgreSqlDataQueryOptions _options;
    private readonly IReadOnlyCollection<string> _views;
    private readonly IDataQueryScope _scope;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _slots;
    private readonly SemaphoreSlim _setUpGate = new(1, 1);
    private readonly ConcurrentDictionary<string, NpgsqlDataSource> _sources = new();
    private volatile bool _ready;
    private DateTimeOffset _lastSetUp = DateTimeOffset.MinValue;

    /// <summary>Creates the executor. <paramref name="registry"/> is the guard's: its views are the ones granted to the read role.</summary>
    public PostgreSqlDataQueryExecutor(PostgreSqlDataQueryOptions options, PostgreSqlGuardOptions registry, IDataQueryScope scope,
        ILogger<PostgreSqlDataQueryExecutor>? logger = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(scope);
        _options = options;
        _views = [.. registry.Views];
        _scope = scope;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _clock = clock ?? TimeProvider.System;
        _slots = new SemaphoreSlim(Math.Max(1, _options.MaxConnections), Math.Max(1, _options.MaxConnections));
    }

    /// <inheritdoc />
    public async Task<DataQueryResult> RunAsync(DataQueryStatement statement, ClaimsPrincipal caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(caller);
        var body = statement.Sql.Trim();
        if (body.EndsWith(';')) body = body[..^1];
        if (string.IsNullOrEmpty(_options.ConnectionString) || string.IsNullOrEmpty(_options.ReaderPassword))
            throw Unavailable("the read connection is not configured (a connection string and the read role's password)");

        if (_options.SetUp && !_ready) await SetUpAsync(force: false, cancellationToken).ConfigureAwait(false);
        var scope = (await _scope.ScopeForAsync(caller, cancellationToken).ConfigureAwait(false)).ToJsonString();

        if (!await _slots.WaitAsync(_options.WaitForConnection, cancellationToken).ConfigureAwait(false))
            throw new DataQueryExecutionException(DataQueryExecutionException.Busy, "every read connection is in use");
        try
        {
            try
            {
                return await RunOnReaderAsync(scope, body, statement.Parameters, cancellationToken).ConfigureAwait(false);
            }
            catch (DataQueryExecutionException e) when (_options.SetUp
                && e.Code is DataQueryExecutionException.Denied or DataQueryExecutionException.Unavailable)
            {
                // A registered view created after the grants were made (a deployment that applies the schema after the host starts), or a
                // role that drifted: set up again, and run again only when that changed something — a reach for a table stays refused.
                if (await SetUpAsync(force: false, cancellationToken).ConfigureAwait(false) != PostgreSqlDataQuerySetup.Outcome.MadeReady) throw;
                return await RunOnReaderAsync(scope, body, statement.Parameters, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>Sets up now (<see cref="PostgreSqlDataQueryOptions.SetUp"/>), outside a run — at start, or after the schema changed.
    /// Returns whether the read role is ready.</summary>
    public async Task<bool> SetUpAsync(CancellationToken cancellationToken) =>
        await SetUpAsync(force: true, cancellationToken).ConfigureAwait(false) != PostgreSqlDataQuerySetup.Outcome.NotReady;

    private async Task<PostgreSqlDataQuerySetup.Outcome> SetUpAsync(bool force, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_options.ConnectionString)) return PostgreSqlDataQuerySetup.Outcome.NotReady;
        await _setUpGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // From a run at most once a minute, so a deployment where the role cannot be made ready is not asked on every question; a set-up
            // the host asks for runs whenever it is asked and does not count.
            if (!force)
            {
                if (_clock.GetUtcNow() - _lastSetUp < TimeSpan.FromMinutes(1)) return PostgreSqlDataQuerySetup.Outcome.NotReady;
                _lastSetUp = _clock.GetUtcNow();
            }
            try
            {
                var outcome = await PostgreSqlDataQuerySetup.EnsureAsync(App(), _options, _views, ReaderLogsInAsync, _logger, cancellationToken)
                    .ConfigureAwait(false);
                _ready = outcome != PostgreSqlDataQuerySetup.Outcome.NotReady;
                return outcome;
            }
            catch (Exception e) when (e is NpgsqlException or TimeoutException && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(e, "Setting up data queries failed; questions about data are refused until the read role is ready.");
                _ready = false;
                return PostgreSqlDataQuerySetup.Outcome.NotReady;
            }
        }
        finally
        {
            _setUpGate.Release();
        }
    }

    private async Task<bool> ReaderLogsInAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await Reader().OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private NpgsqlDataSource App() => _sources.GetOrAdd("app", _ => NpgsqlDataSource.Create(_options.ConnectionString!));

    private NpgsqlDataSource Reader() => _sources.GetOrAdd("reader", _ =>
    {
        var builder = new NpgsqlConnectionStringBuilder(_options.ConnectionString)
        {
            Username = _options.ReaderRole,
            Password = _options.ReaderPassword,
            Pooling = false,
            Enlist = false,
            ApplicationName = "iyu-dataquery-reader",
        };
        return NpgsqlDataSource.Create(builder.ConnectionString);
    });

    private async Task<DataQueryResult> RunOnReaderAsync(string scope, string body, IReadOnlyList<object?> parameters, CancellationToken cancellationToken)
    {
        NpgsqlConnection reader;
        try
        {
            reader = await Reader().OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.TooManyConnections)
        {
            throw new DataQueryExecutionException(DataQueryExecutionException.Busy, "the database has no connection to spare", e);
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            throw Unavailable("the read connection cannot be opened", e);
        }
        await using (reader.ConfigureAwait(false))
        {
            // The scope is written before the transaction opens, so its first snapshot sees the row whatever the isolation level.
            var pid = reader.ProcessID;
            var token = Guid.NewGuid();
            try
            {
                await WriteScopeAsync(pid, token, scope, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is NpgsqlException or TimeoutException && !cancellationToken.IsCancellationRequested)
            {
                throw Unavailable("the caller's scope cannot be written", e);
            }
            try
            {
                return await QueryAsync(reader, body, parameters, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await RemoveScopeAsync(pid, token).ConfigureAwait(false);
            }
        }
    }

    private async Task WriteScopeAsync(int pid, Guid token, string scope, CancellationToken cancellationToken)
    {
        await using var command = App().CreateCommand(
            $"INSERT INTO {PostgreSqlDataQuerySetup.Qualified(_options.Schema, _options.ScopeTable)} (pid, token, scope, expires_at) "
            + "VALUES ($1, $2, $3::jsonb, pg_catalog.now() + pg_catalog.make_interval(secs => $4)) "
            + "ON CONFLICT (pid) DO UPDATE SET token = EXCLUDED.token, scope = EXCLUDED.scope, expires_at = EXCLUDED.expires_at");
        command.Parameters.Add(new NpgsqlParameter { Value = pid });
        command.Parameters.Add(new NpgsqlParameter { Value = token });
        command.Parameters.Add(new NpgsqlParameter { Value = scope });
        // Past the time limit with room to spare; a row left by a run that was cut off is not read after it.
        command.Parameters.Add(new NpgsqlParameter { Value = (_options.StatementTimeout + _options.StatementTimeout + TimeSpan.FromSeconds(30)).TotalSeconds });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes this run's row (process id and token), even when the caller gave up. A later run on the same process id overwrites
    /// it anyway; until then its expiry keeps it from being read.</summary>
    private async Task RemoveScopeAsync(int pid, Guid token)
    {
        try
        {
            await using var command = App().CreateCommand(
                $"DELETE FROM {PostgreSqlDataQuerySetup.Qualified(_options.Schema, _options.ScopeTable)} WHERE pid = $1 AND token = $2");
            command.Parameters.Add(new NpgsqlParameter { Value = pid });
            command.Parameters.Add(new NpgsqlParameter { Value = token });
            await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException)
        {
            _logger.LogWarning(e, "A data query scope row could not be removed; it expires on its own.");
        }
    }

    private async Task<DataQueryResult> QueryAsync(NpgsqlConnection reader, string body, IReadOnlyList<object?> parameters, CancellationToken cancellationToken)
    {
        NpgsqlTransaction transaction;
        try
        {
            transaction = await reader.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
        }
        catch (NpgsqlException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw Unavailable("the read transaction cannot be opened", e);
        }
        await using (transaction.ConfigureAwait(false))
        {
            async Task Execute(string text)
            {
                await using var command = new NpgsqlCommand(text, reader, transaction);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await Execute("SET TRANSACTION READ ONLY").ConfigureAwait(false);
            await Execute(string.Create(CultureInfo.InvariantCulture,
                $"SET LOCAL statement_timeout = {Math.Max(1, (long)_options.StatementTimeout.TotalMilliseconds)}")).ConfigureAwait(false);
            await Execute("SET LOCAL standard_conforming_strings = on").ConfigureAwait(false);   // the guard reads string literals so

            bool bounded;
            try
            {
                await using var check = new NpgsqlCommand(
                    "SELECT " + PostgreSqlDataQuerySetup.BoundarySql("current_user", "$1", _options), reader, transaction);
                check.Parameters.Add(new NpgsqlParameter { Value = PostgreSqlDataQuerySetup.Views(_views) });
                bounded = await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
            }
            catch (PostgresException) when (!cancellationToken.IsCancellationRequested)
            {
                bounded = false;
            }
            if (!bounded) throw Unavailable("the read role is not bounded as it must be");

            // One command: a batch command is never split at «;». Lines of its own, so a trailing line comment cannot swallow the limit.
            // The server's limit decides; the client waits a little longer, so the server's refusal is the one that arrives.
            await using var batch = new NpgsqlBatch(reader, transaction) { Timeout = (int)Math.Ceiling(_options.StatementTimeout.TotalSeconds) + 5 };
            var command = new NpgsqlBatchCommand(string.Create(CultureInfo.InvariantCulture,
                $"SELECT * FROM (\n{body}\n) AS iyu_query LIMIT {_options.MaxRows + 1}"));
            foreach (var value in parameters) command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
            batch.BatchCommands.Add(command);
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            string[] columns;
            var reading = false;
            try
            {
                // Parsed and described before it runs: what the database refuses here, no row had a part in. The same error while it runs
                // may be a row's doing, and quote it (a name made from a value).
                await using (await batch.ExecuteReaderAsync(System.Data.CommandBehavior.SchemaOnly, cancellationToken).ConfigureAwait(false)) { }
                reading = true;
                await using var result = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                columns = [.. Enumerable.Range(0, result.FieldCount).Select(result.GetName)];
                while (await result.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                    for (var i = 0; i < result.FieldCount; i++) row[columns[i]] = Plain(result, i);
                    rows.Add(row);
                }
            }
            catch (PostgresException e) when (!cancellationToken.IsCancellationRequested)
            {
                throw Failure(e, reading);
            }
            catch (NpgsqlException e) when (!cancellationToken.IsCancellationRequested)
            {
                throw e.InnerException is TimeoutException
                    ? new DataQueryExecutionException(DataQueryExecutionException.TimedOut, "the statement ran past the time limit", e)
                    : Unavailable("the read connection failed during the run", e);
            }
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            var truncated = rows.Count > _options.MaxRows;
            if (truncated) rows.RemoveRange(_options.MaxRows, rows.Count - _options.MaxRows);
            return new DataQueryResult(columns, rows, truncated);
        }
    }

    /// <summary>
    /// What the database's refusal means, in words that carry no value from the data: a rejection of the statement before
    /// it ran keeps the database's message, which is made of the statement's own words (names, syntax); one while it ran is named by its kind.
    /// </summary>
    private static DataQueryExecutionException Failure(PostgresException e, bool reading) => e.SqlState switch
    {
        PostgresErrorCodes.QueryCanceled => new(DataQueryExecutionException.TimedOut, "the statement ran past the time limit", e),
        PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.ReadOnlySqlTransaction
            => new(DataQueryExecutionException.Denied, $"the read role may not do this ({e.SqlState})", e),
        PostgresErrorCodes.DivisionByZero => new(DataQueryExecutionException.InvalidQuery, $"division by zero ({e.SqlState})", e),
        _ when !reading && e.SqlState.StartsWith("42", StringComparison.Ordinal)
            => new(DataQueryExecutionException.InvalidQuery, $"{e.MessageText}{(e.Hint is { Length: > 0 } hint ? " — " + hint : "")} ({e.SqlState})", e) { FromStatementAlone = true },
        _ when e.SqlState.StartsWith("42", StringComparison.Ordinal) || e.SqlState.StartsWith("22", StringComparison.Ordinal) || e.SqlState is PostgresErrorCodes.CardinalityViolation
            or PostgresErrorCodes.FeatureNotSupported || e.SqlState.StartsWith("54", StringComparison.Ordinal)
            => new(DataQueryExecutionException.InvalidQuery, $"a value or a construct the statement uses cannot be evaluated ({e.SqlState})", e),
        _ => Unavailable($"the database could not run the statement ({e.SqlState})", e),
    };

    private static DataQueryExecutionException Unavailable(string message, Exception? inner = null) =>
        new(DataQueryExecutionException.Unavailable, message, inner);

    /// <summary>A value as <see cref="DataQueryResult"/> carries it: dates and times as ISO text, numbers and booleans as they are.</summary>
    private object? Plain(DbDataReader reader, int i)
    {
        try
        {
            return PlainOrThrow(reader, i);
        }
        catch (Exception e) when (e is InvalidCastException or OverflowException or NotSupportedException)
        {
            throw new DataQueryExecutionException(DataQueryExecutionException.InvalidQuery,
                $"column {reader.GetName(i)} is of a type the result cannot carry ({reader.GetDataTypeName(i)}); convert it in the statement", e);
        }
    }

    private object? PlainOrThrow(DbDataReader reader, int i)
    {
        if (reader.IsDBNull(i)) return null;
        switch (reader.GetDataTypeName(i))
        {
            case "date": return reader.GetFieldValue<DateOnly>(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case "time without time zone": return reader.GetFieldValue<TimeOnly>(i).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            case "timestamp with time zone":
                return TimeZoneInfo.ConvertTime(reader.GetFieldValue<DateTimeOffset>(i), _options.TimeZone)
                    .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            case "timestamp without time zone": return reader.GetFieldValue<DateTime>(i).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            // NaN, ±Infinity and a value past decimal's range are refused as a type the result cannot carry.
            case "numeric": return reader.GetFieldValue<decimal>(i);
        }
        return reader.GetValue(i) switch
        {
            double d when !double.IsFinite(d) => d.ToString(CultureInfo.InvariantCulture),
            float f when !float.IsFinite(f) => f.ToString(CultureInfo.InvariantCulture),
            var v when v is short or int or long or decimal or double or float or bool or string => v,
            Guid g => g.ToString(),
            Array a => string.Join(", ", a.Cast<object?>().Select(x => Convert.ToString(x, CultureInfo.InvariantCulture))),
            var other => Convert.ToString(other, CultureInfo.InvariantCulture),
        };
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var source in _sources.Values) await source.DisposeAsync().ConfigureAwait(false);
        _sources.Clear();
        _slots.Dispose();
        _setUpGate.Dispose();
    }
}
