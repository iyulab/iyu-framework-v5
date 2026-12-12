using Iyu.Core.Entities;
using Iyu.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.OData.Abstracts;
using Microsoft.AspNetCore.OData.Deltas;
using Microsoft.AspNetCore.OData.Edm;
using Microsoft.AspNetCore.OData.Extensions;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Results;
using Microsoft.AspNetCore.OData.Routing.Controllers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Microsoft.OData;
using Microsoft.OData.UriParser;

namespace Iyu.Server.OData;

/// <summary>
/// Generic OData controller providing GET / GET(key) / POST / PATCH / DELETE for
/// an entity pair. Reads query the view-backed <typeparamref name="TRead"/>
/// DbSet, writes persist the table-backed <typeparamref name="TWrite"/> DbSet.
/// </summary>
/// <remarks>
/// <para>
/// Reads and writes share the CLR property-name space via mdd-booster's field
/// duplication strategy (<c>IXxx</c> marker interface, same getter names on
/// both classes). The runtime copies overlapping properties via reflection;
/// extra fields on the read side (lookups/rollups/computed) are silently
/// skipped because they are not part of the write entity's EF model.
/// </para>
/// <para>
/// Consumers typically subclass this with a concrete type pair:
/// <c>public class OrdersController : IyuODataController&lt;OrderExt, Order&gt;</c>.
/// The generic base handles routing through OData conventions on the subclass
/// name. Custom per-entity behavior is added by overriding the virtuals.
/// </para>
/// </remarks>
[IyuBufferWriteBody]
public abstract class IyuODataController<TRead, TWrite> : IyuODataQueryController<TRead>
    where TRead : IyuEntity
    where TWrite : IyuEntity, new()
{
    /// <summary>DbSet backing the write (table) type.</summary>
    protected DbSet<TWrite> WriteSet => Context.Set<TWrite>();

    protected IyuODataController(IyuDbContext context) : base(context)
    {
    }

    /// <summary>
    /// POST — creates a new write entity. The request body is bound as
    /// <typeparamref name="TRead"/>, then common properties are copied to a
    /// fresh <typeparamref name="TWrite"/> before persistence. Returns the
    /// created read-side projection.
    /// </summary>
    public virtual async Task<IActionResult> Post(
        [FromBody] TRead body, [FromServices] IyuEntityPairRegistry registry, CancellationToken ct)
    {
        if (ReadOnlyRejection(registry, ODataVerb.Post) is { } rejected) return rejected;
        // Checked before the null check below: a malformed EDM literal (e.g. a DateTimeOffset
        // string with no offset) fails the whole [FromBody] bind — body comes back null with no
        // clue why, unless the binder's own ModelState entry is looked at first. See
        // SanitizedModelState's remarks for why that entry needs sanitizing before it goes out.
        if (!ModelState.IsValid) return await BindingFailureAsync(ct);
        if (body is null) return MissingBody();

        var pair = registry.FindByReadType(typeof(TRead));
        if (pair?.SharedKeyPrincipalSet is not null
            && await SharedKeyRejectionAsync(registry, pair, body.Id, ct) is { } refused)
            return refused;

        var write = new TWrite();
        if (body.Id == Guid.Empty) body.Id = Guid.NewGuid();
        write.Id = body.Id;
        CopyCommonProperties(body, write, WithDatabaseSet(pair?.WriteExcludedProperties));

        WriteSet.Add(write);
        await Context.SaveChangesAsync(ct);

        // Return the freshly materialized read row (includes server-assigned timestamps).
        var created = await ReadSet.AsNoTracking().FirstOrDefaultAsync(e => e.Id == write.Id, ct);

        // The echoed row is a read of the entity. A caller who does not satisfy the set's read policy and every property
        // read policy of it is not handed it: the Location is the answer. (Withheld whole rather than blanked property by property —
        // there is no query surface to recover a value from, and the write itself must stay possible.)
        if (await EchoWithheldAsync(pair))
        {
            Response.Headers[HeaderNames.Location] = $"{Request.Path}({write.Id})";
            return StatusCode(StatusCodes.Status201Created);
        }

        return Created($"{Request.Path}({write.Id})", created ?? (object)write);
    }

    /// <summary>
    /// Whether the caller fails the read policy of this set or a property read policy of it, so that the row a write would
    /// echo back must not be handed to them: the echo is a read of the entity, re-read through the read type, and the write
    /// policy does not stand in for the read one. A set with no read policy of either kind echoes as before; a policy that
    /// cannot be evaluated (no authorization service) withholds.
    /// </summary>
    private async Task<bool> EchoWithheldAsync(IyuEntityPairRegistry.EntityPair? pair)
    {
        if (pair is null) return false;
        var policies = pair.ReadPolicy is { } setPolicy
            ? pair.PropertyReadPolicies.Values.Prepend(setPolicy)
            : pair.PropertyReadPolicies.Values;
        if (!policies.Any()) return false;
        if (HttpContext.RequestServices.GetService<Microsoft.AspNetCore.Authorization.IAuthorizationService>()
            is not { } authorization)
            return true;
        foreach (var policy in policies.Distinct(StringComparer.Ordinal))
            if (!(await authorization.AuthorizeAsync(User, policy)).Succeeded) return true;
        return false;
    }

    /// <summary>
    /// PATCH — partial update. Loads the existing write row, applies the delta,
    /// validates the properties the client actually sent, persists, and returns
    /// 204 (no body) on success, 400 when a sent value violates the model's
    /// annotations, or 404 if the key is unknown.
    /// </summary>
    /// <remarks>
    /// An unknown key is answered before the payload is looked at, so a request
    /// that is both unknown and invalid is a 404. Both answers are defensible;
    /// what is not defensible is letting statement order decide, so the order is
    /// deliberate and pinned by a test.
    /// </remarks>
    public virtual async Task<IActionResult> Patch(
        Guid key, [FromBody] Delta<TRead> delta, [FromServices] IyuEntityPairRegistry registry, CancellationToken ct)
    {
        if (ReadOnlyRejection(registry, ODataVerb.Patch) is { } rejected) return rejected;
        // Same reasoning as Post: a malformed EDM literal fails the whole Delta<TRead> bind before
        // NotFound is even checked, and the binder's own ModelState entry needs sanitizing — see
        // SanitizedModelState's remarks.
        if (!ModelState.IsValid) return await BindingFailureAsync(ct);
        if (delta is null) return MissingBody();

        var write = await WriteSet.FirstOrDefaultAsync(e => e.Id == key, ct);
        if (write is null) return IyuEnableQueryAttribute.KeyNotFound();
        var precondition = await MatchIfMatchAsync(key, write, ct);
        if (precondition.Failed) return PreconditionFailed();

        // Apply ONLY the properties the client actually set. Copying the full
        // TRead placeholder would overwrite untouched fields with defaults.
        var changedNames = delta.GetChangedPropertyNames().ToHashSet(StringComparer.Ordinal);
        if (changedNames.Count == 0)
            return StatusCode(StatusCodes.Status204NoContent);

        var readProjection = Activator.CreateInstance<TRead>();
        delta.Patch(readProjection);

        if (!ValidateChangedProperties(readProjection, changedNames))
            return Invalid(SanitizedModelState(), ODataErrorCodes.InvalidBody);

        var excludedFromWrite = registry.FindByReadType(typeof(TRead))?.WriteExcludedProperties;
        var (writable, unwritable) = PartitionByWritability(changedNames, excludedFromWrite, RowVersionNames(), ComputedNames());

        // A request whose every property is unwritable cannot change anything. Reporting
        // success for it is what let a caller conclude the field was locked rather than
        // absent from the write model.
        if (writable.Count == 0)
            return Invalid(UnwritableDetails(unwritable), ODataErrorCodes.UnwritableProperty);

        CopySelectedProperties(readProjection, write, writable, excludedFromWrite);
        if (!await SaveUnderPreconditionAsync(precondition, ct)) return PreconditionFailed();

        return StatusCode(StatusCodes.Status204NoContent);
    }

    /// <summary>
    /// Splits the sent property names into the ones this update can actually store
    /// and the ones it cannot, each of the latter with the reason it cannot.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The decision itself is <see cref="WriteSurface"/>'s — the same one <c>$metadata</c>
    /// advertises from — and the set it yields here both answers the caller and drives
    /// <see cref="CopySelectedProperties"/>, so the three cannot disagree.
    /// </para>
    /// <para>
    /// A property the read type declares but the write type does not is the ordinary
    /// derived column — a view produces it, no table stores it. Sending it back is
    /// normal and stays harmless: it is dropped whenever anything else in the same
    /// request is writable, which is what keeps a whole-object round-trip working.
    /// </para>
    /// </remarks>
    private static (ISet<string> Writable, IReadOnlyDictionary<string, string> Unwritable) PartitionByWritability(
        ISet<string> changedNames, IReadOnlySet<string>? excludedFromWrite, IReadOnlySet<string> rowVersions,
        IReadOnlySet<string> computed)
    {
        var writable = new HashSet<string>(StringComparer.Ordinal);
        var unwritable = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var name in changedNames)
        {
            var reason = Surface.Classify(name, excludedFromWrite, rowVersions, computed) switch
            {
                WriteSurface.Refusal.None => null,
                WriteSurface.Refusal.ServerManaged => "The property is managed by the server and cannot be updated.",
                WriteSurface.Refusal.RowVersion => "The property is the row's version, which the database sets. " +
                                                   "Name the version a write expects with If-Match instead.",
                WriteSurface.Refusal.Computed => "The property is read-only: the database computes it on every write.",
                WriteSurface.Refusal.Excluded => "The property is read-only: the model excludes it from writes.",
                WriteSurface.Refusal.Derived => "The property is read-only: it is derived and has no stored counterpart.",
                WriteSurface.Refusal.TypeMismatch => "The property cannot be stored: its type has no writable counterpart.",
                var other => throw new InvalidOperationException($"Unhandled write refusal: {other}."),
            };
            if (reason is null) writable.Add(name);
            else unwritable[name] = reason;
        }

        return (writable, unwritable);
    }

    private static readonly WriteSurface Surface = new(typeof(TRead), typeof(TWrite));

    /// <summary>
    /// Builds the 400 body for an update that could not have stored anything, keyed by
    /// property so a caller handles it exactly like a validation failure.
    /// </summary>
    /// <remarks>
    /// Echoing the property names carries nothing the caller did not already write. What
    /// it adds is the distinction they could not otherwise draw: a value refused because
    /// it is derived, versus one refused because a policy locked it.
    /// </remarks>
    private static IReadOnlyList<RefusalDetail> UnwritableDetails(IReadOnlyDictionary<string, string> unwritable)
        => unwritable.Select(u => new RefusalDetail(u.Key, u.Value, ODataErrorDetailCodes.UnwritableProperty)).ToList();

    /// <summary>
    /// Validates a partial update: the annotations on <typeparamref name="TRead"/>
    /// are evaluated against the values the client actually sent, and errors
    /// about anything else are discarded. Returns true when nothing is left.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The whole model is validated and the result is then narrowed — the
    /// validator itself is never narrowed.</b> Evaluating attributes property by
    /// property would mean building a second validation pipeline beside MVC's,
    /// and the two disagree about things a caller sees: how a display name is
    /// resolved, how localization applies, how the message is assembled. A
    /// create and a partial update would then reject the same value with
    /// different words. Running the same validator and filtering afterwards is
    /// what makes the two responses identical by construction.
    /// </para>
    /// <para>
    /// <b>The filtering is not tidy-up — it is what makes the update partial.</b>
    /// The projection is a fresh instance with the delta applied on top, so every
    /// required string the client did not send holds its default, which
    /// <c>[Required]</c> rejects. Validating the whole model therefore
    /// <i>always</i> reports errors for unsent required fields. Removing them is
    /// the step that produces partial-update semantics. Anyone who reads this as
    /// redundant and "narrows the validation instead" reintroduces the asymmetry
    /// above.
    /// </para>
    /// <para>
    /// <b>Type-level validation is out of scope for a partial update.</b> A class
    /// level attribute or <c>IValidatableObject</c> reports against no particular
    /// property, so its key matches nothing sent and is discarded. Keeping those
    /// would make an entity with cross-field rules impossible to patch at all,
    /// because the rule would be judged against fields the request never carried.
    /// </para>
    /// </remarks>
    private bool ValidateChangedProperties(TRead projection, ISet<string> changedNames)
    {
        // The delta's own binding state is not what is being judged here, and
        // this action has never consulted it.
        ModelState.Clear();
        TryValidateModel(projection);

        foreach (var key in ModelState.Keys.Where(k => !IsUnderChangedProperty(k, changedNames)).ToList())
            ModelState.Remove(key);

        return ModelState.IsValid;
    }

    /// <summary>
    /// True when a model-state key belongs to one of the sent properties —
    /// either the property itself or something beneath it.
    /// </summary>
    /// <remarks>
    /// Exact-matching the key would discard errors from inside a sent complex
    /// value: patching <c>Address</c> reports failures under <c>Address.City</c>
    /// and <c>Items[0].Name</c>, and those are errors about what was sent.
    /// </remarks>
    private static bool IsUnderChangedProperty(string key, ISet<string> changedNames)
        => changedNames.Contains(key)
           || changedNames.Any(n => key.StartsWith(n + ".", StringComparison.Ordinal)
                                 || key.StartsWith(n + "[", StringComparison.Ordinal));

    /// <summary>DELETE by key.</summary>
    public virtual async Task<IActionResult> Delete(
        Guid key, [FromServices] IyuEntityPairRegistry registry, CancellationToken ct)
    {
        if (ReadOnlyRejection(registry, ODataVerb.Delete) is { } rejected) return rejected;

        var write = await WriteSet.FirstOrDefaultAsync(e => e.Id == key, ct);
        if (write is null) return IyuEnableQueryAttribute.KeyNotFound();
        var precondition = await MatchIfMatchAsync(key, write, ct);
        if (precondition.Failed) return PreconditionFailed();

        WriteSet.Remove(write);
        if (!await SaveUnderPreconditionAsync(precondition, ct)) return PreconditionFailed();
        return NoContent();
    }

    /// <summary>
    /// The write type's concurrency tokens — the row's version. The store sets it and a client names
    /// the version it expects with <c>If-Match</c>; a value in the body is never stored. Copying one
    /// would let a client pick the version its next conditional write is checked against, and for a
    /// <c>rowversion</c> column the database refuses an explicit value outright.
    /// </summary>
    private IReadOnlySet<string> RowVersionNames()
        => Context.Model.FindEntityType(typeof(TWrite))?.GetProperties()
               .Where(p => p.IsConcurrencyToken)
               .Select(p => p.Name)
               .ToHashSet(StringComparer.Ordinal)
           ?? new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The write type's other properties the database computes on every write — a computed column, or one declared
    /// <c>[DatabaseGenerated(Computed)]</c>. Entity Framework never sends a value for one, so a value the caller sets is
    /// taken and silently not stored.
    /// </summary>
    private IReadOnlySet<string> ComputedNames()
        => Context.Model.FindEntityType(typeof(TWrite))?.GetProperties()
               .Where(p => p.ValueGenerated == Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.OnAddOrUpdate
                           && !p.IsConcurrencyToken)
               .Select(p => p.Name)
               .ToHashSet(StringComparer.Ordinal)
           ?? new HashSet<string>(StringComparer.Ordinal);

    // What a create never copies from the body: the excluded properties and those the database sets.
    private IReadOnlySet<string> WithDatabaseSet(IReadOnlySet<string>? excluded)
    {
        var set = RowVersionNames().Union(ComputedNames()).ToHashSet(StringComparer.Ordinal);
        if (set.Count == 0) return excluded ?? set;
        return excluded is null ? set : excluded.Union(set).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>What an <c>If-Match</c> header decided before a write.</summary>
    /// <param name="Failed">The header names no version of the row as it is now.</param>
    /// <param name="Conditional">The header was honoured, so a concurrent change found at save time is
    /// the same failure, not a conflict.</param>
    private readonly record struct Precondition(bool Failed, bool Conditional);

    /// <summary>
    /// Checks <c>If-Match</c> against the row's current ETag, for a set whose type has concurrency
    /// properties — the sets this server answers with <c>@odata.etag</c>. Advertising an ETag and then
    /// ignoring <c>If-Match</c> is what turned a client's stale write into a silent overwrite.
    /// </summary>
    /// <remarks>
    /// <para>
    /// No header, or a set without concurrency properties, leaves the write unconditional, as before.
    /// <c>*</c> matches any existing row; the caller has already answered a missing one with 404.
    /// </para>
    /// <para>
    /// The ETag is the read type's (it is what responses carry). Where the write type maps the same
    /// property as an EF concurrency token, the save checks it too, so a change landing between this
    /// check and the save fails the save rather than being overwritten — answered with the same 412.
    /// Its original value is set to the version the client named, not the one this request happened to
    /// load, so a row that changed between the load and the check is judged by the client's version.
    /// </para>
    /// </remarks>
    private async Task<Precondition> MatchIfMatchAsync(Guid key, TWrite write, CancellationToken ct)
    {
        var ifMatch = Request.GetTypedHeaders().IfMatch;
        if (ifMatch is not { Count: > 0 } || !HasConcurrencyProperties()) return default;
        if (ifMatch.Any(t => t.Equals(EntityTagHeaderValue.Any))) return default;

        var row = ReadSet.AsNoTracking().Where(e => e.Id == key);
        foreach (var tag in ifMatch)
        {
            var etag = Request.GetETag<TRead>(tag);
            if (etag is not { IsWellFormed: true } || !AlignToReadType(etag)) continue;
            if (!await etag.ApplyTo(row).AnyAsync(ct)) continue;

            var entry = Context.Entry(write);
            foreach (var property in entry.Properties.Where(p => p.Metadata.IsConcurrencyToken))
            {
                var value = etag[property.Metadata.Name];
                if (value is not null) property.OriginalValue = ToClrType(value, property.Metadata.ClrType);
            }
            return new Precondition(Failed: false, Conditional: true);
        }
        return new Precondition(Failed: true, Conditional: true);
    }

    /// <summary>
    /// Gives each value an ETag carries the CLR type of the read type's property it stands for.
    /// </summary>
    /// <remarks>
    /// An ETag value comes back typed by the EDM, which widens what it cannot represent — a
    /// <c>uint</c> row version (how EF maps PostgreSQL's <c>xmin</c>) becomes <c>Edm.Int64</c>, so the
    /// value is a <c>long</c>. <c>ETag.ApplyTo</c> then compares the <c>uint</c> property with a
    /// <c>long</c> constant, an expression .NET refuses to build, and the request failed with 500.
    /// Converting here is the comparison the ETag meant; the same value then seeds the write type's
    /// original value, whose type is the read type's.
    /// <para>
    /// The ETag is the client's text: a value the property's type cannot hold (a negative number, one
    /// past <c>uint.MaxValue</c>) names no version this row could have, so the tag is reported as not
    /// matching — the request fails its precondition (412) instead of the server failing (500).
    /// </para>
    /// </remarks>
    /// <returns><see langword="false"/> when a value cannot be the property's type.</returns>
    private bool AlignToReadType(ETag etag)
    {
        var model = Request.GetModel();
        var source = Request.ODataFeature().Path?.NavigationSource();
        if (model is null || source is null) return true;

        foreach (var edmProperty in model.GetConcurrencyProperties(source))
        {
            var value = etag[edmProperty.Name];
            var clr = typeof(TRead).GetProperty(edmProperty.Name)?.PropertyType;
            if (value is null || clr is null) continue;
            try
            {
                etag[edmProperty.Name] = ToClrType(value, clr);
            }
            catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException)
            {
                return false;
            }
        }
        return true;
    }

    private static object ToClrType(object value, Type clrType)
    {
        var target = Nullable.GetUnderlyingType(clrType) ?? clrType;
        return target.IsInstanceOfType(value) || value is not IConvertible
            ? value
            : Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture);
    }

    private bool HasConcurrencyProperties()
    {
        var model = Request.GetModel();
        var source = Request.ODataFeature().Path?.NavigationSource();
        return model is not null && source is not null && model.GetConcurrencyProperties(source).Any();
    }

    /// <summary>Saves; <see langword="false"/> when a conditional write lost to a concurrent change.</summary>
    private async Task<bool> SaveUnderPreconditionAsync(Precondition precondition, CancellationToken ct)
    {
        try
        {
            await Context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException) when (precondition.Conditional)
        {
            return false;
        }
    }

    /// <summary>The <c>412</c> a write answers when <c>If-Match</c> names a version the row no longer has.</summary>
    private static ObjectResult PreconditionFailed()
        => new(new ODataError
        {
            Code = ODataErrorCodes.PreconditionFailed,
            Message = "The entity has changed since the version named in If-Match.",
        })
        { StatusCode = StatusCodes.Status412PreconditionFailed };

    /// <summary>
    /// The three ways a POST to a shared-key set can fail before anything is written, or
    /// <see langword="null"/> when none of them applies.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only reached for a set declared through
    /// <see cref="IyuEntityPairRegistry.DeclareSharedKey"/>. An ordinary set keeps the behaviour
    /// it has always had, including a server-invented key — that behaviour is correct wherever
    /// the key is the row's own.
    /// </para>
    /// <para>
    /// The principal is looked up on its <em>write</em> type. The key is a reference to the
    /// principal's stored row, and the read side may be a view that filters, projects, or lags
    /// behind it; answering "does the principal exist" from a view would make the answer depend on
    /// what that view chooses to show.
    /// </para>
    /// <para>
    /// This is a check, not a constraint. Under a relational provider the foreign key enforces the
    /// same relationship at <c>SaveChanges</c> time and would refuse the write regardless; what
    /// this adds is a stated status and reason in place of whatever a constraint violation would
    /// surface as. Both layers are wanted — a check alone races, and a constraint alone explains
    /// nothing.
    /// </para>
    /// </remarks>
    private async Task<IActionResult?> SharedKeyRejectionAsync(
        IyuEntityPairRegistry registry,
        IyuEntityPairRegistry.EntityPair pair,
        Guid key,
        CancellationToken ct)
    {
        var principalSet = pair.SharedKeyPrincipalSet!;

        if (key == Guid.Empty)
        {
            return Invalid(
                [new RefusalDetail(
                    nameof(IyuEntity.Id),
                    $"The key is required: entity set '{pair.SetName}' shares its key with "
                    + $"'{principalSet}', so the key identifies which row of '{principalSet}' this "
                    + "belongs to and cannot be assigned by the server.",
                    ODataErrorDetailCodes.SharedKeyRequired)],
                ODataErrorCodes.SharedKeyRequired);
        }

        if (registry.Find(principalSet) is not { } principal)
            throw new InvalidOperationException(
                $"Entity set '{pair.SetName}' is declared to share its key with '{principalSet}', "
                + "which is not registered.");

        // DeclareSharedKey refuses a read-only principal, so the principal always has a table to look in.
        var principalWriteType = principal.WriteType
            ?? throw new InvalidOperationException($"Entity set '{principalSet}' is read-only and cannot own a shared key.");
        var owner = await Context.FindAsync(principalWriteType, [key], ct);
        if (owner is not null) Context.Entry(owner).State = EntityState.Detached;
        if (owner is null)
            return Refusal(StatusCodes.Status409Conflict, ODataErrorCodes.SharedKeyPrincipalMissing,
                $"No row of entity set '{principalSet}' has key {key}, so there is nothing for "
                + $"this '{pair.SetName}' row to belong to.");

        var existing = await WriteSet.AsNoTracking().FirstOrDefaultAsync(e => e.Id == key, ct);
        return existing is null
            ? null
            : Refusal(StatusCodes.Status409Conflict, ODataErrorCodes.SharedKeyRowExists,
                $"Entity set '{pair.SetName}' already has the row with key {key}: a set that "
                + $"shares its key with '{principalSet}' holds at most one row per principal.");
    }

    /// <summary>A <c>400</c> for a request that carried no body to bind.</summary>
    private static ObjectResult MissingBody()
        => Refusal(StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidBody, "The request has no body.");

    /// <summary>One <c>details</c> entry of a refusal: what it is about, what it says, and why.</summary>
    /// <param name="Target">The property the entry is about — the entry's <c>target</c>.</param>
    /// <param name="Message">What the entry says — the entry's <c>message</c>.</param>
    /// <param name="Code">
    /// The entry's own code, from <see cref="ODataErrorDetailCodes"/> — the refusal's code where the refusal has
    /// one cause, the entry's cause where one refusal carries several (<see cref="ODataErrorCodes.InvalidBody"/>).
    /// </param>
    private sealed record RefusalDetail(string Target, string Message, string Code);

    /// <summary>
    /// A <c>400</c> carrying <paramref name="details"/> as the error's <c>details</c>, each with its
    /// <c>target</c> and its own <c>code</c> — the shape OData gives a model-state <c>400</c> already, with
    /// <paramref name="code"/> in place of the empty code it leaves and a code on every entry, so a caller
    /// tells one entry's cause from another's without reading the message.
    /// </summary>
    private static ObjectResult Invalid(IReadOnlyList<RefusalDetail> details, string code)
    {
        var state = new ModelStateDictionary();
        foreach (var detail in details) state.AddModelError(detail.Target, detail.Message);

        // OData's own conversion keeps the message and detail shape a client already parses; the entry
        // codes are matched back by what each entry is about and says.
        var error = new SerializableError(state).CreateODataError();
        error.Code = code;
        var codes = details.ToLookup(d => (d.Target, d.Message), d => d.Code);
        foreach (var entry in error.Details ?? [])
            entry.Code = codes[(entry.Target, entry.Message)].FirstOrDefault();
        return new ObjectResult(error) { StatusCode = StatusCodes.Status400BadRequest };
    }

    /// <summary>
    /// Refuses <paramref name="verb"/> when the entity pair backing this controller
    /// was registered read-only for it, via <c>IyuEdmModelBuilder.AddEntityPair</c>'s
    /// <c>readOnlyVerbs</c> parameter.
    /// </summary>
    /// <remarks>
    /// 405, not 400: the request is well-formed and the resource exists — it is
    /// this specific method that the entity set does not support, which is
    /// exactly what 405 Method Not Allowed means. <c>$metadata</c> advertises the
    /// same restriction via the OData Capabilities vocabulary
    /// (<see cref="IyuEdmModelBuilder"/>), so a client that reads it and one that
    /// does not are rejected identically here — this check does not trust the
    /// client to have read it.
    /// </remarks>
    private ObjectResult? ReadOnlyRejection(IyuEntityPairRegistry registry, ODataVerb verb)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var pair = registry.FindByReadType(typeof(TRead));
        if (pair is null || !pair.ReadOnlyVerbs.Contains(verb)) return null;

        return Refusal(StatusCodes.Status405MethodNotAllowed, ODataErrorCodes.ReadOnlySet,
            $"Entity set '{pair.SetName}' is registered read-only for {verb} and does not accept this request.");
    }

    /// <summary>
    /// The <c>400</c> for a body that did not bind: the undeclared property names it carries when
    /// there are any (<see cref="ODataErrorCodes.UnknownProperty"/>), otherwise the sanitized binder
    /// errors (<see cref="ODataErrorCodes.InvalidBody"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// An undeclared name is reported as the name alone. It is what the caller wrote, so echoing it
    /// discloses nothing; the reader's own message is not used because it also names the EDM type.
    /// </para>
    /// <para>
    /// The reader stops at the first thing it cannot read, so a body with both an undeclared name
    /// and a malformed value surfaces the names first and the value once they are gone. Every
    /// undeclared name is reported together, which the reader alone would not do.
    /// </para>
    /// </remarks>
    private async Task<IActionResult> BindingFailureAsync(CancellationToken ct)
    {
        LogBindingFailure();
        var findings = HttpContext is null ? WriteBodyFindings.None : await WriteBodyInspector.InspectAsync(Request, ct);

        if (findings.Undeclared.Count > 0)
        {
            return Invalid(
                findings.Undeclared
                    .Select(name => new RefusalDetail(
                        name, $"The property '{name}' is not declared by this entity set's type.",
                        ODataErrorDetailCodes.UnknownProperty))
                    .ToList(),
                ODataErrorCodes.UnknownProperty);
        }
        if (findings.Unconvertible.Count > 0)
        {
            return Invalid(
                findings.Unconvertible
                    .Select(value => new RefusalDetail(value.Path, value.Message, ODataErrorDetailCodes.Unconvertible))
                    .ToList(),
                ODataErrorCodes.InvalidBody);
        }
        return Invalid(SanitizedModelState(), ODataErrorCodes.InvalidBody);
    }

    /// <summary>
    /// Records the reader's own exception for the operator before the response replaces it with a
    /// fixed sentence. The caller gets the property and the declared type; the server keeps the
    /// rest, so "who sent what that failed" can still be answered from the log.
    /// </summary>
    private void LogBindingFailure()
    {
        var cause = ModelState.Values.SelectMany(e => e.Errors).FirstOrDefault(e => e.Exception is not null)?.Exception;
        if (cause is null || HttpContext?.RequestServices.GetService<ILoggerFactory>() is not { } factory) return;

        var set = Request.ODataFeature().Path?.OfType<EntitySetSegment>().FirstOrDefault()?.EntitySet.Name;
        factory.CreateLogger<IyuODataController<TRead, TWrite>>().LogWarning(cause,
            "{Method} body for entity set {EntitySet} did not bind", Request.Method, set);
    }

    /// <summary>
    /// Rebuilds <c>ModelState</c> with every binder/deserialization-originated error
    /// message replaced by a generic one, before it is returned to the client.
    /// </summary>
    /// <remarks>
    /// A malformed EDM literal (e.g. a <c>DateTimeOffset</c> string with no offset) fails OData's
    /// own body binder, which adds an error to <c>ModelState</c> carrying the raw
    /// <c>ODataException</c> message — internal vocabulary (<c>Edm.DateTimeOffset</c>, the
    /// exception's type name) a client has no business seeing. A <c>[Required]</c>-style
    /// annotation failure, by contrast, never attaches an <see cref="ModelError.Exception"/> — MVC
    /// only sets it for errors raised by model binding/deserialization, never for
    /// <c>TryValidateModel</c>'s own DataAnnotations messages. That is the distinction this method
    /// relies on, not string-matching the message text: it survives a future OData/EF package
    /// upgrade changing exactly what that text says, which is not something a regex could promise.
    /// <para>
    /// When the body failed to bind, the body parameter is left null and MVC's implicit
    /// <c>[Required]</c> for a non-nullable parameter adds a second error under the parameter's name
    /// — <i>"The body field is required."</i> for a body that was sent. It restates the first error
    /// and points the wrong way, so it is dropped whenever another error explains the failure. The
    /// parameter names come from the action descriptor, not from this class, so an override that
    /// renames the parameter is covered too.
    /// </para>
    /// </remarks>
    private IReadOnlyList<RefusalDetail> SanitizedModelState()
    {
        var bodyParameters = (ControllerContext.ActionDescriptor?.Parameters ?? [])
            .Where(p => p.BindingInfo?.BindingSource == BindingSource.Body)
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);
        var otherErrors = ModelState.Any(e => !bodyParameters.Contains(e.Key) && e.Value is { Errors.Count: > 0 });

        var sanitized = new List<RefusalDetail>();
        foreach (var (key, entry) in ModelState)
        {
            if (entry is null) continue;
            if (otherErrors && bodyParameters.Contains(key)) continue;
            foreach (var error in entry.Errors)
            {
                sanitized.Add(error.Exception is not null
                    ? new RefusalDetail(key, "The value could not be converted to its expected type.", ODataErrorDetailCodes.Unconvertible)
                    : new RefusalDetail(key, error.ErrorMessage, ODataErrorDetailCodes.ValidationFailed));
            }
        }
        return sanitized;
    }

    /// <summary>
    /// Copies overlapping (name + assignable type) properties from
    /// <paramref name="source"/> to <paramref name="target"/>. Used by POST
    /// where every field on the body is intentionally a new value. Nav
    /// properties and collections are naturally excluded because only scalar
    /// writable properties match.
    /// </summary>
    /// <param name="source">The bound request body.</param>
    /// <param name="target">The freshly constructed write entity.</param>
    /// <param name="excluded">
    /// Property names to skip regardless of <paramref name="source"/>/<paramref name="target"/>
    /// overlap — the set's <see cref="IyuEdmModelBuilder.ExcludeFromWrite{T}"/>
    /// marks, if any.
    /// </param>
    protected static void CopyCommonProperties(TRead source, TWrite target, IReadOnlySet<string>? excluded = null)
        => CopySelectedProperties(source, target, filter: null, excluded);

    /// <summary>
    /// Copies a subset of properties from <paramref name="source"/> to
    /// <paramref name="target"/>. When <paramref name="filter"/> is non-null,
    /// only property names present in it are considered. Always skips
    /// <c>Id</c>/<c>CreatedAt</c>/<c>UpdatedAt</c> — those are owned by the
    /// caller (Id) or the interceptor (timestamps) — and any name present in
    /// <paramref name="excluded"/> (<see cref="IyuEdmModelBuilder.ExcludeFromWrite{T}"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A property with no writable counterpart is skipped, and a partial
    /// update that only carried such properties therefore succeeds without
    /// changing anything.</b> That is a recorded choice, not an oversight, and a
    /// test pins it — but it is a weak one, so here is the reasoning.
    /// </para>
    /// <para>
    /// The read type carries fields the write type does not: lookups, rollups
    /// and computed values, which the view produces. A client that reads an
    /// entity, edits one field and sends the whole object back — an ordinary
    /// pattern — carries all of them, and every one is reported as changed.
    /// Rejecting a request because it mentioned a derived property would break
    /// that client for doing nothing wrong. Skipping is what makes it work.
    /// </para>
    /// <para>
    /// The cost is that a request which mentions <em>only</em> such properties
    /// changes nothing and is answered 204, which reads as success. Narrowing
    /// the rejection to that case would keep round-tripping working, but it is
    /// still a behaviour change for callers who patch a computed field today
    /// and get a quiet no-op — so it is a decision to take deliberately with a
    /// consumer in view, not a tidy-up to fold into an unrelated release.
    /// </para>
    /// </remarks>
    protected static void CopySelectedProperties(
        TRead source, TWrite target, ISet<string>? filter, IReadOnlySet<string>? excluded = null)
    {
        var targetProps = typeof(TWrite).GetProperties()
            .Where(p => p.CanWrite && p.GetSetMethod(nonPublic: false) is not null)
            .ToDictionary(p => p.Name, StringComparer.Ordinal);

        foreach (var srcProp in typeof(TRead).GetProperties())
        {
            if (filter is not null && !filter.Contains(srcProp.Name)) continue;
            if (excluded is not null && excluded.Contains(srcProp.Name)) continue;
            if (!targetProps.TryGetValue(srcProp.Name, out var tgtProp)) continue;
            if (!tgtProp.PropertyType.IsAssignableFrom(srcProp.PropertyType)) continue;
            if (srcProp.Name is nameof(IyuEntity.Id)
                or nameof(IyuEntity.CreatedAt)
                or nameof(IyuEntity.UpdatedAt))
                continue;
            tgtProp.SetValue(target, srcProp.GetValue(source));
        }
    }
}
