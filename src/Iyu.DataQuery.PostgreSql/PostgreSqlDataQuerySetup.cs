using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Iyu.DataQuery.PostgreSql;

/// <summary>
/// The database side of <see cref="PostgreSqlDataQueryExecutor"/>: the scope table and view, the read role and its grants, and the check
/// that the role is bounded as it must be.
/// </summary>
public static class PostgreSqlDataQuerySetup
{
    /// <summary>
    /// The scope table and the scope view, as idempotent SQL — for a schema that is applied from files (the application's views that read
    /// the scope view need it to exist first). The executor runs the same text when <see cref="PostgreSqlDataQueryOptions.SetUp"/> is on.
    /// </summary>
    /// <remarks>
    /// The view reads the row of the connection that queries it (<c>pg_backend_pid()</c>) with the privileges of its owner, so the read role
    /// needs no privilege on the table and a statement cannot change which row it reads. A row past its expiry is not read: a run that was
    /// cut off before it removed its row leaves nothing a later connection with the same process id would see.
    /// </remarks>
    public static string ScopeObjectsSql(PostgreSqlDataQueryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var table = Qualified(options.Schema, options.ScopeTable);
        var view = Qualified(options.Schema, options.ScopeView);
        return $$"""
            CREATE TABLE IF NOT EXISTS {{table}} (
                pid integer NOT NULL PRIMARY KEY,
                token uuid NOT NULL,
                scope jsonb NOT NULL,
                expires_at timestamptz NOT NULL
            );
            CREATE OR REPLACE VIEW {{view}} AS
            SELECT coalesce((SELECT t.scope FROM {{table}} t
                             WHERE t.pid = pg_catalog.pg_backend_pid() AND t.expires_at > pg_catalog.now()), '{}'::jsonb) AS s;
            REVOKE ALL ON {{table}}, {{view}} FROM PUBLIC;
            """;
    }

    internal enum Outcome { NotReady, Ready, MadeReady }

