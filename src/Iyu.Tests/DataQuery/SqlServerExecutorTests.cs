using System.Security.Claims;
using System.Text.Json.Nodes;
using Iyu.AI;
using Iyu.DataQuery;
using Iyu.DataQuery.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Iyu.Tests.DataQuery;

/// <summary>
/// Runs only against a live SQL Server: <c>IYU_TEST_SQLSERVER</c> is a connection string of a login that may create databases. Skipped when
/// it is unset — except under CI, where a missing SQL Server service is a failure, not a pass.
/// </summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrEmpty(SqlServerDatabase.AdminConnectionString) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
            Skip = "IYU_TEST_SQLSERVER is not set";
    }
}

/// <summary>A throwaway database with a scoped view over a function that filters, a table the read user must never see, and a view that
/// filters nothing. Dropped afterwards, and the read user with it.</summary>
public sealed class SqlServerDatabase : IAsyncLifetime
{
    public static string? AdminConnectionString => Environment.GetEnvironmentVariable("IYU_TEST_SQLSERVER");

    public string Database { get; } = "iyu_dq_" + Guid.NewGuid().ToString("N")[..10];

    public string ConnectionString => new SqlConnectionStringBuilder(AdminConnectionString) { InitialCatalog = Database, Pooling = false }.ConnectionString;

    public SqlServerDataQueryOptions Options(Action<SqlServerDataQueryOptions>? configure = null)
    {
        var options = new SqlServerDataQueryOptions { ConnectionString = ConnectionString };
        options.UnfilteredViews.Add("q_rates");
        configure?.Invoke(options);
        return options;
    }

    public static SqlServerGuardOptions Registry(params string[] more)
    {
        var registry = new SqlServerGuardOptions { ViewPrefix = "q_" };
        registry.Views.UnionWith(["q_orders", "q_rates", .. more]);
        return registry;
    }

    public async Task ExecuteAsync(params string[] batches)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        foreach (var sql in batches)
        {
            await using var command = new SqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    public async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    public static async Task AdminAsync(string sql)
    {
        await using var admin = new SqlConnection(AdminConnectionString);
        await admin.OpenAsync();
        await using var command = new SqlCommand(sql, admin) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrEmpty(AdminConnectionString))
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
                throw new InvalidOperationException("IYU_TEST_SQLSERVER must be set under CI: the SQL Server executor's tests need a live server.");
            return;
        }
        await AdminAsync($"CREATE DATABASE {Database}");
        await ExecuteAsync(
            SqlServerDataQuerySetup.ScopeObjectsSql(Options()),
            """
            CREATE TABLE orders (id int PRIMARY KEY, dept nvarchar(9) NOT NULL, amount decimal(18, 2) NOT NULL, placed date NOT NULL,
                at datetimeoffset NOT NULL, paid bit NOT NULL, ref uniqueidentifier NOT NULL, rank tinyint NOT NULL, note varchar(20));
            INSERT INTO orders VALUES
              (1, 'A', 120.50, '2026-12-01', '2026-12-01 00:30:00 +00:00', 1, '00000000-0000-0000-0000-000000000001', 3, 'first'),
              (2, 'A', 80, '2026-12-02', '2026-12-02 12:00:00 +00:00', 0, '00000000-0000-0000-0000-000000000002', 2, NULL),
              (3, 'B', 999, '2026-12-03', '2026-12-03 12:00:00 +00:00', 1, '00000000-0000-0000-0000-000000000003', 1, 'hidden');
            CREATE TABLE ledger_secret (id int, body nvarchar(50));
            CREATE TABLE rates (code char(3), rate decimal(9, 4)); INSERT INTO rates VALUES ('EUR', 1.1);
            """,
            """
            CREATE FUNCTION orders_in_scope() RETURNS @rows TABLE (id int, dept nvarchar(9), amount decimal(18, 2), placed date,
                at datetimeoffset, paid bit, ref uniqueidentifier, rank tinyint, note varchar(20)) AS
            BEGIN
                INSERT @rows SELECT o.id, o.dept, o.amount, o.placed, o.at, o.paid, o.ref, o.rank, o.note FROM dbo.orders o
                WHERE o.dept IN (SELECT j.value FROM dbo.iyu_dataquery_scope sc CROSS APPLY OPENJSON(sc.s, '$.depts') j);
                RETURN;
            END
            """,
            "CREATE VIEW q_orders AS SELECT id, dept, amount, placed, at, paid, ref, rank, note FROM dbo.orders_in_scope()",
            "CREATE VIEW q_rates AS SELECT code, rate FROM dbo.rates");
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(AdminConnectionString)) return;
        await AdminAsync($"IF DB_ID('{Database}') IS NOT NULL BEGIN ALTER DATABASE {Database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Database} END");
    }
}

