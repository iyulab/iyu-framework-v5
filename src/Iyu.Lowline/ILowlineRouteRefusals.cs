using Lowline;
using Microsoft.AspNetCore.Http;

namespace Iyu.Lowline;

/// <summary>
/// Gives the refusals of the routes <c>MapIyuLowline</c> maps the application's own shape — its error codes, its language.
/// Optional, and one per application (register it with the container): without it, or when it answers <c>null</c>, a route
/// answers as it always has.
/// </summary>
/// <remarks>
/// <para>
/// Every refusal the routes make after a request is admitted comes here — a body that does not read, is too large or is
/// not JSON, a form or record that is not there, values the engine refused, too many records awaiting settlement, and each
/// reason a settle is refused. Three things do not: a proposal or settlement that succeeded (its body is what the form
/// element reads, the same as the engine's own host), a request from another site (an answer to a forged request, whose
/// body means nothing), and a refusal by an authorization policy — that one goes through the host's
/// <c>IAuthorizationMiddlewareResultHandler</c>, as every other 403 of the host does.
/// </para>
/// <para>
/// <b>Keep the status code.</b> The form element reads a failed call's status and, from a Problem Details body, its
/// <c>detail</c>; a body of another shape is fine (the element shows a general sentence instead), a different status changes
/// what the element decides.
/// </para>
/// </remarks>
public interface ILowlineRouteRefusals
{
    /// <summary>The response for <paramref name="refusal"/>, or <c>null</c> for the route's own.</summary>
    /// <param name="refusal">What was refused, and the status the route answers it with.</param>
    /// <param name="http">The request being answered; headers already set on its response (<c>Retry-After</c>) stay.</param>
    IResult? Refuse(LowlineRouteRefusal refusal, HttpContext http);
}

/// <summary>A refusal by one of the routes <c>MapIyuLowline</c> maps.</summary>
/// <param name="Route"><c>propose</c> or <c>settle</c>.</param>
/// <param name="Form">The form named in the path, defined or not.</param>
/// <param name="Kind">What was refused.</param>
/// <param name="StatusCode">The status the route answers it with.</param>
/// <param name="Detail">For <see cref="LowlineRefusalKind.InputRefused"/>: the sentence the route's own answer carries — the
/// engine's words about the caller's own values, or one that quotes none where the form's hook made the values. Never set
/// for a settle, whose engine words can quote a stored value.</param>
/// <param name="RetryAfter">For <see cref="LowlineRefusalKind.CheckBacklog"/>: when a place is likely to be free.</param>
/// <param name="Field">For <see cref="LowlineRefusalKind.InputRefused"/> and <see cref="LowlineRefusalKind.NotLearned"/>, when
/// the engine refused something about one field: that field, by its name in the form — where to put the refusal. Set for a
/// settle too: a field's name quotes no value.</param>
/// <param name="Reason">With <paramref name="Field"/>: what was wrong, so the refusal can be worded in the application's own
/// language rather than the engine's. A later engine version may add a reason.</param>
public sealed record LowlineRouteRefusal(
    string Route,
    string Form,
    LowlineRefusalKind Kind,
    int StatusCode,
    string? Detail = null,
    TimeSpan? RetryAfter = null,
    string? Field = null,
    RefusalReason? Reason = null);

/// <summary>What one of the routes refused.</summary>
public enum LowlineRefusalKind
{
    /// <summary>The body does not read, or lacks what the route needs (a record id; for <c>propose</c>, values). 400.</summary>
    BodyUnreadable,

    /// <summary>The body is larger than <see cref="IyuLowlineOptions.MaxRequestBytes"/>. 413.</summary>
    BodyTooLarge,

    /// <summary>The body is not JSON. 415.</summary>
    NotJson,

    /// <summary>No form of that name is defined, or no hook serves it. 404.</summary>
    FormUnknown,

    /// <summary>The hook found no record the caller may work on — missing and forbidden look the same. 404.</summary>
    RecordNotFound,

    /// <summary><c>propose</c>: the engine refused the values. 400.</summary>
    InputRefused,

    /// <summary><c>propose</c>: too many records await settlement with a check (<see cref="IyuLowlineOptions.MaxPendingChecks"/>). 429.</summary>
    CheckBacklog,

    /// <summary><c>settle</c>: the caller is not signed in. 401.</summary>
    Unauthenticated,

    /// <summary><c>settle</c>: the caller is a machine (a service client); only a person settles a record. 403.</summary>
    MachineCaller,

    /// <summary><c>settle</c>: the caller carries no account id claim to name the settler by. 400.</summary>
    AccountIdMissing,

    /// <summary><c>settle</c>: the draft is longer than <see cref="IyuLowlineOptions.MaxDraftLength"/>. 400.</summary>
    DraftTooLarge,

    /// <summary>
    /// <c>settle</c>: the record the application saved was refused by the engine, which learned nothing from it. The record
    /// itself stays saved — this is the refusal a person should hear about. 400.
    /// </summary>
    NotLearned,
}
