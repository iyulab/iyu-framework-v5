using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Iyu.ML.EntityFrameworkCore;

/// <summary>One declared dataset in the form the source reads it, without the entity type showing.</summary>
internal interface IEFDatasetPlan
{
    MLDatasetDefinition Definition { get; }

    /// <summary>The entity the rows come from.</summary>
    Type EntityType { get; }

    /// <summary>Every stored value the dataset reads: for its columns, its time, its looks at the past and its filter. Each is a read.</summary>
    IReadOnlyList<EFDatasetRead> Reads { get; }

    IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadAsync(DbContext context, CancellationToken cancellationToken);

    /// <summary>Refuses a subject no input can be made from. Needs no database.</summary>
    void CheckSubject(object subject);

    Task<IReadOnlyDictionary<string, object?>> InputAsync(DbContext context, object subject, CancellationToken cancellationToken);
}

/// <summary>A stored value a dataset reads, the entity its path starts at, and what it is read as.</summary>
internal sealed record EFDatasetRead(Type Root, EFPropertyPath Path, string Use);

internal sealed class EFDatasetPlan<TEntity> : IEFDatasetPlan where TEntity : class
{
    private readonly StoredValues<TEntity> _stored = new();
    private readonly IReadOnlyList<Column> _columns;
    private readonly IReadOnlyList<Past> _pasts;
    private readonly ColumnCalculation? _asOf;
    private readonly int _asOfPlace;
    private readonly Expression<Func<TEntity, bool>>? _filter;
    private readonly Expression<Func<TEntity, object?[]>> _projection;

    public EFDatasetPlan(
        MLDatasetDefinition definition,
        IReadOnlyList<MLDatasetBuilder<TEntity>.ColumnBinding> columns,
        ColumnCalculation? asOf,
        IReadOnlyList<IEFPast> pasts,
        Expression<Func<TEntity, bool>>? filter)
    {
        Definition = definition;
        _filter = filter;
        _asOf = asOf;

        _columns = columns.Select(c => new Column(
            c.Column, c.Role is MLColumnRole.Label or MLColumnRole.LabelKnownAt,
            c.Calculation is null ? null : new PlacedCalculation(c.Calculation, _stored.Place(c.Calculation)),
            c.Past)).ToList();
        _asOfPlace = asOf is null ? -1 : _stored.Place(asOf)[0];
        _pasts = pasts.Select(p => new Past(p, p.RowKeys.Select(k => new PlacedCalculation(k, _stored.Place(k))).ToList())).ToList();
        _projection = _stored.Projection();

        var reads = columns.Where(c => c.Calculation is not null)
            .SelectMany(c => c.Calculation!.Reads.Select(p => Own(p, UseOf(c.Role)))).ToList();
        reads.AddRange(pasts.SelectMany(p => p.RowKeys).SelectMany(k => k.Reads).Select(p => Own(p, "key of past values")));
        reads.AddRange(pasts.SelectMany(p => p.Reads));
        if (filter is not null)
        {
            var named = new FilterReads(filter.Parameters[0]);
            named.Visit(filter.Body);
            reads.AddRange(named.Paths.Select(p => Own(p, "filter")));
        }
        Reads = reads.DistinctBy(r => (r.Root, r.Path.Key, r.Use)).ToList();

        static string UseOf(MLColumnRole role) => role switch
        {
            MLColumnRole.Label => "label",
            MLColumnRole.Time => "row's time",
            MLColumnRole.Group => "group",
            MLColumnRole.Key => "key",
            MLColumnRole.LabelKnownAt => "time the label became known",
            _ => "feature",
        };

        static EFDatasetRead Own(EFPropertyPath path, string use) => new(typeof(TEntity), path, use);
    }

    public MLDatasetDefinition Definition { get; }

    public Type EntityType => typeof(TEntity);

    public IReadOnlyList<EFDatasetRead> Reads { get; }

