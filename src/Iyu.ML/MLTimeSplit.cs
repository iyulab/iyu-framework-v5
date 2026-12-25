namespace Iyu.ML;

/// <summary>
/// The rows of a dataset as they stood at one moment: what a model trained then could have learned from, and what it would have been
/// asked afterwards. A score on the second part is a score at foretelling; one on rows picked at random is not, because the model has
/// then seen what came after them.
/// </summary>
/// <remarks>
/// Three kinds of rows are in neither part, and how many is said, because a score on what is left is only as good as what was left out.
/// </remarks>
public sealed class MLTimeSplit
{
    private MLTimeSplit(IReadOnlyList<IReadOnlyDictionary<string, object?>> training, IReadOnlyList<IReadOnlyDictionary<string, object?>> test)
    {
        Training = training;
        Test = test;
    }

    /// <summary>The rows asked before the moment whose label, when the dataset says when it became known, was known before it too. In the order they came.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Training { get; }

    /// <summary>The rows asked at the moment or later, except those of a group in <see cref="Training"/>. In the order they came.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Test { get; }

    /// <summary>Rows asked before the moment and left out because their label was not known yet.</summary>
    public int LabelNotKnownYet { get; private init; }

    /// <summary>Rows asked at the moment or later and left out because their group is in <see cref="Training"/>.</summary>
    public int GroupInTraining { get; private init; }

    /// <summary>Rows left out because they have no time.</summary>
    public int WithoutTime { get; private init; }

    /// <summary>Splits rows at a moment.</summary>
    /// <param name="definition">The dataset's definition. It needs a time column; its group and label-known-at columns are used when it has them.</param>
    /// <param name="rows">The rows, as <see cref="IMLDatasetSource.ReadAsync"/> returns them.</param>
    /// <param name="moment">When the model would have been trained, in the type of the time column.</param>
    /// <typeparam name="TTime"><see cref="DateTime"/>, <see cref="DateTimeOffset"/> or <see cref="DateOnly"/>.</typeparam>
    /// <remarks>
    /// Without a label-known-at column every row asked before the moment is learned from, including one whose answer came later. A row
    /// without a group belongs to none.
    /// </remarks>
    /// <exception cref="ArgumentException">The dataset has no time column, or a time in a row is of another type than <paramref name="moment"/>, or local where the other is UTC.</exception>
    public static MLTimeSplit At<TTime>(MLDatasetDefinition definition, IEnumerable<IReadOnlyDictionary<string, object?>> rows, TTime moment)
        where TTime : struct, IComparable<TTime>
    {
        ArgumentNullException.ThrowIfNull(rows);
        var parts = new Parts<TTime>(definition, moment);
        foreach (var row in rows)
            parts.Add(row);
        return parts.Split();
    }

    /// <summary>The asynchronous <see cref="At{TTime}"/>.</summary>
    /// <param name="definition">The dataset's definition.</param>
    /// <param name="rows">The rows, as <see cref="IMLDatasetSource.ReadAsync"/> returns them.</param>
    /// <param name="moment">When the model would have been trained, in the type of the time column.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <typeparam name="TTime"><see cref="DateTime"/>, <see cref="DateTimeOffset"/> or <see cref="DateOnly"/>.</typeparam>
    public static async ValueTask<MLTimeSplit> AtAsync<TTime>(
        MLDatasetDefinition definition, IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows, TTime moment, CancellationToken cancellationToken = default)
        where TTime : struct, IComparable<TTime>
    {
        ArgumentNullException.ThrowIfNull(rows);
        var parts = new Parts<TTime>(definition, moment);
        await foreach (var row in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
            parts.Add(row);
        return parts.Split();
    }

    private sealed class Parts<TTime> where TTime : struct, IComparable<TTime>
    {
        private readonly string _time;
        private readonly string? _group;
        private readonly string? _labelKnownAt;
        private readonly TTime _moment;
        private readonly List<IReadOnlyDictionary<string, object?>> _training = [];
        private readonly List<IReadOnlyDictionary<string, object?>> _later = [];
        private int _labelNotKnownYet;
        private int _withoutTime;

        public Parts(MLDatasetDefinition definition, TTime moment)
        {
            ArgumentNullException.ThrowIfNull(definition);
            _time = definition.Time
                ?? throw new ArgumentException($"Dataset '{definition.Name}' has no time column, so which rows came first is not known.", nameof(definition));
            _group = definition.Group;
            _labelKnownAt = definition.LabelKnownAt;
            _moment = moment;
        }

        public void Add(IReadOnlyDictionary<string, object?> row)
        {
            if (IsBefore(row, _time) is not { } before)
                _withoutTime++;
            else if (!before)
                _later.Add(row);
            else if (_labelKnownAt is not null && IsBefore(row, _labelKnownAt) is not true)
                _labelNotKnownYet++;
            else
                _training.Add(row);
        }

        public MLTimeSplit Split()
        {
            var learned = _training.Select(GroupOf).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var test = _later.Where(r => GroupOf(r) is not { } group || !learned.Contains(group)).ToList();
            return new MLTimeSplit(_training, test)
            {
                LabelNotKnownYet = _labelNotKnownYet,
                GroupInTraining = _later.Count - test.Count,
                WithoutTime = _withoutTime,
            };
        }

        private string? GroupOf(IReadOnlyDictionary<string, object?> row) =>
            _group is not null && row.TryGetValue(_group, out var group) && group is not null ? MLCsv.Format(group) : null;

        private bool? IsBefore(IReadOnlyDictionary<string, object?> row, string column)
        {
            if (!row.TryGetValue(column, out var value) || value is null)
                return null;
            if (value is not TTime time)
                throw new ArgumentException($"Column '{column}' holds a {value.GetType().Name} and the rows are split at a {typeof(TTime).Name}; give the moment in the column's type.", nameof(row));
            // Their ticks cannot be compared, and a comparison that did would be hours off without a word.
            if (time is DateTime { Kind: not DateTimeKind.Unspecified } a && _moment is DateTime { Kind: not DateTimeKind.Unspecified } b && a.Kind != b.Kind)
                throw new ArgumentException($"Column '{column}' holds a {(a.Kind == DateTimeKind.Utc ? "UTC" : "local")} time and the rows are split at a {(b.Kind == DateTimeKind.Utc ? "UTC" : "local")} one.", nameof(row));
            return time.CompareTo(_moment) < 0;
        }
    }
}
