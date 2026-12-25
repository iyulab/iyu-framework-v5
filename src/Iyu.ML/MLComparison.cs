namespace Iyu.ML;

/// <summary>How far one predictor's numbers were from the true ones, over the rows it answered.</summary>
public sealed record MLNumberScore
{
    /// <summary>The rows it answered.</summary>
    public required int Answered { get; init; }

    /// <summary>The rows it refused or had no value for. They are in no other figure here, so a predictor that answers only easy rows shows it here alone.</summary>
    public required int NotAnswered { get; init; }

    /// <summary>The mean distance from the true number, or <c>null</c> when it answered nothing.</summary>
    public required double? MeanAbsoluteError { get; init; }

    /// <summary>The median distance from the true number, which a few wild misses do not move, or <c>null</c> when it answered nothing.</summary>
    public required double? MedianAbsoluteError { get; init; }

    /// <summary>How many of its answers came with an interval.</summary>
    public required int Intervals { get; init; }

    /// <summary>The share of those intervals that held the true number, or <c>null</c> when there were none.</summary>
    public required double? IntervalsHeld { get; init; }

    /// <summary>The share they said they would hold, on average: well above <see cref="IntervalsHeld"/>, the intervals promise too much.</summary>
    public required double? IntervalsPromised { get; init; }

    /// <summary>How wide they were on average, or <c>null</c> when there were none. Of two that hold equally often, the narrower says more.</summary>
    public required double? MeanIntervalWidth { get; init; }
}

/// <summary>Two predictors of a number, asked about the same rows. Which one to use is for the application to say.</summary>
public sealed record MLNumberComparison
{
    /// <summary>The first predictor by itself.</summary>
    public required MLNumberScore First { get; init; }

    /// <summary>The second predictor by itself.</summary>
    public required MLNumberScore Second { get; init; }

    /// <summary>The rows both answered; the figures below are over these.</summary>
    public required int BothAnswered { get; init; }

    /// <summary>On how many of them the first was closer.</summary>
    public required int FirstCloser { get; init; }

    /// <summary>On how many of them the second was closer. On the rest they were equally far.</summary>
    public required int SecondCloser { get; init; }

    /// <summary>The mean, row by row, of the first one's distance less the second one's: below zero, the first was closer. <c>null</c> when there is no such row.</summary>
    public required double? MeanDifference { get; init; }

    /// <summary>The median of the same differences.</summary>
    public required double? MedianDifference { get; init; }

    /// <summary>Rows that were not asked about because they have no label to compare with.</summary>
    public required int WithoutLabel { get; init; }
}

/// <summary>How often one predictor's label was the true one, over the rows it answered.</summary>
public sealed record MLLabelScore
{
    /// <summary>The rows it answered.</summary>
    public required int Answered { get; init; }

    /// <summary>The rows it refused or had no value for. They are in no other figure here.</summary>
    public required int NotAnswered { get; init; }

    /// <summary>The share of its answers that were right, or <c>null</c> when it answered nothing.</summary>
    public required double? Right { get; init; }
}

/// <summary>Two predictors of a label, asked about the same rows. Which one to use is for the application to say.</summary>
public sealed record MLLabelComparison
{
    /// <summary>The first predictor by itself.</summary>
    public required MLLabelScore First { get; init; }

    /// <summary>The second predictor by itself.</summary>
    public required MLLabelScore Second { get; init; }

    /// <summary>The rows both answered; the figures below are over these.</summary>
    public required int BothAnswered { get; init; }

    /// <summary>On how many of them only the first was right.</summary>
    public required int OnlyFirstRight { get; init; }

    /// <summary>On how many of them only the second was right.</summary>
    public required int OnlySecondRight { get; init; }

    /// <summary>Rows that were not asked about because they have no label to compare with.</summary>
    public required int WithoutLabel { get; init; }
}