    public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadAsync(
        DbContext context, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        IQueryable<TEntity> query = context.Set<TEntity>().AsNoTracking();
        if (_filter is not null)
            query = query.Where(_filter);

        // The past is held in memory and the rows go by in the order of their time, so each record is taken in once however many
        // rows ask about it.
        var followers = new List<PastFollower>(_pasts.Count);
        foreach (var past in _pasts)
            followers.Add(await past.Declared.LoadAsync(context, onlyKey: null, cancellationToken).ConfigureAwait(false));
        if (_pasts.Count > 0)
            query = InOrder(query, _asOf!.Reads[0]);

        await foreach (var stored in query.Select(_projection).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
            yield return Row(stored, followers, withAnswer: true);
    }

    public void CheckSubject(object subject)
    {
        if (subject is not TEntity)
            throw new ArgumentException($"Dataset '{Definition.Name}' is made of {typeof(TEntity).Name}, not of {subject.GetType().Name}.", nameof(subject));
        if (_asOf is null) return;
        var time = _asOf.Reads[0].Property.GetValue(subject);
        if (time is null || time.Equals(Activator.CreateInstance(time.GetType())))
            throw new ArgumentException($"Set {typeof(TEntity).Name}.{_asOf.Reads[0].Property.Name}: it says at which moment the question is asked, and what counts as known depends on it.", nameof(subject));
    }

    public async Task<IReadOnlyDictionary<string, object?>> InputAsync(DbContext context, object subject, CancellationToken cancellationToken)
    {
        // The answer's own values are left out: it is what will be predicted.
        var needed = _columns.Where(c => !c.IsAnswer && c.Own is not null).SelectMany(c => c.Own!.Places)
            .Concat(_pasts.SelectMany(p => p.Keys).SelectMany(k => k.Places)).ToHashSet();
        if (_asOf is not null) needed.Add(_asOfPlace);

        var stored = await SubjectValues.ReadAsync(context, typeof(TEntity), subject, _stored.Paths, needed, cancellationToken).ConfigureAwait(false);
        var followers = new List<PastFollower>(_pasts.Count);
        foreach (var past in _pasts)
        {
            var key = past.Keys.Select(k => k.Compute(stored)).ToArray();
            followers.Add(await past.Declared.LoadAsync(context, key, cancellationToken).ConfigureAwait(false));
        }
        return Row(stored, followers, withAnswer: false);
    }

    private Dictionary<string, object?> Row(object?[] stored, List<PastFollower> followers, bool withAnswer)
    {
        var known = new object?[_pasts.Count][];
        for (var i = 0; i < _pasts.Count; i++)
            known[i] = stored[_asOfPlace] is { } moment
                ? followers[i].Before(moment, _pasts[i].Keys.Select(k => k.Compute(stored)).ToArray())
                : followers[i].Unknown();

        var row = new Dictionary<string, object?>(_columns.Count, StringComparer.Ordinal);
        foreach (var column in _columns)
        {
            if (column.IsAnswer && !withAnswer) continue;
            try
            {
                row[column.Name] = column.Own is { } own ? own.Compute(stored) : known[column.Past!.Value.Past][column.Past.Value.Place];
            }
            catch (OverflowException overflow)
            {
                throw new InvalidOperationException(
                    $"The column '{column.Name}' of dataset '{Definition.Name}' has a value that does not fit the type it is calculated in.", overflow);
            }
        }
        return row;
    }

    private static IQueryable<TEntity> InOrder(IQueryable<TEntity> query, EFPropertyPath time)
    {
        var entity = Expression.Parameter(typeof(TEntity), "e");
        var key = time.On(entity);
        return query.Provider.CreateQuery<TEntity>(Expression.Call(
            typeof(Queryable), nameof(Queryable.OrderBy), [typeof(TEntity), key.Type], query.Expression, Expression.Quote(Expression.Lambda(key, entity))));
    }

    /// <summary>A column; <c>IsAnswer</c> for the label and for when it became known, as neither is there when the question is asked.</summary>
    private sealed record Column(string Name, bool IsAnswer, PlacedCalculation? Own, (int Past, int Place)? Past);

    private sealed record Past(IEFPast Declared, IReadOnlyList<PlacedCalculation> Keys);
}
