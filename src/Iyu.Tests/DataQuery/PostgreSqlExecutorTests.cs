using System.Security.Claims;
using System.Text.Json.Nodes;
using Iyu.AI;
using Iyu.DataQuery;
using Iyu.DataQuery.PostgreSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Xunit;

namespace Iyu.Tests.DataQuery;

/// <summary>
/// Runs only against a live PostgreSQL: <c>IYU_TEST_POSTGRES</c> is a connection string of a role that may create databases and roles.
/// Skipped when it is unset — except under CI, where a missing PostgreSQL service is a failure, not a pass.
/// </summary>
public sealed class PostgreSqlFactAttribute : FactAttribute
{
    public PostgreSqlFactAttribute()
    {
        if (string.IsNullOrEmpty(PostgreSqlDatabase.AdminConnectionString) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
            Skip = "IYU_TEST_POSTGRES is not set";
    }
}

/// <summary><see cref="PostgreSqlFactAttribute"/> for a test with data.</summary>
public sealed class PostgreSqlTheoryAttribute : TheoryAttribute
{
    public PostgreSqlTheoryAttribute() => Skip = new PostgreSqlFactAttribute().Skip;
}

/// <summary>
/// A throwaway database with a scoped view over a table, a table the read role must never see, and a read role of its own (roles are the
/// cluster's, so its name is the run's). Dropped with the role afterwards.
/// </summary>
public sealed class PostgreSqlDatabase : IAsyncLifetime
{
    public static string? AdminConnectionString => Environment.GetEnvironmentVariable("IYU_TEST_POSTGRES");

    private readonly string _suffix = Guid.NewGuid().ToString("N")[..10];

    public string Database => "iyu_dq_" + _suffix;

    public string Reader => "iyu_dq_reader_" + _suffix;

    public string ReaderPassword { get; } = Guid.NewGuid().ToString("N");

    public string ConnectionString => new NpgsqlConnectionStringBuilder(AdminConnectionString) { Database = Database, Pooling = false }.ConnectionString;

    public PostgreSqlDataQueryOptions Options(Action<PostgreSqlDataQueryOptions>? configure = null)
    {
        var options = new PostgreSqlDataQueryOptions { ConnectionString = ConnectionString, ReaderRole = Reader, ReaderPassword = ReaderPassword };
        configure?.Invoke(options);
        return options;
    }

