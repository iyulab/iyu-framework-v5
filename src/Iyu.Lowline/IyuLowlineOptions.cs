using System.Security.Claims;
using Lowline;
using Microsoft.Extensions.Options;

namespace Iyu.Lowline;

/// <summary>
/// What <c>AddIyuLowline</c> is configured with. The engine's own options stay the engine's: the forms are defined on
/// <see cref="Engine"/>, which refuses a definition it cannot resolve at the moment it is given, so a host with a
/// form the engine does not take does not start.
/// </summary>
public sealed class IyuLowlineOptions
{
    /// <summary>
    /// The engine's options — define the forms with <see cref="LowlineOptions.Form"/> and, to fill a form from what a
    /// person wrote, give a model with <see cref="LowlineOptions.UseModel"/>. The store is the application's own
    /// tables (<c>AddIyuLowline</c>'s type arguments); <see cref="LowlineOptions.UseStore"/> is not for the caller.
    /// </summary>
    public LowlineOptions Engine { get; } = new();

    /// <summary>
    /// The longest draft (the caller's account of what was shown while a record was written) a settle request may carry,
    /// in characters. A longer one is refused before anything is read. Defaults to 65,536.
    /// </summary>
    public int MaxDraftLength { get; set; } = 64 * 1024;

    /// <summary>
    /// The authorization policy the endpoints require. <c>null</c> (the default) requires a signed-in caller, which is
    /// the least that is accepted: the endpoints have no anonymous mode.
    /// </summary>
    public string? Policy { get; set; }

    /// <summary>
    /// A form's own authorization policy, by form name, required on top of <see cref="Policy"/> — for forms whose callers
    /// need different permissions. The routes judge it before reading the body or asking the form's hook, for the caller
    /// <see cref="Policy"/> already admitted and with the form's name as the resource (so one policy can tell forms apart),
    /// and a caller it refuses is answered by the host's <c>IAuthorizationMiddlewareResultHandler</c>, as for any other
    /// policy. It only narrows: it never signs the caller in again — only the policy's requirements are judged, so the
    /// authentication schemes a policy names take no part, and a permission policy that lists them (as every permission
    /// policy of the framework's identity module does) can be named here as it is. A requirement that reads the request
    /// rather than the caller is judged with the form's name as its resource and is met by nobody. A form left out needs only
    /// <see cref="Policy"/>. A policy named for a form that is not defined, or a policy name nobody defined, stops the host
    /// from starting.
    /// </summary>
    /// <remarks>
    /// It guards the routes <c>MapIyuLowline</c> maps. A host that calls <see cref="IyuLowlineProposeService"/> or
    /// <see cref="IyuLowlineSettleService"/> from its own route authorizes that route itself, as before.
    /// </remarks>
    public IDictionary<string, string> FormPolicies { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The largest request body an endpoint reads, in bytes. A larger one is refused with 413. Defaults to 256 KiB.</summary>
    public int MaxRequestBytes { get; set; } = 256 * 1024;

    /// <summary>
    /// How often the recovery pass runs, forgetting the records whose source is gone. <see cref="TimeSpan.Zero"/> turns
    /// it off. A record's source can be deleted and the engine keep answering from it for up to this long. Defaults to one hour.
    /// </summary>
    public TimeSpan RecoveryInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// The largest share of a scope's records (from ten records up) one recovery pass will forget. A pass that would forget
    /// more leaves the scope alone and logs an error: forgetting cannot be undone, and so many missing sources more likely
    /// mean a source listing that came back short than a source that emptied. Defaults to 0.5; 1 turns the guard off.
    /// </summary>
    public double MaxForgetFraction { get; set; } = 0.5;

    /// <summary>
    /// How often the history pass runs, learning the records an <see cref="ILowlineHistorySource"/> declares. It does
    /// nothing for a form with no source. <see cref="TimeSpan.Zero"/> turns it off. Defaults to five minutes.
    /// </summary>
    public TimeSpan HistoryInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The most records one history pass learns per scope, so a large history arrives over several passes. Defaults to 500.
    /// </summary>
    public int HistoryBatchSize { get; set; } = 500;

    /// <summary>
    /// How long a proposal's held-back answers are kept for the record to be settled. A record settled after that is settled
    /// with no check. Defaults to six hours.
    /// </summary>
    public TimeSpan CheckLifetime { get; set; } = TimeSpan.FromHours(6);

    /// <summary>
    /// The most records one settler can have awaiting settlement with an answer held back. A proposal that would draw a check
    /// for one more is refused (429) instead of answered without the check — answering it would let anyone who fills the
    /// limit avoid every check after. Honest use never gets near it: only about one proposal in twenty keeps anything, and a
    /// settled record frees its place. Under several nodes the count is approximate: it limits memory, it is not a quota.
    /// Defaults to 256.
    /// </summary>
    public int MaxPendingChecks { get; set; } = 256;

    /// <summary>
    /// How often a field whose answer would be shown is held back instead, so the value the person settles can be checked
    /// against it (above 0, at most 1). Needs <see cref="IyuLowlineSettlerOptions.Salt"/>: without a settler id nothing is held
    /// back. Defaults to 0.05 — one answer in twenty, the engine's own default.
    /// </summary>
    public double CheckRate { get; set; } = 0.05;

    /// <summary>Who settled a record, as the engine is told: an opaque id, never an account id.</summary>
    public IyuLowlineSettlerOptions Settler { get; } = new();
}

/// <summary>How a signed-in caller becomes the opaque id the engine keeps as the person who settled a record.</summary>
/// <remarks>
/// The engine tells one person's settlements from another's to judge whether an answer has been checked by someone
/// other than whoever settled the field before; it needs a stable id for that, not a name. The id is
/// <c>HMAC-SHA256</c> of the account id under a key derived (HKDF) from <see cref="Salt"/>, so it cannot be turned back
/// into the account id without the salt and is the same for the same account for as long as the salt is.
/// <b>Changing or losing the salt re-attributes every later settlement to a new set of ids</b> — keep it with the other
/// secrets, and do not rotate it casually.
/// </remarks>
public sealed class IyuLowlineSettlerOptions
{
    /// <summary>The shortest salt accepted, in characters.</summary>
    public const int MinSaltLength = 32;