/// <summary>
/// The read user is the boundary: the executor's runs against a live SQL Server, the statement given straight to it as if the guard had
/// passed anything — what a caller sees, what a statement cannot reach or change, and every way the executor closes instead of running.
/// </summary>
public sealed class SqlServerExecutorTests(SqlServerDatabase db) : IClassFixture<SqlServerDatabase>
{
    private const string Reader = "iyu_dataquery_reader";

    private sealed class DeptScope : IDataQueryScope
    {
        public ValueTask<JsonObject> ScopeForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken)
        {
            var depts = caller.FindAll("dept").Select(c => (JsonNode?)JsonValue.Create(c.Value)).ToArray();
            return ValueTask.FromResult(depts.Length == 0 ? new JsonObject() : new JsonObject { ["depts"] = new JsonArray(depts) });
        }
    }

    private static ClaimsPrincipal Caller(params string[] depts) => new(new ClaimsIdentity(depts.Select(d => new Claim("dept", d)), "test"));

    private SqlServerDataQueryExecutor Executor(Action<SqlServerDataQueryOptions>? configure = null, SqlServerGuardOptions? registry = null,
        TimeProvider? clock = null) =>
        new(db.Options(configure), registry ?? SqlServerDatabase.Registry(), new DeptScope(), clock: clock);

    private static Task<DataQueryResult> Run(SqlServerDataQueryExecutor executor, string sql, params string[] depts) =>
        executor.RunAsync(sql, Caller(depts), CancellationToken.None);

    private static async Task<DataQueryExecutionException> Fails(SqlServerDataQueryExecutor executor, string sql) =>
        await Assert.ThrowsAsync<DataQueryExecutionException>(() => Run(executor, sql, "A"));

    private async Task<int> ScopeRows() => (int)(await db.ScalarAsync("SELECT COUNT(*) FROM iyu_dataquery_scope_session"))!;

    [SqlServerFact]
    public async Task A_caller_sees_the_rows_of_their_scope_and_nothing_else()
    {
        using var executor = Executor();

        var a = await Run(executor, "SELECT id FROM q_orders ORDER BY id", "A");
        var b = await Run(executor, "SELECT id FROM q_orders ORDER BY id; -- all of them", "B");
        var none = await Run(executor, "SELECT id FROM q_orders");
        var rates = await Run(executor, "SELECT rate FROM q_rates");

        Assert.Equal([1, 2], a.Rows.Select(r => (int)r["id"]!));
        Assert.Equal([3], b.Rows.Select(r => (int)r["id"]!));
        Assert.Empty(none.Rows);
        Assert.Equal(1.1m, rates.Rows.Single()["rate"]);
        Assert.Equal(0, await ScopeRows());
    }

    [SqlServerFact]
    public async Task A_statements_parameters_are_sent_as_values_and_its_scope_still_applies()
    {
        using var executor = Executor();
        var statement = new DataQueryStatement("SELECT id FROM q_orders WHERE placed >= @p1 AND COALESCE(note, '') <> @p2 AND amount > @p3 ORDER BY id",
            [new DateOnly(2026, 12, 2), "'; DROP TABLE orders; --", 1.5m]);

        var a = await executor.RunAsync(statement, Caller("A"), CancellationToken.None);
        var both = await executor.RunAsync(statement, Caller("A", "B"), CancellationToken.None);

        Assert.Equal([2], a.Rows.Select(r => (int)r["id"]!));
        Assert.Equal([2, 3], both.Rows.Select(r => (int)r["id"]!));
    }

    [SqlServerFact]
    public async Task A_reach_for_a_table_or_a_write_is_denied_and_leaves_no_scope_row()
    {
        using var executor = Executor();

        foreach (var sql in new[]
        {
            "SELECT * FROM orders", "SELECT * FROM ledger_secret", "SELECT * FROM iyu_dataquery_scope_session", "SELECT * FROM iyu_dataquery_scope",
            "SELECT * FROM orders_in_scope()", "UPDATE q_rates SET rate = 0", "CREATE TABLE made (x int)",
            "INSERT INTO iyu_dataquery_scope_session VALUES (@@SPID, NEWID(), '{}', SYSUTCDATETIME())",
        })
            Assert.Equal((sql, DataQueryExecutionException.Denied), (sql, (await Fails(executor, sql)).Code));

        await Fails(executor, "DELETE FROM q_orders");   // refused as a view that cannot be written through, before its permission is looked at

        Assert.Equal(3, await db.ScalarAsync("SELECT COUNT(*) FROM orders"));
        Assert.Equal(1.1m, await db.ScalarAsync("SELECT rate FROM rates"));
        Assert.Equal(0, await ScopeRows());
    }

    [SqlServerFact]
    public async Task A_statement_cannot_go_back_to_the_application_or_become_another_user()
    {
        using var executor = Executor();

        foreach (var sql in new[]
        {
            "REVERT; SELECT COUNT(*) AS n FROM orders", "EXECUTE AS USER = 'dbo'; SELECT COUNT(*) AS n FROM orders",
            "EXECUTE AS LOGIN = 'sa'; SELECT COUNT(*) AS n FROM orders", "SETUSER; SELECT COUNT(*) AS n FROM orders",
        })
            await Fails(executor, sql);

        var who = (await Run(executor, "SELECT USER_NAME() AS u, IS_SRVROLEMEMBER('sysadmin') AS a, HAS_PERMS_BY_NAME(NULL, NULL, 'CONTROL SERVER') AS c", "A")).Rows.Single();
        Assert.Equal(Reader, who["u"]);
        Assert.NotEqual(1, who["a"]);
        Assert.Equal(0, who["c"]);
    }

    [SqlServerFact]
    public async Task A_condition_that_raises_an_error_does_not_reach_the_rows_a_caller_cannot_see()
    {
        using var executor = Executor();

        Assert.Equal(2, (await Run(executor, "SELECT id FROM q_orders WHERE 1 / (amount - 999) <> 5", "A")).Rows.Count);
        // The rows a caller sees may fail, and the hidden row's value is never the one that does.
        Assert.Equal(1, (await Run(executor, "SELECT COUNT(*) AS n FROM q_orders WHERE id = 2 AND COALESCE(note, '0') = 0", "A")).Rows.Single()["n"]);
    }

    [SqlServerFact]
    public async Task A_rejected_statement_is_named_in_its_own_words_and_a_data_error_carries_no_value()
    {
        using var executor = Executor();

        var unknown = await Fails(executor, "SELECT nope FROM q_orders");
        var data = await Fails(executor, "SELECT CAST(note AS int) AS n FROM q_orders WHERE id = 1");
        var zero = await Fails(executor, "SELECT 1 / (id - 1) AS n FROM q_orders");
        var carried = await Fails(executor, "SELECT CAST(note AS varbinary(9)) AS n FROM q_orders WHERE id = 1");
        var two = await Fails(executor, "SELECT 1 a SELECT 2 b");

        Assert.All(new[] { unknown, data, zero, carried, two }, e => Assert.Equal(DataQueryExecutionException.InvalidQuery, e.Code));
        Assert.Contains("nope", unknown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("first", data.Message, StringComparison.Ordinal);
        Assert.Contains("division by zero", zero.Message, StringComparison.Ordinal);
        Assert.Contains("convert it in the statement", carried.Message, StringComparison.Ordinal);
        Assert.Equal([true, false, false, false, true], new[] { unknown, data, zero, carried, two }.Select(e => e.FromStatementAlone));
    }

    [SqlServerFact]
    public async Task Rows_past_the_limit_are_cut_without_cutting_what_a_view_adds_up()
    {
        using var executor = Executor(o => o.MaxRows = 1);

        var cut = await Run(executor, "SELECT id FROM q_orders -- a trailing comment", "A");
        var counted = await Run(executor, "SELECT COUNT(*) AS n FROM q_orders", "A");

        Assert.True(cut.Truncated);
        Assert.Single(cut.Rows);
        Assert.False(counted.Truncated);
        Assert.Equal(2, counted.Rows.Single()["n"]);
    }

    [SqlServerFact]
    public async Task A_long_statement_times_out_and_a_cancelled_one_ends_as_cancelled()
    {
        using var executor = Executor(o => o.StatementTimeout = TimeSpan.FromMilliseconds(300));
        const string Slow = "SELECT COUNT_BIG(*) AS n FROM sys.all_columns a CROSS JOIN sys.all_columns b CROSS JOIN sys.all_columns c WHERE a.name + b.name > c.name";

        Assert.Equal(DataQueryExecutionException.TimedOut, (await Fails(executor, Slow)).Code);

        using var patient = Executor(o => o.StatementTimeout = TimeSpan.FromSeconds(60));
        await Run(patient, "SELECT 1 AS one", "A");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => patient.RunAsync(Slow, Caller("A"), stop.Token));
        Assert.Equal(0, await ScopeRows());
    }

    [SqlServerFact]
    public async Task A_statement_that_hands_over_its_rows_slowly_is_held_to_the_same_limit()
    {
        // Every row comes well inside the limit and all of them together far outside it.
        using var executor = Executor(o => { o.StatementTimeout = TimeSpan.FromSeconds(2); o.MaxRows = 1_000_000; });
        await Run(executor, "SELECT 1 AS one", "A");
        const string Trickle = "SELECT a.name, REPLICATE(CAST('x' AS varchar(max)), 9000) AS wide, "
            + "(SELECT COUNT_BIG(*) FROM sys.all_columns b WHERE b.name + a.name > 'm') AS n FROM sys.all_columns a CROSS JOIN sys.all_objects o OPTION (MAXDOP 1)";

        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(DataQueryExecutionException.TimedOut, (await Fails(executor, Trickle)).Code);
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(20));
        Assert.Equal(0, await ScopeRows());
    }

    [SqlServerFact]
    public async Task Runs_at_the_same_time_each_see_their_own_scope()
    {
        using var executor = Executor(o => o.MaxConnections = 3);

        var runs = Enumerable.Range(0, 12).Select(async i =>
        {
            var dept = i % 2 == 0 ? "A" : "B";
            var result = await Run(executor, "SELECT dept FROM q_orders", dept);
            return (dept, seen: result.Rows.Select(r => (string)r["dept"]!).Distinct().ToArray());
        });

        foreach (var (dept, seen) in await Task.WhenAll(runs)) Assert.Equal([dept], seen);
        Assert.Equal(0, await ScopeRows());
    }

    [SqlServerFact]
    public async Task An_expired_scope_row_is_not_read()
    {
        Assert.Equal("{}", await db.ScalarAsync("""
            INSERT INTO iyu_dataquery_scope_session VALUES (@@SPID, NEWID(), N'{"depts":["A"]}', DATEADD(second, -1, SYSUTCDATETIME()));
            SELECT s FROM iyu_dataquery_scope; DELETE FROM iyu_dataquery_scope_session;
            """));
    }

    [SqlServerFact]
    public async Task Any_other_permission_a_role_an_owned_schema_or_a_view_without_a_barrier_closes_the_executor_until_it_is_taken_back()
    {
        using var executor = Executor();
        await Run(executor, "SELECT 1 AS one", "A");

        foreach (var (grant, revoke) in new[]
        {
            ($"GRANT SELECT ON ledger_secret TO {Reader}", $"REVOKE SELECT ON ledger_secret FROM {Reader}"),
            ("GRANT SELECT ON ledger_secret TO public", "REVOKE SELECT ON ledger_secret FROM public"),
            ($"GRANT SELECT ON ledger_secret (body) TO {Reader}", $"REVOKE SELECT ON ledger_secret (body) FROM {Reader}"),
            ($"GRANT SELECT ON iyu_dataquery_scope_session TO {Reader}", $"REVOKE SELECT ON iyu_dataquery_scope_session FROM {Reader}"),
            ($"GRANT UPDATE ON q_rates TO {Reader}", $"REVOKE UPDATE ON q_rates FROM {Reader}"),
            ($"GRANT SELECT ON SCHEMA::dbo TO {Reader}", $"REVOKE SELECT ON SCHEMA::dbo FROM {Reader}"),
            ("GRANT EXECUTE TO public", "REVOKE EXECUTE FROM public"),
            ($"ALTER ROLE db_datareader ADD MEMBER {Reader}", $"ALTER ROLE db_datareader DROP MEMBER {Reader}"),
            ($"EXEC('CREATE SCHEMA theirs AUTHORIZATION {Reader}')", "DROP SCHEMA theirs"),
            ($"ALTER USER {Reader} WITH DEFAULT_SCHEMA = sys", $"ALTER USER {Reader} WITH DEFAULT_SCHEMA = dbo"),
            // A registered view that filters in its own SELECT would let a statement's condition see the rows it filters out.
            ("EXEC('ALTER VIEW q_orders AS SELECT * FROM dbo.orders WHERE dept = ''A''')",
             "EXEC('ALTER VIEW q_orders AS SELECT id, dept, amount, placed, at, paid, ref, rank, note FROM dbo.orders_in_scope()')"),
            ("EXEC('ALTER VIEW q_orders AS SELECT f.id FROM dbo.orders_in_scope() f JOIN dbo.ledger_secret l ON l.id = f.id')",
             "EXEC('ALTER VIEW q_orders AS SELECT id, dept, amount, placed, at, paid, ref, rank, note FROM dbo.orders_in_scope()')"),
            // It reads the function, and filters once more where a statement's condition can see it.
            ("EXEC('ALTER VIEW q_orders AS SELECT id, amount, note FROM dbo.orders_in_scope() WHERE paid = 1')",
             "EXEC('ALTER VIEW q_orders AS SELECT id, dept, amount, placed, at, paid, ref, rank, note FROM dbo.orders_in_scope()')"),
        })
        {
            await db.ExecuteAsync(grant);
            try
            {
                var e = await Fails(executor, "SELECT id FROM q_orders");
                Assert.Equal((grant, DataQueryExecutionException.Unavailable), (grant, e.Code));
            }
            finally
            {
                await db.ExecuteAsync(revoke);
            }
        }
        Assert.Equal(2, (await Run(executor, "SELECT id FROM q_orders", "A")).Rows.Count);
    }

    [SqlServerFact]
    public async Task Another_database_that_lets_a_guest_in_closes_the_executor_and_is_named_in_the_log()
    {
        var other = db.Database + "_other";
        var log = new Identity.RecordingLogger<SqlServerDataQueryExecutor>();
        using var executor = new SqlServerDataQueryExecutor(db.Options(), SqlServerDatabase.Registry(), new DeptScope(), log);
        var reach = $"SELECT body FROM {other}.dbo.payroll";
        await SqlServerDatabase.AdminAsync($"CREATE DATABASE {other}");
        try
        {
            await SqlServerDatabase.AdminAsync($"USE {other}; EXEC('CREATE TABLE payroll (body int); INSERT INTO payroll VALUES (1); GRANT SELECT ON payroll TO public')");
            Assert.Equal(DataQueryExecutionException.Denied, (await Fails(executor, reach)).Code);

            await SqlServerDatabase.AdminAsync($"USE {other}; GRANT CONNECT TO guest");
            Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(executor, reach)).Code);
            Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(executor, "SELECT id FROM q_orders")).Code);
            Assert.False(await executor.SetUpAsync(CancellationToken.None));
            Assert.Contains(log.Messages, m => m.Contains(other, StringComparison.Ordinal));
            using (var accepted = Executor(o => o.AcceptedDatabases.Add(other.ToUpperInvariant())))
                Assert.Equal(2, (await Run(accepted, "SELECT id FROM q_orders", "A")).Rows.Count);

            await SqlServerDatabase.AdminAsync($"USE {other}; REVOKE CONNECT FROM guest");
            Assert.True(await executor.SetUpAsync(CancellationToken.None));
            Assert.Equal(2, (await Run(executor, "SELECT id FROM q_orders", "A")).Rows.Count);
        }
        finally
        {
            await SqlServerDatabase.AdminAsync($"ALTER DATABASE {other} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {other}");
        }
    }

    [SqlServerFact]
    public async Task A_statement_that_runs_is_not_analysed_as_well()
    {
        // The analysis refuses a temporary table; the read user may make one, and it goes with the connection.
        using var executor = Executor();
        Assert.Equal(2, (await Run(executor, "SELECT id INTO #seen FROM q_orders; SELECT COUNT(*) AS n FROM #seen", "A")).Rows.Single()["n"]);
    }

    [SqlServerFact]
    public async Task A_filtering_view_named_as_unfiltered_runs_and_one_not_named_does_not()
    {
        using var strict = Executor(o => o.UnfilteredViews.Clear());
        Assert.False(await strict.SetUpAsync(CancellationToken.None));
        Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(strict, "SELECT rate FROM q_rates")).Code);
    }

    [SqlServerFact]
    public async Task A_user_with_a_login_is_not_a_read_user_and_without_one_nothing_runs()
    {
        using var missing = Executor(o => { o.ReaderUser = "iyu_dq_missing"; o.SetUp = false; });
        using var owner = Executor(o => { o.ReaderUser = "dbo"; o.SetUp = false; });

        Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(missing, "SELECT 1 AS one")).Code);
        Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(owner, "SELECT 1 AS one")).Code);
    }

    [SqlServerFact]
    public async Task An_application_that_is_not_an_administrator_needs_to_impersonate_and_to_read_the_catalog()
    {
        using (var executor = Executor()) Assert.True(await executor.SetUpAsync(CancellationToken.None));
        var password = "Aa1!" + Guid.NewGuid().ToString("N");
        var login = db.Database + "_app";
        await db.ExecuteAsync($"CREATE LOGIN {login} WITH PASSWORD = '{password}'; CREATE USER {login} FOR LOGIN {login}; "
            + $"GRANT SELECT, INSERT, DELETE ON iyu_dataquery_scope_session TO {login}; GRANT VIEW DEFINITION TO {login}; GRANT SELECT ON sys.sql_expression_dependencies TO {login}");
        try
        {
            using var app = Executor(o =>
            {
                o.ConnectionString = new SqlConnectionStringBuilder(db.ConnectionString) { UserID = login, Password = password }.ConnectionString;
                o.SetUp = false;
            });
            Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(app, "SELECT id FROM q_orders")).Code);
            await db.ExecuteAsync($"GRANT IMPERSONATE ON USER::{Reader} TO {login}");
            Assert.Equal(2, (await Run(app, "SELECT id FROM q_orders", "A")).Rows.Count);
            await SqlServerDatabase.AdminAsync($"USE master; DENY VIEW ANY DATABASE TO {login}");
            Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(app, "SELECT id FROM q_orders")).Code);
            await SqlServerDatabase.AdminAsync($"USE master; REVOKE VIEW ANY DATABASE FROM {login}");
            Assert.Equal(2, (await Run(app, "SELECT id FROM q_orders", "A")).Rows.Count);
            await db.ExecuteAsync($"REVOKE VIEW DEFINITION FROM {login}");
            Assert.Equal(DataQueryExecutionException.Unavailable, (await Fails(app, "SELECT id FROM q_orders")).Code);
        }
        finally
        {
            await db.ExecuteAsync($"REVOKE IMPERSONATE ON USER::{Reader} FROM {login}; DROP USER {login}; DROP LOGIN {login}");
        }
    }

    [SqlServerFact]
    public async Task A_registered_view_created_after_set_up_is_granted_when_it_is_first_refused()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        using var executor = Executor(registry: SqlServerDatabase.Registry("q_late"), clock: clock);
        Assert.True(await executor.SetUpAsync(CancellationToken.None));
        await db.ExecuteAsync("CREATE VIEW q_late AS SELECT id FROM dbo.orders_in_scope()");
        try
        {
            Assert.Equal(2, (await Run(executor, "SELECT id FROM q_late", "A")).Rows.Count);
        }
        finally
        {
            await db.ExecuteAsync("DROP VIEW q_late");
        }
    }

    [SqlServerFact]
    public async Task Values_come_back_as_plain_text_numbers_and_booleans()
    {
        using var executor = Executor(o => o.TimeZone = TimeZoneInfo.CreateCustomTimeZone("plus9", TimeSpan.FromHours(9), "plus9", "plus9"));

        var row = (await Run(executor, "SELECT amount, placed, at, paid, ref, rank, note, CAST(at AS datetime2) AS d, CAST(at AS time) AS t FROM q_orders WHERE id = 1", "A")).Rows.Single();
        var unnamed = await Run(executor, "SELECT COUNT(*), MAX(id), id = 5, 6 AS id FROM q_orders", "A");

        Assert.Equal(120.50m, row["amount"]);
        Assert.Equal("2026-12-01", row["placed"]);
        Assert.Equal("2026-12-01 09:30:00", row["at"]);
        Assert.Equal(true, row["paid"]);
        Assert.Equal("00000000-0000-0000-0000-000000000001", row["ref"]);
        Assert.Equal(3, row["rank"]);
        Assert.Equal("first", row["note"]);
        Assert.Equal("2026-12-01 00:30:00", row["d"]);
        Assert.Equal("00:30:00", row["t"]);
        Assert.Equal(["column1", "column2", "id", "id_2"], unnamed.Columns);
        Assert.Equal([2, 2, 5, 6], unnamed.Columns.Select(c => (int)unnamed.Rows.Single()[c]!));
    }

    [SqlServerFact]
    public async Task A_date_reads_the_same_whatever_the_logins_language_is()
    {
        using var executor = Executor(o => o.ConnectionString = new SqlConnectionStringBuilder(db.ConnectionString) { CurrentLanguage = "French" }.ConnectionString);
        var month = (await Run(executor, "SELECT MONTH(CAST('2026-02-11' AS datetime)) AS m", "A")).Rows.Single()["m"];
        Assert.Equal(2, month);
    }

    [Theory]
    [InlineData("CREATE VIEW v AS SELECT id, amount * 2 AS d, CASE WHEN paid = 1 THEN note END AS n FROM dbo.f()", true)]
    [InlineData("create or alter view [dbo].[v] with schemabinding as select id from dbo.f() x", true)]
    [InlineData("CREATE VIEW v AS SELECT dept, SUM(amount) AS s FROM dbo.f() GROUP BY dept", true)]
    [InlineData("CREATE VIEW v AS SELECT id FROM dbo.f() WHERE paid = 1", false)]
    [InlineData("CREATE VIEW v AS SELECT dept FROM dbo.f() GROUP BY dept HAVING SUM(amount) > 1", false)]
    [InlineData("CREATE VIEW v AS SELECT TOP 5 id FROM dbo.f() ORDER BY id", false)]
    [InlineData("CREATE VIEW v AS SELECT a.id FROM dbo.f() a JOIN dbo.g() b ON a.id = b.id", false)]
    [InlineData("CREATE VIEW v AS SELECT id FROM (SELECT id FROM dbo.f() WHERE paid = 1) x", false)]
    [InlineData("CREATE VIEW v AS WITH x AS (SELECT id FROM dbo.f() WHERE paid = 1) SELECT id FROM x", false)]
    [InlineData("CREATE VIEW v AS SELECT id FROM dbo.f() EXCEPT SELECT id FROM dbo.g()", false)]
    [InlineData("CREATE VIEW v AS SELECT id FROM dbo.t", false)]
    [InlineData("not a view", false)]
    [InlineData(null, false)]
    [InlineData("CREATE VIEW q AS SELECT f.id, (SELECT c.name FROM dbo.customer c WHERE c.id = f.id AND c.dept = 'A') AS customer FROM dbo.f() f", false)]
    [InlineData("CREATE VIEW q AS SELECT f.id, CASE WHEN EXISTS (SELECT 1 FROM dbo.scope s WHERE s.dept = f.dept) THEN f.amount END AS amount FROM dbo.f() f", false)]
    [InlineData("CREATE VIEW q AS SELECT f.id, IIF(f.dept IN (SELECT s.dept FROM dbo.scope s), f.amount, NULL) AS amount FROM dbo.f() f", false)]
    [InlineData("CREATE VIEW q AS SELECT f.id FROM dbo.f((SELECT TOP 1 s.dept FROM dbo.scope s)) f", false)]
    public void A_view_that_filters_hands_on_what_its_function_returns_and_filters_nothing_itself(string? definition, bool handsOn) =>
        Assert.Equal(handsOn, SqlServerDataQuerySetup.OnlyHandsOn(definition));

    [Fact]
    public void Registration_needs_a_connection_known_views_and_the_host_needs_a_scope()
    {
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddIyuDataQuerySqlServer(SqlServerDatabase.Registry(), _ => { }));
        Assert.Contains("q_typo", Assert.Throws<ArgumentException>(() => new ServiceCollection().AddIyuDataQuerySqlServer(SqlServerDatabase.Registry(),
            o => { o.ConnectionString = "Server=x"; o.UnfilteredViews.Add("q_typo"); })).Message, StringComparison.Ordinal);

        var services = new ServiceCollection();
        services.AddIyuAI().UseScripted(_ => "");
        services.AddSingleton<IDataViewAccess>(new Views());
        services.AddIyuDataQuerySqlServer(SqlServerDatabase.Registry(), o => o.ConnectionString = "Server=x");
        services.AddIyuDataQuery();
        using var provider = services.BuildServiceProvider();
        var e = Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() =>
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<DataQueryOptions>>().Value);

        Assert.Contains(nameof(IDataQueryScope), e.Message, StringComparison.Ordinal);
    }

    [SqlServerFact]
    public async Task A_question_is_answered_end_to_end_from_the_callers_rows()
    {
        string? asked = null;
        var services = new ServiceCollection();
        services.AddIyuAI().UseScripted(turn =>
        {
            if (turn.Purpose != DataQueryService.SqlPurpose) return "The total is 200.50.";
            asked = turn.Messages[0].Text;
            return "```sql\nSELECT SUM(amount) AS total FROM q_orders\n```";
        });
        services.AddSingleton<IDataQueryScope>(new DeptScope());
        services.AddSingleton<IDataViewAccess>(new Views());
        services.AddIyuDataQuerySqlServer(SqlServerDatabase.Registry(), o =>
        {
            o.ConnectionString = db.ConnectionString;
            o.UnfilteredViews.Add("q_rates");
        });
        services.AddIyuDataQuery();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var answer = await scope.ServiceProvider.GetRequiredService<DataQueryService>().AskAsync("What did we order?", Caller("A"));

        Assert.StartsWith("Write one SQL Server (T-SQL) SELECT statement", asked);
        Assert.Contains("AVG(1.0 * x)", asked, StringComparison.Ordinal);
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