    public static PostgreSqlGuardOptions Registry(params string[] more)
    {
        var registry = new PostgreSqlGuardOptions { ViewPrefix = "q_" };
        registry.Views.UnionWith(["q_orders", .. more]);
        return registry;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrEmpty(AdminConnectionString))
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
                throw new InvalidOperationException("IYU_TEST_POSTGRES must be set under CI: the PostgreSQL executor's tests need a live server.");
            return;
        }
        await using (var admin = new NpgsqlConnection(AdminConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {Database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        await ExecuteAsync(PostgreSqlDataQuerySetup.ScopeObjectsSql(Options()));
        await ExecuteAsync("""
            CREATE TABLE orders (id int PRIMARY KEY, dept text NOT NULL, amount numeric NOT NULL, placed date NOT NULL, at timestamptz NOT NULL,
                                 paid boolean NOT NULL, ref uuid NOT NULL, tags text[] NOT NULL, note text);
            INSERT INTO orders VALUES
              (1, 'A', 120.50, '2026-12-01', '2026-12-01 00:30:00+00', true, '00000000-0000-0000-0000-000000000001', '{x,y}', 'first'),
              (2, 'A', 80, '2026-12-02', '2026-12-02 12:00:00+00', false, '00000000-0000-0000-0000-000000000002', '{}', NULL),
              (3, 'B', 999, '2026-12-03', '2026-12-03 12:00:00+00', true, '00000000-0000-0000-0000-000000000003', '{}', 'hidden');
            CREATE TABLE ledger_secret (id int, body text);
            CREATE VIEW q_orders WITH (security_barrier = true) AS
              SELECT o.id, o.dept, o.amount, o.placed, o.at, o.paid, o.ref, o.tags, o.note
              FROM orders o CROSS JOIN iyu_dataquery_scope sc
              WHERE jsonb_typeof(sc.s -> 'depts') = 'array' AND (sc.s -> 'depts') ? o.dept;
            """);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(AdminConnectionString)) return;
        await using var admin = new NpgsqlConnection(AdminConnectionString);
        await admin.OpenAsync();
        await using (var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Database} WITH (FORCE)", admin)) await drop.ExecuteNonQueryAsync();
        await using (var role = new NpgsqlCommand($"DROP ROLE IF EXISTS {Reader}", admin)) await role.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// The read role is the boundary: the executor's runs against a live PostgreSQL, the statement given straight to it as if the guard had
/// passed anything — what a caller sees, what a statement cannot reach or change, and every way the executor closes instead of running.
/// </summary>
public sealed class PostgreSqlExecutorTests(PostgreSqlDatabase db) : IClassFixture<PostgreSqlDatabase>
{
    private sealed class DeptScope : IDataQueryScope
    {
        public ValueTask<JsonObject> ScopeForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken)
        {
            var depts = caller.FindAll("dept").Select(c => (JsonNode?)JsonValue.Create(c.Value)).ToArray();
            return ValueTask.FromResult(depts.Length == 0 ? new JsonObject() : new JsonObject { ["depts"] = new JsonArray(depts) });
        }
    }

    private static ClaimsPrincipal Caller(params string[] depts) =>
        new(new ClaimsIdentity(depts.Select(d => new Claim("dept", d)), "test"));

    private PostgreSqlDataQueryExecutor Executor(Action<PostgreSqlDataQueryOptions>? configure = null, PostgreSqlGuardOptions? registry = null,
        TimeProvider? clock = null) =>
        new(db.Options(configure), registry ?? PostgreSqlDatabase.Registry(), new DeptScope(), clock: clock);

    private static async Task<DataQueryExecutionException> Fails(PostgreSqlDataQueryExecutor executor, string sql, ClaimsPrincipal? caller = null) =>
        await Assert.ThrowsAsync<DataQueryExecutionException>(() => executor.RunAsync(sql, caller ?? Caller("A"), CancellationToken.None));

    private async Task<long> ScopeRows() => (long)(await db.ScalarAsync("SELECT count(*) FROM iyu_dataquery_scope_session"))!;

    [PostgreSqlFact]
    public async Task A_statements_parameters_are_sent_as_values_and_its_scope_still_applies()
    {
        await using var executor = Executor();
        var statement = new DataQueryStatement("SELECT id FROM q_orders WHERE placed >= $1 AND note IS DISTINCT FROM $2 ORDER BY id",
            [new DateOnly(2026, 12, 2), "'; DROP TABLE orders; --"]);

        var a = await executor.RunAsync(statement, Caller("A"), CancellationToken.None);
        var both = await executor.RunAsync(statement, Caller("A", "B"), CancellationToken.None);

        Assert.Equal([2], a.Rows.Select(r => (int)r["id"]!));
        Assert.Equal([2, 3], both.Rows.Select(r => (int)r["id"]!));
    }

    [PostgreSqlFact]
    public async Task A_caller_sees_the_rows_of_their_scope_and_nothing_else()
    {
        await using var executor = Executor();

        var a = await executor.RunAsync("SELECT id FROM q_orders ORDER BY id", Caller("A"), CancellationToken.None);
        var b = await executor.RunAsync("SELECT id FROM q_orders ORDER BY id;", Caller("B"), CancellationToken.None);
        var none = await executor.RunAsync("SELECT id FROM q_orders", Caller(), CancellationToken.None);

        Assert.Equal([1, 2], a.Rows.Select(r => (int)r["id"]!));
        Assert.Equal([3], b.Rows.Select(r => (int)r["id"]!));
        Assert.Empty(none.Rows);
        Assert.Equal(0, await ScopeRows());
    }

    [PostgreSqlFact]
    public async Task The_read_role_on_its_own_sees_no_rows_and_no_table()
    {
        await using var executor = Executor();
        Assert.True(await executor.SetUpAsync(CancellationToken.None));
        var reader = new NpgsqlConnectionStringBuilder(db.ConnectionString) { Username = db.Reader, Password = db.ReaderPassword }.ConnectionString;
        await using var connection = new NpgsqlConnection(reader);
        await connection.OpenAsync();

        await using (var view = new NpgsqlCommand("SELECT count(*) FROM q_orders", connection))
            Assert.Equal(0L, await view.ExecuteScalarAsync());
        foreach (var table in new[] { "orders", "ledger_secret", "iyu_dataquery_scope_session", "iyu_dataquery_scope" })
        {
            await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table}", connection);
            var e = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, e.SqlState);
        }
    }

