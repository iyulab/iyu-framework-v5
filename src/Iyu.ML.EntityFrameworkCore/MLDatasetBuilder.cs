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
    private readonly List<IEFPast> _pasts = [];
    private Expression<Func<TEntity, bool>>? _filter;
    private ColumnCalculation? _asOf;
    private Type? _asOfType;
    private Type? _pastType;
    private Type? _labelKnownType;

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
    /// Says when a row's label became known, which is often long after the question was asked: a model trained in between could not have
    /// learned from it, and <see cref="MLTimeSplit"/> then leaves the row out.
    /// </summary>
    /// <param name="time">A property or a calculation, as for <see cref="Feature{TValue}"/>, of the same type as <see cref="AsOf{TTime}"/>.</param>
    /// <param name="column">The column's name in the exported file. A property of the entity itself defaults to its own name; anything else needs one.</param>
    /// <typeparam name="TTime">The time's type.</typeparam>
    /// <exception cref="ArgumentException">The expression is not allowed in a column, has no name or another type than the row's time, or this was already said.</exception>
    public MLDatasetBuilder<TEntity> LabelKnownAt<TTime>(Expression<Func<TEntity, TTime>> time, string? column = null)
    {
        if (_labelKnownType is not null) throw new ArgumentException("When the label became known is said once.", nameof(time));
        Add(time, column, MLColumnRole.LabelKnownAt);
        _labelKnownType = Nullable.GetUnderlyingType(typeof(TTime)) ?? typeof(TTime);
        RefuseWrongTime();
        return this;
    }

    /// <summary>
    /// Says which rows belong together, such as the order they are lines of, so that <see cref="MLTimeSplit"/> does not test on a group the
    /// model learned from. The column is in the file and is not an input; to use the value as one too, add it as a feature under
    /// another name.
    /// </summary>
    /// <param name="value">A property or a calculation, as for <see cref="Feature{TValue}"/>.</param>
    /// <param name="column">The column's name in the exported file. A property of the entity itself defaults to its own name; anything else needs one.</param>
    /// <typeparam name="TValue">The column's type.</typeparam>
    /// <exception cref="ArgumentException">The expression is not allowed in a column, has no name or gives away the answer, or a group was already given.</exception>
    public MLDatasetBuilder<TEntity> Group<TValue>(Expression<Func<TEntity, TValue>> value, string? column = null)
    {
        if (_columns.Any(c => c.Role == MLColumnRole.Group))
            throw new ArgumentException("A dataset has at most one group column.", nameof(value));
        return Add(value, column, MLColumnRole.Group);
    }

    /// <summary>
    /// Adds a column that tells which record a row is, so an answer finds its way back to it. It is in the file and is not an input. A
    /// dataset may have several.
    /// </summary>
    /// <param name="value">A property or a calculation, as for <see cref="Feature{TValue}"/>.</param>
    /// <param name="column">The column's name in the exported file. A property of the entity itself defaults to its own name; anything else needs one.</param>
    /// <typeparam name="TValue">The column's type.</typeparam>
    /// <exception cref="ArgumentException">The expression is not allowed in a column, has no name, or gives away the answer.</exception>
    public MLDatasetBuilder<TEntity> Key<TValue>(Expression<Func<TEntity, TValue>> value, string? column = null) =>
        Add(value, column, MLColumnRole.Key);

    /// <summary>
    /// Says at which moment a row's question was asked, or would have been: what was known before it may be used to answer, and
    /// nothing later. Required by <see cref="Past{TPast}"/>. It is a column of the file and not an input; to use the time or a part of
    /// it as one, add that as a feature under another name.
    /// </summary>
    /// <param name="time">A property of the entity itself of type <see cref="DateTime"/>, <see cref="DateTimeOffset"/> or <see cref="DateOnly"/>.</param>
    /// <param name="column">The column's name in the exported file; the property's own when not given.</param>
    /// <typeparam name="TTime">The time's type.</typeparam>
    /// <exception cref="ArgumentException">The expression is not such a property or is the answer, or a time was already given.</exception>
    public MLDatasetBuilder<TEntity> AsOf<TTime>(Expression<Func<TEntity, TTime>> time, string? column = null)
    {
        ArgumentNullException.ThrowIfNull(time);
        if (_asOf is not null) throw new ArgumentException("A row has one time.", nameof(time));
        var type = Nullable.GetUnderlyingType(typeof(TTime)) ?? typeof(TTime);
        var calculation = ColumnCalculation.Of(time);
        if (calculation is not { IsStoredValue: true, Reads: [{ Via.Count: 0 }] } || (type != typeof(DateTime) && type != typeof(DateTimeOffset) && type != typeof(DateOnly)))
            throw new ArgumentException("A row's time is a date or time property of the entity itself, such as e => e.StartedAt.", nameof(time));
        Add(time, column, MLColumnRole.Time);
        (_asOf, _asOfType) = (calculation, type);
        RefuseWrongTime();
        return this;
    }

    /// <summary>
    /// Adds columns that sum up what was already known at the row's time: how many records there were, and what <paramref name="configure"/>
    /// takes of them. The records are chosen by when they became known, so the answer cannot leak in from a record that was still
    /// open — which a column written as a nested query would not notice.
    /// </summary>
    /// <param name="countColumn">The column for the number of records; a median of two is not a median of two hundred, and the model should see which it is.</param>
    /// <param name="configure">Says when a record became known, which records belong to a row, and the statistics.</param>
    /// <typeparam name="TPast">The entity the records are; it may be the dataset's own.</typeparam>
    /// <remarks>
    /// Reading the dataset holds the needed values of all past records in memory at once. A row whose time has no value has none in
    /// these columns.
    /// </remarks>
    /// <exception cref="ArgumentException">There is no <c>KnownAt</c>, no <c>Same</c>, or the time's type is not the one of <see cref="AsOf{TTime}"/>.</exception>
    public MLDatasetBuilder<TEntity> Past<TPast>(string countColumn, Action<MLPastBuilder<TEntity, TPast>> configure) where TPast : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(countColumn);
        ArgumentNullException.ThrowIfNull(configure);
        var past = new MLPastBuilder<TEntity, TPast>();
        configure(past);
        if (past.Known is null)
            throw new ArgumentException($"Say with KnownAt when a {typeof(TPast).Name} became known; without it a value from after the row's time could be used.", nameof(configure));
        if (past.Keys.Count == 0)
            throw new ArgumentException($"Say with Same which {typeof(TPast).Name} records belong to a row.", nameof(configure));
        if (_pastType is not null && _pastType != past.KnownType)
            throw new ArgumentException("Every KnownAt of a dataset has the type of its AsOf.", nameof(configure));
        _pastType = past.KnownType;
        RefuseWrongTime();

        var declared = new EFPast<TPast>(countColumn, past.Known, past.Filter, past.Keys, past.Statistics);
        for (var place = 0; place < declared.Columns.Count; place++)
            _columns.Add(new ColumnBinding(declared.Columns[place], MLColumnRole.Feature, null, null, (_pasts.Count, place)));
        _pasts.Add(declared);
        return this;
    }

    private void RefuseWrongTime()
    {
        if (_asOfType is not null && _pastType is not null && _asOfType != _pastType)
            throw new ArgumentException($"KnownAt is a {_pastType.Name} and AsOf a {_asOfType.Name}; which came first is only certain when both have the same type.");
        if (_asOfType is not null && _labelKnownType is not null && _asOfType != _labelKnownType)
            throw new ArgumentException($"LabelKnownAt is a {_labelKnownType.Name} and AsOf a {_asOfType.Name}; which came first is only certain when both have the same type.");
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
        if (_pasts.Count > 0 && _asOf is null)
            throw new ArgumentException($"Dataset '{name}' uses past values, so say with AsOf at which moment each row's question was asked.");
        return new EFDatasetPlan<TEntity>(definition, _columns, _asOf, _pasts, _filter);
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
        foreach (var other in _columns.Where(c => c.Calculation is not null))
        {
            if (IsLearned(added) && IsLearned(other)
                && calculation.IsStoredValue && other.Calculation!.IsStoredValue && calculation.Reads[0].Key == other.Calculation.Reads[0].Key)
                throw new ArgumentException($"The property '{calculation.Reads[0].Key}' is already a column of this dataset; the same value as both an input and the answer would leak the answer.", nameof(value));
            // When the answer became known may well be the answer itself. Any other column goes into a prediction's input, where the answer has no place.
            if ((added.Role == MLColumnRole.Label) != (other.Role == MLColumnRole.Label) && added.Role != MLColumnRole.LabelKnownAt && other.Role != MLColumnRole.LabelKnownAt)
                RefuseLeak(added.Role == MLColumnRole.Label ? added : other, added.Role == MLColumnRole.Label ? other : added);
        }
        _columns.Add(added);
        return this;
    }

    private static bool IsLearned(ColumnBinding column) => column.Role is MLColumnRole.Feature or MLColumnRole.Label;

    private static void RefuseLeak(ColumnBinding label, ColumnBinding other)
    {
        if (label.Calculation!.IsStoredValue && other.Calculation!.Reads.Any(r => r.Key == label.Calculation.Reads[0].Key))
            throw new ArgumentException($"The column '{other.Column}' reads '{label.Calculation.Reads[0].Key}', which is the answer.", "value");
        if (ExpressionEqualityComparer.Instance.Equals(
                label.Declared!.Body, new ParameterReplacer(other.Declared!.Parameters[0], label.Declared.Parameters[0]).Visit(other.Declared.Body)))
            throw new ArgumentException($"The column '{other.Column}' is calculated the same way as the answer.", "value");
    }

    /// <summary>A column: calculated from the row, or — when <c>Past</c> says which look at the past and which of its values — known from earlier records.</summary>
    internal sealed record ColumnBinding(
        string Column, MLColumnRole Role, ColumnCalculation? Calculation, LambdaExpression? Declared, (int Past, int Place)? Past = null);

    private sealed class ParameterReplacer(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
