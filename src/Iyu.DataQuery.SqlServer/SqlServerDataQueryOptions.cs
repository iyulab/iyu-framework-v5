namespace Iyu.DataQuery.SqlServer;

/// <summary>Where and how <see cref="SqlServerDataQueryExecutor"/> runs a statement.</summary>
public sealed class SqlServerDataQueryOptions
{
    /// <summary>
    /// The application's own connection. A run opens a connection of its own with it, writes the caller's scope and becomes
    /// <see cref="ReaderUser"/> for as long as that connection lives, so the login must be able to impersonate that user and to read the whole
    /// catalog. A member of <c>db_owner</c> can; any other needs <c>IMPERSONATE</c> on the user, <c>VIEW DEFINITION</c> on the database and
    /// <c>SELECT</c> on <c>sys.sql_expression_dependencies</c>, beside <c>SELECT</c>, <c>INSERT</c> and <c>DELETE</c> on the scope table. It
    /// must see every database of the server (<c>VIEW ANY DATABASE</c>, which <c>public</c> has unless it was taken away), and it also sets
    /// up (<see cref="SetUp"/>).
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// The read user: a database user without a login, a member of no role and the owner of nothing, that may read the registered views
    /// and nothing else — any other permission it holds, its own or <c>public</c>'s, closes the executor. Default
    /// <c>iyu_dataquery_reader</c>.
    /// </summary>
    public string ReaderUser { get; set; } = "iyu_dataquery_reader";

    /// <summary>The schema of the registered views, the scope table and the scope view; it is the read user's default schema. Default
    /// <c>dbo</c>.</summary>
    public string Schema { get; set; } = "dbo";

    /// <summary>The table the scope is written to, one row per read connection. The read user must have no permission on it. Default
    /// <c>iyu_dataquery_scope_session</c>.</summary>
    public string ScopeTable { get; set; } = "iyu_dataquery_scope_session";

    /// <summary>
    /// The view a scoped view's function reads the caller's scope from: one row, one <c>nvarchar(max)</c> column <c>s</c> — the JSON
    /// document <see cref="IDataQueryScope"/> gave, or <c>{}</c> when there is none. Default <c>iyu_dataquery_scope</c>.
    /// </summary>
    public string ScopeView { get; set; } = "iyu_dataquery_scope";

    /// <summary>
    /// The registered views that filter no rows — everyone who may query one sees all of it. Only these may read tables directly. Any
    /// other registered view must read nothing but multi-statement table-valued functions, which finish filtering before the statement's
    /// own conditions see a row; SQL Server has no other barrier, and without one an error raised by a condition tells of a row the view
    /// filters out. A view named here that does filter gives that protection up.
    /// </summary>
    public ISet<string> UnfilteredViews { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The other databases of the server the read user may enter. SQL Server lets any user into a database whose <c>guest</c> may connect,
    /// where it reads what <c>public</c> may read; one that is not named here closes the executor. Take <c>CONNECT</c> from its
    /// <c>guest</c> instead where that is possible. <c>master</c>, <c>tempdb</c> and <c>msdb</c> need <c>guest</c> and are never asked about.
    /// </summary>
    public ISet<string> AcceptedDatabases { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many read connections may be open at once. A read connection is opened for one run and closed after it, outside any
    /// pool: a connection that became the read user cannot go back. Default 2.</summary>
    public int MaxConnections { get; set; } = 2;

    /// <summary>How long a run waits for a free read connection before it is <see cref="DataQueryExecutionException.Busy"/>. Default 10
    /// seconds.</summary>
    public TimeSpan WaitForConnection { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The time limit of one statement, in whole seconds (a part of a second counts as one). Default 5 seconds.</summary>
    public TimeSpan StatementTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The most rows a run returns; a result with more is cut there and marked <see cref="DataQueryResult.Truncated"/>. Default
    /// 200.</summary>
    public int MaxRows { get; set; } = 200;

    /// <summary>The time zone a <c>datetimeoffset</c> value is given in. Default UTC.</summary>
    public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Utc;

    /// <summary>
    /// Whether the executor sets up before its first run and again when a registered view is refused to the read user: it creates the scope
    /// table and view when they are missing and the read user where the connection may, and grants it the registered views. Default
    /// <c>true</c>. Turn it off when the database's owner does this; the executor then only checks.
    /// </summary>
    public bool SetUp { get; set; } = true;
}
