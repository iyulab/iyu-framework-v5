using Iyu.ML;
using Xunit;
using static Iyu.Tests.ML.MLTestData;

namespace Iyu.Tests.ML;

/// <summary>A split at a moment keeps from the model what it could not have known then, and says what it left out.</summary>
public class MLTimeSplitTests
{
    private static readonly DateTime Moment = new(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);

    private static readonly MLDatasetDefinition Full = Dataset(MLColumnRole.Group, MLColumnRole.LabelKnownAt);

    private static MLDatasetDefinition Dataset(params MLColumnRole[] roles) => new("d",
        [new("n", MLColumnRole.Feature), new("y", MLColumnRole.Label), new("at", MLColumnRole.Time), .. roles.Select(r => new MLColumn(r.ToString(), r))]);

    private static IReadOnlyDictionary<string, object?> At(int n, double? day, double? known = null, object? group = null) => Row(
        ("n", n), ("y", 1.0), ("at", day is { } d ? Moment.AddDays(d) : null),
        ("LabelKnownAt", known is { } k ? Moment.AddDays(k) : null), ("Group", group));

    private static IEnumerable<object?> Numbers(IEnumerable<IReadOnlyDictionary<string, object?>> rows) => rows.Select(r => r["n"]);

    [Fact]
    public void Rows_before_the_moment_are_learned_from_and_the_rest_are_asked()
    {
        var split = MLTimeSplit.At(Dataset(), [At(1, 1), At(2, -1), At(3, 0), At(4, -2), At(5, null)], Moment);

        Assert.Equal([2, 4], Numbers(split.Training));
        Assert.Equal([1, 3], Numbers(split.Test));
        Assert.Equal((0, 0, 1), (split.LabelNotKnownYet, split.GroupInTraining, split.WithoutTime));
    }

    [Fact]
    public void A_row_whose_label_came_at_the_moment_or_later_or_never_is_not_learned_from()
    {
        var split = MLTimeSplit.At(Full, [At(1, -3, -1), At(2, -3, 0), At(3, -3, 2), At(4, -3), At(5, 1), At(6, 1, 2)], Moment);

        Assert.Equal([1], Numbers(split.Training));
        // What is asked needs no answer yet.
        Assert.Equal([5, 6], Numbers(split.Test));
        Assert.Equal(3, split.LabelNotKnownYet);
    }

    [Fact]
    public void A_group_that_was_learned_from_is_not_tested_on_and_one_that_was_left_out_is()
    {
        var split = MLTimeSplit.At(Full,
        [
            At(1, 1, 2, group: 7), At(2, -1, -0.5, group: 7), At(3, -1, 1, group: 8), At(4, 1, 2, group: 8),
            At(5, -1, -0.5), At(6, 1, 2), At(7, 2, 3, group: 7),
        ], Moment);

        Assert.Equal([2, 5], Numbers(split.Training));
        // 8 was not learned from, its label being unknown; and rows without a group are not one group.
        Assert.Equal([4, 6], Numbers(split.Test));
        Assert.Equal((1, 2), (split.LabelNotKnownYet, split.GroupInTraining));
    }

    [Fact]
    public async Task The_asynchronous_split_is_the_same()
    {
        IReadOnlyDictionary<string, object?>[] rows = [At(1, -2, -1, 1), At(2, 1, 2, 1), At(3, 1, 2, 2), At(4, -1, 1), At(5, null)];

        var (split, same) = (MLTimeSplit.At(Full, rows, Moment), await MLTimeSplit.AtAsync(Full, AsAsync(rows), Moment));

        Assert.Equal(split.Training, same.Training);
        Assert.Equal(split.Test, same.Test);
        Assert.Equal((1, 1, 1), (same.LabelNotKnownYet, same.GroupInTraining, same.WithoutTime));
    }

    [Fact]
    public void A_dataset_without_a_time_or_a_moment_that_cannot_be_compared_is_refused()
    {
        Assert.Contains("no time column", Assert.Throws<ArgumentException>(() => MLTimeSplit.At(Definition(), [], Moment)).Message);
        Assert.Contains("'at' holds a DateTime", Assert.Throws<ArgumentException>(() => MLTimeSplit.At(Dataset(), [At(1, 1)], new DateOnly(2026, 3, 10))).Message);
        Assert.Contains("UTC", Assert.Throws<ArgumentException>(() => MLTimeSplit.At(Dataset(), [At(1, 1)], DateTime.SpecifyKind(Moment, DateTimeKind.Local))).Message);
        Assert.Single(MLTimeSplit.At(Dataset(), [At(1, 1)], DateTime.SpecifyKind(Moment, DateTimeKind.Unspecified)).Test);
    }
}
