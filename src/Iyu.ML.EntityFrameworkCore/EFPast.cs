using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace Iyu.ML.EntityFrameworkCore;

/// <summary>One declared look at the past, without the past entity's type showing.</summary>
internal interface IEFPast
{
    /// <summary>What the look at the past reads from the past entity.</summary>
    IEnumerable<EFDatasetRead> Reads { get; }

    /// <summary>The row's side of each key.</summary>
    IReadOnlyList<ColumnCalculation> RowKeys { get; }

    /// <summary>The count's column and then one for each statistic.</summary>
    IReadOnlyList<string> Columns { get; }

    /// <summary>Reads the past records, all of them or those with one key, ready to be followed through time.</summary>
    Task<PastFollower> LoadAsync(DbContext context, object?[]? onlyKey, CancellationToken cancellationToken);
}

internal sealed class EFPast<TPast> : IEFPast where TPast : class
{
    // The types two engines and .NET agree on when they compare for equality, or where the engine finds more and never fewer (a
    // text under a case-insensitive collation). For these the database narrows a single key; the follower keeps the keys apart anyway.
    private static readonly HashSet<Type> Narrowable =
    [
        typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
        typeof(bool), typeof(Guid), typeof(string),
    ];

    private readonly Expression<Func<TPast, bool>>? _filter;
    private readonly Expression<Func<TPast, object?[]>> _projection;
    private readonly PlacedCalculation _known;
    private readonly IReadOnlyList<PlacedCalculation> _keys;
    private readonly IReadOnlyList<PlacedCalculation> _values;
    private readonly IReadOnlyList<PastStatistic> _statistics;

    public EFPast(
        string countColumn, ColumnCalculation known, Expression<Func<TPast, bool>>? filter,
        IReadOnlyList<(ColumnCalculation Row, ColumnCalculation Past)> keys,
        IReadOnlyList<(string Column, PastStatistic Statistic, ColumnCalculation Value)> statistics)
    {
        var stored = new StoredValues<TPast>();
        _known = new PlacedCalculation(known, stored.Place(known));
        _keys = keys.Select(k => new PlacedCalculation(k.Past, stored.Place(k.Past))).ToList();
        _values = statistics.Select(s => new PlacedCalculation(s.Value, stored.Place(s.Value))).ToList();
        _statistics = statistics.Select(s => s.Statistic).ToList();
        _filter = filter;
        _projection = stored.Projection();
        RowKeys = keys.Select(k => k.Row).ToList();
        Columns = [countColumn, .. statistics.Select(s => s.Column)];

        var reads = stored.Paths.Select(p => new EFDatasetRead(typeof(TPast), p, "past value")).ToList();
        if (filter is not null)
        {
            var named = new FilterReads(filter.Parameters[0]);
            named.Visit(filter.Body);
            reads.AddRange(named.Paths.Select(p => new EFDatasetRead(typeof(TPast), p, "filter of past values")));
        }
        Reads = reads;
    }

    public IEnumerable<EFDatasetRead> Reads { get; }

    public IReadOnlyList<ColumnCalculation> RowKeys { get; }

    public IReadOnlyList<string> Columns { get; }

    public async Task<PastFollower> LoadAsync(DbContext context, object?[]? onlyKey, CancellationToken cancellationToken)
    {
        IQueryable<TPast> query = context.Set<TPast>().AsNoTracking();
        if (_filter is not null) query = query.Where(_filter);

        var records = new List<PastRecord>();
        if (onlyKey is null || !onlyKey.Contains(null))
        {
            if (onlyKey is not null) query = Narrow(query, onlyKey!);
            await foreach (var stored in query.Select(_projection).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (_known.Compute(stored) is not { } known) continue;
                var key = _keys.Select(k => k.Compute(stored)).ToArray();
                if (key.Contains(null)) continue;
                records.Add(new PastRecord(known, key, ValuesOf(stored)));
            }
        }
        return new PastFollower(records, _statistics);
    }

    private object?[] ValuesOf(object?[] stored)
    {
        var values = new object?[_values.Count];
        for (var i = 0; i < values.Length; i++)
        {
            try
            {
                values[i] = Value(_values[i].Compute(stored), _statistics[i]);
            }
            catch (OverflowException overflow)
            {
                throw new InvalidOperationException($"The column '{Columns[i + 1]}' takes a past value that does not fit the type it is calculated in.", overflow);
            }
        }
        return values;
    }

    private IQueryable<TPast> Narrow(IQueryable<TPast> query, object?[] key)
    {
        for (var i = 0; i < _keys.Count; i++)
        {
            if (!_keys[i].Calculation.IsStoredValue) continue;
            var past = Expression.Parameter(typeof(TPast), "p");
            var side = _keys[i].Calculation.Reads[0].On(past);
            var type = Nullable.GetUnderlyingType(side.Type) ?? side.Type;
            if (!Narrowable.Contains(type) && !type.IsEnum) continue;
            query = query.Where(Expression.Lambda<Func<TPast, bool>>(Expression.Equal(side, QueryParameter.Of(key[i]!, side.Type)), past));
        }
        return query;
    }

    private static object? Value(object? value, PastStatistic statistic)
    {
        if (value is null || statistic == PastStatistic.Last) return value;
        var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        return double.IsFinite(number) ? number : null;
    }
}
