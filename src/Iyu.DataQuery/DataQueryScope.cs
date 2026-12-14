using System.Security.Claims;
using System.Text.Json.Nodes;

namespace Iyu.DataQuery;

/// <summary>
/// What the views filter rows by for one caller — the application's own reckoning of who may see what (their department, their projects,
/// the screens they can open). An engine adapter puts it where the views read it, out of reach of the statement it runs; the views are the
/// application's, and so is the shape of this document.
/// </summary>
public interface IDataQueryScope
{
    /// <summary>The scope of <paramref name="caller"/>. An empty object means the caller sees no rows in any view that reads it.</summary>
    ValueTask<JsonObject> ScopeForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken);
}
