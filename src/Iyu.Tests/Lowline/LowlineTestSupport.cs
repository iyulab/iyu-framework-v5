using System.Security.Claims;
using Iyu.Lowline;
using Lowline;

namespace Iyu.Tests.Lowline;

/// <summary>An application's one form hook: rows by id, each owned by a person and kept in a space.</summary>
public sealed class OrderHook : ILowlineFormHook
{
    private readonly Dictionary<string, (string Owner, LowlineSavedRecord Row)> _rows = [];

    public int Reads { get; private set; }

    public string Form => "order";

    public void Save(string id, string owner, string space, string customer, string colour, string? site = null)
    {
        var values = new Dictionary<string, FieldValue>
        {
            ["customer"] = customer,
            ["colour"] = colour,
        };
        if (site is not null) values["site"] = site;
        _rows[id] = (owner, new LowlineSavedRecord(space, values));
    }

    /// <summary>Whether this hook lists its sources (a form that does not leaves its records to be forgotten some other way).</summary>
    public bool CanList { get; set; }

    /// <summary>Runs inside the source listing, after it was taken — a save that lands while the recovery pass is working.</summary>
    public Func<Task>? DuringList { get; set; }

    /// <summary>Spaces whose source listing throws, as a database that is down for one tenant would.</summary>
    public HashSet<string> ListingFailsFor { get; } = [];

    public void Delete(string id) => _rows.Remove(id);

    public async Task<IReadOnlySet<string>?> ListSourceKeysAsync(string space, CancellationToken cancellationToken)
    {
        if (!CanList) return null;
        if (ListingFailsFor.Contains(space)) throw new InvalidOperationException("the source for this space is unreachable");
        IReadOnlySet<string> keys = _rows.Where(r => r.Value.Row.Space == space).Select(r => r.Key).ToHashSet();
        if (DuringList is not null) await DuringList();
        return keys;
    }

    /// <summary>The choices <see cref="OpenAsync"/> answers, by field; none when null.</summary>
    public Dictionary<string, IReadOnlyList<LowlineChoice>>? Choices { get; set; }

    /// <summary>Record ids <see cref="OpenAsync"/> refuses, as a record the caller may not work on.</summary>
    public HashSet<string> Closed { get; } = [];

    /// <summary>Makes the engine's values from the requested ones, as a form that derives them on the server would.</summary>
    public Func<IReadOnlyDictionary<string, FieldValue>, IReadOnlyDictionary<string, FieldValue>>? MakeValues { get; set; }

    public int ValuesMade { get; private set; }

    public int Opens { get; private set; }

    public Task<LowlineFormContext?> OpenAsync(string recordId, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        Opens++;
        return Task.FromResult(Closed.Contains(recordId) ? null : new LowlineFormContext("plant-a", Choices: Choices));
    }

    public Task<IReadOnlyDictionary<string, FieldValue>> ValuesAsync(
        string recordId, IReadOnlyDictionary<string, FieldValue> requested, LowlineFormContext context, ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        ValuesMade++;
        return Task.FromResult(MakeValues?.Invoke(requested) ?? requested);
    }

    public Task<LowlineSavedRecord?> ReadSavedAsync(string recordId, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(
            _rows.TryGetValue(recordId, out var row) && row.Owner == user.Identity?.Name ? row.Row : null);
    }
}
