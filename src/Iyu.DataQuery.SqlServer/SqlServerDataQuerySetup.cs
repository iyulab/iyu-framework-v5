using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Iyu.DataQuery.SqlServer;

/// <summary>
/// The database side of <see cref="SqlServerDataQueryExecutor"/>: the scope table and view, the read user and its grants, and the check
/// that the user is bounded as it must be.
/// </summary>
public static class SqlServerDataQuerySetup
{
    /// <summary>
    /// The scope table and the scope view, as idempotent SQL in one batch — for a schema that is applied from files (the application's
    /// functions that read the scope view need it to exist first). The executor runs the same text when
    /// <see cref="SqlServerDataQueryOptions.SetUp"/> is on.
    /// </summary>
    /// <remarks>
    /// The view reads the row of the session that queries it (<c>@@SPID</c>). The read user needs no permission on either: a registered
    /// view reaches them through its owner, and a statement cannot change which row it reads. A row past its expiry is not read: a run that
    /// was cut off before it removed its row leaves nothing a later session with the same number would see.
    /// </remarks>
    public static string ScopeObjectsSql(SqlServerDataQueryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var table = Qualified(options.Schema, options.ScopeTable);
        var view = Qualified(options.Schema, options.ScopeView);
        var body = $"CREATE VIEW {view} AS SELECT COALESCE((SELECT t.scope FROM {table} t "
            + "WHERE t.spid = @@SPID AND t.expires_at > SYSUTCDATETIME()), N'{}') AS s";
        return $"""
            IF OBJECT_ID({Literal(table)}) IS NULL
                CREATE TABLE {table} (
                    spid int NOT NULL PRIMARY KEY,
                    token uniqueidentifier NOT NULL,
                    scope nvarchar(max) NOT NULL,
                    expires_at datetime2 NOT NULL
                );
            IF OBJECT_ID({Literal(view)}) IS NULL
                EXEC ({Literal(body)});
            """;
    }

    internal enum Outcome { NotReady, Ready, MadeReady }

