using Iyu.Core.Entities;
using Microsoft.AspNetCore.OData.Abstracts;
using Microsoft.AspNetCore.OData.Edm;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Microsoft.OData.Edm;

namespace Iyu.Server.OData;

/// <summary>What an <c>If-Match</c> header decided before a write.</summary>
/// <param name="Failed">The header names no version of the row as it is now.</param>
/// <param name="Conditional">The header was honoured, so a concurrent change found at save time is
/// the same failure, not a conflict.</param>
internal readonly record struct Precondition(bool Failed, bool Conditional);

/// <summary>
/// Checks <c>If-Match</c> against a row's current ETag and makes the save check the same version.
/// </summary>
internal sealed class IfMatchPrecondition(IEdmModel model, IETagHandler etags)
{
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
            return new Precondition(Failed: false, Conditional: true);
        }
        return new Precondition(Failed: true, Conditional: true);
    }

    /// <summary>Saves; <see langword="false"/> when a conditional write lost to a concurrent change.</summary>
    internal static async Task<bool> SaveAsync(DbContext db, Precondition precondition, CancellationToken ct)
    {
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
        var values = etags.ParseETag(tag);
        var etag = new ETag<TRead> { IsWellFormed = values.Count == concurrency.Count };
        if (!etag.IsWellFormed) return etag;
        var i = 0;
        foreach (var value in values.Values) etag[concurrency[i++].Name] = value;
        return etag;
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
