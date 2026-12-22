using System.Security.Claims;
using Lowline;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.Lowline;

/// <summary>How a request to propose for a record ended.</summary>
public enum IyuLowlineProposeStatus
{
    /// <summary>The engine proposed; <see cref="IyuLowlineProposeOutcome.Proposals"/> holds what to show.</summary>
    Proposed,

    /// <summary>No form of that name is defined, or no hook serves it.</summary>
    FormUnknown,

    /// <summary>The hook found no record the caller may work on — missing and forbidden look the same.</summary>
    RecordNotFound,

    /// <summary>The request or the values were refused; nothing was proposed or kept.</summary>
    Refused,

    /// <summary>
    /// The caller already has as many records waiting for their settle with a check kept as
    /// <see cref="IyuLowlineOptions.MaxPendingChecks"/> allows. Nothing is proposed: answering without the check would be
    /// the way round the limit. <see cref="IyuLowlineProposeOutcome.RetryAfter"/> says when a place is likely to be free.
    /// </summary>
    CheckBacklog,
}

/// <summary>The result of <see cref="IyuLowlineProposeService.ProposeAsync"/>.</summary>
/// <param name="Status">How the request ended.</param>
/// <param name="Proposals">For <see cref="IyuLowlineProposeStatus.Proposed"/>: what to show, with the answers held back for a
/// check already left out.</param>
/// <param name="Detail">For <see cref="IyuLowlineProposeStatus.Refused"/>: why, in the engine's or this service's words — the
/// values are the caller's own, so they may go back to the caller. When a form's hook made the values
/// (<see cref="IyuLowlineProposeService.ProposeRequestedAsync"/>), a sentence that quotes none of them: they may hold what the
/// application read.</param>
/// <param name="RetryAfter">For <see cref="IyuLowlineProposeStatus.CheckBacklog"/>: how long until the oldest waiting draw lapses.</param>
/// <param name="Choices">For <see cref="IyuLowlineProposeStatus.Proposed"/>: the choices the hook gave
/// (<see cref="LowlineFormContext.Choices"/>), so the caller can show a suggestion by the screen's key and name.</param>
/// <param name="Field">For <see cref="IyuLowlineProposeStatus.Refused"/>, when the engine refused something about one field:
/// that field, by its name in the form (or the name given, when the form has none such) — so the refusal can stand beside it.</param>
/// <param name="Reason">With <paramref name="Field"/>: what was wrong, for a sentence in the application's own words.</param>
public sealed record IyuLowlineProposeOutcome(
    IyuLowlineProposeStatus Status,
    IReadOnlyList<Proposal>? Proposals = null,
    string? Detail = null,
    TimeSpan? RetryAfter = null,
    IReadOnlyDictionary<string, IReadOnlyList<LowlineChoice>>? Choices = null,
    string? Field = null,
    RefusalReason? Reason = null)
{
    /// <summary>Whether the engine proposed.</summary>
    public bool Proposed => Status == IyuLowlineProposeStatus.Proposed;
}

