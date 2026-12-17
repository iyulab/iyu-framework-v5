using Iyu.Core.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OData.Abstracts;
using Microsoft.AspNetCore.OData.Edm;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Net.Http.Headers;
using Microsoft.OData;
using Microsoft.OData.Edm;

namespace Iyu.Server.OData;

/// <summary>What an <c>If-Match</c> header (or a version a worker names) decided before a write.</summary>
/// <param name="Failed">The tag names no version of the row as it is now — answer 412 and write nothing.</param>
/// <param name="Conditional">The tag was honoured, so a concurrent change found at save time is the same
/// failure (<see cref="IfMatchPrecondition.SaveAsync"/> returns <see langword="false"/>), not a conflict.</param>
public readonly record struct Precondition(bool Failed, bool Conditional)
{
    /// <summary>The entry whose version the tag named — what <see cref="IfMatchPrecondition.SaveAsync"/> makes the save check.</summary>
    internal EntityEntry? Guarded { get; init; }
}

/// <summary>
/// The optimistic-concurrency check the OData write endpoints run, for writes that do not go through them: a
/// dedicated endpoint, or a background worker. The version is the ETag OData already gives the row
/// (<c>@odata.etag</c>, from the read type's concurrency properties), so a client can read through OData and
/// write through a dedicated endpoint with the same string, and both answer a stale version with 412.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Microsoft.Extensions.DependencyInjection.IServiceCollection"/> registration comes with the main
/// server's OData model. A write is three steps: <see cref="EvaluateAsync{TRead, TWrite}(HttpRequest, DbContext, TWrite, CancellationToken)"/>
/// before changing the tracked write entity, then the change, then <see cref="SaveAsync"/> instead of
/// <c>SaveChangesAsync</c>. Either returning a failure is answered with <see cref="PreconditionFailed"/>.
/// </para>
/// <para>
/// A set whose read type has no concurrency property has no version: the header is ignored and the write is
/// unconditional, as on the OData endpoints.
/// </para>
/// <para>
/// An entity that is not served through OData needs no read type: <see cref="VersionOf{TWrite}"/> gives its version from
/// Entity Framework's concurrency token and <see cref="Evaluate{TWrite}(HttpRequest, DbContext, TWrite)"/> checks it. For a
/// served pair whose two types give the token the same name, that string is the row's <c>@odata.etag</c>.
/// </para>
/// </remarks>
public sealed class IfMatchPrecondition
{
    private readonly IEdmModel model;
    private readonly IETagHandler etags;
    private readonly IyuEntityPairRegistry? registry;
    private readonly TimeZoneInfo timeZone;

    /// <summary>Creates the check over an OData model and the ETag handler of its route.</summary>
    /// <param name="model">The model the read types are served from.</param>
    /// <param name="etags">The route's ETag handler — the one that wrote the <c>@odata.etag</c> values.</param>
    /// <param name="registry">Finds a read type's set.</param>
    /// <param name="timeZone">The route's time zone, for a date-valued version; the server's local zone when omitted, as OData's.</param>
    public IfMatchPrecondition(IEdmModel model, IETagHandler etags, IyuEntityPairRegistry registry, TimeZoneInfo? timeZone = null)
        : this(model, etags)
    {
        this.registry = registry;
        this.timeZone = timeZone ?? TimeZoneInfo.Local;
    }

    // The OData controller's own: it knows its set from the request path.
    internal IfMatchPrecondition(IEdmModel model, IETagHandler etags)
    {
        this.model = model;
        this.etags = etags;
        timeZone = TimeZoneInfo.Local;
    }

    /// <summary>
    /// Checks the request's <c>If-Match</c> against the row <paramref name="write"/> is, and makes the save check
    /// the version it names. Call it before changing <paramref name="write"/>, which must be tracked by <paramref name="db"/>.
    /// </summary>
    /// <typeparam name="TRead">The read type whose ETag the client holds — the set's served type.</typeparam>
    /// <typeparam name="TWrite">The write type being changed.</typeparam>
    /// <returns>No header or <c>*</c>: unconditional. Otherwise <see cref="Precondition.Failed"/> when no tag names the row's current version.</returns>
    public Task<Precondition> EvaluateAsync<TRead, TWrite>(HttpRequest request, DbContext db, TWrite write, CancellationToken ct = default)
        where TRead : IyuEntity
        where TWrite : IyuEntity
    {
        ArgumentNullException.ThrowIfNull(request);
        return EvaluateAsync<TRead, TWrite>(SetOf<TRead>(), request.GetTypedHeaders().IfMatch, db, write, ct);
    }

