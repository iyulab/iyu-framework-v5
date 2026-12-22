using System.Security.Claims;
using Lowline;

namespace Iyu.Lowline;

/// <summary>
/// What the application tells Lowline about one form: how to read a record it has already saved. One implementation per
/// form, registered with the container (scoped — it reads the application's own tables).
/// </summary>
/// <remarks>
/// This is the single place the application's domain meets the engine. Everything the engine learns from a record comes
/// through here, from the <em>stored</em> row — never from the request that asked for the record to be settled.
/// </remarks>
public interface ILowlineFormHook
{
    /// <summary>The name of the form this hook serves — the name it was given in <c>Engine.Form</c>.</summary>
    string Form { get; }

    /// <summary>
    /// Says where a record being written belongs and what its caller may pick, so the engine can propose for it — or
    /// <c>null</c> when <paramref name="recordId"/> names a record <paramref name="user"/> may not work on. The record may
    /// not be saved yet: <paramref name="recordId"/> is whatever id the form element uses for it.
    /// </summary>
    Task<LowlineFormContext?> OpenAsync(string recordId, ClaimsPrincipal user, CancellationToken cancellationToken);

    /// <summary>
    /// The keys of every record that exists in <paramref name="space"/> — the ids a settled record may carry. The recovery
    /// pass forgets the settled records whose id is not in this set, which is how a deleted source is forgotten whatever
    /// removed it. <c>null</c> (the default) means this form cannot list its sources, and its records are never forgotten
    /// that way. A set that comes back short makes the pass forget records that still have a source — see
    /// <see cref="IyuLowlineOptions.MaxForgetFraction"/>.
    /// </summary>
    Task<IReadOnlySet<string>?> ListSourceKeysAsync(string space, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>?>(null);

    /// <summary>
    /// The values the engine proposes from, made from what the screen sent — for the <c>propose</c> route only. A form whose
    /// evidence the server derives (from a catalogue, a parent record, the caller) or whose screen holds keys of its own rather
    /// than the engine's codes makes them here, so it needs no route of its own. Called after <see cref="OpenAsync"/> admitted
    /// the caller, with what it answered. The default hands the requested values over unchanged.
    /// </summary>
    /// <remarks>
    /// A host that calls <see cref="IyuLowlineProposeService.ProposeAsync"/> itself has made its values already; this is not
    /// called then.
    /// </remarks>
    /// <param name="recordId">The id the form element uses for the record.</param>
    /// <param name="requested">The values the request carried, by field.</param>
    /// <param name="context">What <see cref="OpenAsync"/> answered for this caller and record.</param>
    /// <param name="user">The signed-in caller.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    Task<IReadOnlyDictionary<string, FieldValue>> ValuesAsync(
        string recordId,
        IReadOnlyDictionary<string, FieldValue> requested,
        LowlineFormContext context,
        ClaimsPrincipal user,
        CancellationToken cancellationToken) =>
        Task.FromResult(requested);

    /// <summary>
    /// Which of the settled records a proposal rests on <paramref name="user"/> may know of. The engine can say that a
    /// suggestion rests on a record like this one, by that record's id, and which record settled the suggested value under
    /// another field's value last; records that learn together are not always open to the
    /// same people, and only the application knows who may see which. An id left out of the answer is taken out of the proposal
    /// before it leaves the server; the suggestion and the rest of what it rests on stay. The default names none.
    /// </summary>
    /// <remarks>Called only when a proposal names a record, once for all of them, after <see cref="OpenAsync"/> admitted the
    /// caller. Answer it from one query over <paramref name="recordIds"/>.</remarks>
    /// <param name="recordIds">The ids the proposals name.</param>
    /// <param name="context">What <see cref="OpenAsync"/> answered for this caller and record.</param>
    /// <param name="user">The signed-in caller.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    Task<IReadOnlySet<string>> ViewableRecordsAsync(
        IReadOnlySet<string> recordIds,
        LowlineFormContext context,
        ClaimsPrincipal user,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());

    /// <summary>
    /// Reads the saved record <paramref name="recordId"/> as the application stored it, or <c>null</c> when there is no
    /// such record <em>that <paramref name="user"/> may settle</em>. Answering <c>null</c> for a record the caller may not
    /// see is how the hook keeps one person from settling another's record; the caller cannot tell the two apart.
    /// </summary>
    Task<LowlineSavedRecord?> ReadSavedAsync(string recordId, ClaimsPrincipal user, CancellationToken cancellationToken);
}

/// <summary>Where a record being written belongs and what its caller may pick, decided by the application.</summary>
/// <param name="Space">Which records answer this request and learn from its saves — a workplace, a team. Decided from the
/// signed-in caller, never from anything the request says of itself.</param>
/// <param name="Allowed">The choices the caller may pick now, by field — their permissions and active filters; a value
/// outside them is never suggested. <c>null</c>, or a field left out, allows any value.</param>
/// <param name="Choices">
/// A decided field's choices as the screen shows them, by field: the engine's code, the screen's key and name, and whether the
/// choice is in use. For a field listed here, what may be suggested is the codes in use — narrowed further by
/// <paramref name="Allowed"/> when it names the field too — and the <c>propose</c> route adds the screen's key and name of the
/// suggestion to its answer (<c>"choice": { "key", "name" }</c>). <c>null</c>, or a field left out, changes nothing.
/// </param>
public sealed record LowlineFormContext(
    string Space,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Allowed = null,
    IReadOnlyDictionary<string, IReadOnlyList<LowlineChoice>>? Choices = null)
{
    /// <summary>
    /// What may be suggested, by field: <see cref="Allowed"/>, with each field that has <see cref="Choices"/> narrowed to the
    /// codes in use. <c>null</c> when neither names a field.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Pickable()
    {
        if (Choices is not { Count: > 0 }) return Allowed;

        var pickable = Allowed is null
            ? new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            : new Dictionary<string, IReadOnlyList<string>>(Allowed, StringComparer.Ordinal);
        foreach (var (field, choices) in Choices)
        {
            var inUse = choices.Where(c => c.InUse).Select(c => c.Code);
            pickable[field] = (pickable.TryGetValue(field, out var allowed) ? inUse.Intersect(allowed, StringComparer.Ordinal) : inUse)
                .Distinct(StringComparer.Ordinal).ToList();
        }
        return pickable;
    }
}

/// <summary>One choice of a decided field, as the engine and the screen each call it.</summary>
/// <param name="Code">The value the engine learns and suggests — the same in every installation.</param>
/// <param name="Key">What the screen holds for it — a row's id, say.</param>
/// <param name="Name">What a person reads.</param>
/// <param name="InUse">Whether it may be picked now; a choice out of use is never suggested and its name never sent.</param>
public sealed record LowlineChoice(string Code, string Key, string Name, bool InUse = true);

/// <summary>A saved record, as the engine needs it: the memory space it belongs to and its decided fields' values.</summary>
/// <param name="Space">Which records learn together — a workplace, a team, whatever the host keeps apart. Decided by the
/// application from the stored row, never by the caller.</param>
/// <param name="Values">The record's values by field name, as stored.</param>
public sealed record LowlineSavedRecord(string Space, IReadOnlyDictionary<string, FieldValue> Values);