    /// <summary>
    /// The installation's secret salt, at least <see cref="MinSaltLength"/> characters. Left out (the default), settlers
    /// are not recorded: a record carries no settler and the settler-based checks do not run. A salt that is present
    /// but too short stops the host from starting.
    /// </summary>
    public string? Salt { get; set; }

    /// <summary>The claim holding the account id. Defaults to <see cref="ClaimTypes.NameIdentifier"/>.</summary>
    public string AccountClaimType { get; set; } = ClaimTypes.NameIdentifier;

    /// <summary>
    /// Whether a caller is a machine (a service client) rather than a person; such a caller cannot settle a record.
    /// Defaults to the presence of the claim the framework's service-client tokens carry.
    /// </summary>
    public Func<ClaimsPrincipal, bool> IsServiceAccount { get; set; } = static principal => principal.HasClaim(c => c.Type == "sc_stamp");
}

/// <summary>
/// Refuses to start a host that turned Lowline on without a form to run it on. Names the setting that is missing,
/// never a value.
/// </summary>
internal sealed class IyuLowlineOptionsValidator : IValidateOptions<IyuLowlineOptions>
{
    public ValidateOptionsResult Validate(string? name, IyuLowlineOptions options)
    {
        if (options.Engine.Forms.Count == 0)
        {
            return ValidateOptionsResult.Fail(
                "AddIyuLowline was called but no form is defined. Define at least one with "
                + $"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.Engine)}.{nameof(LowlineOptions.Form)}(name, definition), "
                + "or do not call AddIyuLowline.");
        }

        foreach (var (form, policy) in options.FormPolicies)
        {
            if (!options.Engine.Forms.ContainsKey(form))
            {
                return ValidateOptionsResult.Fail(
                    $"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.FormPolicies)} names the form '{form}', which is not defined.");
            }
            if (string.IsNullOrWhiteSpace(policy))
            {
                return ValidateOptionsResult.Fail(
                    $"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.FormPolicies)} gives the form '{form}' no policy name.");
            }
        }

        if (options.Settler.Salt is { } salt && salt.Length < IyuLowlineSettlerOptions.MinSaltLength)
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.Settler)}.{nameof(IyuLowlineSettlerOptions.Salt)} "
                + $"must be at least {IyuLowlineSettlerOptions.MinSaltLength} characters, or left out to record no settlers.");
        }

        if (string.IsNullOrWhiteSpace(options.Settler.AccountClaimType))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.Settler)}.{nameof(IyuLowlineSettlerOptions.AccountClaimType)} must not be empty.");
        }

        if (!(options.CheckRate > 0 && options.CheckRate <= 1))
            return ValidateOptionsResult.Fail($"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.CheckRate)} must be above 0 and at most 1.");
        if (options.CheckLifetime <= TimeSpan.Zero)
            return ValidateOptionsResult.Fail($"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.CheckLifetime)} must be positive.");

        if (options.MaxPendingChecks < 1)
            return ValidateOptionsResult.Fail($"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.MaxPendingChecks)} must be at least 1.");

        if (options.RecoveryInterval < TimeSpan.Zero)
            return ValidateOptionsResult.Fail($"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.RecoveryInterval)} must not be negative.");
        if (options.HistoryInterval < TimeSpan.Zero)
            return ValidateOptionsResult.Fail($"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.HistoryInterval)} must not be negative.");
        if (options.HistoryBatchSize < 1)
            return ValidateOptionsResult.Fail($"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.HistoryBatchSize)} must be at least 1.");
        if (!(options.MaxForgetFraction > 0 && options.MaxForgetFraction <= 1))
            return ValidateOptionsResult.Fail($"{nameof(IyuLowlineOptions)}.{nameof(IyuLowlineOptions.MaxForgetFraction)} must be above 0 and at most 1.");

        return ValidateOptionsResult.Success;
    }
}