    /// <summary>
    /// The same check for a write with no request — a worker that was handed the version it acts on. <paramref name="etag"/>
    /// is the row's <c>@odata.etag</c> (or <see cref="ETagOf{TRead}"/>) as it was read; <see langword="null"/> or empty is unconditional.
    /// </summary>
    public Task<Precondition> EvaluateAsync<TRead, TWrite>(DbContext db, TWrite write, string? etag, CancellationToken ct = default)
        where TRead : IyuEntity
        where TWrite : IyuEntity
    {
        if (string.IsNullOrWhiteSpace(etag)) return Task.FromResult(default(Precondition));
        // Text that is not an entity tag names no version: the same 412 a stale one gets.
        if (!EntityTagHeaderValue.TryParse(etag, out var tag)) return Task.FromResult(new Precondition(Failed: true, Conditional: true));
        return EvaluateAsync<TRead, TWrite>(SetOf<TRead>(), [tag], db, write, ct);
    }

    /// <summary>
    /// The ETag OData gives <paramref name="row"/> — for a dedicated endpoint to return the version it just wrote.
    /// <see langword="null"/> when the read type has no concurrency property.
    /// </summary>
    public string? ETagOf<TRead>(TRead row) where TRead : IyuEntity
    {
        ArgumentNullException.ThrowIfNull(row);
        var concurrency = model.GetConcurrencyProperties(SetOf<TRead>()).OrderBy(p => p.Name).ToList();
        if (concurrency.Count == 0) return null;
        var values = concurrency.ToDictionary(p => p.Name, p => typeof(TRead).GetProperty(p.Name)?.GetValue(row));
        return etags.CreateETag(values!, timeZone)?.ToString();
    }