    internal static string Ident(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    internal static string Qualified(string schema, string name) => Ident(schema) + "." + Ident(name);

    private static string Literal(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>The registered views as <c>to_regclass</c> reads them.</summary>
    internal static string[] Views(IEnumerable<string> views) => [.. views.Select(Ident)];

    // Relations of the application, outside the catalogs, that a role holds any privilege on — its own or PUBLIC's, table or column —
    // other than the registered views.
    private static string Reachable(string who, string views) =>
        "SELECT c.oid::regclass::text FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE c.relkind IN ('r', 'p', 'v', 'm', 'f') AND n.nspname <> 'pg_catalog' AND n.nspname <> 'information_schema' "
        + $"AND c.oid <> ALL (SELECT pg_catalog.to_regclass(v) FROM pg_catalog.unnest({views}::text[]) v WHERE pg_catalog.to_regclass(v) IS NOT NULL) "
        + $"AND (pg_catalog.has_table_privilege({who}, c.oid, 'SELECT,INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER') "
        + $"OR pg_catalog.has_any_column_privilege({who}, c.oid, 'SELECT,INSERT,UPDATE,REFERENCES'))";

    // Registered views that exist but are not security barriers: a predicate the statement adds could then see the rows they filter out.
    private static string Unbarred(string views) =>
        $"SELECT v FROM pg_catalog.unnest({views}::text[]) v WHERE pg_catalog.to_regclass(v) IS NOT NULL AND NOT EXISTS ("
        + "SELECT 1 FROM pg_catalog.pg_class c WHERE c.oid = pg_catalog.to_regclass(v) AND c.relkind = 'v' "
        + "AND c.reloptions @> ARRAY['security_barrier=true'])";

    /// <summary>
    /// True when the role <paramref name="who"/> (an SQL expression) is bounded: not a superuser and without the attributes that reach past
    /// grants, a member of no role, the scope table and view exist, it holds no privilege on any relation but the registered views
    /// (parameter <paramref name="views"/>, <see cref="Views"/>), and every registered view that exists is a security barrier.
    /// </summary>
    internal static string BoundarySql(string who, string views, PostgreSqlDataQueryOptions options) =>
        $"EXISTS (SELECT 1 FROM pg_catalog.pg_roles r WHERE r.rolname = {who} AND NOT r.rolsuper AND NOT r.rolbypassrls AND NOT r.rolcreaterole "
        + "AND NOT r.rolcreatedb AND NOT r.rolreplication) "
        + $"AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members m JOIN pg_catalog.pg_roles r ON r.oid = m.member WHERE r.rolname = {who}) "
        + $"AND pg_catalog.to_regclass({Literal(Qualified(options.Schema, options.ScopeTable))}) IS NOT NULL "
        + $"AND pg_catalog.to_regclass({Literal(Qualified(options.Schema, options.ScopeView))}) IS NOT NULL "
        + $"AND NOT EXISTS ({Reachable(who, views)}) AND NOT EXISTS ({Unbarred(views)})";

    /// <summary>Whether the read role is ready, read on the application's connection: it exists and may log in, it is bounded, and it may
    /// read every registered view that exists.</summary>
    private static async Task<bool> IsReadyAsync(NpgsqlConnection app, PostgreSqlDataQueryOptions options, string[] views, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = $1 AND rolcanlogin) AND " + BoundarySql("$1::name", "$2", options)
            + " AND NOT EXISTS (SELECT 1 FROM pg_catalog.unnest($2::text[]) v WHERE pg_catalog.to_regclass(v) IS NOT NULL "
            + "AND NOT pg_catalog.has_table_privilege($1::name, pg_catalog.to_regclass(v), 'SELECT'))", app);
        command.Parameters.Add(new NpgsqlParameter { Value = options.ReaderRole });
        command.Parameters.Add(new NpgsqlParameter { Value = views });
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    /// <summary>
    /// Sets up on the application's connection, idempotently: the scope objects, the read role where the connection may create or alter it
    /// (its password only when it cannot log in with the one configured), the revokes, and the grants of the registered views that exist.
    /// A step the connection is not allowed to take is logged and skipped, so the database's owner can take it instead; what still keeps the
    /// role from being ready is logged by name.
    /// </summary>
    internal static async Task<Outcome> EnsureAsync(NpgsqlDataSource app, PostgreSqlDataQueryOptions options, IEnumerable<string> registered,
        Func<CancellationToken, Task<bool>> readerLogsIn, ILogger logger, CancellationToken cancellationToken)
    {
        var views = Views(registered);
        await using var connection = await app.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var logsIn = await readerLogsIn(cancellationToken).ConfigureAwait(false);
        if (logsIn && await IsReadyAsync(connection, options, views, cancellationToken).ConfigureAwait(false)) return Outcome.Ready;
        // The role is the cluster's, so another database or another instance may be setting it up at the same moment.
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                await SetUpAsync(connection, options, views, alterPassword: !logsIn, logger, cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.InternalError or PostgresErrorCodes.SerializationFailure
                or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.DuplicateObject)
            {
                await Task.Delay(100 * attempt + Random.Shared.Next(100), cancellationToken).ConfigureAwait(false);
            }
        }
        if (await IsReadyAsync(connection, options, views, cancellationToken).ConfigureAwait(false)
            && await readerLogsIn(cancellationToken).ConfigureAwait(false))
            return Outcome.MadeReady;
        await LogWhyNotReadyAsync(connection, options, views, logger, cancellationToken).ConfigureAwait(false);
        return Outcome.NotReady;
    }