/// <summary>
/// Proposes for a record being written: asks the form's hook where the record belongs and what its caller may pick, has the
/// engine propose from <em>the values it is given</em>, and — for a signed-in person, when the host names settlers — holds
/// some answers back to check the values that are settled afterwards. The mirror of <see cref="IyuLowlineSettleService"/>,
/// and what the <c>propose</c> route calls.
/// </summary>
/// <remarks>
/// <para>
/// The values are the <em>caller's</em>: a host that derives the evidence of a proposal on the server — from a catalogue, a
/// parent record, a rule of its own domain — calls this from its own route and hands over what it derived. The route this
/// package maps hands over what the request carried. The check is the same either way: it is drawn, kept and bounded here,
/// so a host that does not use the mapped route gets it too, and gets the same answer when too many are waiting.
/// </para>
/// <para>
/// Pair it with <see cref="IyuLowlineSettleService"/> on the same record id: the draw kept here is what the settle finds.
/// </para>
/// </remarks>
public sealed class IyuLowlineProposeService(
    LowlineForms forms,
    IEnumerable<ILowlineFormHook> hooks,
    IOptions<IyuLowlineOptions> options,
    IServiceProvider services,
    ILogger<IyuLowlineProposeService> logger)
{
    /// <summary>Proposes for the record <paramref name="recordId"/> of form <paramref name="form"/>.</summary>
    /// <param name="form">The form's name, as defined in <c>Engine.Form</c>.</param>
    /// <param name="recordId">The id the form element uses for the record; it may not be saved yet.</param>
    /// <param name="values">The values the proposal rests on, by field name — what the host decided to put in front of the
    /// engine. They are not read from anywhere else.</param>
    /// <param name="user">The signed-in caller; handed to the hook so it can refuse a record the caller may not work on, and
    /// the settler the check is kept under when the host names settlers.</param>
    /// <param name="cancellationToken">Cancels the hook, the engine and the cache.</param>
    public Task<IyuLowlineProposeOutcome> ProposeAsync(
        string form,
        string recordId,
        IReadOnlyDictionary<string, FieldValue> values,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(user);
        return ProposeCoreAsync(form, recordId, null, (_, _) => Task.FromResult(values), user, cancellationToken);
    }

    /// <summary>
    /// Proposes for the record <paramref name="recordId"/> of form <paramref name="form"/> from what a screen sent: the form's
    /// hook makes the engine's values from <paramref name="requested"/> (<see cref="ILowlineFormHook.ValuesAsync"/>) once it
    /// has admitted the caller. What the <c>propose</c> route calls.
    /// </summary>
    /// <param name="form">The form's name, as defined in <c>Engine.Form</c>.</param>
    /// <param name="recordId">The id the form element uses for the record; it may not be saved yet.</param>
    /// <param name="requested">The values the request carried, by field.</param>
    /// <param name="user">The signed-in caller.</param>
    /// <param name="cancellationToken">Cancels the hook, the engine and the cache.</param>
    public Task<IyuLowlineProposeOutcome> ProposeRequestedAsync(
        string form,
        string recordId,
        IReadOnlyDictionary<string, FieldValue> requested,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(user);
        return ProposeCoreAsync(
            form, recordId, requested,
            (hook, context) => hook.ValuesAsync(recordId, requested, context, user, cancellationToken),
            user, cancellationToken);
    }

    private async Task<IyuLowlineProposeOutcome> ProposeCoreAsync(
        string form,
        string recordId,
        IReadOnlyDictionary<string, FieldValue>? requested,
        Func<ILowlineFormHook, LowlineFormContext, Task<IReadOnlyDictionary<string, FieldValue>>> makeValues,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {

        var settings = options.Value;
        if (string.IsNullOrEmpty(form) || !settings.Engine.Forms.ContainsKey(form))
            return new(IyuLowlineProposeStatus.FormUnknown);
        var hook = hooks.FirstOrDefault(h => string.Equals(h.Form, form, StringComparison.Ordinal));
        if (hook is null)
            return new(IyuLowlineProposeStatus.FormUnknown);

        if (string.IsNullOrWhiteSpace(recordId))
            return new(IyuLowlineProposeStatus.Refused, Detail: "a record id is required");

        var context = await hook.OpenAsync(recordId, user, cancellationToken);
        if (context is null)
            return new(IyuLowlineProposeStatus.RecordNotFound);

        // Made only now: a record the caller may not work on never has the application's tables read for it. Outside the
        // refusal below: the hook is the application's code, and what it throws is its failure, not words for the caller.
        var values = await makeValues(hook, context);
        // The engine's words quote the values it was given. They go back to the caller only when those are the caller's own;
        // values a hook made may hold what the application read for them.
        var callersOwn = requested is null || ReferenceEquals(values, requested);

        IReadOnlyList<Proposal> shown;
        try
        {
            var scope = new LowlineScope(form, context.Space);
            shown = await forms.ProposeAsync(scope, recordId, values, context.Pickable(), cancellationToken);

            // With a settler id (a salt) the server holds some answers back to check the values people then settle; a machine
            // is not checked, and a caller with no account id has no settler to keep the draw under.
            if (!settings.Settler.IsServiceAccount(user)
                && IyuLowlineSettlerIdentity.Resolve(settings.Settler, user, out _) is { } settler)
            {
                var recheck = services.GetRequiredService<IyuLowlineRecheck>();
                shown = await recheck.ApplyAsync(scope, recordId, settler, values, shown, cancellationToken);
            }
        }
        catch (ArgumentException refused)
        {
            // A field's name and the reason are the form's own vocabulary, never a value — they may go back either way.
            var about = (refused as LowlineRefusedException)?.Refusal;
            return new(IyuLowlineProposeStatus.Refused,
                Detail: callersOwn ? refused.Message : "The engine refused the values the form's hook made for this request.",
                Field: about?.Field,
                Reason: about?.Reason);
        }
        catch (IyuLowlineCheckBacklogException backlog)
        {
            // Logged for whoever runs the host, without the record or the person: the id is the caller's and the pseudonym
            // ties to records.
            logger.LogWarning(
                "Lowline refused a proposal of form {Form}: the settler already has {Limit} records awaiting settlement with a check.",
                form, settings.MaxPendingChecks);
            return new(IyuLowlineProposeStatus.CheckBacklog, RetryAfter: backlog.RetryAfter);
        }

        // Outside the refusal above for the same reason as the values: this asks the application's code.
        var named = RecordsNamed(shown);
        if (named.Count > 0)
            shown = NamingOnly(shown, await hook.ViewableRecordsAsync(named, context, user, cancellationToken));
        return new(IyuLowlineProposeStatus.Proposed, shown, Choices: context.Choices);
    }

    /// <summary>The settled records the proposals name in what they rest on: one like the record asked about, or the one that
    /// settled the suggested value under another field's value last.</summary>
    internal static IReadOnlySet<string> RecordsNamed(IReadOnlyList<Proposal> proposals) =>
        proposals.SelectMany(p => p.Basis).SelectMany(b => new[] { b.Id, b.Record }).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>The proposals with every record id outside <paramref name="viewable"/> taken out of what they rest on.</summary>
    internal static IReadOnlyList<Proposal> NamingOnly(IReadOnlyList<Proposal> proposals, IReadOnlySet<string> viewable)
    {
        string? Known(string? id) => id is not null && viewable.Contains(id) ? id : null;
        return [.. proposals.Select(p => p with { Basis = [.. p.Basis.Select(b => b with { Id = Known(b.Id), Record = Known(b.Record) })] })];
    }
}
