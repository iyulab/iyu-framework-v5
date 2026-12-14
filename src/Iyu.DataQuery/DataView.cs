using System.Security.Claims;

namespace Iyu.DataQuery;

/// <summary>
/// A view the model may query: the only kind of relation a question is answered from. Its SQL, and the rows it shows to whom, are the
/// application's; this record is what the model is told about it.
/// </summary>
/// <param name="Name">The view's name in the database, as the engine folds it.</param>
/// <param name="Label">What a person calls it («Expenses»).</param>
/// <param name="Description">What one row is and when to use it rather than another view — the model reads this.</param>
/// <param name="Columns">Its columns.</param>
public sealed record DataView(string Name, string Label, string Description, IReadOnlyList<DataViewColumn> Columns);

/// <summary>A column of a <see cref="DataView"/>.</summary>
/// <param name="Name">The column's name.</param>
/// <param name="Type">Its kind as the model should read it: <c>text</c>, <c>number</c>, <c>date</c>, <c>boolean</c>.</param>
/// <param name="Description">What it holds.</param>
/// <param name="Codes">For a coded column, the label of each code — the model writes the code in SQL and the label in an answer.</param>
/// <param name="Additive">Whether adding its values up means something; a rate, a unit price or a stock level does not.</param>
public sealed record DataViewColumn(string Name, string Type, string Description, IReadOnlyDictionary<string, string>? Codes = null, bool Additive = true);

/// <summary>Which views a caller may query. The application answers from its own permissions — the guard and the read role enforce it.</summary>
public interface IDataViewAccess
{
    /// <summary>The views <paramref name="caller"/> may query; none means the caller may ask nothing.</summary>
    ValueTask<IReadOnlyList<DataView>> ViewsForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken);
}