    [PostgreSqlFact]
    public async Task A_reach_for_a_table_or_a_write_is_denied_and_leaves_no_scope_row()
    {
        await using var executor = Executor();

        Assert.Equal(DataQueryExecutionException.Denied, (await Fails(executor, "SELECT * FROM orders")).Code);
        Assert.Equal(DataQueryExecutionException.Denied, (await Fails(executor, "SELECT * FROM iyu_dataquery_scope_session")).Code);
        // Wrapped to cap the rows, a data-modifying WITH is not at the top level, which PostgreSQL refuses before it plans anything.
        Assert.Equal(DataQueryExecutionException.InvalidQuery,
            (await Fails(executor, "WITH gone AS (DELETE FROM orders RETURNING id) SELECT * FROM gone")).Code);
        // A write the role holds the privilege for is refused by the read-only transaction.
        await db.ExecuteAsync($"CREATE SEQUENCE counter; GRANT USAGE ON SEQUENCE counter TO {db.Reader}");
        try
        {
            Assert.Equal(DataQueryExecutionException.Denied, (await Fails(executor, "SELECT nextval('counter') AS n")).Code);
            Assert.Equal(false, await db.ScalarAsync("SELECT is_called FROM counter"));
        }
        finally
        {
            await db.ExecuteAsync("DROP SEQUENCE counter");
        }
        Assert.Equal(3L, await db.ScalarAsync("SELECT count(*) FROM orders"));
        Assert.Equal(0, await ScopeRows());
    }

    [PostgreSqlFact]
    public async Task Neither_set_config_nor_set_role_changes_what_the_views_show()
    {
        await using var executor = Executor();

        var forged = await executor.RunAsync(
            "SELECT set_config('iyu.scope', '{\"depts\":[\"A\",\"B\"]}', false) AS s, (SELECT count(*) FROM q_orders) AS n", Caller("A"),
            CancellationToken.None);
        Assert.Equal(2L, forged.Rows.Single()["n"]);

        var role = await Fails(executor, "SELECT set_config('role', 'postgres', false) AS r");
        Assert.Equal(DataQueryExecutionException.Denied, role.Code);
    }

    [PostgreSqlFact]
    public async Task Session_state_a_statement_leaves_behind_does_not_outlive_the_run()
    {
        await using var executor = Executor();

        await executor.RunAsync("SELECT pg_advisory_lock(424242) AS l", Caller("A"), CancellationToken.None);

        Assert.Equal(0L, await db.ScalarAsync("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND objid = 424242"));
    }

    [PostgreSqlFact]
    public async Task Runs_at_the_same_time_each_see_their_own_scope()
    {
        await using var executor = Executor(o => o.MaxConnections = 3);

        var runs = Enumerable.Range(0, 12).Select(async i =>
        {
            var dept = i % 2 == 0 ? "A" : "B";
            var result = await executor.RunAsync("SELECT dept, pg_sleep(0.05) AS z FROM q_orders", Caller(dept), CancellationToken.None);
            return (dept, seen: result.Rows.Select(r => (string)r["dept"]!).Distinct().ToArray());
        });

        foreach (var (dept, seen) in await Task.WhenAll(runs)) Assert.Equal([dept], seen);
        Assert.Equal(0, await ScopeRows());
    }

    [PostgreSqlFact]
    public async Task A_failed_run_removes_its_scope_row_and_an_expired_row_is_not_read()
    {
        await using var executor = Executor();
        Assert.Equal(DataQueryExecutionException.InvalidQuery, (await Fails(executor, "SELECT nope FROM q_orders")).Code);
        Assert.Equal(0, await ScopeRows());

        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using (var stale = new NpgsqlCommand(
            "INSERT INTO iyu_dataquery_scope_session VALUES (pg_backend_pid(), gen_random_uuid(), '{\"depts\":[\"A\"]}', now() - interval '1 second')",
            connection))
            await stale.ExecuteNonQueryAsync();
        await using (var read = new NpgsqlCommand("SELECT s::text FROM iyu_dataquery_scope", connection))
            Assert.Equal("{}", await read.ExecuteScalarAsync());
        await using (var clean = new NpgsqlCommand("DELETE FROM iyu_dataquery_scope_session", connection)) await clean.ExecuteNonQueryAsync();
    }

