using System.Linq.Expressions;

namespace Iyu.ML.EntityFrameworkCore;

/// <summary>
/// Says what is summed up from records that were already known when a row's question was asked: which records belong to the row,
/// when each became known, and what is taken of them.
/// </summary>
/// <remarks>
/// Only records known <b>before</b> the row's time count; one known at that very moment does not. A record that began earlier and
/// ended later was not known yet, so it does not count either — and neither does the row's own record, for the same reason.
/// </remarks>
/// <typeparam name="TEntity">The dataset's entity.</typeparam>
/// <typeparam name="TPast">The entity the past records are.</typeparam>
public sealed class MLPastBuilder<TEntity, TPast> where TEntity : class where TPast : class
{
    internal MLPastBuilder() { }

    internal List<(ColumnCalculation Row, ColumnCalculation Past)> Keys { get; } = [];

    internal List<(string Column, PastStatistic Statistic, ColumnCalculation Value)> Statistics { get; } = [];

    internal ColumnCalculation? Known { get; private set; }

    internal Type? KnownType { get; private set; }

    internal Expression<Func<TPast, bool>>? Filter { get; private set; }

    /// <summary>
    /// When a record became known: the moment its value was recorded or its outcome was final, not the moment it began. Required. A
    /// record without one was never known.
    /// </summary>
    /// <param name="time">A property or a calculation of the past record, of the same type as the dataset's <c>AsOf</c>.</param>
    /// <typeparam name="TTime">The time's type.</typeparam>
    /// <exception cref="ArgumentException">The expression is not allowed, or a time was already given.</exception>
    public MLPastBuilder<TEntity, TPast> KnownAt<TTime>(Expression<Func<TPast, TTime>> time)
    {
        ArgumentNullException.ThrowIfNull(time);
        if (Known is not null) throw new ArgumentException("When a past record became known is said once.", nameof(time));
        Known = ColumnCalculation.Of(time);
        KnownType = Nullable.GetUnderlyingType(typeof(TTime)) ?? typeof(TTime);
        return this;
    }

    /// <summary>
    /// A record belongs to a row when both sides are equal; called again, all of them have to be. A side without a value equals
    /// nothing. Texts are equal character by character, whatever the database's collation says.
    /// </summary>
    /// <param name="row">The row's side.</param>
    /// <param name="past">The past record's side.</param>
    /// <typeparam name="TKey">What is compared.</typeparam>
    /// <exception cref="ArgumentException">An expression is not allowed.</exception>
    public MLPastBuilder<TEntity, TPast> Same<TKey>(Expression<Func<TEntity, TKey>> row, Expression<Func<TPast, TKey>> past)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(past);
        Keys.Add((ColumnCalculation.Of(row), ColumnCalculation.Of(past)));
        return this;
    }

    /// <summary>Restricts the past records. A property it names is read, as in the dataset's own filter.</summary>
    /// <param name="predicate">Which records may count.</param>
    /// <exception cref="ArgumentException">The filter reads what cannot be named, or one was already given.</exception>
    public MLPastBuilder<TEntity, TPast> Where(Expression<Func<TPast, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (Filter is not null) throw new ArgumentException("The past records have one filter; combine the conditions with &&.", nameof(predicate));
        new FilterReads(predicate.Parameters[0]).Visit(predicate.Body);
        Filter = predicate;
        return this;
    }

    /// <summary>The mean of a number. Records without a value take no part, here and in the others; with none left the column has no value.</summary>
    /// <param name="value">A property or a calculation of the past record.</param>
    /// <param name="column">The column's name.</param>
    /// <typeparam name="TValue">A numeric type.</typeparam>
    public MLPastBuilder<TEntity, TPast> Mean<TValue>(Expression<Func<TPast, TValue>> value, string column) => Add(PastStatistic.Mean, value, column);

    /// <summary>The median of a number; of an even count, the middle of the two in the middle.</summary>
    /// <param name="value">A property or a calculation of the past record.</param>
    /// <param name="column">The column's name.</param>
    /// <typeparam name="TValue">A numeric type.</typeparam>
    public MLPastBuilder<TEntity, TPast> Median<TValue>(Expression<Func<TPast, TValue>> value, string column) => Add(PastStatistic.Median, value, column);

    /// <summary>The smallest of a number.</summary>
    /// <param name="value">A property or a calculation of the past record.</param>
    /// <param name="column">The column's name.</param>
    /// <typeparam name="TValue">A numeric type.</typeparam>
    public MLPastBuilder<TEntity, TPast> Min<TValue>(Expression<Func<TPast, TValue>> value, string column) => Add(PastStatistic.Min, value, column);

    /// <summary>The largest of a number.</summary>
    /// <param name="value">A property or a calculation of the past record.</param>
    /// <param name="column">The column's name.</param>
    /// <typeparam name="TValue">A numeric type.</typeparam>
    public MLPastBuilder<TEntity, TPast> Max<TValue>(Expression<Func<TPast, TValue>> value, string column) => Add(PastStatistic.Max, value, column);

    /// <summary>The value that became known last, of any type. Of several known at the same moment, the greatest.</summary>
    /// <param name="value">A property or a calculation of the past record.</param>
    /// <param name="column">The column's name.</param>
    /// <typeparam name="TValue">The value's type.</typeparam>
    public MLPastBuilder<TEntity, TPast> Last<TValue>(Expression<Func<TPast, TValue>> value, string column) => Add(PastStatistic.Last, value, column);

    private MLPastBuilder<TEntity, TPast> Add<TValue>(PastStatistic statistic, Expression<Func<TPast, TValue>> value, string column)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        if (statistic != PastStatistic.Last && !ColumnCalculation.IsArithmetic(typeof(TValue)))
            throw new ArgumentException($"The column '{column}' takes the {statistic.ToString().ToLowerInvariant()} of a {typeof(TValue).Name}, which is not a number.", nameof(value));
        Statistics.Add((column, statistic, ColumnCalculation.Of(value)));
        return this;
    }
}

internal enum PastStatistic { Mean, Median, Min, Max, Last }
