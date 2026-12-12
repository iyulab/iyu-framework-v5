using System.Buffers.Text;
using System.Text;
using Iyu.Core.Entities;
using Iyu.Data.ChangeFeed;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.OData.Deltas;
using Microsoft.AspNetCore.OData.Edm;
using Microsoft.AspNetCore.OData.Extensions;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace Iyu.Server.OData;

/// <summary>
/// OData change tracking over a set whose write type records its changes (<c>AddIyuChangeFeed</c>): a read asked with
/// <c>Prefer: odata.track-changes</c> ends with a delta link, and the delta link answers the rows added, changed and
/// removed since.
/// </summary>
/// <remarks>
/// <para>
/// The first read pages by key, not by <c>$skip</c>: a row removed from an earlier page between two requests would move
/// a later row onto a page already read, and that row, unchanged, would come in no delta. The token the delta link
/// carries is taken when the first page is read, so whatever changes while the pages are read comes in the first delta —
/// a row may come twice, never not at all.
/// </para>
/// <para>
/// Each next link and delta link carries one opaque <c>$deltatoken</c>. A delta's rows are read through the action's own
/// query — the same read policies, the same narrowing — and projected by <c>$select</c> over the EDM's properties. A key
/// the record names whose row the caller cannot read (removed, or narrowed away) comes as removed. The time every change
/// before was read is sent in the <c>Iyu-Caught-Up-To</c> header.
/// </para>
/// </remarks>
/// <summary>The headers a change-tracking response carries beyond the OData ones.</summary>
public static class IyuChangeTrackingHeaders
{
    /// <summary>
    /// On a delta response: the time every change made before it had been read (ISO 8601). Absent while changes made
    /// before the read may still be committing.
    /// </summary>
    public const string CaughtUpTo = "Iyu-Caught-Up-To";
}

internal static class IyuChangeTracking
{
    private const int DefaultPageSize = 100;

