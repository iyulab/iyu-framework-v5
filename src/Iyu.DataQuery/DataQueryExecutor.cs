using System.Security.Claims;

namespace Iyu.DataQuery;

/// <summary>
/// Runs a statement the guard passed, as the caller: on a connection of a read role that can read only the registered views, in a read-only
/// transaction with a time limit, with the caller's scope where the views read it — so that whatever the statement says, it sees what the
/// caller may see and nothing else. An engine adapter implements it.
/// </summary>
/// <remarks>
/// An implementation sets <c>standard_conforming_strings = on</c> (or its engine's equivalent) for the transaction, because the guard's
/// reading of string literals assumes it; it sends the statement as one command, never splits it, and caps the rows it returns. The guard
/// passes one trailing semicolon and a trailing line comment, so an implementation that wraps the statement (to cap rows) drops that
/// semicolon and puts the statement on lines of its own, so a comment cannot swallow what follows it. It reports a cut-off result as
/// <see cref="DataQueryResult.Truncated"/>.
/// </remarks>
public interface IDataQueryExecutor
{
    /// <summary>Runs <paramref name="statement"/> for <paramref name="caller"/>.</summary>
    /// <exception cref="DataQueryExecutionException">The statement could not run; <see cref="DataQueryExecutionException.Code"/> says why.</exception>
    Task<DataQueryResult> RunAsync(DataQueryStatement statement, ClaimsPrincipal caller, CancellationToken cancellationToken);
}

/// <summary>
/// A statement to run: its text and the values of its positional parameters (<c>$1</c>, <c>$2</c> … in PostgreSQL, <c>@p1</c>, <c>@p2</c> … in SQL Server), so that a value — a
/// period from a template, say — is sent as a value and never spliced into the text. A statement the model writes has none.
/// </summary>
/// <param name="Sql">The text, as the guard checked it.</param>
/// <param name="Parameters">The value of each parameter, in order: text, a number, a boolean, a <see cref="DateOnly"/>, a <see cref="DateTime"/> or <c>null</c>.</param>
public sealed record DataQueryStatement(string Sql, IReadOnlyList<object?> Parameters)
{
    /// <summary>A statement without parameters.</summary>
    public DataQueryStatement(string sql) : this(sql, []) { }

    /// <summary>A statement without parameters.</summary>
    public static implicit operator DataQueryStatement(string sql) => new(sql);
}

/// <summary>Rows a statement returned.</summary>
/// <param name="Columns">The column names, in order.</param>
/// <param name="Rows">The rows, each by column name; values are strings, numbers, booleans or <c>null</c>, dates as ISO text.</param>
/// <param name="Truncated">There were more rows than the executor returns.</param>
public sealed record DataQueryResult(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows, bool Truncated);

/// <summary>A statement that could not run. The message is for the log and for a rewrite prompt; it never carries the scope or a value.</summary>
public sealed class DataQueryExecutionException : Exception
{
    /// <summary>The database rejected the statement itself (an unknown column, a type error) — worth asking the model again.</summary>
    public const string InvalidQuery = "invalid_query";

    /// <summary>The statement ran past the time limit.</summary>
    public const string TimedOut = "timed_out";

    /// <summary>The read role was refused — the statement reached past the views, or the views are not granted.</summary>
    public const string Denied = "denied";

    /// <summary>Every slot for a read connection is taken.</summary>
    public const string Busy = "busy";

    /// <summary>The read connection cannot be used: not set up, cannot connect, or its role is not bounded as it must be. Never falls back to
    /// the application's own connection.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>Creates the exception.</summary>
    public DataQueryExecutionException(string code, string message, Exception? innerException = null) : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        Code = code;
    }

    /// <summary>Why the statement could not run.</summary>
    public string Code { get; }

    /// <summary>
    /// The refusal follows from the statement and the views' definitions alone (an unknown column, a type mismatch), whatever the rows
    /// hold. <c>false</c>, the default, when the rows may have decided it (a division by zero, a value that does not convert): that a
    /// statement failed so says something about the data, so it is not told to a statement connection that is not the answer's.
    /// </summary>
    public bool FromStatementAlone { get; init; }
}
