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

    /// <summary>Every stored value the dataset reads: for its columns, and for its filter. Each is a read.</summary>
    IReadOnlyList<EFDatasetRead> Reads { get; }

    IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadAsync(DbContext context, CancellationToken cancellationToken);
}

/// <summary>A stored value a dataset reads, and what it reads it as.</summary>
internal sealed record EFDatasetRead(EFPropertyPath Path, string Use);

internal sealed class EFDatasetPlan<TEntity> : IEFDatasetPlan where TEntity : class
{
    private readonly IReadOnlyList<Column> _columns;
    private readonly Expression<Func<TEntity, bool>>? _filter;
    private readonly Expression<Func<TEntity, object?[]>> _projection;

    public EFDatasetPlan(
        MLDatasetDefinition definition,
        IReadOnlyList<MLDatasetBuilder<TEntity>.ColumnBinding> columns,
        Expression<Func<TEntity, bool>>? filter)
    {
        Definition = definition;
        _filter = filter;

        // One projection of the stored values alone, each once: a property the dataset does not declare is never selected from the
        // database — not read and then left out — and no calculation is left to the engine.
        var stored = new List<EFPropertyPath>();
        _columns = columns.Select(c => new Column(c.Column, c.Calculation.Compute, c.Calculation.Reads.Select(Place).ToArray())).ToList();
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        _projection = Expression.Lambda<Func<TEntity, object?[]>>(
            Expression.NewArrayInit(typeof(object), stored.Select(p => Selected(p, parameter))), parameter);

        var reads = columns
            .SelectMany(c => c.Calculation.Reads.Select(p => new EFDatasetRead(p, c.Role == MLColumnRole.Label ? "label" : "feature")))
            .ToList();
        if (filter is not null)
        {
            var named = new FilterReads(filter.Parameters[0]);
            named.Visit(filter.Body);
            reads.AddRange(named.Paths.Select(p => new EFDatasetRead(p, "filter")));
        }
        Reads = reads.DistinctBy(r => (r.Path.Key, r.Use)).ToList();

        int Place(EFPropertyPath path)
        {
            var index = stored.FindIndex(p => p.Key == path.Key);
            if (index >= 0) return index;
            stored.Add(path);
            return stored.Count - 1;
        }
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

        await foreach (var stored in query.Select(_projection).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
            yield return Row(stored);
    }

    private Dictionary<string, object?> Row(object?[] stored)
    {
        var row = new Dictionary<string, object?>(_columns.Count, StringComparer.Ordinal);
        foreach (var column in _columns)
        {
            try
            {
                row[column.Name] = column.Compute(Array.ConvertAll(column.Places, i => stored[i]));
            }
            catch (OverflowException overflow)
            {
                throw new InvalidOperationException(
                    $"The column '{column.Name}' of dataset '{Definition.Name}' has a value that does not fit the type it is calculated in.", overflow);
            }
        }
        return row;
    }

    // A value behind a navigation may be missing even when its own type cannot be: selected as nullable, it arrives as null.
    private static Expression Selected(EFPropertyPath path, ParameterExpression entity)
    {
        var value = path.Via.Append(path.Property).Aggregate((Expression)entity, Expression.Property);
        if (path.Via.Count > 0 && value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null)
            value = Expression.Convert(value, typeof(Nullable<>).MakeGenericType(value.Type));
        return Expression.Convert(value, typeof(object));
    }

    private sealed record Column(string Name, Func<object?[], object?> Compute, int[] Places);
}