    internal static string Ident(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    internal static string Qualified(string schema, string name) => Ident(schema) + "." + Ident(name);

    internal static string Literal(string text) => "N'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>The registered views as the queries below read them (<c>@views</c>): their names, and whether each may read tables.</summary>
    internal static string Views(SqlServerDataQueryOptions options, IEnumerable<string> views) =>
        JsonSerializer.Serialize(views.Select(v => new { n = Qualified(options.Schema, v), u = options.UnfilteredViews.Contains(v) }));

    private const string Registered =
        "WITH registered AS (SELECT v.n AS name, v.u AS unfiltered, OBJECT_ID(v.n) AS id FROM OPENJSON(@views) WITH (n nvarchar(600), u bit) v) ";

    // Permissions the read user holds, its own or public's, other than reading a registered view — of any class: an object, a column, a
    // schema, the database. What every database gives public on its system objects is not the application's.
    private const string Reachable =
        "SELECT CONCAT(p.permission_name, N' ', p.class_desc, N' ', CASE WHEN p.class = 1 THEN OBJECT_NAME(p.major_id) WHEN p.class = 3 THEN SCHEMA_NAME(p.major_id) END) AS what "
        + "FROM sys.database_permissions p WHERE p.state IN ('G', 'W') AND p.grantee_principal_id IN (0, USER_ID(@reader)) "
        + "AND NOT (p.class = 0 AND p.permission_name IN (N'CONNECT', N'VIEW ANY COLUMN ENCRYPTION KEY DEFINITION', N'VIEW ANY COLUMN MASTER KEY DEFINITION')) "
        + "AND NOT (p.class = 1 AND p.major_id < 0 AND p.grantee_principal_id = 0) "
        + "AND NOT (p.class = 1 AND p.permission_name = N'SELECT' AND EXISTS (SELECT 1 FROM registered r WHERE r.id = p.major_id))";

    // Registered names that exist but may show a statement's condition the rows they filter out: anything that is not a view, and a view
    // that reads something other than multi-statement functions without being named as one that filters nothing.
    private const string Unbarred =
        "SELECT r.name AS what FROM registered r WHERE r.id IS NOT NULL AND (NOT EXISTS (SELECT 1 FROM sys.views v WHERE v.object_id = r.id) "
        + "OR (r.unfiltered = 0 AND (NOT EXISTS (SELECT 1 FROM sys.sql_expression_dependencies d WHERE d.referencing_id = r.id) "
        + "OR EXISTS (SELECT 1 FROM sys.sql_expression_dependencies d LEFT JOIN sys.objects o ON o.object_id = d.referenced_id AND d.referenced_database_name IS NULL "
        + "WHERE d.referencing_id = r.id AND (o.type IS NULL OR o.type <> 'TF')))))";

    private const string Owned =
        "SELECT CONCAT(N'schema ', s.name) AS what FROM sys.schemas s WHERE s.principal_id = USER_ID(@reader) "
        + "UNION ALL SELECT CONCAT(N'object ', o.name) FROM sys.objects o WHERE o.principal_id = USER_ID(@reader) "
        + "UNION ALL SELECT CONCAT(N'principal ', q.name) FROM sys.database_principals q WHERE q.owning_principal_id = USER_ID(@reader) "
        + "UNION ALL SELECT CONCAT(N'member of ', USER_NAME(m.role_principal_id)) FROM sys.database_role_members m WHERE m.member_principal_id = USER_ID(@reader)";

    /// <summary>
    /// 1 when the read user (<c>@reader</c>) is bounded: a user without a login, in the views' schema, a member of no role and the owner of
    /// nothing, the scope objects exist, it holds no permission but reading the registered views (<c>@views</c>), and none of those that
    /// exist lets a statement see past its filter. Run as the application, which must be able to read the whole catalog: what it cannot see
    /// it cannot rule out.
    /// </summary>
    internal static string BoundarySql(SqlServerDataQueryOptions options) =>
        Registered + "SELECT CASE WHEN HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION') = 1 "
        + "AND EXISTS (SELECT 1 FROM sys.database_principals u WHERE u.principal_id = USER_ID(@reader) AND u.type = 'S' AND u.authentication_type = 0 "
        + "AND u.principal_id > 4 AND u.default_schema_name = @schema) "
        + $"AND NOT EXISTS ({Owned}) "
        + $"AND OBJECT_ID({Literal(Qualified(options.Schema, options.ScopeTable))}) IS NOT NULL "
        + $"AND OBJECT_ID({Literal(Qualified(options.Schema, options.ScopeView))}) IS NOT NULL "
        + $"AND NOT EXISTS ({Reachable}) AND NOT EXISTS ({Unbarred}) THEN 1 ELSE 0 END";

    internal static void AddBoundaryParameters(SqlCommand command, SqlServerDataQueryOptions options, string views)
    {
        command.Parameters.AddWithValue("@reader", options.ReaderUser);
        command.Parameters.AddWithValue("@schema", options.Schema);
        command.Parameters.AddWithValue("@views", views);
    }

    // The catalog says what a view reads and not what it does with it. A WHERE, a join, a TOP or a nested query in the view's own SELECT
    // reads or filters where a statement's condition can still see the rows, so the definition of a view that filters has to be its columns from the function.
    private const string Definitions =
        "SELECT r.name, OBJECT_DEFINITION(r.id) FROM registered r WHERE r.id IS NOT NULL AND r.unfiltered = 0";

    private static readonly ConcurrentDictionary<string, bool> PassesThrough = new(StringComparer.Ordinal);

    /// <summary>Whether a view's definition only hands on what one function returns, filtering nothing itself.</summary>
    internal static bool OnlyHandsOn(string? definition)
    {
        if (definition is null) return false;   // encrypted, or not the application's to read
        if (PassesThrough.TryGetValue(definition, out var known)) return known;
        var script = new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(definition), out var errors) as TSqlScript;
        var body = errors.Count == 0 && script is { Batches: [{ Statements: [ViewStatementBody view] }] } ? view.SelectStatement : null;
        var passes = body is { WithCtesAndXmlNamespaces: null, QueryExpression: QuerySpecification
        {
            WhereClause: null, HavingClause: null, TopRowFilter: null, OffsetClause: null,
            FromClause.TableReferences: [SchemaObjectFunctionTableReference],
        } } && Queries.In(body) == 1;
        if (PassesThrough.Count < 1000) PassesThrough[definition] = passes;   // a host has few views; one that rewrites them for ever is parsed each time
        return passes;
    }

