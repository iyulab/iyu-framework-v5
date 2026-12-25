using System.Globalization;

namespace Iyu.ML;

/// <summary>
/// The answer someone who knows the records would give without a model: what this kind of thing usually came to. It is the median
/// (regression) or the most frequent label (classification) of the fitted rows that share some of the inputs, and where too few of them
/// do, of those that share fewer. A model has to beat this one, not <see cref="ConstantBaseline"/>, to be worth its upkeep.
/// </summary>
/// <remarks>
/// <para>
/// The levels are tried in the order they are given, for example item and step together and then the step alone; after the last one come
/// all rows. A level answers when the row has a value for each of its columns and at least the asked-for number of fitted rows share them.
/// Which level answered, and from how many rows, is in the stamp's notes under <see cref="GroupedByNote"/> and <see cref="RowsNote"/>.
/// </para>
/// <para>
/// It is fitted once and then answers from memory. Rows with no label are left out of the fit.
/// </para>
/// </remarks>
public sealed class GroupedBaseline : IMLPredictor
{
    /// <summary>The note naming the columns of the level that answered, separated by a comma and a space; empty when it was all rows.</summary>
    public const string GroupedByNote = "groupedBy";

    /// <summary>The note saying how many fitted rows the answer was taken from.</summary>
    public const string RowsNote = "rows";

    private readonly Level[] _levels;

    private GroupedBaseline(string modelName, string version, string task, Level[] levels, long rows)
    {
        ModelName = modelName;
        Version = version;
        Task = task;
        _levels = levels;
        Rows = rows;
    }

    /// <summary>The name this baseline answers to.</summary>
    public string ModelName { get; }

    /// <summary>The version it stamps on its answers.</summary>
    public string Version { get; }

    /// <summary>Either <see cref="MLTasks.Classification"/> or <see cref="MLTasks.Regression"/>.</summary>
    public string Task { get; }

    /// <summary>How many rows with a label the fit used.</summary>
    public long Rows { get; }

    /// <summary>Fits the median of the label for each group, with an interval where a group has enough rows for an honest one.</summary>
    /// <param name="modelName">The name it will answer to.</param>
    /// <param name="version">The version it will stamp.</param>
    /// <param name="definition">The dataset's definition; its label column and the levels' columns are read.</param>
    /// <param name="rows">The rows to fit from.</param>
    /// <param name="levels">The feature columns rows have to share, the most particular level first.</param>
    /// <param name="minimumRows">How many rows a group needs before it answers; the last resort, all rows, needs one.</param>
    /// <param name="coverage">
    /// The share of true values the interval should hold, or <c>null</c> for no interval. An interval of 0.8 takes nine rows, one of 0.9
    /// nineteen; an answer from fewer has none.
    /// </param>
    /// <exception cref="ArgumentException">The dataset has no label column, a level is empty, repeated or names what is not a feature, a name is empty, or a label is not a number.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimumRows"/> is below 1, or <paramref name="coverage"/> is not between 0 and 1.</exception>
    /// <exception cref="InvalidOperationException">No row carries a label.</exception>
    public static GroupedBaseline FitRegression(
        string modelName, string version, MLDatasetDefinition definition, IEnumerable<IReadOnlyDictionary<string, object?>> rows,
        IReadOnlyList<IReadOnlyList<string>> levels, int minimumRows, double? coverage = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var fit = Fit.Regression(modelName, version, definition, levels, minimumRows, coverage);
        foreach (var row in rows)
            fit.Add(row);
        return fit.Build();
    }

