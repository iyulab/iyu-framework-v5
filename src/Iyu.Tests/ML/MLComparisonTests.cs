using Iyu.ML;
using Xunit;
using static Iyu.Tests.ML.MLTestData;

namespace Iyu.Tests.ML;

/// <summary>Two predictors over the same rows, each measured against the label it is not shown.</summary>
public class MLComparisonTests
{
    private static readonly MLDatasetDefinition Data = new("d",
        [new("x", MLColumnRole.Feature), new("id", MLColumnRole.Key), new("y", MLColumnRole.Label), new("done", MLColumnRole.LabelKnownAt)]);

    private static IReadOnlyDictionary<string, object?> Case(object? x, object? y) => Row(("x", x), ("id", 1), ("y", y), ("done", DateTime.UnixEpoch));

    private sealed class Rule(Func<IReadOnlyDictionary<string, object?>, object?> answer, Func<object?, MLInterval?>? interval = null) : IMLPredictor
    {
        public List<IReadOnlyDictionary<string, object?>> Asked { get; } = [];

        public ValueTask<MLPrediction> PredictAsync(string model, IReadOnlyDictionary<string, object?> row, CancellationToken cancellationToken = default)
        {
            Asked.Add(row);
            var value = answer(row);
            return ValueTask.FromResult(new MLPrediction(value, new MLStamp(model, "1", MLTasks.Regression, "p"), interval: interval?.Invoke(value)));
        }
    }

    private static readonly Rule Refuses = new(_ => throw new ArgumentException("cannot read it"));

    [Fact]
    public async Task Numbers_are_compared_row_by_row()
    {
        var exact = new Rule(r => r["x"], v => new MLInterval((int)v! - 1, (int)v + 1, 0.9));
        var ten = new Rule(_ => 10m);

        var result = await MLComparison.OfNumbersAsync(Data, [Case(1, 1), Case(9, 10), Case(20, 24), Case(5, null), Case(12, 11)], exact, "x", ten, "ten");

        // Off by 0, 1, 4, 1 and by 9, 0, 14, 1.
        Assert.Equal((4, 0, 1.5, 1.0), (result.First.Answered, result.First.NotAnswered, result.First.MeanAbsoluteError, result.First.MedianAbsoluteError));
        Assert.Equal((6.0, 5.0), (result.Second.MeanAbsoluteError, result.Second.MedianAbsoluteError));
        Assert.Equal((4, 0.75, 2.0), (result.First.Intervals, result.First.IntervalsHeld, result.First.MeanIntervalWidth));
        Assert.Equal(0.9, result.First.IntervalsPromised!.Value, 12);
        Assert.Equal((0, null, null, null), (result.Second.Intervals, result.Second.IntervalsHeld, result.Second.IntervalsPromised, result.Second.MeanIntervalWidth));
        // -9, 1, -10, 0
        Assert.Equal((4, 2, 1, 1), (result.BothAnswered, result.FirstCloser, result.SecondCloser, result.WithoutLabel));
        Assert.Equal((-4.5, -4.5), (result.MeanDifference, result.MedianDifference));
    }

    [Fact]
    public async Task A_predictor_is_not_shown_the_label_or_when_it_became_known()
    {
        var rule = new Rule(_ => 1);

        await MLComparison.OfNumbersAsync(Data, [Case(1, 1)], rule, "a", rule, "b");
        await MLComparison.OfLabelsAsync(Data, [Case(1, 1)], rule, "a", rule, "b");

        Assert.Equal(4, rule.Asked.Count);
        Assert.All(rule.Asked, row => Assert.Equal(["id", "x"], row.Keys.Order()));
    }

    [Fact]
    public async Task A_row_one_of_them_cannot_read_is_counted_and_not_taken_from_the_other()
    {
        var picky = new Rule(r => r["x"] switch { "?" => throw new ArgumentException("cannot read it"), "none" => null, var x => x });
        var ten = new Rule(_ => 10);

        var result = await MLComparison.OfNumbersAsync(Data, [Case(1, 2), Case("?", 10), Case("none", 7), Case(4, 4)], picky, "x", ten, "ten");

        Assert.Equal((2, 2, 0.5), (result.First.Answered, result.First.NotAnswered, result.First.MeanAbsoluteError));
        Assert.Equal((4, 0, 4.25), (result.Second.Answered, result.Second.NotAnswered, result.Second.MeanAbsoluteError));
        Assert.Equal((2, 2), (result.BothAnswered, result.FirstCloser));
    }

