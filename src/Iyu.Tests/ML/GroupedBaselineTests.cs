using Iyu.ML;
using Xunit;
using static Iyu.Tests.ML.MLTestData;

namespace Iyu.Tests.ML;

/// <summary>What this kind of thing usually came to, from the most particular group that has enough rows.</summary>
public class GroupedBaselineTests
{
    private static readonly MLDatasetDefinition Jobs = new("jobs",
        [new("item", MLColumnRole.Feature), new("step", MLColumnRole.Feature), new("order", MLColumnRole.Group), new("y", MLColumnRole.Label)]);

    private static readonly string[][] Levels = [["item", "step"], ["step"]];

    private static IReadOnlyDictionary<string, object?> Job(object? item, object? step, object? y) => Row(("item", item), ("step", step), ("y", y));

    private static async Task<(object? Value, string By, string Rows)> Ask(GroupedBaseline baseline, object? item, object? step)
    {
        var answer = await baseline.PredictAsync("usual", Row(("item", item), ("step", step)));
        return (answer.Value, answer.Stamp.Notes![GroupedBaseline.GroupedByNote], answer.Stamp.Notes[GroupedBaseline.RowsNote]);
    }

    [Fact]
    public async Task A_group_with_too_few_rows_gives_way_to_the_next_level_and_at_last_to_all_rows()
    {
        var baseline = GroupedBaseline.FitRegression("usual", "1", Jobs,
        [
            Job("a", "cut", 10), Job("a", "cut", 12), Job("a", "cut", 50),
            Job("b", "cut", 100), Job("b", "cut", 102), Job("b", "weld", 7), Job("c", "weld", 9), Job("c", "cut", null),
        ], Levels, minimumRows: 3);

        Assert.Equal((12.0, "item, step", "3"), await Ask(baseline, "a", "cut"));
        Assert.Equal((50.0, "step", "5"), await Ask(baseline, "b", "cut"));  // two rows are not three
        Assert.Equal((50.0, "step", "5"), await Ask(baseline, "c", "cut"));  // its one row has no label
        Assert.Equal((50.0, "step", "5"), await Ask(baseline, null, "cut")); // nor is a missing item a kind of item
        Assert.Equal((12.0, "", "7"), await Ask(baseline, "b", "weld"));
        Assert.Equal((12.0, "", "7"), await Ask(baseline, "a", null));
        Assert.Equal((7, MLTasks.Regression), (baseline.Rows, baseline.Task));
        await Assert.ThrowsAsync<MLModelNotFoundException>(async () => await baseline.PredictAsync("other", Row()));
    }

    [Fact]
    public async Task Values_that_only_read_alike_when_put_together_are_different_groups()
    {
        var baseline = GroupedBaseline.FitRegression("usual", "1", Jobs, [Job("a", "bc", 1), Job("ab", "c", 2), Job("1:a", "", 3)], [["item", "step"]], 1);

        Assert.Equal(1.0, (await Ask(baseline, "a", "bc")).Value);
        Assert.Equal(2.0, (await Ask(baseline, "ab", "c")).Value);
        Assert.Equal(3.0, (await Ask(baseline, "1:a", "")).Value);
    }

    [Fact]
    public async Task A_classification_answers_the_groups_most_frequent_label_and_its_share()
    {
        IReadOnlyDictionary<string, object?>[] rows = [Job("a", "cut", "ok"), Job("a", "cut", "ok"), Job("a", "cut", "bad"), Job("b", "cut", "bad"), Job("b", "cut", "bad")];

        foreach (var baseline in new[]
        {
            GroupedBaseline.FitClassification("usual", "1", Jobs, rows, Levels, 2),
            await GroupedBaseline.FitClassificationAsync("usual", "1", Jobs, AsAsync(rows), Levels, 2),
        })
        {
            var (a, b, c) = (await baseline.PredictAsync("usual", Job("a", "cut", null)), await baseline.PredictAsync("usual", Job("b", "cut", null)),
                await baseline.PredictAsync("usual", Job("c", "cut", null)));

            Assert.Equal(("ok", 2.0 / 3), (a.Value, a.Confidence));
            Assert.Equal(("bad", 1.0), (b.Value, b.Confidence));
            Assert.Equal(("bad", 0.6, MLTasks.Classification), (c.Value, c.Confidence, c.Stamp.Task));
            Assert.Null(a.Interval);
        }
    }

    [Theory]
    [InlineData(8, 0.8, null, null)]
    [InlineData(9, 0.8, 1.0, 9.0)]
    [InlineData(18, 0.9, null, null)]
    [InlineData(19, 0.9, 1.0, 19.0)]
    [InlineData(39, 0.9, 2.0, 38.0)]
    [InlineData(99, 0.5, 25.0, 75.0)]
    public async Task An_interval_needs_enough_rows_to_be_honest(int rows, double coverage, double? lower, double? upper)
    {
        var baseline = await GroupedBaseline.FitRegressionAsync(
            "usual", "1", Jobs, AsAsync(Enumerable.Range(1, rows).Reverse().Select(i => Job("a", "cut", i))), Levels, 1, coverage);

        var interval = (await baseline.PredictAsync("usual", Job("a", "cut", null))).Interval;

        Assert.Equal((lower, upper), (interval?.Lower, interval?.Upper));
        if (interval is not null) Assert.Equal(coverage, interval.Coverage);
    }

    [Fact]
    public async Task An_interval_holds_new_values_as_often_as_it_says()
    {
        // The share holds on average over fits, so many small ones are made; the tenth row plays the new value.
        var random = new Random(5);
        var held = 0;
        for (var i = 0; i < 4000; i++)
        {
            var values = Enumerable.Range(0, 10).Select(_ => Math.Exp(random.NextDouble() * 4)).ToArray();
            var baseline = GroupedBaseline.FitRegression("usual", "1", Jobs, values[..9].Select(v => Job("a", "cut", v)), Levels, 1, 0.8);
            var interval = (await baseline.PredictAsync("usual", Job("a", "cut", null))).Interval!;
            if (interval.Lower <= values[9] && values[9] <= interval.Upper) held++;
        }

        Assert.InRange(held / 4000.0, 0.77, 0.83);
    }

    [Fact]
    public void A_level_that_a_question_need_not_carry_or_that_says_nothing_new_is_refused()
    {
        Assert.Contains("'order' is not a feature", Refused([["order"]]));
        Assert.Contains("'y' is not a feature", Refused([["item", "y"]]));
        Assert.Contains("last resort", Refused([["item"], []]));
        Assert.Contains("repeats", Refused([["item", "step"], ["step", "item"]]));
        Assert.Contains("repeats", Refused([["item", "item"]]));
        Assert.Throws<ArgumentOutOfRangeException>(() => GroupedBaseline.FitRegression("usual", "1", Jobs, [Job("a", "b", 1)], Levels, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => GroupedBaseline.FitRegression("usual", "1", Jobs, [Job("a", "b", 1)], Levels, 1, 1));
        Assert.Throws<InvalidOperationException>(() => GroupedBaseline.FitRegression("usual", "1", Jobs, [Job("a", "b", null)], Levels, 1));
        Assert.Throws<InvalidOperationException>(() => GroupedBaseline.FitClassification("usual", "1", Jobs, [], Levels, 1));

        static string Refused(string[][] levels) =>
            Assert.Throws<ArgumentException>(() => GroupedBaseline.FitRegression("usual", "1", Jobs, [Job("a", "b", 1)], levels, 1)).Message;
    }
}