    // Every nested query - in the select list, a CASE, an IN, the function's own arguments - is one more of these.
    private sealed class Queries : TSqlFragmentVisitor
    {
        private int _count;

        public static int In(TSqlFragment body)
        {
            var queries = new Queries();
            body.Accept(queries);
            return queries._count;
        }

        public override void Visit(QuerySpecification node) => _count++;
    }

    /// <summary>The registered views that filter in their own SELECT, by name.</summary>
    internal static async Task<IReadOnlyList<string>> FilteringInTheViewAsync(SqlConnection app, SqlServerDataQueryOptions options, string views,
        CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(Registered + Definitions, app);
        AddBoundaryParameters(command, options, views);
        var found = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            if (!OnlyHandsOn(await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(1))) found.Add(reader.GetString(0));
        return found;
    }

    // The names come from the application and the answer from the read user: the read user does not see every database it may enter. Sent
    // with parameters, so the batch is a module of its own and the application is back when it ends, even on an error. Azure SQL Database
    // has no other database to name.
    private const string Elsewhere =
        "SET NOCOUNT ON; DECLARE @names nvarchar(max) = (SELECT d.name AS n FROM sys.databases d WHERE d.database_id <> DB_ID() "
        + "AND d.name NOT IN (N'master', N'tempdb', N'msdb') AND SERVERPROPERTY('EngineEdition') <> 5 FOR JSON PATH); "
        + "DECLARE @all bit = CASE WHEN SERVERPROPERTY('EngineEdition') = 5 OR HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW ANY DATABASE') = 1 THEN 1 ELSE 0 END; "
        + "EXECUTE AS USER = @reader; "
        + "SELECT v.n FROM OPENJSON(@names) WITH (n sysname) v WHERE HAS_DBACCESS(v.n) = 1 "
        + "UNION ALL SELECT N'not known, the application may not see every database' WHERE @all = 0; REVERT";

    /// <summary>The other databases the read user may enter that <see cref="SqlServerDataQueryOptions.AcceptedDatabases"/> does not name, or
    /// why that is not known. The read user must exist.</summary>
    internal static async Task<IReadOnlyList<string>> OtherDatabasesAsync(SqlConnection app, SqlServerDataQueryOptions options, CancellationToken cancellationToken)
    {
        var found = new List<string>();
        try
        {
            await using var command = new SqlCommand(Elsewhere, app);
            command.Parameters.AddWithValue("@reader", options.ReaderUser);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                if (!options.AcceptedDatabases.Contains(reader.GetString(0))) found.Add(reader.GetString(0));
        }
        catch (SqlException e) when (e.Class < 17 && !cancellationToken.IsCancellationRequested)
        {
            found.Add($"not known, the application may not become the read user ({e.Number})");
        }
        return found;
    }

    /// <summary>Whether the read user is bounded, no registered view lets a statement see past its filter (<see cref="BoundarySql"/>
    /// and the views' own definitions) and no other database lets the user in, asked on the application's connection.</summary>
    internal static async Task<bool> IsBoundedAsync(SqlConnection app, SqlServerDataQueryOptions options, string views, CancellationToken cancellationToken)
    {
        await using (var bounded = new SqlCommand(BoundarySql(options), app))
        {
            AddBoundaryParameters(bounded, options, views);
            if (await bounded.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1) return false;
        }
        return (await FilteringInTheViewAsync(app, options, views, cancellationToken).ConfigureAwait(false)).Count == 0
            && (await OtherDatabasesAsync(app, options, cancellationToken).ConfigureAwait(false)).Count == 0;
    }

    private static async Task<bool> IsReadyAsync(SqlConnection app, SqlServerDataQueryOptions options, string views, CancellationToken cancellationToken)
    {
        if (!await IsBoundedAsync(app, options, views, cancellationToken).ConfigureAwait(false)) return false;
        await using var granted = new SqlCommand(Registered
            + "SELECT CASE WHEN EXISTS (SELECT 1 FROM registered r WHERE r.id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM sys.database_permissions p "
            + "WHERE p.class = 1 AND p.major_id = r.id AND p.minor_id = 0 AND p.permission_name = N'SELECT' AND p.state IN ('G', 'W') "
            + "AND p.grantee_principal_id IN (0, USER_ID(@reader)))) THEN 0 ELSE 1 END", app);
        AddBoundaryParameters(granted, options, views);
        return await granted.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is 1;
    }

