using System.Security.Claims;

namespace Iyu.DataQuery;

/// <summary>
/// A statement the application chose for a question instead of one the model writes — a template an administrator registered, a
/// shortcut its own lookup answers, a default for a question the model cannot turn into SQL.
/// </summary>
/// <param name="Statement">What runs. It passes the same guard, runs as the caller on the same read connection, and its answer passes the
/// same evidence check as a statement the model wrote.</param>
/// <param name="Name">What to call it where the answer says how it was found («Monthly expenses by category»); <c>null</c> says nothing.</param>
/// <param name="Id">The application's own id for it (a template's row), for its history; never shown to the model.</param>
public sealed record DataQueryShortcut(DataQueryStatement Statement, string? Name = null, string? Id = null);

/// <summary>
/// Where the application puts its own statements into the flow. Both places offer a statement, never an answer: whatever the application
/// picks still meets the guard, the caller's read connection and the evidence check. The default offers nothing; an application derives
/// from this class and registers the derived one.
/// </summary>
public class DataQueryShortcuts
{
    /// <summary>Before the model is asked: a statement that answers <paramref name="context"/>'s question — a registered template that
    /// matches it, a lookup of the application's own. <c>null</c> lets the model write one.</summary>
    public virtual ValueTask<DataQueryShortcut?> BeforeModelAsync(DataQueryContext context, ClaimsPrincipal caller, CancellationToken cancellationToken) => default;

    /// <summary>When the model says the views cannot answer the question: a statement to run instead, for a question whose answer the
    /// application knows the shape of. <c>null</c> lets the question end as one the views cannot answer.</summary>
    public virtual ValueTask<DataQueryShortcut?> InsteadOfCannotAnswerAsync(DataQueryContext context, ClaimsPrincipal caller, CancellationToken cancellationToken) => default;
}
