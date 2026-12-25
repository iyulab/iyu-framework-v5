using System.Linq.Expressions;

namespace Iyu.ML.EntityFrameworkCore;

/// <summary>
/// The stored values one query selects, each once. A property nothing asked for is never selected from the database — not read
/// and then left out — and no calculation is left to the engine.
/// </summary>
internal sealed class StoredValues<TEntity>
{
    private readonly List<EFPropertyPath> _paths = [];

    public IReadOnlyList<EFPropertyPath> Paths => _paths;

    /// <summary>Where in the selected array each value a calculation reads will be.</summary>
    public int[] Place(ColumnCalculation calculation) => calculation.Reads.Select(Place).ToArray();

    private int Place(EFPropertyPath path)
    {
        var index = _paths.FindIndex(p => p.Key == path.Key);
        if (index >= 0) return index;
        _paths.Add(path);
        return _paths.Count - 1;
    }

    public Expression<Func<TEntity, object?[]>> Projection()
    {
        var entity = Expression.Parameter(typeof(TEntity), "e");
        return Expression.Lambda<Func<TEntity, object?[]>>(
            Expression.NewArrayInit(typeof(object), _paths.Select(p => Expression.Convert(p.On(entity), typeof(object)))), entity);
    }
}

/// <summary>A value in a query as the engine's parameter, so the engine sees one text whatever the value is.</summary>
internal static class QueryParameter
{
    public static Expression Of(object value, Type type)
    {
        var held = Activator.CreateInstance(typeof(Held<>).MakeGenericType(value.GetType()), value)!;
        return Expression.Convert(Expression.Property(Expression.Constant(held), nameof(Held<int>.Value)), type);
    }

    private sealed class Held<T>(T value)
    {
        public T Value { get; } = value;
    }
}

/// <summary>A calculation, and where its stored values are in the selected array.</summary>
internal sealed record PlacedCalculation(ColumnCalculation Calculation, int[] Places)
{
    public object? Compute(object?[] stored) => Calculation.Compute(Array.ConvertAll(Places, i => stored[i]));
}
