namespace Iyu.DataQuery.PostgreSql;

/// <summary>Where and how <see cref="PostgreSqlDataQueryExecutor"/> runs a statement.</summary>
public sealed class PostgreSqlDataQueryOptions
{
    /// <summary>
    /// The application's own connection. It writes the caller's scope before a run and removes it after, and it sets up the scope table,
    /// the read role and its grants (<see cref="SetUp"/>). The read connection is this one with <see cref="ReaderRole"/> and
    /// <see cref="ReaderPassword"/> in place of its user — same host, same database.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// The read role: a login role of its own, a member of no other role, that may read the registered views and nothing else — a privilege
    /// it holds on any other relation outside the catalogs, its own or <c>PUBLIC</c>'s, table or column, closes the executor. Every
    /// registered view must be a security barrier (<c>WITH (security_barrier = true)</c>). Default <c>iyu_dataquery_reader</c>.
    /// </summary>
    public string ReaderRole { get; set; } = "iyu_dataquery_reader";

    /// <summary>The read role's password. Required: the host does not start without it. Setting up sends it to the server only as a SCRAM
    /// verifier, and only when the role cannot log in with it.</summary>
    public string? ReaderPassword { get; set; }

    /// <summary>The schema of the scope table and the scope view. Default <c>public</c>.</summary>
    public string Schema { get; set; } = "public";

    /// <summary>The table the scope is written to, one row per read connection. The read role must have no privilege on it. Default
    /// <c>iyu_dataquery_scope_session</c>.</summary>
    public string ScopeTable { get; set; } = "iyu_dataquery_scope_session";

    /// <summary>
    /// The view a scoped view reads the caller's scope from: one row, one <c>jsonb</c> column <c>s</c> — the document
    /// <see cref="IDataQueryScope"/> gave, or <c>{}</c> when there is none. Default <c>iyu_dataquery_scope</c>.
    /// </summary>
    public string ScopeView { get; set; } = "iyu_dataquery_scope";

    /// <summary>How many read connections may be open at once. A read connection is opened for one run and closed after it, outside any
    /// pool, so that session state a statement leaves behind does not outlive it. Default 2.</summary>
    public int MaxConnections { get; set; } = 2;

    /// <summary>How long a run waits for a free read connection before it is <see cref="DataQueryExecutionException.Busy"/>. Default 10
    /// seconds.</summary>
    public TimeSpan WaitForConnection { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The time limit of one statement. Default 5 seconds.</summary>
    public TimeSpan StatementTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The most rows a run returns; a result with more is cut there and marked <see cref="DataQueryResult.Truncated"/>. Default
    /// 200.</summary>
    public int MaxRows { get; set; } = 200;

    /// <summary>The time zone a <c>timestamp with time zone</c> value is given in. Default UTC.</summary>
    public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Utc;

    /// <summary>
    /// Whether the executor sets up before its first run and again when a registered view is refused to the read role: it creates the
    /// scope table and view when they are missing, creates the read role (or gives it its password and login) where the application's
    /// connection may, revokes the scope objects from it and grants it the registered views. Default <c>true</c>. Turn it off
    /// when the database's owner does this; the executor then only checks.
    /// </summary>
    public bool SetUp { get; set; } = true;
}