/// <summary>
/// Asks two predictors about the same rows and measures both against the label. The rows should be ones neither has learned from, such as
/// <see cref="MLTimeSplit.Test"/>.
/// </summary>
/// <remarks>
/// A predictor is not shown the label or when it became known; everything else in the row it gets as it is. One that refuses a row with
/// an <see cref="ArgumentException"/>, as the port says it should for a row it cannot read, has not answered it; any other failure ends the
/// comparison.
/// </remarks>
public static class MLComparison
{
    private const int BatchSize = 500;

    /// <summary>Compares two predictors of a number.</summary>
    /// <param name="definition">The dataset's definition; its label column is read.</param>
    /// <param name="rows">The rows to ask about.</param>
    /// <param name="first">The first predictor.</param>
    /// <param name="firstModel">The model to ask it for.</param>
    /// <param name="second">The second predictor; it may be the same one, asked for another model.</param>
    /// <param name="secondModel">The model to ask it for.</param>
    /// <param name="cancellationToken">Cancels the comparison.</param>
    /// <exception cref="ArgumentException">The dataset has no label column, or a label is not a number.</exception>
    /// <exception cref="InvalidOperationException">A predictor answered with something that is not a number.</exception>
    public static async ValueTask<MLNumberComparison> OfNumbersAsync(
        MLDatasetDefinition definition, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        IMLPredictor first, string firstModel, IMLPredictor second, string secondModel, CancellationToken cancellationToken = default)
    {
        var (asked, withoutLabel) = Labelled(definition, rows);
        var truth = asked.Select(r => MLValues.TryRead(r.Label, definition.Label!, out var number) ? number : 0).ToList();
        var one = await AskAsync(first, firstModel, asked, cancellationToken).ConfigureAwait(false);
        var two = await AskAsync(second, secondModel, asked, cancellationToken).ConfigureAwait(false);
        var (errors, others) = (Errors(one, truth, firstModel), Errors(two, truth, secondModel));

        var differences = errors.Zip(others, (a, b) => a - b).OfType<double>().Order().ToList();
        return new MLNumberComparison
        {
            First = Score(one, truth, errors),
            Second = Score(two, truth, others),
            BothAnswered = differences.Count,
            FirstCloser = differences.Count(d => d < 0),
            SecondCloser = differences.Count(d => d > 0),
            MeanDifference = differences.Count == 0 ? null : differences.Average(),
            MedianDifference = differences.Count == 0 ? null : MLValues.Median(differences),
            WithoutLabel = withoutLabel,
        };
    }

    /// <summary>Compares two predictors of a label. Labels are the same when they are written the same, as by <see cref="MLCsv.Format"/>.</summary>
    /// <param name="definition">The dataset's definition; its label column is read.</param>
    /// <param name="rows">The rows to ask about.</param>
    /// <param name="first">The first predictor.</param>
    /// <param name="firstModel">The model to ask it for.</param>
    /// <param name="second">The second predictor; it may be the same one, asked for another model.</param>
    /// <param name="secondModel">The model to ask it for.</param>
    /// <param name="cancellationToken">Cancels the comparison.</param>
    /// <exception cref="ArgumentException">The dataset has no label column.</exception>
    public static async ValueTask<MLLabelComparison> OfLabelsAsync(
        MLDatasetDefinition definition, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        IMLPredictor first, string firstModel, IMLPredictor second, string secondModel, CancellationToken cancellationToken = default)
    {
        var (asked, withoutLabel) = Labelled(definition, rows);
        var one = Right(await AskAsync(first, firstModel, asked, cancellationToken).ConfigureAwait(false), asked);
        var two = Right(await AskAsync(second, secondModel, asked, cancellationToken).ConfigureAwait(false), asked);

        var both = one.Zip(two).Where(p => p.First is not null && p.Second is not null).ToList();
        return new MLLabelComparison
        {
            First = Score(one),
            Second = Score(two),
            BothAnswered = both.Count,
            OnlyFirstRight = both.Count(p => p is (true, false)),
            OnlySecondRight = both.Count(p => p is (false, true)),
            WithoutLabel = withoutLabel,
        };
    }