    /// <summary>
    /// The version of <paramref name="write"/> from its Entity Framework concurrency tokens, written the way OData writes
    /// an ETag — for an entity with no OData set. Return it with what the client reads, and again after a save (the
    /// database's new version is on the entity by then). <see langword="null"/> when the entity has no concurrency token.
    /// </summary>
    /// <param name="db">The context that maps <typeparamref name="TWrite"/>.</param>
    /// <param name="write">The entity, tracked or not.</param>
    public string? VersionOf<TWrite>(DbContext db, TWrite write) where TWrite : class
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(write);
        var tokens = TokensOf(db.Entry(write));
        if (tokens.Count == 0) return null;
        return etags.CreateETag(tokens.ToDictionary(p => p.Metadata.Name, p => p.CurrentValue)!, timeZone)?.ToString();
    }

    /// <summary>
    /// Checks the request's <c>If-Match</c> against the version <paramref name="write"/> was loaded with, for an entity with
    /// no OData set. Call it before changing <paramref name="write"/>, which must be tracked by <paramref name="db"/>; save
    /// with <see cref="SaveAsync"/>, which finds a change that landed after the load.
    /// </summary>
    /// <returns>No header or <c>*</c>, or an entity with no concurrency token: unconditional. Otherwise
    /// <see cref="Precondition.Failed"/> when no tag names the loaded version.</returns>
    public Precondition Evaluate<TWrite>(HttpRequest request, DbContext db, TWrite write) where TWrite : class
    {
        ArgumentNullException.ThrowIfNull(request);
        return Evaluate(request.GetTypedHeaders().IfMatch, db, write);
    }

    /// <summary>
    /// The same check for a version that did not arrive as <c>If-Match</c> — a worker's message, a field of a form.
    /// <paramref name="version"/> is what <see cref="VersionOf{TWrite}"/> gave; <see langword="null"/> or empty is unconditional.
    /// </summary>
    public Precondition Evaluate<TWrite>(DbContext db, TWrite write, string? version) where TWrite : class
    {
        if (string.IsNullOrWhiteSpace(version)) return default;
        // Text that is not an entity tag names no version: the same 412 a stale one gets.
        if (!EntityTagHeaderValue.TryParse(version, out var tag)) return new Precondition(Failed: true, Conditional: true);
        return Evaluate([tag], db, write);
    }

    private Precondition Evaluate<TWrite>(IList<EntityTagHeaderValue>? ifMatch, DbContext db, TWrite write) where TWrite : class
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(write);
        if (ifMatch is not { Count: > 0 }) return default;
        var entry = Tracked(db.Entry(write));
        var tokens = TokensOf(entry);
        if (tokens.Count == 0 || ifMatch.Any(t => t.Equals(EntityTagHeaderValue.Any))) return default;

        // The loaded version is already the save's original value, so a tag that names it needs nothing set; a row that
        // changed since the load loses at the save.
        return ifMatch.Any(tag => Names(tag, tokens))
            ? new Precondition(Failed: false, Conditional: true) { Guarded = entry }
            : new Precondition(Failed: true, Conditional: true);
    }

    private bool Names(EntityTagHeaderValue tag, IReadOnlyList<PropertyEntry> tokens)
    {
        var values = ValuesOf(tag);
        if (values.Count != tokens.Count) return false;
        for (var i = 0; i < tokens.Count; i++)
        {
            var property = tokens[i].Metadata;
            object? value;
            try
            {
                value = values[i] is { } given ? ToClrType(given, property.ClrType) : null;
            }
            catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException)
            {
                return false; // not a version this property can hold
            }
            if (value is not null && !(Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType).IsInstanceOfType(value))
                return false;
            if (!property.GetValueComparer().Equals(value, tokens[i].OriginalValue)) return false;
        }
        return true;
    }

    /// <summary>
    /// Makes the next save write <paramref name="entity"/>'s row although none of its own values changed, so its version
    /// advances and is checked — for a document whose lines changed and whose head row did not. Call it on every such
    /// write, with or without <c>If-Match</c>: otherwise a client holding the old version does not see that the lines moved.
    /// </summary>
    /// <remarks>
    /// The row is written with the values it has (for an <see cref="IyuEntity"/>, with a new <see cref="IyuEntity.UpdatedAt"/>).
    /// An entity that is already added, changed or removed is left as it is.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The entity is not tracked, or has no column a save may write.</exception>
    public static void Touch(DbContext db, object entity)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(entity);
        Touch(Tracked(db.Entry(entity)));
    }

    private static void Touch(EntityEntry entry)
    {
        if (entry.State != EntityState.Unchanged) return;
        var writable = entry.Properties
            .Where(p => !p.Metadata.IsKey() && !p.Metadata.IsConcurrencyToken
                && (p.Metadata.ValueGenerated & ValueGenerated.OnUpdate) == 0
                && p.Metadata.GetAfterSaveBehavior() == PropertySaveBehavior.Save)
            .ToList();
        var property = writable.Find(p => p.Metadata.Name == nameof(IyuEntity.UpdatedAt)) ?? writable.FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"{entry.Metadata.ClrType.Name} has no column a save may write, so its version cannot be advanced.");
        property.IsModified = true;
    }

    private static EntityEntry Tracked(EntityEntry entry)
        => entry.State != EntityState.Detached
            ? entry
            : throw new InvalidOperationException(
                $"{entry.Metadata.ClrType.Name} is not tracked by this context; load it through the context that saves it.");

    // Ordered by name: the order OData writes the values into an ETag and reads them back in.
    private static List<PropertyEntry> TokensOf(EntityEntry entry)
        => entry.Properties.Where(p => p.Metadata.IsConcurrencyToken).OrderBy(p => p.Metadata.Name).ToList();

    /// <summary>
    /// The 412 for a failed precondition, as the server's other errors outside OData are written: a problem
    /// details body whose <c>code</c> is <see cref="ODataErrorCodes.PreconditionFailed"/> — the code the OData
    /// endpoints answer with, so a client handles both the same way.
    /// </summary>
    public static IResult PreconditionFailed()
        => TypedResults.Problem(
            statusCode: StatusCodes.Status412PreconditionFailed,
            title: "The entity has changed.",
            detail: "The entity has changed since the version named in If-Match.",
            extensions: new Dictionary<string, object?> { ["code"] = ODataErrorCodes.PreconditionFailed });

    private IEdmEntitySet SetOf<TRead>()
    {
        var name = registry?.FindByReadType(typeof(TRead))?.SetName
            ?? throw new InvalidOperationException(
                $"{typeof(TRead).Name} is not a served read type; register its set before checking If-Match against it.");
        return model.EntityContainer.FindEntitySet(name)
            ?? throw new InvalidOperationException($"The OData model has no set '{name}' for {typeof(TRead).Name}.");
    }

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
    internal async Task<Precondition> EvaluateAsync<TRead, TWrite>(
        IEdmNavigationSource? source, IList<EntityTagHeaderValue>? ifMatch, DbContext db, TWrite write, CancellationToken ct)
        where TRead : IyuEntity
        where TWrite : IyuEntity
    {
        if (ifMatch is not { Count: > 0 } || source is null) return default;
        // Ordered by name: the order OData writes the values into an ETag and reads them back in.
        var concurrency = model.GetConcurrencyProperties(source).OrderBy(p => p.Name).ToList();
        if (concurrency.Count == 0) return default;
        if (ifMatch.Any(t => t.Equals(EntityTagHeaderValue.Any))) return default;

        var key = write.Id;
        var row = db.Set<TRead>().AsNoTracking().Where(e => e.Id == key);
        foreach (var tag in ifMatch)
        {
            var etag = Parse<TRead>(tag, concurrency);
            if (etag is not { IsWellFormed: true } || !AlignToReadType<TRead>(etag, concurrency)) continue;
            if (!await etag.ApplyTo(row).AnyAsync(ct)) continue;

            var entry = db.Entry(write);
            foreach (var property in entry.Properties.Where(p => p.Metadata.IsConcurrencyToken))
            {
                var value = etag[property.Metadata.Name];
                if (value is not null) property.OriginalValue = ToClrType(value, property.Metadata.ClrType);
            }
            return new Precondition(Failed: false, Conditional: true) { Guarded = entry };
        }
        return new Precondition(Failed: true, Conditional: true);
    }

    /// <summary>Saves; <see langword="false"/> when a conditional write lost to a concurrent change.</summary>
    /// <remarks>
    /// A conditional save that finds the row changed since the version the tag named returns <see langword="false"/> — answer it
    /// with <see cref="PreconditionFailed"/>. An unconditional save's <see cref="DbUpdateConcurrencyException"/> is thrown as before.
    /// A conditional save that changes other rows but not the one the tag named writes that row too (<see cref="Touch(DbContext, object)"/>):
    /// Entity Framework checks a version only on a row it writes, so the save would otherwise honour the tag without checking it.
    /// </remarks>
    public static async Task<bool> SaveAsync(DbContext db, Precondition precondition, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (precondition is { Conditional: true, Guarded: { } guarded } && db.ChangeTracker.HasChanges()) Touch(guarded);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException) when (precondition.Conditional)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads a tag the way OData's own request extension does: the handler returns the values in order, and
    /// they stand for the set's concurrency properties ordered by name. A count that differs is malformed.
    /// </summary>
    private ETag<TRead> Parse<TRead>(EntityTagHeaderValue tag, IReadOnlyList<IEdmStructuralProperty> concurrency)
    {
        var values = ValuesOf(tag);
        var etag = new ETag<TRead> { IsWellFormed = values.Count == concurrency.Count };
        if (!etag.IsWellFormed) return etag;
        var i = 0;
        foreach (var value in values) etag[concurrency[i++].Name] = value;
        return etag;
    }

    /// <summary>
    /// The values a tag carries, in order. The tag is the client's text: one that is an entity tag but not an ETag OData
    /// writes (not base64, not literals) carries none, so it names no version — a 412, not the server's failure.
    /// </summary>
    private List<object> ValuesOf(EntityTagHeaderValue tag)
    {
        try
        {
            return [.. etags.ParseETag(tag).Values];
        }
        catch (Exception ex) when (ex is FormatException or ODataException)
        {
            return [];
        }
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
    private static bool AlignToReadType<TRead>(ETag etag, IEnumerable<IEdmStructuralProperty> concurrency)
    {
        foreach (var edmProperty in concurrency)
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
}
