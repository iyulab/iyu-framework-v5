using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.OData.Abstracts;
using Microsoft.AspNetCore.OData.Extensions;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Query.Container;
using Microsoft.AspNetCore.OData.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;
using Microsoft.OData.ModelBuilder.Config;

namespace Iyu.Server.OData;

/// <summary>
/// <see cref="EnableQueryAttribute"/>, with the two refusals it makes itself answered in the same
/// shape as every other refusal of <see cref="IyuODataController{TRead, TWrite}"/>: an OData error
/// whose <c>error.code</c> is one of <see cref="ODataErrorCodes"/>.
/// </summary>
/// <remarks>
/// <para>
/// The stock attribute answers a query option it cannot apply — an unknown property, a malformed
/// literal, a limit exceeded — with a <c>400</c> whose error has an empty code, and a key that names
/// no row with a <c>404</c> that has no body. It builds both in private members, so they are
/// relabelled here after it has run: <see cref="ODataErrorCodes.InvalidQuery"/> and
/// <see cref="ODataErrorCodes.KeyNotFound"/>. The message and, where detailed errors are enabled, the
/// <c>innererror</c> are the attribute's own.
/// </para>
/// <para>
/// Over an EF Core query, every statement the request needs — the page of a list, an unpaged list, the
/// <c>$count</c> total, <c>/$count</c> and a single entity — runs asynchronously and carries the request's abort
/// token, so a request the client has left stops its statement. The stock attribute runs them synchronously, inside
/// the filter or while the response is written, where the token never reaches the database. The query is composed
/// by the same <see cref="ODataQueryOptions"/> in the same order; only where it is executed differs. Any other
/// response value (an in-memory sequence, a materialized entity), and a subclass that overrides <c>ApplyQuery</c> or
/// <c>OnActionExecuted</c>, go through the stock attribute unchanged.
/// </para>
/// <para>
/// Every option the stock attribute takes applies unchanged. A controller that overrides
/// <c>Get</c> keeps these answers by putting this attribute on the override.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true, AllowMultiple = false)]
public class IyuEnableQueryAttribute : EnableQueryAttribute
{
    /// <summary>
    /// The stock options, and <c>$deltatoken</c>: a delta link's token, which change tracking answers — or refuses, on a
    /// set that does not track its changes — before any other path sees the request.
    /// </summary>
    public IyuEnableQueryAttribute() => AllowedQueryOptions |= AllowedQueryOptions.DeltaToken;

    /// <inheritdoc />
    public override void OnActionExecuting(ActionExecutingContext actionExecutingContext)
    {
        base.OnActionExecuting(actionExecutingContext);
        actionExecutingContext.Result = Relabel(actionExecutingContext.Result);
    }

    /// <inheritdoc />
    public override void OnActionExecuted(ActionExecutedContext actionExecutedContext)
    {
        base.OnActionExecuted(actionExecutedContext);
        actionExecutedContext.Result = Relabel(actionExecutedContext.Result);
    }

    /// <inheritdoc />
    /// <remarks>
    /// A <c>search(…)</c> lifted out of <c>$apply</c> (<see cref="IyuApplySearchAttribute"/>) narrows the rows first, by
    /// the set's search binder; every option then applies as the stock attribute applies it.
    /// </remarks>
    public override IQueryable ApplyQuery(IQueryable queryable, ODataQueryOptions queryOptions)
    {
        ArgumentNullException.ThrowIfNull(queryOptions);
        var settings = new ODataQuerySettings { HandleNullPropagation = HandleNullPropagation };
        return base.ApplyQuery(IyuApplySearchAttribute.ApplyLifted(queryable, queryOptions, settings), queryOptions);
    }

