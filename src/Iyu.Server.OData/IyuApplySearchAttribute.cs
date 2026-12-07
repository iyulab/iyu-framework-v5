using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.Extensions.Primitives;
using Microsoft.OData;
using Microsoft.OData.UriParser;

namespace Iyu.Server.OData;

/// <summary>
/// The <c>search(…)</c> transformation of <c>$apply</c> — <c>$apply=search("acme")/aggregate(Total with sum as total)</c> —
/// taken as the first steps of the apply: the rows are narrowed by the same rule the set's <c>$search</c> applies, and
/// what remains of the apply runs on them.
/// </summary>
/// <remarks>
/// <para>
/// <c>$apply</c> is evaluated before every other query option, so <c>$search</c> next to an aggregating apply searches
/// the aggregated rows, not the entity's. The transformation is how a total counts the rows a list shows for a search.
/// The query parser does not take it, so it is lifted out of <c>$apply</c> before the options are bound and applied to
/// the set ahead of the rest of the apply by the set's own search binder — one rule for the list and its totals,
/// searchable references and the references a caller may not read included.
/// </para>
/// <para>
/// Only the leading steps: a <c>search(…)</c> among the <c>filter(…)</c> steps the apply starts with (both select rows,
/// so their order does not change the result). A <c>search(…)</c> after a grouping or an aggregation would search the
/// results of that step, which is not served, and is refused.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true, AllowMultiple = false)]
internal sealed class IyuApplySearchAttribute : Attribute, IResourceFilter, IOrderedFilter
{
    /// <summary>
    /// The <see cref="HttpContext.Items"/> key holding the search text lifted out of <c>$apply</c>. Read by the
    /// query's application (<see cref="IyuEnableQueryAttribute"/>) and by the host's authorization, which holds it to
    /// what it holds a <c>$search</c> to.
    /// </summary>
    internal const string SearchItem = "Iyu.Apply.Search";

    private const string Step = "search(";

    // Before every other resource filter: the authorization reads what the pipeline will apply, which is the rewritten
    // query string.
    public int Order => int.MinValue;

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.HttpContext.Request;
        var applies = request.Query.Where(q => string.Equals(q.Key.TrimStart('$'), "apply", StringComparison.OrdinalIgnoreCase)).ToList();
        // Under both spellings: the authorization refuses that as it stands.
        if (applies.Count != 1) return;

        var (key, value) = (applies[0].Key, applies[0].Value.ToString());
        if (!value.Contains(Step, StringComparison.Ordinal)) return;

        var steps = Steps(value);
        var searches = new List<string>();
        var rest = new List<string>();
        var leading = true;
        foreach (var step in steps)
        {
            var isSearch = step.StartsWith(Step, StringComparison.Ordinal) && step.EndsWith(')');
            if (isSearch && !leading)
            {
                context.Result = Refusal("search() is taken as the first steps of $apply, before any step other than "
                                         + "filter(); after a grouping or an aggregation it would search their results.");
                return;
            }
            if (isSearch) searches.Add(step[Step.Length..^1]);
            else
            {
                if (!step.StartsWith("filter(", StringComparison.Ordinal)) leading = false;
                rest.Add(step);
            }
        }
        if (searches.Count == 0) return;
        if (searches.Any(string.IsNullOrWhiteSpace))
        {
            context.Result = Refusal("search() needs a search expression, as $search does.");
            return;
        }

        context.HttpContext.Items[SearchItem] = searches.Count == 1
            ? searches[0]
            : string.Join(" AND ", searches.Select(s => "(" + s + ")"));

        var query = request.Query
            .Where(q => q.Key != key)
            .Select(q => KeyValuePair.Create(q.Key, q.Value))
            .ToList();
        if (rest.Count > 0) query.Add(KeyValuePair.Create(key, new StringValues(string.Join('/', rest))));
        request.QueryString = QueryString.Create(query);
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }

    /// <summary>
    /// The search the request lifted out of <c>$apply</c>, applied to <paramref name="queryable"/> by the set's search
    /// binder — the rows the same <c>$search</c> would select. Returns <paramref name="queryable"/> unchanged when there
    /// is none.
    /// </summary>
    internal static IQueryable ApplyLifted(IQueryable queryable, ODataQueryOptions options, ODataQuerySettings settings)
    {
        if (options.Request.HttpContext.Items[SearchItem] is not string search) return queryable;

        var context = options.Context;
        var parser = new ODataQueryOptionParser(
            context.Model, context.ElementType, context.NavigationSource,
            new Dictionary<string, string> { ["$search"] = search }, context.RequestContainer);
        return new SearchQueryOption(search, context, parser).ApplyTo(queryable, settings);
    }

    /// <summary>The transformations of <paramref name="apply"/>: split at each <c>/</c> outside brackets and quotes.</summary>
    internal static IReadOnlyList<string> Steps(string apply)
    {
        var steps = new List<string>();
        var current = new StringBuilder();
        var depth = 0;
        char? quote = null;
        for (var i = 0; i < apply.Length; i++)
        {
            var c = apply[i];
            if (quote is { } open)
            {
                current.Append(c);
                // A double-quoted search phrase escapes with a backslash; a single-quoted literal doubles its quote,
                // which closes and reopens here to the same effect.
                if (c == '\\' && open == '"' && i + 1 < apply.Length) current.Append(apply[++i]);
                else if (c == open) quote = null;
                continue;
            }
            switch (c)
            {
                case '"' or '\'':
                    quote = c;
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case '/' when depth == 0:
                    steps.Add(current.ToString().Trim());
                    current.Clear();
                    continue;
            }
            current.Append(c);
        }
        steps.Add(current.ToString().Trim());
        return steps;
    }

    private static ObjectResult Refusal(string message)
        => new(new ODataError { Code = ODataErrorCodes.InvalidQuery, Message = message })
        { StatusCode = StatusCodes.Status400BadRequest };
}
