using System.Globalization;
using System.Security.Claims;
using Microsoft.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Iyu.DataQuery.SqlServer;

/// <summary>
/// Runs a statement for a caller on SQL Server. A run opens a connection of its own, checks that the read user is bounded, writes the
/// caller's scope to the row of that session and then becomes the read user for good (<c>EXECUTE AS USER … WITH NO REVERT</c>): a user
/// without a login that may read the registered views and nothing else. Whatever the statement says — <c>REVERT</c>, <c>EXECUTE AS</c>, a
/// reach for a table — it sees what the caller may see and nothing else.
/// </summary>
/// <remarks>
/// The connection is outside any pool, closed after the run, and never reconnects by itself — a reconnected one would be the application
/// again. SQL Server has no read-only transaction; the read user has no permission to write, and a temporary table a statement makes goes
/// with its connection.
/// </remarks>
public sealed class SqlServerDataQueryExecutor : IDataQueryExecutor, IDisposable
{
    private readonly SqlServerDataQueryOptions _options;
    private readonly IReadOnlyCollection<string> _views;
    private readonly IDataQueryScope _scope;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _slots;
    private readonly SemaphoreSlim _setUpGate = new(1, 1);
    private volatile bool _ready;
    private DateTimeOffset _lastSetUp = DateTimeOffset.MinValue;

    /// <summary>Creates the executor. <paramref name="registry"/> is the guard's: its views are the ones granted to the read user.</summary>
    public SqlServerDataQueryExecutor(SqlServerDataQueryOptions options, SqlServerGuardOptions registry, IDataQueryScope scope,
        ILogger<SqlServerDataQueryExecutor>? logger = null, TimeProvider? clock = null)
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
        if (string.IsNullOrEmpty(_options.ConnectionString)) throw Unavailable("the connection is not configured");

        if (_options.SetUp && !_ready) await SetUpAsync(force: false, cancellationToken).ConfigureAwait(false);
        var scope = (await _scope.ScopeForAsync(caller, cancellationToken).ConfigureAwait(false)).ToJsonString();

        if (!await _slots.WaitAsync(_options.WaitForConnection, cancellationToken).ConfigureAwait(false))
            throw new DataQueryExecutionException(DataQueryExecutionException.Busy, "every read connection is in use");
        try
        {
            try
            {
                return await RunAsReaderAsync(scope, statement, cancellationToken).ConfigureAwait(false);
            }
            catch (DataQueryExecutionException e) when (_options.SetUp
                && e.Code is DataQueryExecutionException.Denied or DataQueryExecutionException.Unavailable)
            {
                // A registered view created after the grants were made (a deployment that applies the schema after the host starts), or a
                // user that drifted: set up again, and run again only when that changed something — a reach for a table stays refused.
                if (await SetUpAsync(force: false, cancellationToken).ConfigureAwait(false) != SqlServerDataQuerySetup.Outcome.MadeReady) throw;
                return await RunAsReaderAsync(scope, statement, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>Sets up now (<see cref="SqlServerDataQueryOptions.SetUp"/>), outside a run — at start, or after the schema changed.
    /// Returns whether the read user is ready.</summary>
    public async Task<bool> SetUpAsync(CancellationToken cancellationToken) =>
        await SetUpAsync(force: true, cancellationToken).ConfigureAwait(false) != SqlServerDataQuerySetup.Outcome.NotReady;

    private async Task<SqlServerDataQuerySetup.Outcome> SetUpAsync(bool force, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_options.ConnectionString)) return SqlServerDataQuerySetup.Outcome.NotReady;
        await _setUpGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // From a run at most once a minute, so a deployment where the user cannot be made ready is not asked on every question; a set-up
            // the host asks for runs whenever it is asked and does not count.
            if (!force)
            {
                if (_clock.GetUtcNow() - _lastSetUp < TimeSpan.FromMinutes(1)) return SqlServerDataQuerySetup.Outcome.NotReady;
                _lastSetUp = _clock.GetUtcNow();
            }
            try
            {
                var outcome = await SqlServerDataQuerySetup.EnsureAsync(_options.ConnectionString, _options, _views, _logger, cancellationToken)
                    .ConfigureAwait(false);
                _ready = outcome != SqlServerDataQuerySetup.Outcome.NotReady;
                return outcome;
            }
            catch (Exception e) when (IsDatabaseFailure(e) && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(e, "Setting up data queries failed; questions about data are refused until the read user is ready.");
                _ready = false;
                return SqlServerDataQuerySetup.Outcome.NotReady;
            }
        }
        finally
        {
            _setUpGate.Release();
        }
    }