    /// <summary>The asynchronous <see cref="FitRegression"/>.</summary>
    /// <param name="modelName">The name it will answer to.</param>
    /// <param name="version">The version it will stamp.</param>
    /// <param name="definition">The dataset's definition; its label column and the levels' columns are read.</param>
    /// <param name="rows">The rows to fit from.</param>
    /// <param name="levels">The feature columns rows have to share, the most particular level first.</param>
    /// <param name="minimumRows">How many rows a group needs before it answers.</param>
    /// <param name="coverage">The share of true values the interval should hold, or <c>null</c> for no interval.</param>
    /// <param name="cancellationToken">Cancels the fit.</param>
    public static async ValueTask<GroupedBaseline> FitRegressionAsync(
        string modelName, string version, MLDatasetDefinition definition, IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows,
        IReadOnlyList<IReadOnlyList<string>> levels, int minimumRows, double? coverage = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var fit = Fit.Regression(modelName, version, definition, levels, minimumRows, coverage);
        await foreach (var row in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
            fit.Add(row);
        return fit.Build();
    }

    /// <summary>
    /// Fits the most frequent label for each group; the confidence is its share of the group's rows. Ties go to the label that sorts first.
    /// </summary>
    /// <param name="modelName">The name it will answer to.</param>
    /// <param name="version">The version it will stamp.</param>
    /// <param name="definition">The dataset's definition; its label column and the levels' columns are read.</param>
    /// <param name="rows">The rows to fit from.</param>
    /// <param name="levels">The feature columns rows have to share, the most particular level first.</param>
    /// <param name="minimumRows">How many rows a group needs before it answers; the last resort, all rows, needs one.</param>
    /// <exception cref="ArgumentException">The dataset has no label column, a level is empty, repeated or names what is not a feature, or a name is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimumRows"/> is below 1.</exception>
    /// <exception cref="InvalidOperationException">No row carries a label.</exception>
    public static GroupedBaseline FitClassification(
        string modelName, string version, MLDatasetDefinition definition, IEnumerable<IReadOnlyDictionary<string, object?>> rows,
        IReadOnlyList<IReadOnlyList<string>> levels, int minimumRows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var fit = Fit.Classification(modelName, version, definition, levels, minimumRows);
        foreach (var row in rows)
            fit.Add(row);
        return fit.Build();
    }

    /// <summary>The asynchronous <see cref="FitClassification"/>.</summary>
    /// <param name="modelName">The name it will answer to.</param>
    /// <param name="version">The version it will stamp.</param>
    /// <param name="definition">The dataset's definition; its label column and the levels' columns are read.</param>
    /// <param name="rows">The rows to fit from.</param>
    /// <param name="levels">The feature columns rows have to share, the most particular level first.</param>
    /// <param name="minimumRows">How many rows a group needs before it answers.</param>
    /// <param name="cancellationToken">Cancels the fit.</param>
    public static async ValueTask<GroupedBaseline> FitClassificationAsync(
        string modelName, string version, MLDatasetDefinition definition, IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows,
        IReadOnlyList<IReadOnlyList<string>> levels, int minimumRows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var fit = Fit.Classification(modelName, version, definition, levels, minimumRows);
        await foreach (var row in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
            fit.Add(row);
        return fit.Build();
    }

    /// <inheritdoc />
    public ValueTask<MLPrediction> PredictAsync(string model, IReadOnlyDictionary<string, object?> row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(row);
        if (!string.Equals(model, ModelName, StringComparison.Ordinal))
            throw new MLModelNotFoundException(model);

        foreach (var level in _levels)
        {
            if (KeyOf(row, level.Columns) is not { } key || !level.Answers.TryGetValue(key, out var answer))
                continue;
            var stamp = new MLStamp(ModelName, Version, Task, MLValues.NewPredictionId(), level.NotesFor(answer));
            return ValueTask.FromResult(new MLPrediction(answer.Value, stamp, answer.Confidence, answer.Interval));
        }
        throw new InvalidOperationException("The level of all rows answers every row."); // unreachable: its key is always there
    }

    // Each part is led by its length, so that no two keys read the same: ("a", "bc") is not ("ab", "c").
    private static string? KeyOf(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> columns)
    {
        var key = new System.Text.StringBuilder();
        foreach (var column in columns)
        {
            if (!row.TryGetValue(column, out var value) || value is null)
                return null;
            var part = MLCsv.Format(value);
            key.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part);
        }
        return key.ToString();
    }

    private sealed record Answer(object Value, double? Confidence, MLInterval? Interval, long Rows);

    private sealed record Level(IReadOnlyList<string> Columns, IReadOnlyDictionary<string, Answer> Answers)
    {
        public IReadOnlyDictionary<string, string> NotesFor(Answer answer) => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [GroupedByNote] = string.Join(", ", Columns),
            [RowsNote] = answer.Rows.ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>What a group's rows came to so far.</summary>
    private interface IGroup
    {
        long Rows { get; }

        void Add(IReadOnlyDictionary<string, object?> row, string label);

        Answer Read();
    }

    private sealed class Numbers(double? coverage) : IGroup
    {
        private readonly List<double> _values = [];

        public long Rows => _values.Count;

        public void Add(IReadOnlyDictionary<string, object?> row, string label) => MLValues.AddNumber(_values, row, label);

        public Answer Read()
        {
            _values.Sort();
            return new Answer(MLValues.Median(_values), null, coverage is { } share ? MLValues.IntervalOf(_values, share) : null, Rows);
        }
    }

    private sealed class Labels : IGroup
    {
        private readonly LabelCounter _counter = new();

        public long Rows => _counter.Total;

        public void Add(IReadOnlyDictionary<string, object?> row, string label) => _counter.Add(row, label);

        public Answer Read()
        {
            var (value, share) = _counter.MostFrequent();
            return new Answer(value, share, null, Rows);
        }
    }

    private sealed class Fit
    {
        private readonly string _modelName;
        private readonly string _version;
        private readonly string _task;
        private readonly string _label;
        private readonly int _minimumRows;
        private readonly Func<IGroup> _newGroup;
        private readonly List<(IReadOnlyList<string> Columns, Dictionary<string, IGroup> Groups)> _levels;

        private Fit(
            string modelName, string version, string task, MLDatasetDefinition definition,
            IReadOnlyList<IReadOnlyList<string>> levels, int minimumRows, Func<IGroup> newGroup)
        {
            MLValues.RequireNames(modelName, version);
            _label = MLValues.LabelOf(definition);
            ArgumentNullException.ThrowIfNull(levels);
            ArgumentOutOfRangeException.ThrowIfLessThan(minimumRows, 1);

            var features = definition.Features.ToHashSet(StringComparer.Ordinal);
            var seen = new List<HashSet<string>>();
            foreach (var level in levels)
            {
                if (level is null || level.Count == 0)
                    throw new ArgumentException("A level names the columns its rows share; all rows are the last resort without being named.", nameof(levels));
                if (level.FirstOrDefault(c => !features.Contains(c)) is { } other)
                    throw new ArgumentException($"'{other}' is not a feature column of dataset '{definition.Name}', so a row that is asked about need not have it.", nameof(levels));
                var columns = level.ToHashSet(StringComparer.Ordinal);
                if (columns.Count < level.Count || seen.Any(s => s.SetEquals(columns)))
                    throw new ArgumentException($"The level '{string.Join(", ", level)}' repeats a column or another level.", nameof(levels));
                seen.Add(columns);
            }

            (_modelName, _version, _task, _minimumRows, _newGroup) = (modelName, version, task, minimumRows, newGroup);
            _levels = levels.Append([]).Select(l => ((IReadOnlyList<string>)l.ToArray(), new Dictionary<string, IGroup>(StringComparer.Ordinal))).ToList();
        }

        public static Fit Regression(
            string modelName, string version, MLDatasetDefinition definition, IReadOnlyList<IReadOnlyList<string>> levels, int minimumRows, double? coverage)
        {
            if (coverage is { } share && !(share > 0 && share < 1))
                throw new ArgumentOutOfRangeException(nameof(coverage), "The share an interval holds is between 0 and 1.");
            return new Fit(modelName, version, MLTasks.Regression, definition, levels, minimumRows, () => new Numbers(coverage));
        }

        public static Fit Classification(
            string modelName, string version, MLDatasetDefinition definition, IReadOnlyList<IReadOnlyList<string>> levels, int minimumRows) =>
            new(modelName, version, MLTasks.Classification, definition, levels, minimumRows, () => new Labels());

        public void Add(IReadOnlyDictionary<string, object?> row)
        {
            foreach (var (columns, groups) in _levels)
            {
                if (KeyOf(row, columns) is not { } key)
                    continue;
                if (!groups.TryGetValue(key, out var group))
                    groups.Add(key, group = _newGroup());
                group.Add(row, _label);
            }
        }

        public GroupedBaseline Build()
        {
            var levels = _levels.Select((level, place) => new Level(level.Columns, level.Groups
                .Where(g => g.Value.Rows >= (place == _levels.Count - 1 ? 1 : _minimumRows))
                .ToDictionary(g => g.Key, g => g.Value.Read(), StringComparer.Ordinal))).ToArray();
            if (levels[^1].Answers.Values.SingleOrDefault() is not { } all)
                throw new InvalidOperationException("No row carries a label, so there is nothing to answer with.");
            return new GroupedBaseline(_modelName, _version, _task, levels, all.Rows);
        }
    }
}
