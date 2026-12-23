namespace Iyu.DataQuery;

/// <summary>What a <see cref="ISqlGuard"/> made of one statement.</summary>
/// <param name="Ok">The statement may run.</param>
/// <param name="Code">Why it may not (<see cref="SqlGuardCodes"/>); <c>null</c> when it may.</param>
/// <param name="Message">The reason in words, for the log and for a rewrite prompt; never shown as data.</param>
/// <param name="Views">The registered views the statement reads. On <see cref="SqlGuardCodes.ViewNotAllowed"/>, the one view outside the caller's set.</param>
/// <param name="Functions">The functions the statement calls, as the engine would name them.</param>
public sealed record SqlGuardResult(bool Ok, string? Code, string? Message, IReadOnlyList<string> Views, IReadOnlyList<string> Functions);

/// <summary>The reasons a guard refuses a statement. A caller that asks the model to write again tells them apart: a made-up view is worth a
/// rewrite, a table outside the registry is not.</summary>
public static class SqlGuardCodes
{
    /// <summary>The text cannot be read with certainty: unbalanced parentheses, an unterminated string or comment, an escape form the guard does not read.</summary>
    public const string ParseError = "parse_error";

    /// <summary>More than one statement.</summary>
    public const string MultiStatement = "multi_statement";

    /// <summary>Not a query, or a write, DDL, transaction or session word anywhere in it.</summary>
    public const string NotSelect = "not_select";

    /// <summary><c>SELECT … INTO</c> or a locking clause.</summary>
    public const string ForbiddenClause = "forbidden_clause";

    /// <summary>A relation that is not a registered view: a table, a catalog, a schema-qualified name.</summary>
    public const string TableNotAllowed = "table_not_allowed";

    /// <summary>A name in the registry's naming pattern that the registry does not hold — the model made a view up.</summary>
    public const string UnknownView = "unknown_view";

    /// <summary>A registered view the caller may not read.</summary>
    public const string ViewNotAllowed = "view_not_allowed";

    /// <summary>A function outside the allow-list, a schema-qualified call, or a session word.</summary>
    public const string FunctionNotAllowed = "function_not_allowed";

    /// <summary>A cast to a type that looks names up in the catalog.</summary>
    public const string TypeNotAllowed = "type_not_allowed";
}

/// <summary>
/// Checks the read-only SQL a model wrote before it runs. A guard is a second line of defence: the boundary is the database — a read role that
/// can read only the registered views, and views that filter rows to the caller's scope. A guard that alone stood between a model and the data
/// would be the design this package does not offer.
/// </summary>
public interface ISqlGuard
{
    /// <summary>The SQL the guard reads, as a model knows it by name («PostgreSQL», «T-SQL»): the statement is asked for in it.</summary>
    string Dialect { get; }

    /// <summary>What a model has to be told about that SQL to get a right answer and not only a statement that runs — one line of the
    /// prompt; <c>null</c> when there is nothing.</summary>
    string? DialectNotes => null;

    /// <summary>Checks one statement against the views the caller may read.</summary>
    /// <param name="sql">The statement as the model wrote it.</param>
    /// <param name="allowedViews">The registered views this caller may read — every one of them registered with the guard.</param>
    /// <exception cref="ArgumentException">A view in <paramref name="allowedViews"/> is not registered: the host's two lists disagree, which a
    /// refusal would hide as the model's mistake.</exception>
    SqlGuardResult Check(string sql, IReadOnlyCollection<string> allowedViews);
}