    [PostgreSqlFact]
    public async Task A_grant_on_any_other_relation_or_a_membership_closes_the_executor_until_it_is_taken_back()
    {
        await using var executor = Executor();
        await executor.RunAsync("SELECT 1 AS one", Caller("A"), CancellationToken.None);

        foreach (var (grant, revoke) in new[]
        {
            ($"GRANT SELECT ON ledger_secret TO {db.Reader}", $"REVOKE SELECT ON ledger_secret FROM {db.Reader}"),
            ("GRANT SELECT ON ledger_secret TO PUBLIC", "REVOKE SELECT ON ledger_secret FROM PUBLIC"),
            ($"GRANT SELECT (body) ON ledger_secret TO {db.Reader}", $"REVOKE SELECT (body) ON ledger_secret FROM {db.Reader}"),
            ($"GRANT SELECT ON iyu_dataquery_scope_session TO {db.Reader}", $"REVOKE SELECT ON iyu_dataquery_scope_session FROM {db.Reader}"),
            ($"GRANT pg_read_all_data TO {db.Reader}", $"REVOKE pg_read_all_data FROM {db.Reader}"),
            // A table nobody named: the boundary is the registered views, not a list of what to protect.
            ("CREATE TABLE unlisted (x int); GRANT SELECT ON unlisted TO PUBLIC", "DROP TABLE unlisted"),
            // A registered view that is not a security barrier would let a statement's predicate see the rows it filters out.
            ("ALTER VIEW q_orders SET (security_barrier = false)", "ALTER VIEW q_orders SET (security_barrier = true)"),
        })
        {
            await db.ExecuteAsync(grant);
            try
            {
                Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(executor, "SELECT id FROM q_orders")).Code);
            }
            finally
            {
                await db.ExecuteAsync(revoke);
            }
        }
        Assert.Equal(2, (await executor.RunAsync("SELECT id FROM q_orders", Caller("A"), CancellationToken.None)).Rows.Count);
    }

    [PostgreSqlFact]
    public async Task Without_the_read_role_or_its_password_nothing_runs()
    {
        await using var noPassword = Executor(o => o.ReaderPassword = null);
        await using var wrongPassword = Executor(o => { o.ReaderPassword = "wrong"; o.SetUp = false; });
        await using var noRole = Executor(o => { o.ReaderRole = "iyu_dq_missing_" + Guid.NewGuid().ToString("N")[..8]; o.SetUp = false; });

        Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(noPassword, "SELECT 1 AS one")).Code);
        await using (var ready = Executor()) Assert.True(await ready.SetUpAsync(CancellationToken.None));
        Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(wrongPassword, "SELECT 1 AS one")).Code);
        Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(noRole, "SELECT 1 AS one")).Code);
    }

    [PostgreSqlFact]
    public async Task Rows_past_the_limit_are_cut_and_a_long_statement_times_out()
    {
        await using var executor = Executor(o => { o.MaxRows = 1; o.StatementTimeout = TimeSpan.FromMilliseconds(300); });

        var cut = await executor.RunAsync("SELECT id FROM q_orders -- a trailing comment", Caller("A"), CancellationToken.None);
        Assert.True(cut.Truncated);
        Assert.Single(cut.Rows);

        Assert.Equal(DataQueryExecutionException.TimedOut, (await Fails(executor, "SELECT pg_sleep(2) AS z")).Code);
        Assert.Equal(0, await ScopeRows());
    }

    [PostgreSqlFact]
    public async Task A_predicate_that_raises_an_error_does_not_reach_the_rows_a_caller_cannot_see()
    {
        await using var executor = Executor();

        var result = await executor.RunAsync("SELECT id FROM q_orders WHERE 1 / (CASE WHEN note = 'hidden' THEN 0 ELSE 1 END) = 1",
            Caller("A"), CancellationToken.None);

        Assert.Equal(2, result.Rows.Count);
    }

    [PostgreSqlFact]
    public async Task A_registered_view_created_after_set_up_is_granted_when_it_is_first_refused()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        await using var executor = Executor(registry: PostgreSqlDatabase.Registry("q_late"), clock: clock);
        Assert.True(await executor.SetUpAsync(CancellationToken.None));
        await db.ExecuteAsync("CREATE VIEW q_late WITH (security_barrier = true) AS SELECT o.id FROM q_orders o");

        var result = await executor.RunAsync("SELECT id FROM q_late", Caller("A"), CancellationToken.None);

        Assert.Equal(2, result.Rows.Count);
        await db.ExecuteAsync("DROP VIEW q_late");
    }

    [PostgreSqlFact]
    public async Task Set_up_is_idempotent_and_the_role_is_bounded_as_it_must_be()
    {
        await using var executor = Executor();
        Assert.True(await executor.SetUpAsync(CancellationToken.None));
        Assert.True(await executor.SetUpAsync(CancellationToken.None));

        Assert.Equal(true, await db.ScalarAsync(
            $"SELECT rolcanlogin AND NOT rolsuper AND NOT rolcreaterole AND NOT rolcreatedb AND NOT rolinherit FROM pg_roles WHERE rolname = '{db.Reader}'"));
        Assert.Equal(false, await db.ScalarAsync($"SELECT has_table_privilege('{db.Reader}', 'orders', 'SELECT')"));
        Assert.Equal(true, await db.ScalarAsync($"SELECT has_table_privilege('{db.Reader}', 'q_orders', 'SELECT')"));
    }

    [PostgreSqlFact]
    public async Task Values_come_back_as_plain_text_numbers_and_booleans()
    {
        await using var executor = Executor(o => o.TimeZone = TimeZoneInfo.CreateCustomTimeZone("plus9", TimeSpan.FromHours(9), "plus9", "plus9"));

        var row = (await executor.RunAsync("SELECT amount, placed, at, paid, ref, tags, note FROM q_orders WHERE id = 1", Caller("A"),
            CancellationToken.None)).Rows.Single();
        var empty = (await executor.RunAsync("SELECT note FROM q_orders WHERE id = 2", Caller("A"), CancellationToken.None)).Rows.Single();

        Assert.Equal(120.50m, row["amount"]);
        Assert.Equal("2026-12-01", row["placed"]);
        Assert.Equal("2026-12-01 09:30:00", row["at"]);
        Assert.Equal(true, row["paid"]);
        Assert.Equal("00000000-0000-0000-0000-000000000001", row["ref"]);
        Assert.Equal("x, y", row["tags"]);
        Assert.Equal("first", row["note"]);
        Assert.Null(empty["note"]);
    }

    [PostgreSqlFact]
    public async Task A_rejected_statement_is_named_in_its_own_words_and_a_data_error_carries_no_value()
    {
        await using var executor = Executor();

        var unknown = await Fails(executor, "SELECT nope FROM q_orders");
        var data = await Fails(executor, "SELECT note::int AS n FROM q_orders WHERE id = 1");
        var named = await Fails(executor, "SELECT note::regclass::text AS n FROM q_orders WHERE id = 1"); // an unknown name, made of a row's value
        var carried = await Fails(executor, "SELECT 'NaN'::numeric AS n FROM q_orders WHERE id = 1");

        Assert.Equal(DataQueryExecutionException.InvalidQuery, unknown.Code);
        Assert.Contains("nope", unknown.Message, StringComparison.Ordinal);
        Assert.Equal(DataQueryExecutionException.InvalidQuery, data.Code);
        Assert.DoesNotContain("first", data.Message, StringComparison.Ordinal);
        Assert.Equal(DataQueryExecutionException.InvalidQuery, named.Code);
        Assert.DoesNotContain("first", named.Message, StringComparison.Ordinal);
        Assert.Equal(DataQueryExecutionException.InvalidQuery, carried.Code);
        Assert.Equal([true, false, false, false], // a row had to be there for all but the first
            new[] { unknown, data, named, carried }.Select(e => e.FromStatementAlone));
    }

    [PostgreSqlFact]
    public async Task A_read_role_that_went_missing_is_made_again_at_most_once_a_minute()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        await using var executor = Executor(clock: clock);
        await executor.RunAsync("SELECT 1 AS one", Caller("A"), CancellationToken.None);
        await db.ExecuteAsync($"DROP OWNED BY {db.Reader}; DROP ROLE {db.Reader}");

        Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(executor, "SELECT id FROM q_orders")).Code);
        clock.Advance(TimeSpan.FromMinutes(2));
        var result = await executor.RunAsync("SELECT id FROM q_orders", Caller("A"), CancellationToken.None);

        Assert.Equal(2, result.Rows.Count);
    }

    [PostgreSqlFact]
    public async Task The_password_reaches_the_server_only_as_a_verifier_and_only_when_it_does_not_log_in()
    {
        await using var executor = Executor();
        Assert.True(await executor.SetUpAsync(CancellationToken.None));
        var first = (string?)await db.ScalarAsync($"SELECT rolpassword FROM pg_authid WHERE rolname = '{db.Reader}'");
        // Not ready (a grant is missing) but the role logs in: setting up grants again and leaves the password alone.
        await db.ExecuteAsync($"REVOKE SELECT ON q_orders FROM {db.Reader}");
        Assert.True(await executor.SetUpAsync(CancellationToken.None));

        Assert.StartsWith("SCRAM-SHA-256$4096:", first, StringComparison.Ordinal);
        Assert.Equal(first, await db.ScalarAsync($"SELECT rolpassword FROM pg_authid WHERE rolname = '{db.Reader}'"));
        Assert.NotEqual(PostgreSqlDataQuerySetup.ScramVerifier("x"), PostgreSqlDataQuerySetup.ScramVerifier("x"));
    }

    [PostgreSqlFact]
    public async Task Values_no_result_can_carry_come_back_as_a_coded_failure_or_as_text()
    {
        await using var executor = Executor(o => o.StatementTimeout = TimeSpan.FromSeconds(40));

        var f = (await executor.RunAsync("SELECT 'NaN'::float8 AS f", Caller("A"), CancellationToken.None)).Rows.Single();
        var nan = await Fails(executor, "SELECT 'NaN'::numeric AS n");
        var big = await Fails(executor, "SELECT 1e40::numeric AS big");
        var other = (await executor.RunAsync("SELECT int4range(1, 5) AS r, '1 day'::interval AS i", Caller("A"), CancellationToken.None)).Rows.Single();

        Assert.Equal("NaN", f["f"]);
        Assert.Equal(DataQueryExecutionException.InvalidQuery, nan.Code);
        Assert.Equal(DataQueryExecutionException.InvalidQuery, big.Code);
        Assert.Contains("convert it in the statement", nan.Message, StringComparison.Ordinal);
        Assert.Equal("[1,5)", other["r"]);
        Assert.IsType<string>(other["i"]);
    }

    [Fact]
    public void Registration_needs_the_password_and_the_host_needs_a_scope()
    {
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddIyuDataQueryPostgreSql(PostgreSqlDatabase.Registry(),
            o => o.ConnectionString = "Host=localhost"));

        var services = new ServiceCollection();
        services.AddIyuAI().UseScripted(_ => "");
        services.AddSingleton<IDataViewAccess>(new Views());
        services.AddIyuDataQueryPostgreSql(PostgreSqlDatabase.Registry(), o => { o.ConnectionString = "Host=localhost"; o.ReaderPassword = "p"; });
        services.AddIyuDataQuery();
        using var provider = services.BuildServiceProvider();
        var e = Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() =>
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<DataQueryOptions>>().Value);

        Assert.Contains(nameof(IDataQueryScope), e.Message, StringComparison.Ordinal);
    }

    [PostgreSqlFact]
    public async Task A_question_is_answered_end_to_end_from_the_callers_rows()
    {
        var services = new ServiceCollection();
        services.AddIyuAI().UseScripted(turn => turn.Purpose == DataQueryService.SqlPurpose
            ? "```sql\nSELECT sum(amount) AS total FROM q_orders\n```"
            : "The total is 200.50.");
        services.AddSingleton<IDataQueryScope>(new DeptScope());
        services.AddSingleton<IDataViewAccess>(new Views());
        services.AddIyuDataQueryPostgreSql(PostgreSqlDatabase.Registry(), o =>
        {
            o.ConnectionString = db.ConnectionString;
            o.ReaderRole = db.Reader;
            o.ReaderPassword = db.ReaderPassword;
        });
        services.AddIyuDataQuery();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var answer = await scope.ServiceProvider.GetRequiredService<DataQueryService>().AskAsync("What did we order?", Caller("A"));

        Assert.Equal(DataQueryOutcome.Answered, answer.Outcome);
        Assert.Equal(200.50m, answer.Result!.Rows.Single()["total"]);
    }

    private sealed class Views : IDataViewAccess
    {
        public ValueTask<IReadOnlyList<DataView>> ViewsForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<DataView>>(
                [new DataView("q_orders", "Orders", "One order.", [new("amount", "number", "Amount"), new("dept", "text", "Department")])]);
    }
}