    [Fact]
    public async Task With_nothing_answered_there_is_no_figure()
    {
        var numbers = await MLComparison.OfNumbersAsync(Data, [Case(1, 1)], Refuses, "a", Refuses, "b");
        var labels = await MLComparison.OfLabelsAsync(Data, [Case(1, 1)], Refuses, "a", Refuses, "b");

        Assert.Equal((1, null, null, null), (numbers.First.NotAnswered, numbers.First.MeanAbsoluteError, numbers.MeanDifference, numbers.MedianDifference));
        Assert.Equal((1, null, 0), (labels.Second.NotAnswered, labels.Second.Right, labels.BothAnswered));
    }

    [Fact]
    public async Task Labels_are_right_when_they_are_written_the_same()
    {
        var says = new Rule(r => r["x"]);
        var yes = new Rule(_ => true);

        var result = await MLComparison.OfLabelsAsync(Data,
            [Case("true", true), Case("false", true), Case("false", false), Case(null, true), Case("True", false), Case("true", null)], says, "x", yes, "yes");

        Assert.Equal((4, 1, 0.5), (result.First.Answered, result.First.NotAnswered, result.First.Right));
        Assert.Equal((5, 0, 0.6), (result.Second.Answered, result.Second.NotAnswered, result.Second.Right));
        Assert.Equal((4, 1, 1, 1), (result.BothAnswered, result.OnlyFirstRight, result.OnlySecondRight, result.WithoutLabel));
    }

    [Fact]
    public async Task A_failure_that_is_not_a_refusal_ends_the_comparison()
    {
        var good = new Rule(_ => 1);

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await MLComparison.OfNumbersAsync(Data, [Case(1, 1)], good, "a", new Rule(_ => throw new TimeoutException()), "b"));
        await Assert.ThrowsAsync<MLModelNotFoundException>(async () =>
            await MLComparison.OfNumbersAsync(Data, [Case(1, 1)], good, "a", new Rule(_ => throw new MLModelNotFoundException("b")), "b"));
        Assert.Contains("'b' answered with a String", (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await MLComparison.OfNumbersAsync(Data, [Case(1, 1)], good, "a", new Rule(_ => "one"), "b"))).Message);
        await Assert.ThrowsAsync<ArgumentException>(async () => await MLComparison.OfNumbersAsync(Data, [Case(1, "one")], good, "a", good, "b"));
    }

    [Fact]
    public async Task More_rows_than_one_batch_keep_their_order()
    {
        var rows = Enumerable.Range(0, 1201).Select(i => Case(i, i)).ToList();

        var result = await MLComparison.OfNumbersAsync(Data, rows, new Rule(r => r["x"]), "x", new Rule(r => (int)r["x"]! == 700 ? throw new ArgumentException("no") : r["x"]), "y");

        Assert.Equal((1201, 0.0), (result.First.Answered, result.First.MeanAbsoluteError));
        Assert.Equal((1200, 1, 0.0), (result.Second.Answered, result.Second.NotAnswered, result.Second.MeanAbsoluteError));
    }

    [Fact]
    public async Task A_grouped_baseline_and_another_predictor_are_compared_on_rows_split_in_time()
    {
        var definition = new MLDatasetDefinition("jobs",
            [new("at", MLColumnRole.Time), new("order", MLColumnRole.Group), new("step", MLColumnRole.Feature), new("y", MLColumnRole.Label)]);
        var start = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var rows = Enumerable.Range(0, 60)
            .Select(i => Row(("at", start.AddHours(i)), ("order", i / 4), ("step", i % 2 == 0 ? "cut" : "weld"), ("y", i % 2 == 0 ? 10.0 : 100.0))).ToList();

        var split = MLTimeSplit.At(definition, rows, start.AddHours(42));
        var grouped = GroupedBaseline.FitRegression("grouped", "1", definition, split.Training, [["step"]], 5, 0.8);
        var constant = ConstantBaseline.FitRegression("constant", "1", definition, split.Training);
        var result = await MLComparison.OfNumbersAsync(definition, split.Test, grouped, "grouped", constant, "constant");

        Assert.Equal((42, 16, 2), (split.Training.Count, split.Test.Count, split.GroupInTraining));
        Assert.Equal((0.0, 45.0, 16), (result.First.MeanAbsoluteError, result.Second.MeanAbsoluteError, result.FirstCloser));
        Assert.Equal((16, 1.0), (result.First.Intervals, result.First.IntervalsHeld));
    }
}