    /// <summary>
    /// Answers a change-tracking request. Returns <see langword="false"/>, having done nothing, for a request that is
    /// neither a tracked read nor a delta.
    /// </summary>
    public static async Task<bool> TryHandleAsync(IyuEnableQueryAttribute attribute, ActionExecutedContext executed)
    {
        var request = executed.HttpContext.Request;
        var token = QueryValue(request, "deltatoken");
        // OData 4.01 drops the "odata." prefix; a 4.0 client sends it.
        var wants = request.Headers["Prefer"].Any(v => v?.Contains("track-changes", StringComparison.OrdinalIgnoreCase) == true);
        if (token is null && !wants) return false;

        if (executed.Exception is not null && !executed.ExceptionHandled) return false;
        // Already answered by a refusal — another query attribute of the action's, or the action itself.
        if (executed.Result is ObjectResult { StatusCode: >= 400 }) return false;
        if (executed.Result is not ObjectResult { Value: IQueryable source } result || source is not IQueryable<IKeyed>)
        {
            if (token is null) return false;
            executed.Result = Refusal(StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidQuery,
                "A $deltatoken reads the changes of an entity set, not of a single entity.");
            return true;
        }

        // A query attribute that composes the query itself may narrow the rows in hooks this path does not run — any of the
        // action's, since an override's attribute sits beside the one its base method declares.
        if (executed.ActionDescriptor.FilterDescriptors.Select(f => f.Filter).OfType<IyuEnableQueryAttribute>()
            .Any(a => a.ComposesItself))
        {
            if (token is null) return false;
            executed.Result = Refusal(StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidQuery,
                "This entity set composes its own query and does not offer change tracking.");
            return true;
        }

        var services = executed.HttpContext.RequestServices;
        var feed = services.GetService<IIyuChangeFeed>();
        var pair = services.GetService<IyuEntityPairRegistry>()?.FindByReadType(source.ElementType);
        var dataset = feed?.FindDataset(pair?.WriteType ?? source.ElementType);
        if (feed is null || dataset is null)
        {
            if (token is null) return false;   // a preference the set cannot honour is not applied
            executed.Result = Refusal(StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidQuery,
                "This entity set does not track its changes.");
            return true;
        }

        // A controller that narrows its rows reads fewer of them than the record names keys of: not offered unless the
        // dataset says every reader may learn every key.
        if (executed.ActionDescriptor is ControllerActionDescriptor action
            && !IsFrameworkGet(action) && !dataset.KeysVisibleToEveryReader)
        {
            if (token is null) return false;
            executed.Result = Refusal(StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidQuery,
                "This entity set's controller overrides Get, so it may narrow the rows, and its change record would name keys " +
                "the read hides. The host tracks the dataset with keysVisibleToEveryReader: true to offer change tracking here.");
            return true;
        }

        var model = attribute.GetModel(source.ElementType, request, executed.ActionDescriptor)
            ?? throw new InvalidOperationException("The query attribute found no EDM model for this request.");
        if (request.ODataFeature().Path?.LastSegment is not Microsoft.OData.UriParser.EntitySetSegment { EntitySet: var entitySet })
        {
            if (token is null) return false;
            executed.Result = Refusal(StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidQuery,
                "A $deltatoken reads the changes of an entity set addressed by its own name.");
            return true;
        }
        var entityType = entitySet.EntityType;
        // $select as the query pipeline parses it — the parse the authorization filter checked — never a second reading.
        IReadOnlyList<IEdmStructuralProperty> selected;
        string? selectText;
        try
        {
            var options = new ODataQueryOptions(new ODataQueryContext(model, source.ElementType, request.ODataFeature().Path), request);
            if (OtherOption(options.RawValues) is { } raw)
            {
                executed.Result = Refusal(StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidQuery,
                    $"Change tracking reads the whole set; only $select can accompany it, not {raw}.");
                return true;
            }
            (selected, selectText) = Selected(entityType, options.SelectExpand?.SelectExpandClause);
        }
        catch (Exception e) when (e is ODataException or InvalidOperationException or NotSupportedException)
        {
            executed.Result = Refusal(StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidQuery,
                "Change tracking selects properties of the set itself only. " + e.Message);
            return true;
        }

        var link = TrackingToken.TryParse(token);
        if (token is not null && link is null)
        {
            executed.Result = Refusal(StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidQuery, "The $deltatoken is not valid.");
            return true;
        }

        // The attribute's page size, else the model's, else a default; never more than the client prefers.
        var context = new ODataQueryContext(model, source.ElementType, request.ODataFeature().Path);
        var size = IyuEnableQueryAttribute.EffectivePageSize(
            (attribute.PageSize > 0 ? attribute.PageSize : (int?)null) ?? IyuEnableQueryAttribute.ModelBoundPageSize(context) ?? DefaultPageSize,
            request)!.Value;
        var handler = (Func<Context, Task>)Delegate.CreateDelegate(typeof(Func<Context, Task>),
            typeof(IyuChangeTracking).GetMethod(nameof(AnswerAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .MakeGenericMethod(source.ElementType));
        try
        {
            await handler(new Context(executed, result, source, feed, dataset.Name, link, size, model, entitySet, entityType, selected, selectText));
        }
        catch (ChangeFeedTokenExpiredException)
        {
            executed.Result = Refusal(StatusCodes.Status410Gone, ODataErrorCodes.InvalidQuery,
                "The $deltatoken stands before changes that are no longer kept; read the set again with Prefer: odata.track-changes.");
        }
        catch (ArgumentException)
        {
            executed.Result = Refusal(StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidQuery, "The $deltatoken is not valid.");
        }
        return true;
    }

    private sealed record Context(
        ActionExecutedContext Executed, ObjectResult Result, IQueryable Source, IIyuChangeFeed Feed, string Dataset,
        TrackingToken? Link, int Size, IEdmModel Model, IEdmEntitySet EntitySet, IEdmEntityType EntityType, IReadOnlyList<IEdmStructuralProperty> Selected,
        string? SelectText);

    private static async Task AnswerAsync<TRead>(Context c) where TRead : class, IKeyed
    {
        var http = c.Executed.HttpContext;
        var aborted = http.RequestAborted;
        var query = (IQueryable<TRead>)c.Source;
        var feature = http.Request.ODataFeature();

        if (c.Link is not { Delta: true } link)
        {
            // The first read, or one of its later pages: by key, after the last one read.
            var feedToken = c.Link?.FeedToken ?? await c.Feed.StartFromNowAsync(c.Dataset, aborted);
            var page = query.OrderBy(e => e.Id).AsQueryable();
            if (c.Link?.After is { } after) page = page.Where(e => e.Id.CompareTo(after) > 0);
            var rows = await page.Take(c.Size + 1).ToListAsync(aborted);
            var more = rows.Count > c.Size;
            if (more) rows.RemoveAt(rows.Count - 1);

            var next = Link(http.Request, c.SelectText, more ? new TrackingToken(false, rows[^1].Id, feedToken) : new TrackingToken(true, null, feedToken));
            if (more) feature.NextLink = next; else feature.DeltaLink = next;
            http.Response.Headers["Preference-Applied"] =
                http.Request.Headers["Prefer"].Any(v => v?.Contains("odata.track-changes", StringComparison.OrdinalIgnoreCase) == true)
                    ? "odata.track-changes"
                    : "track-changes";
            // $select is the only option left (the rest were refused): the stock projection, so the rows read as any read
            // does — with the key always selected, which a reader applies every delta by. A delta's rows carry only the
            // properties set on them, and its serializer is handed no clause.
            IQueryable value = rows.AsQueryable();
            if (c.SelectText is { } text)
            {
                var select = new SelectExpandQueryOption(text, null, new ODataQueryContext(c.Model, typeof(TRead), feature.Path),
                    new Microsoft.OData.UriParser.ODataQueryOptionParser(c.Model, c.EntityType, c.EntitySet,
                        new Dictionary<string, string> { ["$select"] = text }));
                feature.SelectExpandClause = select.SelectExpandClause;
                value = select.ApplyTo(value, new ODataQuerySettings());
            }
            c.Result.Value = value;
            c.Result.DeclaredType = null;
            return;
        }

        var changes = await c.Feed.ReadAsync(c.Dataset, link.FeedToken, c.Size, aborted);
        // The last kind of a key is its kind now; it keeps the place of its last change.
        var last = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var change in changes.Changes) { last.Remove(change.Key); last[change.Key] = change.Removed; }

        var wanted = last.Where(k => !k.Value && Guid.TryParse(k.Key, out _)).Select(k => Guid.Parse(k.Key)).ToList();
        var found = wanted.Count == 0
            ? new Dictionary<Guid, TRead>()
            : (await query.Where(e => wanted.Contains(e.Id)).ToListAsync(aborted)).ToDictionary(e => e.Id);

        var set = new DeltaSet<TRead>();
        foreach (var (key, removed) in last)
        {
            if (!removed && Guid.TryParse(key, out var id) && found.TryGetValue(id, out var row))
            {
                var delta = new Delta<TRead>();
                foreach (var (name, value) in Values(row, c)) delta.TrySetPropertyValue(name, value);
                set.Add(delta);
                continue;
            }

            var gone = new DeltaDeletedResource<TRead>
            {
                Reason = removed ? DeltaDeletedEntryReason.Deleted : DeltaDeletedEntryReason.Changed,
            };
            gone.TrySetPropertyValue(nameof(IKeyed.Id), Guid.TryParse(key, out var removedId) ? removedId : Guid.Empty);
            set.Add(gone);
        }

        var nextLink = Link(http.Request, c.SelectText, new TrackingToken(true, null, changes.Token));
        if (changes.More) feature.NextLink = nextLink; else feature.DeltaLink = nextLink;
        if (changes.CaughtUpTo is { } caughtUp) http.Response.Headers[IyuChangeTrackingHeaders.CaughtUpTo] = caughtUp.ToString("O");
        c.Result.Value = set;
        c.Result.DeclaredType = null;
    }

    private static IEnumerable<(string Name, object? Value)> Values<TRead>(TRead row, Context c) where TRead : class, IKeyed
    {
        foreach (var property in c.Selected)
            yield return (c.Model.GetClrPropertyName(property) ?? property.Name, ClrValue(row, c.Model, property));
    }

    private static object? ClrValue(object row, IEdmModel model, IEdmStructuralProperty property) =>
        row.GetType().GetProperty(model.GetClrPropertyName(property) ?? property.Name)?.GetValue(row);

    // The first option of the request beside $select and $deltatoken that the pipeline would apply.
    private static string? OtherOption(ODataRawQueryOptions raw) =>
        raw.Filter is not null ? "$filter" : raw.Apply is not null ? "$apply" : raw.OrderBy is not null ? "$orderby"
        : raw.Top is not null ? "$top" : raw.Skip is not null ? "$skip" : raw.Expand is not null ? "$expand"
        : raw.Search is not null ? "$search" : raw.Compute is not null ? "$compute" : raw.Count is not null ? "$count"
        : raw.SkipToken is not null ? "$skiptoken" : null;

    /// <summary>
    /// The structural properties <paramref name="clause"/> selects, with the key always among them, and the
    /// <c>$select</c> text that names them — <see langword="null"/> when every property is selected.
    /// </summary>
    private static (IReadOnlyList<IEdmStructuralProperty> Properties, string? Text) Selected(IEdmEntityType type, SelectExpandClause? clause)
    {
        var all = type.StructuralProperties().ToList();
        if (clause is null || clause.AllSelected) return (all, null);

        var chosen = new List<IEdmStructuralProperty>();
        foreach (var item in clause.SelectedItems)
        {
            switch (item)
            {
                case WildcardSelectItem:
                    return (all, null);
                case PathSelectItem { SelectedPath: { Count: 1, FirstSegment: PropertySegment { Property: IEdmStructuralProperty property } },
                        FilterOption: null, OrderByOption: null, TopOption: null, SkipOption: null,
                        CountOption: null, SearchOption: null, ComputeOption: null } path
                    when path.SelectAndExpand is null || path.SelectAndExpand is { AllSelected: true } nested && !nested.SelectedItems.Any():
                    if (!chosen.Contains(property)) chosen.Add(property);
                    break;
                default:
                    throw new NotSupportedException($"'{item.GetType().Name}' is not a property of the set.");
            }
        }
        foreach (var key in type.Key())
            if (!chosen.Contains(key)) chosen.Insert(0, key);
        return (chosen, string.Join(',', chosen.Select(p => p.Name)));
    }

    private static bool IsFrameworkGet(ControllerActionDescriptor action)
    {
        var declaring = action.MethodInfo.DeclaringType;
        return declaring is { IsGenericType: true } && declaring.GetGenericTypeDefinition() == typeof(IyuODataQueryController<>);
    }

    // The query option with or without its '$', as the OData pipeline reads it.
    private static string? QueryValue(HttpRequest request, string name)
    {
        foreach (var (key, value) in request.Query)
            if (key.Equals("$" + name, StringComparison.OrdinalIgnoreCase) || key.Equals(name, StringComparison.OrdinalIgnoreCase))
                return value.ToString();
        return null;
    }

    private static Uri Link(HttpRequest request, string? select, TrackingToken token)
    {
        var query = new QueryBuilder();
        if (select is not null) query.Add("$select", select);
        query.Add("$deltatoken", token.ToString());
        return new Uri(UriHelper.BuildAbsolute(request.Scheme, request.Host, request.PathBase, request.Path, query.ToQueryString()));
    }

    private static ObjectResult Refusal(int status, string code, string message)
        => new(new ODataError { Code = code, Message = message }) { StatusCode = status };

    /// <summary>
    /// What a next link or delta link carries: a page of the first read (the last key read and the change token taken
    /// when it began), or a delta (the change token).
    /// </summary>
    private sealed record TrackingToken(bool Delta, Guid? After, string FeedToken)
    {
        public override string ToString() =>
            Base64Url.EncodeToString(Encoding.UTF8.GetBytes((Delta ? "D|" : "I|") + (After?.ToString("N") ?? "") + "|" + FeedToken));

        public static TrackingToken? TryParse(string? text)
        {
            if (text is null) return null;
            try
            {
                var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(text)).Split('|');
                if (parts.Length != 3 || parts[2].Length == 0) return null;
                Guid? after = parts[1].Length == 0 ? null : Guid.ParseExact(parts[1], "N");
                return parts[0] switch
                {
                    "D" when after is null => new TrackingToken(true, null, parts[2]),
                    "I" => new TrackingToken(false, after, parts[2]),
                    _ => null,
                };
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
