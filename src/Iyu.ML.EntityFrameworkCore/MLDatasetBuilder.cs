using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;

namespace Iyu.ML.EntityFrameworkCore;

/// <summary>
/// Says what makes up one dataset: the inputs, the answer, and which rows. The columns are written as lambdas over an entity
/// and the entities it refers to, so a rename in the entity breaks the declaration at compile time instead of at the first export.
/// </summary>
/// <typeparam name="TEntity">The entity the dataset is read from.</typeparam>
public sealed class MLDatasetBuilder<TEntity> where TEntity : class
{
    private readonly List<ColumnBinding> _columns = [];
    private Expression<Func<TEntity, bool>>? _filter;

    /// <summary>Adds an input column.</summary>
    /// <param name="value">
    /// A property of the entity (<c>e =&gt; e.Temperature</c>), a property of an entity it refers to (<c>e =&gt; e.Machine.Age</c>), or a
    /// calculation of such properties (<c>e =&gt; (e.EndedAt - e.StartedAt).TotalMinutes / e.Quantity</c>) with arithmetic, comparisons,
    /// <c>?:</c>, <c>??</c>, fixed values and the parts of a date or a duration. A calculation runs in the application, not in the database.
    /// Where a property it uses has no value, the column has none, unless <c>??</c> or a test for <c>null</c> says otherwise; a
    /// division by zero has none either.
    /// </param>
    /// <param name="column">The column's name in the exported file. A property of the entity itself defaults to its own name; anything else needs one.</param>
    /// <typeparam name="TValue">The column's type.</typeparam>
    /// <exception cref="ArgumentException">The expression is not allowed in a column, has no name, or gives away the answer.</exception>
    public MLDatasetBuilder<TEntity> Feature<TValue>(Expression<Func<TEntity, TValue>> value, string? column = null) =>
        Add(value, column, MLColumnRole.Feature);

    /// <summary>Adds the column holding the true answer. A dataset has at most one.</summary>
    /// <param name="value">A property or a calculation, as for <see cref="Feature{TValue}"/>.</param>
    /// <param name="column">The column's name in the exported file. A property of the entity itself defaults to its own name; anything else needs one.</param>
    /// <typeparam name="TValue">The column's type.</typeparam>
    /// <exception cref="ArgumentException">The expression is not allowed in a column, has no name, an input reads it, or a label was already given.</exception>
    /// <remarks>
    /// An input that reads the label's own property is refused. When the label is a calculation, an input may share a property with it —
    /// the hour a job started is an honest input for how long it took — so what the shared property gives away is the author's to judge.
    /// </remarks>
    public MLDatasetBuilder<TEntity> Label<TValue>(Expression<Func<TEntity, TValue>> value, string? column = null)
    {
        if (_columns.Any(c => c.Role == MLColumnRole.Label))
            throw new ArgumentException("A dataset has at most one label column.", nameof(value));
        return Add(value, column, MLColumnRole.Label);
    }

    /// <summary>
    /// Restricts the rows. A filter reads the properties it names, so a property the host's read policies guard cannot
    /// appear in it any more than in a column. Called again, the predicates are combined with AND.
    /// </summary>
    /// <param name="predicate">Which rows belong to the dataset.</param>
    public MLDatasetBuilder<TEntity> Where(Expression<Func<TEntity, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        new FilterReads(predicate.Parameters[0]).Visit(predicate.Body); // refuses a filter whose reads cannot be named
        _filter = _filter is null
            ? predicate
            : Expression.Lambda<Func<TEntity, bool>>(
                Expression.AndAlso(_filter.Body, new ParameterReplacer(predicate.Parameters[0], _filter.Parameters[0]).Visit(predicate.Body)),
                _filter.Parameters);
        return this;
    }

    internal EFDatasetPlan<TEntity> Build(string name)
    {
        var definition = new MLDatasetDefinition(name, _columns.Select(c => new MLColumn(c.Column, c.Role)));
        return new EFDatasetPlan<TEntity>(definition, _columns, _filter);
    }

    private MLDatasetBuilder<TEntity> Add<TValue>(Expression<Func<TEntity, TValue>> value, string? column, MLColumnRole role)
    {
        ArgumentNullException.ThrowIfNull(value);
        ColumnCalculation calculation;
        try
        {
            calculation = ColumnCalculation.Of(value);
        }
        catch (ArgumentException refusal)
        {
            throw new ArgumentException(refusal.Message, nameof(value), refusal);
        }

        var name = column;
        if (string.IsNullOrWhiteSpace(name))
            name = calculation is { IsStoredValue: true, Reads: [{ Via.Count: 0 } own] }
                ? own.Property.Name
                : throw new ArgumentException($"The column '{value.Body}' needs a name: only a property of the entity itself can lend it its own.", nameof(column));

        var added = new ColumnBinding(name, role, calculation, value);
        foreach (var other in _columns)
        {
            if (calculation.IsStoredValue && other.Calculation.IsStoredValue && calculation.Reads[0].Key == other.Calculation.Reads[0].Key)
                throw new ArgumentException($"The property '{calculation.Reads[0].Key}' is already a column of this dataset; the same value as both an input and the answer would leak the answer.", nameof(value));
            if (added.Role != other.Role)
                RefuseLeak(added.Role == MLColumnRole.Label ? added : other, added.Role == MLColumnRole.Label ? other : added);
        }
        _columns.Add(added);
        return this;
    }

    private static void RefuseLeak(ColumnBinding label, ColumnBinding feature)
    {
        if (label.Calculation.IsStoredValue && feature.Calculation.Reads.Any(r => r.Key == label.Calculation.Reads[0].Key))
            throw new ArgumentException($"The input '{feature.Column}' reads '{label.Calculation.Reads[0].Key}', which is the answer.", "value");
        if (ExpressionEqualityComparer.Instance.Equals(
                label.Declared.Body, new ParameterReplacer(feature.Declared.Parameters[0], label.Declared.Parameters[0]).Visit(feature.Declared.Body)))
            throw new ArgumentException($"The input '{feature.Column}' is calculated the same way as the answer.", "value");
    }

    internal sealed record ColumnBinding(string Column, MLColumnRole Role, ColumnCalculation Calculation, LambdaExpression Declared);

    private sealed class ParameterReplacer(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