    private static (List<Question> Asked, int WithoutLabel) Labelled(MLDatasetDefinition definition, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        var label = MLValues.LabelOf(definition);
        ArgumentNullException.ThrowIfNull(rows);
        var asked = new List<Question>(rows.Count);
        foreach (var row in rows)
            if (row.TryGetValue(label, out var truth) && truth is not null)
                asked.Add(new Question(
                    row.Where(c => c.Key != label && c.Key != definition.LabelKnownAt).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal), truth));
        return (asked, rows.Count - asked.Count);
    }

    private static async ValueTask<List<MLPrediction?>> AskAsync(IMLPredictor predictor, string model, List<Question> asked, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(predictor);
        ArgumentNullException.ThrowIfNull(model);
        var answers = new List<MLPrediction?>(asked.Count);
        foreach (var batch in asked.Select(q => q.Row).Chunk(BatchSize))
        {
            try
            {
                var together = await predictor.PredictBatchAsync(model, batch, cancellationToken).ConfigureAwait(false);
                if (together.Count != batch.Length)
                    throw new InvalidOperationException($"The model '{model}' was asked about {batch.Length} rows and answered {together.Count}.");
                answers.AddRange(together.Select(a => a.Value is null ? null : a));
            }
            catch (ArgumentException)
            {
                // One row it cannot read fails a whole batch; asked one by one, the others still get their answer.
                foreach (var row in batch)
                    answers.Add(await AskAsync(predictor, model, row, cancellationToken).ConfigureAwait(false));
            }
        }
        return answers;
    }

    private static async ValueTask<MLPrediction?> AskAsync(
        IMLPredictor predictor, string model, IReadOnlyDictionary<string, object?> row, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await predictor.PredictAsync(model, row, cancellationToken).ConfigureAwait(false);
            return answer.Value is null ? null : answer;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static List<double?> Errors(List<MLPrediction?> answers, List<double> truth, string model) => answers.Select((answer, i) =>
    {
        if (answer is null) return (double?)null;
        try
        {
            MLValues.TryRead(answer.Value, "answer", out var number);
            return Math.Abs(number - truth[i]);
        }
        catch (ArgumentException refusal)
        {
            throw new InvalidOperationException($"The model '{model}' answered with a {answer.Value!.GetType().Name} that is not a finite number.", refusal);
        }
    }).ToList();

    private static MLNumberScore Score(List<MLPrediction?> answers, List<double> truth, List<double?> errors)
    {
        var sorted = errors.OfType<double>().Order().ToList();
        var intervals = answers.Select((a, i) => (a?.Interval, Truth: truth[i])).Where(p => p.Interval is not null).Select(p => (Interval: p.Interval!, p.Truth)).ToList();
        return new MLNumberScore
        {
            Answered = sorted.Count,
            NotAnswered = errors.Count - sorted.Count,
            MeanAbsoluteError = sorted.Count == 0 ? null : sorted.Average(),
            MedianAbsoluteError = sorted.Count == 0 ? null : MLValues.Median(sorted),
            Intervals = intervals.Count,
            IntervalsHeld = intervals.Count == 0 ? null : intervals.Average(p => p.Interval.Lower <= p.Truth && p.Truth <= p.Interval.Upper ? 1.0 : 0.0),
            IntervalsPromised = intervals.Count == 0 ? null : intervals.Average(p => p.Interval.Coverage),
            MeanIntervalWidth = intervals.Count == 0 ? null : intervals.Average(p => p.Interval.Upper - p.Interval.Lower),
        };
    }

    private static List<bool?> Right(List<MLPrediction?> answers, List<Question> asked) =>
        answers.Select((a, i) => a is null ? (bool?)null : MLCsv.Format(a.Value) == MLCsv.Format(asked[i].Label)).ToList();

    private static MLLabelScore Score(List<bool?> right)
    {
        var answered = right.OfType<bool>().ToList();
        return new MLLabelScore
        {
            Answered = answered.Count,
            NotAnswered = right.Count - answered.Count,
            Right = answered.Count == 0 ? null : answered.Average(r => r ? 1.0 : 0.0),
        };
    }

    private sealed record Question(IReadOnlyDictionary<string, object?> Row, object Label);
}
