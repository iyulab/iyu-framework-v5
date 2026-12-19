using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Iyu.Shared;
using Lowline;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.Lowline;

/// <summary>Puts the forms behind two routes.</summary>
public static class IyuLowlineEndpoints
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Maps <c>POST {prefix}/{form}/propose</c> and <c>POST {prefix}/{form}/settle</c> — the same two routes, and the same
    /// request and response bodies, as the engine's own web host, so its form element talks to either.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>propose</c> takes <c>{ "id", "values" }</c> — the values the screen holds so far — and answers what to show for
    /// each open decided field. The memory space and the choices the caller may pick come from the form's
    /// <see cref="ILowlineFormHook"/>. <c>settle</c> takes <c>{ "id", "draft" }</c> and answers <c>{ "id", "settledAt" }</c>
    /// once the record is stored and learned; it reads the saved record through the hook and takes <b>no values from the
    /// request</b> — see <see cref="IyuLowlineSettleService"/>.
    /// </para>
    /// <para>
    /// The routes require a signed-in caller (or <see cref="IyuLowlineOptions.Policy"/>); there is no anonymous mode, and a
    /// form can require a policy of its own on top (<see cref="IyuLowlineOptions.FormPolicies"/>). A
    /// request must be JSON, within <see cref="IyuLowlineOptions.MaxRequestBytes"/>, and same-origin: a browser's
    /// <c>Sec-Fetch-Site</c> other than <c>same-origin</c> is refused with 403 — or, from a client that does not send it, an
    /// <c>Origin</c> or <c>Referer</c> that is not this host — so a page on another site cannot act with the caller's cookie. A form that is not defined, a record the hook does not
    /// return for the caller and a form with no hook are all 404. A refused settle is 400 without the engine's words, which
    /// can quote a stored value.
    /// </para>
    /// <para>
    /// An application that answers refusals in a shape of its own registers one <see cref="ILowlineRouteRefusals"/>; the
    /// routes hand it each refusal they make and answer as above where it gives none.
    /// </para>
    /// </remarks>
    public static RouteGroupBuilder MapIyuLowline(this IEndpointRouteBuilder endpoints, string prefix = "/lowline")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var settings = endpoints.ServiceProvider.GetRequiredService<IOptions<IyuLowlineOptions>>().Value;

        var group = endpoints.MapGroup(prefix);
        if (settings.Policy is { } policy) group.RequireAuthorization(policy);
        else group.RequireAuthorization();
        group.AddEndpointFilter(SameOriginJson);
        group.AddEndpointFilter(FormPolicy);
        group.MapPost("{form}/propose", ProposeAsync).WithMetadata(new LowlineRoute(ProposeRoute));
        group.MapPost("{form}/settle", SettleAsync).WithMetadata(new LowlineRoute(SettleRoute));
        return group;
    }

    private const string ProposeRoute = "propose";
    private const string SettleRoute = "settle";

    /// <summary>Which of the two routes an endpoint is, for the refusals its filters make.</summary>
    private sealed record LowlineRoute(string Name);

    private static async ValueTask<object?> SameOriginJson(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var request = invocation.HttpContext.Request;

        // Browsers say where a request came from; anything but this origin is another site acting with the caller's cookie.
        // The browser's own word decides when it gives one: it compares the page with the address it sent the request to,
        // which a proxy in front of the host may rewrite before the host sees it. Only a client that does not send it — an
        // older browser — has its Origin compared with the address this host was reached at.
        if (RequestOrigin.IsFromAnotherSite(request))
            return RouteRefusal.FromAnotherSite();

        // A form post (a request another site can send without asking) is not JSON.
        if (!request.HasJsonContentType())
        {
            return Refuse(invocation.HttpContext, LowlineRefusalKind.NotJson, StatusCodes.Status415UnsupportedMediaType);
        }

        return await next(invocation);
    }

    /// <summary>
    /// The form's own policy — before the body is read or the hook asked — judged for the caller the route group already
    /// admitted, with the form's name as the resource; a refusal is the host's to answer, as for any other policy.
    /// </summary>
    /// <remarks>
    /// It narrows the group's requirement and never re-authenticates: only the policy's requirements are judged, against the
    /// principal the group admitted. The authentication schemes a policy names say which handlers to ask when it guards an
    /// endpoint; here nobody is asked again, so they take no part — a caller the group admitted by another scheme is judged
    /// by the same requirements, and a requirement that must know which scheme answered says so itself.
    /// </remarks>
    private static async ValueTask<object?> FormPolicy(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        var settings = http.RequestServices.GetRequiredService<IOptions<IyuLowlineOptions>>().Value;
        if (http.GetRouteValue("form") is not string form || !settings.FormPolicies.TryGetValue(form, out var name))
            return await next(invocation);

        // The host refuses to start without it (IyuLowlinePolicyCheck); a policy provider that drops one later is still a fault.
        var policy = await http.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync(name)
            ?? throw new InvalidOperationException(
                $"The authorization policy '{name}' that {nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.FormPolicies)} "
                + $"names for the form '{form}' was not found.");

        var result = await http.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(http.User, form, policy);
        if (result.Succeeded)
            return await next(invocation);

        // As the policy evaluator decides it: a caller who is not signed in is challenged, one who is is forbidden.
        var authorized = http.User.Identity?.IsAuthenticated == true
            ? PolicyAuthorizationResult.Forbid(result.Failure)
            : PolicyAuthorizationResult.Challenge();
        await http.RequestServices.GetRequiredService<IAuthorizationMiddlewareResultHandler>()
            .HandleAsync(static _ => Task.CompletedTask, http, policy, authorized);
        return Results.Empty;
    }

    /// <summary>The application's answer to a refusal (<see cref="ILowlineRouteRefusals"/>), or the route's own.</summary>
    private static IResult Refuse(
        HttpContext http,
        LowlineRefusalKind kind,
        int status,
        string? words = null,
        string? detail = null,
        TimeSpan? retryAfter = null,
        string? field = null,
        RefusalReason? reason = null)
    {
        var own = RouteRefusal.Of(status, Code(kind), words);
        if (http.RequestServices.GetService<ILowlineRouteRefusals>() is not { } refusals)
            return own;
        var route = http.GetEndpoint()?.Metadata.GetMetadata<LowlineRoute>()?.Name ?? string.Empty;
        var form = http.GetRouteValue("form") as string ?? string.Empty;
        return refusals.Refuse(new LowlineRouteRefusal(route, form, kind, status, detail, retryAfter, field, reason), http) ?? own;
    }

    /// <summary>What a client branches on: the kind in the words the family's other routes use for the same refusal.</summary>
    private static string Code(LowlineRefusalKind kind) => kind switch
    {
        LowlineRefusalKind.NotJson => RouteRefusal.NotJson,
        LowlineRefusalKind.BodyUnreadable => RouteRefusal.InvalidBody,
        LowlineRefusalKind.BodyTooLarge => RouteRefusal.TooLarge,
        LowlineRefusalKind.Unauthenticated => RouteRefusal.NotSignedIn,
        _ => JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString()),
    };

    private static IResult Unreadable(HttpContext http) =>
        Refuse(http, LowlineRefusalKind.BodyUnreadable, StatusCodes.Status400BadRequest,
            "The request body does not read.");

    private static IResult NotFound(HttpContext http, LowlineRefusalKind kind) =>
        Refuse(http, kind, StatusCodes.Status404NotFound);

    private static async Task<IResult> ProposeAsync(
        string form,
        HttpContext http,
        IEnumerable<ILowlineFormHook> hooks,
        IyuLowlineProposeService service,
        IOptions<IyuLowlineOptions> options)
    {
        var settings = options.Value;
        if (!settings.Engine.Forms.ContainsKey(form) || Hook(hooks, form) is null)
            return NotFound(http, LowlineRefusalKind.FormUnknown);

        var (request, refusal) = await ReadAsync<ProposeRequest>(http, settings.MaxRequestBytes);
        if (request is null || string.IsNullOrWhiteSpace(request.Id) || request.Values is null)
            return refusal ?? Unreadable(http);

        // The form's hook makes the engine's values from what the request carried (by default, those values unchanged).
        var outcome = await service.ProposeRequestedAsync(form, request.Id, request.Values, http.User, http.RequestAborted);
        switch (outcome.Status)
        {
            case IyuLowlineProposeStatus.Proposed:
                // The engine's types carry their own wire names and enum spellings, so the default serializer writes them as
                // the engine's own host does; the screen's key and name of a suggestion are added beside, never instead.
                return outcome.Choices is { Count: > 0 } choices
                    ? Results.Json(Named(outcome.Proposals!, choices), Web)
                    : Results.Json(outcome.Proposals, Web);

            case IyuLowlineProposeStatus.Refused:
                // The service words a refusal so that it may go back to the caller: the engine's words only about the
                // caller's own values, a sentence that quotes none where the hook made them.
                return Refuse(http, LowlineRefusalKind.InputRefused, StatusCodes.Status400BadRequest,
                    outcome.Detail, detail: outcome.Detail,
                    field: outcome.Field, reason: outcome.Reason);

            case IyuLowlineProposeStatus.CheckBacklog:
                http.Response.Headers.RetryAfter = ((int)Math.Ceiling((outcome.RetryAfter ?? TimeSpan.Zero).TotalSeconds))
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Refuse(http, LowlineRefusalKind.CheckBacklog, StatusCodes.Status429TooManyRequests,
                    "Too many records are awaiting settlement. Settle them, or wait for the oldest to lapse.",
                    retryAfter: outcome.RetryAfter);

            case IyuLowlineProposeStatus.FormUnknown:
                return NotFound(http, LowlineRefusalKind.FormUnknown);

            default:
                return NotFound(http, LowlineRefusalKind.RecordNotFound);
        }
    }

    private static async Task<IResult> SettleAsync(
        string form,
        HttpContext http,
        IyuLowlineSettleService service,
        IOptions<IyuLowlineOptions> options)
    {
        var settings = options.Value;
        var (request, refusal) = await ReadAsync<SettleRequest>(http, settings.MaxRequestBytes);
        if (request is null || string.IsNullOrWhiteSpace(request.Id))
            return refusal ?? Unreadable(http);

        var draft = request.Draft is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } kept
            ? kept.GetRawText()
            : null;
        var outcome = await service.SettleAsync(form, request.Id, draft, http.User, http.RequestAborted);

        return outcome.Status switch
        {
            IyuLowlineSettleStatus.Settled => Results.Json(
                new SettleResponse(request.Id, outcome.SettledAt!.Value), Web),
            IyuLowlineSettleStatus.Unauthenticated => Refuse(http, LowlineRefusalKind.Unauthenticated,
                StatusCodes.Status401Unauthorized),
            IyuLowlineSettleStatus.Forbidden => Refuse(http, LowlineRefusalKind.MachineCaller,
                StatusCodes.Status403Forbidden),
            IyuLowlineSettleStatus.FormUnknown => NotFound(http, LowlineRefusalKind.FormUnknown),
            IyuLowlineSettleStatus.RecordNotFound => NotFound(http, LowlineRefusalKind.RecordNotFound),
            // Never the engine's words, here or to the refusal place: they can quote a stored value.
            _ => Refuse(http, SettleRefusal(outcome.Refusal), StatusCodes.Status400BadRequest,
                "The record was refused.",
                field: outcome.Field, reason: outcome.Reason),
        };
    }

    private static LowlineRefusalKind SettleRefusal(IyuLowlineSettleRefusal? refusal) => refusal switch
    {
        IyuLowlineSettleRefusal.AccountIdMissing => LowlineRefusalKind.AccountIdMissing,
        IyuLowlineSettleRefusal.DraftTooLarge => LowlineRefusalKind.DraftTooLarge,
        // The route refuses a request with no record id before the service sees it.
        IyuLowlineSettleRefusal.RecordIdMissing => LowlineRefusalKind.BodyUnreadable,
        _ => LowlineRefusalKind.NotLearned,
    };

    /// <summary>
    /// The proposals, each whose suggestion is a choice in use with <c>"choice": { "key", "name" }</c> added. A suggestion that
    /// is a class a value begins with (<c>fit: prefix</c>) is no choice, and a choice out of use is never named.
    /// </summary>
    private static JsonArray Named(IReadOnlyList<Proposal> proposals, IReadOnlyDictionary<string, IReadOnlyList<LowlineChoice>> choices)
    {
        var named = new JsonArray();
        foreach (var proposal in proposals)
        {
            var node = JsonSerializer.SerializeToNode(proposal, Web)!.AsObject();
            if (proposal.Suggestion is { } suggestion
                && !string.Equals(suggestion.Fit, "prefix", StringComparison.Ordinal)
                && choices.TryGetValue(proposal.Field, out var fieldChoices)
                && fieldChoices.FirstOrDefault(c => c.InUse && string.Equals(c.Code, suggestion.Value, StringComparison.Ordinal)) is { } choice)
            {
                node["choice"] = new JsonObject { ["key"] = choice.Key, ["name"] = choice.Name };
            }
            named.Add(node);
        }
        return named;
    }

    private static ILowlineFormHook? Hook(IEnumerable<ILowlineFormHook> hooks, string form) =>
        hooks.FirstOrDefault(h => string.Equals(h.Form, form, StringComparison.Ordinal));

    /// <summary>The request body, read no further than <paramref name="limit"/> bytes; or why it was not.</summary>
    private static async Task<(T? Body, IResult? Refusal)> ReadAsync<T>(HttpContext http, int limit)
        where T : class
    {
        if (http.Request.ContentLength > limit)
            return (null, TooLarge(http));

        // A body without a declared length (chunked) is cut off at the limit the same way.
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            if (buffer.Length + read > limit)
                return (null, TooLarge(http));
            buffer.Write(chunk, 0, read);
        }

        try
        {
            buffer.Position = 0;
            return (await JsonSerializer.DeserializeAsync<T>(buffer, Web, http.RequestAborted), null);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static IResult TooLarge(HttpContext http) =>
        Refuse(http, LowlineRefusalKind.BodyTooLarge, StatusCodes.Status413PayloadTooLarge);

    private sealed record ProposeRequest(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("values")] Dictionary<string, FieldValue> Values);

    private sealed record SettleRequest(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("draft")] JsonElement? Draft);

    private sealed record SettleResponse(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("settledAt")] DateTimeOffset SettledAt);
}