    private static async Task SetUpAsync(NpgsqlConnection connection, PostgreSqlDataQueryOptions options, string[] views, bool alterPassword,
        ILogger logger, CancellationToken cancellationToken)
    {
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        async Task<T?> Scalar<T>(string sql, params object[] values)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            foreach (var value in values) command.Parameters.Add(new NpgsqlParameter { Value = value });
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is T found ? found : default;
        }
        async Task Try(string sql, string what)
        {
            try
            {
                await Execute(sql).ConfigureAwait(false);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            {
                logger.LogWarning("Setting up data queries could not {What}: the application's connection may not. The database's owner does it "
                    + "instead. {Reason}", what, e.MessageText);
            }
        }

        await Execute(ScopeObjectsSql(options)).ConfigureAwait(false);

        var role = Ident(options.ReaderRole);
        var exists = await Scalar<bool>("SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = $1)", options.ReaderRole).ConfigureAwait(false);
        // NOSUPERUSER, NOREPLICATION and NOBYPASSRLS are left unsaid: they are the defaults, and stating one requires holding it. The password
        // goes as a SCRAM verifier, so the statement — and a server log of it — never holds the password itself.
        var attributes = "LOGIN NOCREATEDB NOCREATEROLE NOINHERIT"
            + ((!exists || alterPassword) && !string.IsNullOrEmpty(options.ReaderPassword) ? " PASSWORD " + Literal(ScramVerifier(options.ReaderPassword)) : "");
        await Try(exists ? $"ALTER ROLE {role} WITH {attributes}" : $"CREATE ROLE {role} {attributes}",
            exists ? "give the read role its attributes" : "create the read role").ConfigureAwait(false);
        if (!await Scalar<bool>("SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = $1)", options.ReaderRole).ConfigureAwait(false))
            return;

        await Try($"REVOKE ALL ON {Qualified(options.Schema, options.ScopeTable)}, {Qualified(options.Schema, options.ScopeView)} FROM {role}",
            "revoke the scope objects from the read role").ConfigureAwait(false);
        foreach (var view in views)
        {
            var name = await Scalar<string>("SELECT pg_catalog.to_regclass($1)::text", view).ConfigureAwait(false);
            if (name is null) continue;   // not created yet; the executor sets up again when the role is refused
            var schema = await Scalar<string>(
                "SELECT n.nspname FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace WHERE c.oid = pg_catalog.to_regclass($1)",
                view).ConfigureAwait(false);
            await Try($"GRANT USAGE ON SCHEMA {Ident(schema!)} TO {role}", $"grant the schema of {name} to the read role").ConfigureAwait(false);
            await Try($"GRANT SELECT ON {name} TO {role}", $"grant {name} to the read role").ConfigureAwait(false);
        }
    }

    private static async Task LogWhyNotReadyAsync(NpgsqlConnection connection, PostgreSqlDataQueryOptions options, string[] views, ILogger logger,
        CancellationToken cancellationToken)
    {
        async Task<string> List(string sql)
        {
            await using var command = new NpgsqlCommand($"SELECT coalesce(string_agg(x, ', '), '') FROM ({sql} LIMIT 20) q(x)", connection);
            command.Parameters.Add(new NpgsqlParameter { Value = options.ReaderRole });
            command.Parameters.Add(new NpgsqlParameter { Value = views });
            return (string)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }
        var reachable = await List(Reachable("$1::name", "$2")).ConfigureAwait(false);
        var unbarred = await List(Unbarred("$2") + " AND $1::name IS NOT NULL").ConfigureAwait(false);
        var memberships = await List("SELECT g.rolname::text FROM pg_catalog.pg_auth_members m JOIN pg_catalog.pg_roles r ON r.oid = m.member "
            + "JOIN pg_catalog.pg_roles g ON g.oid = m.roleid WHERE r.rolname = $1 AND $2::text[] IS NOT NULL").ConfigureAwait(false);
        logger.LogWarning("The data query read role {Role} is not ready, and questions about data are refused until it is. It must exist, log in "
            + "with the configured password, hold no role attribute or membership (it is a member of: {Memberships}), hold no privilege on a "
            + "relation other than the registered views (it may reach: {Reachable}), and read every registered view, each a security barrier "
            + "(not one: {Unbarred}).", options.ReaderRole, memberships, reachable, unbarred);
    }

    /// <summary>A SCRAM-SHA-256 verifier of <paramref name="password"/>, in the form PostgreSQL stores (RFC 5803). The algorithm is the
    /// protocol's; the password is normalized as PostgreSQL normalizes it before hashing (NFKC, which SASLprep applies).</summary>
    internal static string ScramVerifier(string password)
    {
        const int iterations = 4096;
        var salt = RandomNumberGenerator.GetBytes(16);
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC)), salt, iterations, HashAlgorithmName.SHA256, 32);
        var clientKey = HMACSHA256.HashData(salted, "Client Key"u8);
        var storedKey = SHA256.HashData(clientKey);
        var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
        return $"SCRAM-SHA-256${iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
    }
}