    /// <summary>
    /// Sets up on the application's connection, idempotently: the scope objects, the read user and its grants of the registered views that
    /// exist. A step the connection is not allowed to take is logged and skipped, so the database's owner can take it instead; what still
    /// keeps the user from being ready is logged by name.
    /// </summary>
    internal static async Task<Outcome> EnsureAsync(string connectionString, SqlServerDataQueryOptions options, IReadOnlyCollection<string> registered,
        ILogger logger, CancellationToken cancellationToken)
    {
        var views = Views(options, registered);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (await IsReadyAsync(connection, options, views, cancellationToken).ConfigureAwait(false)) return Outcome.Ready;

        async Task Try(string sql, string what)
        {
            try
            {
                await using var command = new SqlCommand(sql, connection);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (SqlException e) when (e.Class < 17 && !cancellationToken.IsCancellationRequested)
            {
                // Not allowed, or another instance took the same step a moment before; what is left to do decides.
                logger.LogWarning("Setting up data queries could not {What} ({Number}); the database's owner does it instead when it is still missing.",
                    what, e.Number);
            }
        }

        await Try(ScopeObjectsSql(options), "create the scope table and view").ConfigureAwait(false);
        var user = Ident(options.ReaderUser);
        var schema = Ident(options.Schema);
        await Try($"IF USER_ID({Literal(options.ReaderUser)}) IS NULL CREATE USER {user} WITHOUT LOGIN WITH DEFAULT_SCHEMA = {schema} "
            + $"ELSE ALTER USER {user} WITH DEFAULT_SCHEMA = {schema}", "create the read user").ConfigureAwait(false);
        foreach (var view in registered)
        {
            var name = Qualified(options.Schema, view);   // not created yet: the executor sets up again when it is refused
            await Try($"IF OBJECT_ID({Literal(name)}) IS NOT NULL GRANT SELECT ON {name} TO {user}", $"grant {name} to the read user").ConfigureAwait(false);
        }

        if (await IsReadyAsync(connection, options, views, cancellationToken).ConfigureAwait(false)) return Outcome.MadeReady;
        await LogWhyNotReadyAsync(connection, options, views, logger, cancellationToken).ConfigureAwait(false);
        return Outcome.NotReady;
    }

    private static async Task LogWhyNotReadyAsync(SqlConnection connection, SqlServerDataQueryOptions options, string views, ILogger logger,
        CancellationToken cancellationToken)
    {
        async Task<string> List(string sql)
        {
            await using var command = new SqlCommand(Registered + $"SELECT COALESCE(STRING_AGG(CONVERT(nvarchar(max), q.what), N', '), N'') FROM (SELECT TOP (20) x.what FROM ({sql}) x) q", connection);
            AddBoundaryParameters(command, options, views);
            return (string)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }
        logger.LogWarning("The data query read user {User} is not ready, and questions about data are refused until it is. The application's connection "
            + "must hold VIEW DEFINITION on the database and SELECT on sys.sql_expression_dependencies; the user must exist without a login and with the default schema {Schema}, own nothing and be a "
            + "member of no role (it has: {Owned}), hold no permission but SELECT on the registered views (it may: {Reachable}), and every "
            + "registered view must read only multi-statement functions or be named in UnfilteredViews (not so: {Unbarred}), with every filter inside "
            + "the function and none in the view's own SELECT (not so: {Filtering}). No other database may let the user in through its guest unless "
            + "AcceptedDatabases names it (it may enter: {Databases}).",
            options.ReaderUser, options.Schema, await List(Owned).ConfigureAwait(false), await List(Reachable).ConfigureAwait(false),
            await List(Unbarred).ConfigureAwait(false),
            string.Join(", ", await FilteringInTheViewAsync(connection, options, views, cancellationToken).ConfigureAwait(false)),
            string.Join(", ", (await OtherDatabasesAsync(connection, options, cancellationToken).ConfigureAwait(false)).Take(20)));
    }
}
