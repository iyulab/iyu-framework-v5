using Iyu.ML;
using Xunit;
using static Iyu.Tests.ML.MLTestData;

namespace Iyu.Tests.ML;

public class MLContractTests
{
    [Fact]
    public void A_definition_without_a_name_a_feature_or_with_two_labels_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new MLDatasetDefinition(" ", [new("a", MLColumnRole.Feature)]));
        Assert.Throws<ArgumentException>(() => new MLDatasetDefinition("d", [new("y", MLColumnRole.Label)]));
        Assert.Throws<ArgumentException>(() => new MLDatasetDefinition("d", [new("a", MLColumnRole.Feature), new("y", MLColumnRole.Label), new("z", MLColumnRole.Label)]));
    }

    [Fact]
    public void A_column_named_twice_ignoring_case_or_not_named_at_all_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new MLDatasetDefinition("d", [new("a", MLColumnRole.Feature), new("A", MLColumnRole.Feature)]));
        Assert.Throws<ArgumentException>(() => new MLDatasetDefinition("d", [new("", MLColumnRole.Feature)]));
    }

    [Fact]
    public void A_definition_reports_its_features_in_column_order_and_its_label()
    {
        var definition = new MLDatasetDefinition("d", [new("b", MLColumnRole.Feature), new("y", MLColumnRole.Label), new("a", MLColumnRole.Feature)]);

        Assert.Equal(["b", "a"], definition.Features);
        Assert.Equal("y", definition.Label);
        Assert.Null(new MLDatasetDefinition("d", [new("a", MLColumnRole.Feature)]).Label);
    }

    [Fact]
    public void A_column_that_says_when_whose_or_which_is_not_an_input()
    {
        var definition = new MLDatasetDefinition("d",
        [
            new("at", MLColumnRole.Time), new("order", MLColumnRole.Group), new("id", MLColumnRole.Key), new("line", MLColumnRole.Key),
            new("a", MLColumnRole.Feature), new("y", MLColumnRole.Label), new("done", MLColumnRole.LabelKnownAt),
        ]);

        Assert.Equal(["a"], definition.Features);
        Assert.Equal(("at", "order", "done", "y"), (definition.Time, definition.Group, definition.LabelKnownAt, definition.Label));
        Assert.Equal(["id", "line"], definition.Keys);
    }

    [Theory]
    [InlineData(MLColumnRole.Time, "time")]
    [InlineData(MLColumnRole.Group, "group")]
    [InlineData(MLColumnRole.LabelKnownAt, "label-known-at")]
    public void A_role_a_dataset_has_once_is_refused_twice(MLColumnRole role, string named)
    {
        var refusal = Assert.Throws<ArgumentException>(() => new MLDatasetDefinition("d",
            [new("a", MLColumnRole.Feature), new("y", MLColumnRole.Label), new("one", role), new("two", role)]));

        Assert.Contains($"more than one {named} column", refusal.Message);
    }

    [Fact]
    public void When_a_label_became_known_needs_a_label()
    {
        Assert.Throws<ArgumentException>(() => new MLDatasetDefinition("d", [new("a", MLColumnRole.Feature), new("done", MLColumnRole.LabelKnownAt)]));
    }

    [Theory]
    [InlineData(2, 1, 0.8)]
    [InlineData(double.NaN, 1, 0.8)]
    [InlineData(double.NegativeInfinity, 1, 0.8)]
    [InlineData(0, double.PositiveInfinity, 0.8)]
    [InlineData(0, double.NaN, 0.8)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 1, 1.01)]
    [InlineData(0, 1, double.NaN)]
    public void An_interval_without_two_ordered_bounds_and_a_share_is_refused(double lower, double upper, double coverage) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new MLInterval(lower, upper, coverage));

    [Fact]
    public void A_prediction_carries_an_interval_only_when_it_is_given_one()
    {
        var stamp = new MLStamp("m", "1", MLTasks.Regression, "p");

        Assert.Null(new MLPrediction(40.0, stamp).Interval);
        Assert.Equal(new MLInterval(30, 65, 0.8), new MLPrediction(40.0, stamp, interval: new MLInterval(30, 65, 0.8)).Interval);
        Assert.Equal(5, new MLInterval(5, 5, 1).Upper);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void A_confidence_outside_zero_to_one_is_refused(double confidence)
    {
        var stamp = new MLStamp("m", "1", MLTasks.Classification, "p");

        Assert.Throws<ArgumentOutOfRangeException>(() => new MLPrediction("x", stamp, confidence));
    }

    [Fact]
    public void A_prediction_may_carry_no_confidence_and_a_stamp_may_not_be_empty()
    {
        var stamp = new MLStamp("m", "1", MLTasks.Anomaly, "p", new Dictionary<string, string> { ["k"] = "v" });

        Assert.Null(new MLPrediction(0.5, stamp).Confidence);
        Assert.Equal("v", stamp.Notes!["k"]);
        Assert.Throws<ArgumentException>(() => new MLStamp("", "1", MLTasks.Anomaly, "p"));
        Assert.Throws<ArgumentException>(() => new MLStamp("m", "1", " ", "p"));
        Assert.Throws<ArgumentException>(() => new MLStamp("m", "1", MLTasks.Anomaly, ""));
    }

    [Fact]
    public async Task The_batch_default_answers_each_row_in_order_through_the_single_row_call()
    {
        var predictor = new EchoPredictor();

        var answers = await ((IMLPredictor)predictor).PredictBatchAsync("echo", [Row(("n", 1)), Row(("n", 2)), Row(("n", 3))]);

        Assert.Equal([1, 2, 3], answers.Select(a => a.Value));
        Assert.Equal(3, predictor.Calls);
    }

    [Fact]
    public async Task One_unreadable_row_fails_the_whole_batch()
    {
        IMLPredictor predictor = new EchoPredictor();

        await Assert.ThrowsAsync<MLModelNotFoundException>(async () => await predictor.PredictBatchAsync("other", [Row(("n", 1))]));
    }

    [Fact]
    public void The_assembly_depends_on_the_platform_and_its_extension_abstractions_alone()
    {
        // A host that keeps no records in a database and serves no web endpoints starts from this assembly by itself:
        // nothing here may pull in the web stack, a data-access library or another layer of this framework. The
        // dependency-injection, options and hosting abstractions are what any host-neutral module needs to register itself.
        var references = typeof(MLCsv).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.NotEmpty(references);
        Assert.All(references, name => Assert.True(
            name.StartsWith("System.", StringComparison.Ordinal)
            || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
            || name is "System" or "mscorlib" or "netstandard",
            $"Iyu.ML references '{name}', which is neither the platform nor one of its extension abstractions."));
        Assert.DoesNotContain(references, n => n.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
            || n.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            || n.StartsWith("Iyu.", StringComparison.Ordinal));
    }

    private sealed class EchoPredictor : IMLPredictor
    {
        public int Calls { get; private set; }

        public ValueTask<MLPrediction> PredictAsync(string model, IReadOnlyDictionary<string, object?> row, CancellationToken cancellationToken = default)
        {
            if (model != "echo")
                throw new MLModelNotFoundException(model);
            Calls++;
            return ValueTask.FromResult(new MLPrediction(row["n"], new MLStamp(model, "1", MLTasks.Regression, Guid.NewGuid().ToString("N"))));
        }
    }
}