    // SqlClient reports a connection that breaks or is cancelled half-way as InvalidOperationException as well.
    private static bool IsDatabaseFailure(Exception e) => e is SqlException or InvalidOperationException or TimeoutException;

    private string ReaderConnectionString => new SqlConnectionStringBuilder(_options.ConnectionString)
    {
        Pooling = false,
        Enlist = false,
        MultipleActiveResultSets = false,
        ConnectRetryCount = 0,   // a connection that came back by itself would be the application, not the read user
        ApplicationName = "iyu-dataquery-reader",
    }.ConnectionString;

    private async Task<DataQueryResult> RunAsReaderAsync(string scope, DataQueryStatement statement, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ReaderConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException e) when (e.Number is 17809 or 10928 or 10929 && !cancellationToken.IsCancellationRequested)
        {
            throw new DataQueryExecutionException(DataQueryExecutionException.Busy, "the database has no connection to spare", e);
        }
        catch (Exception e) when (IsDatabaseFailure(e) && !cancellationToken.IsCancellationRequested)
        {
            throw Unavailable("the read connection cannot be opened", e);
        }

        var token = Guid.NewGuid();
        int? spid = null;
        try
        {
            try
            {
                if (!await SqlServerDataQuerySetup.IsBoundedAsync(connection, _options, SqlServerDataQuerySetup.Views(_options, _views), cancellationToken).ConfigureAwait(false)) throw Unavailable("the read user is not bounded as it must be");
                spid = await WriteScopeAsync(connection, token, scope, cancellationToken).ConfigureAwait(false);
                await BecomeReaderAsync(connection, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (IsDatabaseFailure(e) && !cancellationToken.IsCancellationRequested)
            {
                throw Unavailable("the read connection cannot be made ready", e);
            }
            return await QueryAsync(connection, statement, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await connection.CloseAsync().ConfigureAwait(false);
            if (spid is { } number) await RemoveScopeAsync(number, token).ConfigureAwait(false);
        }
    }

    private async Task<int> WriteScopeAsync(SqlConnection connection, Guid token, string scope, CancellationToken cancellationToken)
    {
        var table = SqlServerDataQuerySetup.Qualified(_options.Schema, _options.ScopeTable);
        await using var command = new SqlCommand(
            $"SET NOCOUNT ON; SET XACT_ABORT ON; BEGIN TRANSACTION; DELETE FROM {table} WHERE spid = @@SPID; "
            + $"INSERT INTO {table} (spid, token, scope, expires_at) VALUES (@@SPID, @token, @scope, DATEADD(second, @seconds, SYSUTCDATETIME())); "
            + "COMMIT; SELECT CONVERT(int, @@SPID)", connection);
        command.Parameters.AddWithValue("@token", token);
        command.Parameters.Add("@scope", System.Data.SqlDbType.NVarChar, -1).Value = scope;
        // Past the time limit with room to spare; a row left by a run that was cut off is not read after it.
        command.Parameters.AddWithValue("@seconds", (2 * TimeoutSeconds) + 30);
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private int TimeoutSeconds => Math.Max(1, (int)Math.Min(int.MaxValue / 4, Math.Ceiling(_options.StatementTimeout.TotalSeconds)));

    // Sent without parameters: with them the client wraps the text in sp_executesql, and both the user and the settings would end with it.
    private async Task BecomeReaderAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await using (var become = new SqlCommand("SET LANGUAGE us_english; "   // dates written yyyy-MM-dd and day names mean the same whatever the login's language is
            + $"EXECUTE AS USER = {SqlServerDataQuerySetup.Literal(_options.ReaderUser)} WITH NO REVERT", connection))
            await become.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await using var who = new SqlCommand("SELECT CASE WHEN USER_ID() = USER_ID(@reader) AND IS_MEMBER('db_owner') = 0 THEN 1 ELSE 0 END", connection);
        who.Parameters.AddWithValue("@reader", _options.ReaderUser);
        if (await who.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1) throw Unavailable("the connection did not become the read user");
    }

    /// <summary>Removes this run's row (session number and token), even when the caller gave up. A later run on the same number overwrites
    /// it anyway; until then its expiry keeps it from being read.</summary>
    private async Task RemoveScopeAsync(int spid, Guid token)
    {
        try
        {
            await using var app = new SqlConnection(_options.ConnectionString);
            await app.OpenAsync(CancellationToken.None).ConfigureAwait(false);
            await using var command = new SqlCommand(
                $"DELETE FROM {SqlServerDataQuerySetup.Qualified(_options.Schema, _options.ScopeTable)} WHERE spid = @spid AND token = @token", app);
            command.Parameters.AddWithValue("@spid", spid);
            command.Parameters.AddWithValue("@token", token);
            await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (IsDatabaseFailure(e))
        {
            _logger.LogWarning(e, "A data query scope row could not be removed; it expires on its own.");
        }
    }

    private async Task<DataQueryResult> QueryAsync(SqlConnection reader, DataQueryStatement statement, CancellationToken cancellationToken)
    {
        // One deadline for the whole run. CommandTimeout starts again at every read, so a statement that hands over its rows slowly would
        // never reach it; it stays as the backstop.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_options.StatementTimeout);
        try
        {
            return await QueryUntilAsync(reader, statement, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (deadline.IsCancellationRequested && (IsDatabaseFailure(e) || e is OperationCanceledException))
        {
            // SqlClient reports an interrupted command as its own error, whichever of the two interrupted it.
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException("The data query was cancelled.", e, cancellationToken);
            throw new DataQueryExecutionException(DataQueryExecutionException.TimedOut, "the statement ran past the time limit", e);
        }
    }

    private async Task<DataQueryResult> QueryUntilAsync(SqlConnection reader, DataQueryStatement statement, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(statement.Sql, reader) { CommandTimeout = TimeoutSeconds };
        for (var i = 0; i < statement.Parameters.Count; i++)
        {
            var value = statement.Parameters[i];
            var parameter = command.Parameters.AddWithValue($"@p{i + 1}", value ?? DBNull.Value);
            if (value is DateTime) parameter.SqlDbType = System.Data.SqlDbType.DateTime2;
        }
        try
        {
            await using var result = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var columns = Names(result);
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            // The rows are cut here and not by SET ROWCOUNT, which would also cut the rows inside the views' functions — and with them
            // every sum and count over them.
            while (await result.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (rows.Count == _options.MaxRows)
                {
                    command.Cancel();
                    return new DataQueryResult(columns, rows, Truncated: true);
                }
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var i = 0; i < columns.Length; i++) row[columns[i]] = Plain(result, i);
                rows.Add(row);
            }
            if (await result.NextResultAsync(cancellationToken).ConfigureAwait(false))
                throw new DataQueryExecutionException(DataQueryExecutionException.InvalidQuery, "the statement returns more than one result") { FromStatementAlone = true };
            return new DataQueryResult(columns, rows, Truncated: false);
        }
        catch (Exception e) when (IsDatabaseFailure(e) && !cancellationToken.IsCancellationRequested)
        {
            var failure = Failure(e, reading: true);
            // Only an error no other name was found for may be the statement's own.
            if (failure is { Code: DataQueryExecutionException.InvalidQuery } && e is SqlException { Number: not 8134 } ran
                && await RefusalAsync(reader, statement, cancellationToken).ConfigureAwait(false) is { } refused && refused.Number == ran.Number)
                failure = Failure(refused, reading: false);
            throw failure;
        }
    }

    /// <summary>What the database refuses about a statement before any row has a part in it, or null. An error while a statement runs may
    /// be a row's doing, and SQL Server quotes the row's value in it, so a failed run is told apart by compiling the statement without
    /// running it. Asked only after a failure: the server keeps no plan for this, and over nested views it can take seconds.</summary>
    private async Task<SqlException?> RefusalAsync(SqlConnection reader, DataQueryStatement statement, CancellationToken cancellationToken)
    {
        try
        {
            await using var describe = new SqlCommand("sys.sp_describe_first_result_set", reader)
            {
                CommandType = System.Data.CommandType.StoredProcedure,
                CommandTimeout = TimeoutSeconds,
            };
            describe.Parameters.Add("@tsql", System.Data.SqlDbType.NVarChar, -1).Value = statement.Sql;
            if (statement.Parameters.Count > 0)
                describe.Parameters.Add("@params", System.Data.SqlDbType.NVarChar, -1).Value = string.Join(", ", statement.Parameters.Select((v, i) => $"@p{i + 1} {TypeOf(v)}"));
            await describe.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (SqlException e) when (!cancellationToken.IsCancellationRequested)
        {
            return e;
        }
    }

    // SQL Server leaves an expression without a name («COUNT(*)») unnamed, and gives two columns the same name when the statement does.
    private static string[] Names(SqlDataReader result)
    {
        var names = new List<string>(result.FieldCount);
        for (var i = 0; i < result.FieldCount; i++)
        {
            var given = result.GetName(i) is { Length: > 0 } name ? name : $"column{i + 1}";
            var unique = given;
            for (var n = 2; names.Contains(unique, StringComparer.Ordinal); n++) unique = $"{given}_{n}";
            names.Add(unique);
        }
        return [.. names];
    }

    private static string TypeOf(object? value) => value switch
    {
        int or short or byte => "int",
        long => "bigint",
        bool => "bit",
        decimal => "decimal(38, 10)",
        double or float => "float",
        DateOnly => "date",
        DateTime => "datetime2",
        Guid => "uniqueidentifier",
        _ => "nvarchar(4000)",
    };

    /// <summary>
    /// What the database's refusal means, in words that carry no value from the data: a rejection of the statement before it ran keeps the
    /// database's message, which is made of the statement's own words (names, syntax); one while it ran is named by its number.
    /// </summary>
    private static DataQueryExecutionException Failure(Exception e, bool reading)
    {
        if (e is not SqlException sql) return Unavailable("the read connection failed during the run", e);
        // The first error is the cause; «could not be analyzed» and the like follow it.
        var number = sql.Number;
        return number switch
        {
            -2 or 1222 => new(DataQueryExecutionException.TimedOut, "the statement ran past the time limit", e),
            229 or 230 or 262 or 297 or 300 or 916 or 15151 or 15247 or 15517
                => new(DataQueryExecutionException.Denied, $"the read user may not do this ({number})", e),
            8134 when reading => new(DataQueryExecutionException.InvalidQuery, $"division by zero ({number})", e),
            1205 => Unavailable($"the database chose this statement to end a deadlock ({number})", e),
            _ when sql.Class >= 17 || number <= 0 => Unavailable($"the database could not run the statement ({number})", e),
            _ when !reading => new(DataQueryExecutionException.InvalidQuery, $"{sql.Errors[0].Message} ({number})", e) { FromStatementAlone = true },
            _ => new(DataQueryExecutionException.InvalidQuery, $"a value or a construct the statement uses cannot be evaluated ({number})", e),
        };
    }

    private static DataQueryExecutionException Unavailable(string message, Exception? inner = null) =>
        new(DataQueryExecutionException.Unavailable, message, inner);

    /// <summary>A value as <see cref="DataQueryResult"/> carries it: dates and times as ISO text, numbers and booleans as they are.</summary>
    private object? Plain(SqlDataReader reader, int i)
    {
        try
        {
            if (reader.IsDBNull(i)) return null;
            return reader.GetValue(i) switch
            {
                DateTime d when string.Equals(reader.GetDataTypeName(i), "date", StringComparison.OrdinalIgnoreCase) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                DateTimeOffset d => TimeZoneInfo.ConvertTime(d, _options.TimeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                TimeSpan t => t.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
                byte b => (int)b,
                Guid g => g.ToString(),
                var v when v is short or int or long or decimal or double or float or bool or string => v,
                _ => throw new InvalidCastException(),
            };
        }
        catch (Exception e) when (e is InvalidCastException or OverflowException or NotSupportedException or FileNotFoundException)
        {
            throw new DataQueryExecutionException(DataQueryExecutionException.InvalidQuery,
                $"column {i + 1} is of a type the result cannot carry ({reader.GetDataTypeName(i)}); convert it in the statement", e);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _slots.Dispose();
        _setUpGate.Dispose();
    }
}