    /// <inheritdoc />
    /// <remarks>An <c>$expand</c> beside an <c>$apply</c> that groups or aggregates is refused; the stock attribute leaves it out without a word.</remarks>
    public override void ValidateQuery(HttpRequest request, ODataQueryOptions queryOptions)
    {
        ArgumentNullException.ThrowIfNull(queryOptions);
        base.ValidateQuery(request, queryOptions);
        if (!string.IsNullOrWhiteSpace(queryOptions.SelectExpand?.RawExpand) && IyuApplyAdvice.ShapesOutput(queryOptions.Apply?.ApplyClause))
            throw new ODataException(IyuApplyAdvice.ExpandOfGroups);
    }

    /// <inheritdoc />
    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        if (Superseded(context.ActionDescriptor))
        {
            await next();
            return;
        }

        OnActionExecuting(context);
        if (context.Result is not null) return;

        var executed = await next();
        // Ahead of every other path: a $deltatoken that fell through would answer the whole set as if it were the changes.
        if (await IyuChangeTracking.TryHandleAsync(this, executed)) return;
        if (!await TryExecuteAsync(executed)) OnActionExecuted(executed);
    }

    // TODO(upstream): drop this path once Microsoft.AspNetCore.OData pages, counts and reads a single result
    // asynchronously; in 9.5.0 it does all three synchronously inside OnActionExecuted.
    /// <summary>
    /// Composes and runs the query of an EF Core response asynchronously. Returns <see langword="false"/>, having
    /// done nothing, for a response the stock attribute should handle — not a success, not an EF Core query, or an
    /// action declared to return <see cref="IAsyncEnumerable{T}"/>.
    /// </summary>
    private async Task<bool> TryExecuteAsync(ActionExecutedContext executed)
    {
        if (ComposesItself) return false;
        // A page size set on the attribute bounds each expanded collection as well, and the stock composition reads it for
        // that only from the settings' PageSize, which also cuts the top level in memory: the query would stop being one
        // Entity Framework can run asynchronously. Such an attribute keeps the stock path.
        if (PageSize > 0) return false;
        if (executed.Exception is not null && !executed.ExceptionHandled) return false;
        if (!IsSuccess(executed.HttpContext.Response.StatusCode)) return false;
        if (executed.Result is not ObjectResult objectResult) return false;
        if (objectResult.StatusCode is { } status && !IsSuccess(status)) return false;
        if (executed.ActionDescriptor is not ControllerActionDescriptor action) return false;
        if (DeclaresAsyncEnumerable(action.MethodInfo.ReturnType)) return false;

        var single = objectResult.Value as SingleResult;
        var source = single is not null ? single.Queryable : objectResult.Value as IQueryable;
        if (source?.Provider is not IAsyncQueryProvider) return false;

        var request = executed.HttpContext.Request;
        var aborted = executed.HttpContext.RequestAborted;

        ODataQueryOptions options;
        ODataQuerySettings settings;
        IQueryable filtered;
        try
        {
            var model = GetModel(source.ElementType, request, action)
                ?? throw new InvalidOperationException("The query attribute found no EDM model for this request.");
            options = CreateAndValidateQueryOptions(request, new ODataQueryContext(model, source.ElementType, request.ODataFeature().Path));
            // A skip token is built from the last row the serializer writes; that path stays the stock attribute's.
            if (options.Context.DefaultQueryConfigurations?.EnableSkipToken == true)
            {
                OnActionExecuted(executed);
                return true;
            }
            settings = Settings(request);

            if (single is not null)
            {
                RefuseCollectionOptions(options);
                var composed = options.ApplyTo(IyuApplySearchAttribute.ApplyLifted(source, options, settings), settings);
                if (Untranslatable(composed) is { } single501) { executed.Result = single501; return true; }
                var entity = await SingleOrDefaultAsync(composed, action, aborted);
                if (entity is null) executed.Result = KeyNotFound();
                else objectResult.Value = entity;
                return true;
            }

            // The rows the request selects, before any order or page: what $count counts.
            filtered = options.ApplyTo(
                IyuApplySearchAttribute.ApplyLifted(source, options, settings), settings, AfterCounting);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or NotImplementedException or NotSupportedException or InvalidOperationException)
        {
            executed.Result = Relabel(new BadRequestObjectResult(CreateErrorResponse("The query specified in the URI is not valid. " + e.Message, e)));
            return true;
        }

        var feature = request.ODataFeature();
        if ((request.IsCountRequest() || options.Count is { Value: true }) && Untranslatable(filtered) is { } count501)
        {
            executed.Result = count501;
            return true;
        }
        if (request.IsCountRequest())
        {
            objectResult.Value = await CountAsync(filtered, aborted);
            return true;
        }

        if (options.Count is { Value: true })
            feature.TotalCount = await CountAsync(filtered, aborted);

        var configuredPage = ModelBoundPageSize(options.Context);
        IQueryable query;
        try
        {
            query = ApplyOrder(filtered, options, settings, configuredPage.HasValue);
            query = options.ApplyTo(query, settings, BeforeCounting | AllowedQueryOptions.OrderBy);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or NotImplementedException or NotSupportedException or InvalidOperationException)
        {
            executed.Result = Relabel(new BadRequestObjectResult(CreateErrorResponse("The query specified in the URI is not valid. " + e.Message, e)));
            return true;
        }

        var pageSize = EffectivePageSize(configuredPage, request);
        if (pageSize is { } size)
        {
            var limited = LimitToPage(query, size, settings.EnableConstantParameterization);
            if (Untranslatable(limited) is { } page501) { executed.Result = page501; return true; }
            var page = await PageAsync(limited, size, aborted);
            // The link the stock serializer writes for a cut page when skip tokens are off: this URL with $skip moved on.
            if (((ITruncatedCollection)page).IsTruncated && request.GetEncodedUrl() is not null && feature.NextLink is null)
                feature.NextLink = request.GetNextPageLink(size, null, null);
            objectResult.Value = ((IEnumerable)page).AsQueryable();
        }
        else
        {
            if (Untranslatable(query) is { } read501) { executed.Result = read501; return true; }
            // No page bounds the result: the serializer streams it, and does so asynchronously, with the abort
            // token, only when the declared type is IAsyncEnumerable<T>.
            objectResult.Value = query;
            objectResult.DeclaredType = typeof(IAsyncEnumerable<>).MakeGenericType(query.ElementType);
        }
        return true;
    }

    /// <summary>
    /// Whether this is the framework's own <c>[IyuEnableQuery]</c> on <c>Get</c>, carried to an override that declares a
    /// query attribute of another type — which then stands alone. Attribute inheritance drops an inherited attribute only
    /// for one of the same type, and with both running every option was applied twice: <c>$skip=1</c> skipped two rows.
    /// </summary>
    /// <remarks>
    /// Nothing else steps aside: an attribute the application declared — on the controller, on a base method of its own,
    /// or of a type of its own — may validate more strictly or narrow the rows, and keeps running.
    /// </remarks>
    private bool Superseded(Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor action)
    {
        if (GetType() != typeof(IyuEnableQueryAttribute)) return false;
        if (action is not ControllerActionDescriptor controllerAction) return false;
        if (action.FilterDescriptors.FirstOrDefault(f => ReferenceEquals(f.Filter, this)) is not { } descriptor || descriptor.Scope != FilterScope.Action)
            return false;
        return _carriedFromFramework.GetOrAdd(controllerAction.MethodInfo, CarriedFromFramework);
    }

    // The override declares a query attribute of another type, and every method between it and the framework's Get
    // declares none — so the plain attribute it carries is the framework's.
    private static bool CarriedFromFramework(MethodInfo method)
    {
        var own = method.GetCustomAttributes<IyuEnableQueryAttribute>(inherit: false).ToArray();
        if (own.Length == 0 || own.Any(a => a.GetType() == typeof(IyuEnableQueryAttribute))) return false;

        var parameters = method.GetParameters().Select(p => p.ParameterType).ToArray();
        for (var type = method.DeclaringType?.BaseType; type is not null; type = type.BaseType)
        {
            var declared = type.GetMethod(method.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                parameters);
            if (declared is null) continue;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IyuODataQueryController<>)) return true;
            if (declared.GetCustomAttributes<IyuEnableQueryAttribute>(inherit: false).Any()) return false;
        }
        return false;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<MethodInfo, bool> _carriedFromFramework = new();

    /// <summary>
    /// Whether a subclass composes or post-processes the query itself — by overriding <c>ApplyQuery</c> or
    /// <c>OnActionExecuted</c>. Those hooks run only on the stock path, so such a subclass keeps it: a hook that narrows
    /// the rows must not be skipped without a word.
    /// </summary>
    internal bool ComposesItself => _composesItself.GetOrAdd(GetType(), static type =>
        type != typeof(IyuEnableQueryAttribute)
        && (DeclaredBelow(type, nameof(ApplyQuery), typeof(IQueryable), typeof(ODataQueryOptions))
            || DeclaredBelow(type, nameof(ApplyQuery), typeof(object), typeof(ODataQueryOptions))
            || DeclaredBelow(type, nameof(OnActionExecuted), typeof(ActionExecutedContext))));

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> _composesItself = new();

    private static bool DeclaredBelow(Type type, string name, params Type[] parameters)
        => type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, parameters)?.DeclaringType is { } declaring
           && declaring != typeof(IyuEnableQueryAttribute)
           && typeof(IyuEnableQueryAttribute).IsAssignableFrom(declaring);

    /// <summary>The options applied before the rows are counted — $apply, $filter, $search.</summary>
    private const AllowedQueryOptions BeforeCounting = AllowedQueryOptions.Apply | AllowedQueryOptions.Filter
        | AllowedQueryOptions.Search | AllowedQueryOptions.Count;

    /// <summary>The options applied after the rows are counted.</summary>
    private const AllowedQueryOptions AfterCounting = AllowedQueryOptions.OrderBy | AllowedQueryOptions.SkipToken
        | AllowedQueryOptions.Select | AllowedQueryOptions.Expand | AllowedQueryOptions.Skip | AllowedQueryOptions.Top;

    /// <summary>
    /// The query settings this attribute composes with — the stock attribute's, less the page size, which is applied
    /// here asynchronously rather than by <see cref="ODataQueryOptions.ApplyTo(IQueryable, ODataQuerySettings)"/>,
    /// where it runs the page synchronously.
    /// </summary>
    private ODataQuerySettings Settings(HttpRequest request) => new()
    {
        EnsureStableOrdering = EnsureStableOrdering,
        HandleNullPropagation = HandleNullPropagation,
        EnableConstantParameterization = EnableConstantParameterization,
        EnableCorrelatedSubqueryBuffering = EnableCorrelatedSubqueryBuffering,
        HandleReferenceNavigationPropertyExpandFilter = HandleReferenceNavigationPropertyExpandFilter,
        MaxFunctionCallDepth = MaxFunctionCallDepth,
        TimeZone = request.GetTimeZoneInfo(),
    };

    /// <summary>
    /// The order <see cref="ODataQueryOptions.ApplyTo(IQueryable, ODataQuerySettings)"/> gives the rows: the
    /// request's <c>$orderby</c>, made stable by the key when the result is cut — by <c>$skip</c>, <c>$top</c> or a
    /// page size.
    /// </summary>
    private static IQueryable ApplyOrder(IQueryable query, ODataQueryOptions options, ODataQuerySettings settings, bool paged)
    {
        var orderBy = settings.EnsureStableOrdering && (options.Skip is not null || options.Top is not null || paged)
            ? options.GenerateStableOrder()
            : options.OrderBy;
        if (orderBy is null) return query;
        if (options.Compute is not null) orderBy.Compute = options.Compute;
        return orderBy.ApplyTo(query, settings);
    }

    /// <summary>The page size the set's model declares, as the stock attribute reads it.</summary>
    internal static int? ModelBoundPageSize(ODataQueryContext context)
    {
        var model = context.Model;
        var typeSettings = context.ElementType is IEdmStructuredType type ? model.GetAnnotationValue<ModelBoundQuerySettings>(type) : null;
        var target = context.Path?.LastOrDefault(segment => segment is not CountSegment);
        IEdmProperty? property = target switch
        {
            NavigationPropertySegment navigation => navigation.NavigationProperty,
            PropertySegment structural => structural.Property,
            _ => null,
        };
        var propertySettings = property is null ? null : model.GetAnnotationValue<ModelBoundQuerySettings>(property);
        return propertySettings?.PageSize ?? typeSettings?.PageSize;
    }

    /// <summary>
    /// The page this response is cut to: the configured size, lowered (never raised) by a
    /// <c>Prefer: odata.maxpagesize</c> the client sent. <see langword="null"/> when nothing bounds it.
    /// </summary>
    internal static int? EffectivePageSize(int? configured, HttpRequest request)
    {
        var size = configured ?? -1;
        if (PreferredMaxPageSize(request) is { } preferred) size = Math.Min(size, preferred);
        return size > 0 ? size : null;
    }

    private static int? PreferredMaxPageSize(HttpRequest request)
    {
        if (!request.Headers.TryGetValue("Prefer", out var values)) return null;
        return PreferenceValue(values, "maxpagesize") ?? PreferenceValue(values, "odata.maxpagesize");
    }

    // The stock attribute's reading of the preference, kept exactly: the first header value naming it, the digits
    // after its '='.
    private static int? PreferenceValue(IEnumerable<string?> values, string name)
    {
        var value = values.FirstOrDefault(v => v?.Contains(name, StringComparison.OrdinalIgnoreCase) == true);
        if (string.IsNullOrEmpty(value)) return null;
        var at = value.IndexOf(name, StringComparison.OrdinalIgnoreCase) + name.Length;
        if (at >= value.Length || value[at++] != '=') return null;
        var end = at;
        while (end < value.Length && char.IsDigit(value[end])) end++;
        return int.TryParse(value.AsSpan(at, end - at), out var size) && size > 0 ? size : null;
    }

    /// <summary>A single entity takes <c>$select</c> and <c>$expand</c> only, as the stock attribute requires.</summary>
    private static void RefuseCollectionOptions(ODataQueryOptions options)
    {
        if (options.Filter is not null || options.Count is not null || options.OrderBy is not null
            || options.Skip is not null || options.Top is not null)
            throw new ODataException("The query options $filter, $count, $orderby, $skip and $top apply to a collection, not to a single entity.");
    }

    private static bool IsSuccess(int status) => status is >= 200 and < 300;

    private static bool DeclaresAsyncEnumerable(Type returnType)
    {
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>)) returnType = returnType.GetGenericArguments()[0];
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ActionResult<>)) returnType = returnType.GetGenericArguments()[0];
        return returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>);
    }

    /// <summary>
    /// The refusal of a query the database provider cannot translate — comparing or ordering a type the database cannot
    /// compare, a function it has no equivalent of — or null when it translates. Translating fails before anything is sent,
    /// so it is tried on the very query about to run (a cache hit for the run that follows, not a second compilation): the
    /// request is well formed and this service cannot carry it out, which OData answers with <c>501</c> rather than the
    /// <c>500</c> of a failure worth retrying. The provider's own sentence quotes the expression tree, so it goes only where
    /// the 400s put the exception — <c>innererror</c>, when the host turned detailed errors on.
    /// </summary>
    private ObjectResult? Untranslatable(IQueryable query)
    {
        try
        {
            _ = query.ToQueryString();
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException)
        {
            var error = CreateErrorResponse(
                "The database behind this entity set cannot run what the query options in the URI ask for: a comparison, an "
                + "order or a function it has no translation of. Retrying does not help; a different query does.", e).CreateODataError();
            error.Code = ODataErrorCodes.UnsupportedQuery;
            return new ObjectResult(error) { StatusCode = StatusCodes.Status501NotImplemented };
        }
    }

    private static Task<long> CountAsync(IQueryable query, CancellationToken cancellationToken)
        => (Task<long>)Generic(nameof(CountCoreAsync), query.ElementType).Invoke(null, [query, cancellationToken])!;

    private static Task<long> CountCoreAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
        => query.LongCountAsync(cancellationToken);

    // One row past the page says whether there is a next page; TruncatedCollection drops it and records the cut.
    private static IQueryable LimitToPage(IQueryable query, int pageSize, bool parameterize)
    {
        var take = pageSize + 1;
        Expression count = parameterize
            ? Expression.Property(Expression.Constant(new Boxed(take)), nameof(Boxed.Value))
            : Expression.Constant(take);
        return query.Provider.CreateQuery(Expression.Call(TakeMethod.MakeGenericMethod(query.ElementType), query.Expression, count));
    }

    private static Task<object> PageAsync(IQueryable limited, int pageSize, CancellationToken cancellationToken)
        => (Task<object>)Generic(nameof(PageCoreAsync), limited.ElementType).Invoke(null, [limited, pageSize, cancellationToken])!;

    private static async Task<object> PageCoreAsync<T>(IQueryable<T> limited, int pageSize, CancellationToken cancellationToken)
        => new TruncatedCollection<T>(await limited.ToListAsync(cancellationToken), pageSize);

    private static Task<object?> SingleOrDefaultAsync(IQueryable query, ControllerActionDescriptor action, CancellationToken cancellationToken)
        => (Task<object?>)Generic(nameof(SingleOrDefaultCoreAsync), query.ElementType).Invoke(null, [query, action, cancellationToken])!;

    // Read as the stock attribute reads it — the statement as composed, stopping at a second row — so no row limit
    // without an order is added to it.
    private static async Task<object?> SingleOrDefaultCoreAsync<T>(IQueryable<T> query, ControllerActionDescriptor action, CancellationToken cancellationToken)
    {
        await using var rows = query.AsAsyncEnumerable().GetAsyncEnumerator(cancellationToken);
        if (!await rows.MoveNextAsync()) return null;
        var first = rows.Current;
        if (await rows.MoveNextAsync())
            throw new InvalidOperationException($"The action '{action.ActionName}' on controller '{action.ControllerName}' returned a SingleResult containing more than one element.");
        return first;
    }

    private static readonly MethodInfo TakeMethod = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.Take) && m.GetParameters()[1].ParameterType == typeof(int));

    private static MethodInfo Generic(string name, Type elementType)
        => typeof(IyuEnableQueryAttribute).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(elementType);

    // A captured value, so EF Core sends the page size as a parameter — one plan for every page size.
    private sealed class Boxed(int value) { public int Value { get; } = value; }

    private static IActionResult? Relabel(IActionResult? result) => result switch
    {
        BadRequestObjectResult { Value: SerializableError serializable } => QueryRefusal(serializable.CreateODataError()),
        BadRequestObjectResult { Value: ODataError { Code: null or "" } error } => QueryRefusal(error),
        StatusCodeResult { StatusCode: StatusCodes.Status404NotFound } => KeyNotFound(),
        _ => result,
    };

    private static ObjectResult QueryRefusal(ODataError error)
    {
        error.Code = ODataErrorCodes.InvalidQuery;
        error.Message += IyuApplyAdvice.For(error.Message);
        return new ObjectResult(error) { StatusCode = StatusCodes.Status400BadRequest };
    }

    /// <summary>The <c>404</c> every verb of the generic controller answers when the key names no row.</summary>
    internal static ObjectResult KeyNotFound()
        => new(new ODataError
        {
            Code = ODataErrorCodes.KeyNotFound,
            Message = "No entity in this set has the given key.",
        })
        { StatusCode = StatusCodes.Status404NotFound };
}
