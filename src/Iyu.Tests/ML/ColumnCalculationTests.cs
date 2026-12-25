using System.Linq.Expressions;
using Iyu.ML.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Iyu.Tests.ML;

/// <summary>What a calculated column computes from the stored values, and what it refuses to be made of.</summary>
public sealed class ColumnCalculationTests
{
    public enum Grade { Low, High }

    public class Part
    {
        public int Id { get; set; }
        public int Count { get; set; }
        public int? Spare { get; set; }
        public double Weight { get; set; }
        public decimal Price { get; set; }
        public string Name { get; set; } = "";
        public Grade Grade { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime? EndedAt { get; set; }
        public DateOnly Due { get; set; }
        public Part? Parent { get; set; }
        public List<Part> Children { get; set; } = [];
        public int PublicField;
    }

    private static readonly DateTime Noon = new(2026, 3, 2, 12, 30, 0, DateTimeKind.Utc); // a Monday

    private static object? Compute<TValue>(Expression<Func<Part, TValue>> column, params object?[] stored) =>
        ColumnCalculation.Of(column).Compute(stored);

    [Fact]
    public void Arithmetic_follows_the_types_it_was_written_in()
    {
        Assert.Equal(3, Compute(p => p.Count / 2, 7));
        Assert.Equal(3.5, Compute(p => p.Count / 2.0, 7));
        Assert.Equal(2.5m, Compute(p => p.Price * 2 - 0.5m, 1.5m));
        Assert.Equal(-1, Compute(p => -(p.Count % 2), 7));
        Assert.Equal(90.0, Compute(p => (p.EndedAt!.Value - p.StartedAt).TotalMinutes, Noon.AddMinutes(90), Noon));
        Assert.Equal(3, Compute(p => p.Due.DayNumber - p.StartedAt.Day, new DateOnly(1, 1, 6), new DateTime(2026, 1, 2)));
    }

    [Fact]
    public void The_parts_of_a_date_are_values()
    {
        Assert.Equal(12, Compute(p => p.StartedAt.Hour, Noon));
        Assert.Equal(DayOfWeek.Monday, Compute(p => p.StartedAt.DayOfWeek, Noon));
        Assert.Equal(new TimeSpan(12, 30, 0), Compute(p => p.StartedAt.TimeOfDay, Noon));
        Assert.Equal(Noon.Date, Compute(p => p.StartedAt.Date, Noon));
    }

    [Fact]
    public void A_value_used_twice_is_read_once()
    {
        var calculation = ColumnCalculation.Of((Expression<Func<Part, int>>)(p => p.Count * p.Count + p.Parent!.Count));

        Assert.Equal(["Count", "Parent.Count"], calculation.Reads.Select(r => r.Key));
        Assert.Equal(13, calculation.Compute([3, 4]));
    }

    [Fact]
    public void A_missing_value_makes_the_result_missing()
    {
        Assert.Null(Compute(p => p.Count + 1, [null]));
        Assert.Null(Compute(p => (p.EndedAt!.Value - p.StartedAt).TotalMinutes, null, Noon));
        Assert.Null(Compute(p => p.Spare > 3, [null]));
        Assert.Null(Compute(p => p.Name == "a", [null]));
        Assert.Null(Compute(p => p.Name != "a", [null]));
        Assert.Null(Compute(p => p.Spare > 3 ? 1 : 0, [null]));
        Assert.Null(Compute(p => !(p.Spare > 3), [null]));
    }

    [Fact]
    public void Only_a_fallback_or_a_test_for_null_looks_at_whether_a_value_is_there()
    {
        Assert.Equal(0, Compute(p => p.Spare ?? 0, [null]));
        Assert.Equal(5, Compute(p => p.Spare ?? 0, 5));
        Assert.Equal(7, Compute(p => (int?)p.Parent!.Count ?? p.Count, null, 7));
        Assert.Equal(true, Compute(p => p.EndedAt == null, [null]));
        Assert.Equal(false, Compute(p => p.EndedAt == null, Noon));
        Assert.Equal(false, Compute(p => p.Spare.HasValue, [null]));
        Assert.Equal(true, Compute(p => p.Name != null, "x"));
        string? none = null;
        Assert.Equal(true, Compute(p => p.Name == none, [null]));
    }

    [Fact]
    public void A_part_that_is_not_evaluated_cannot_make_the_result_missing()
    {
        Assert.Equal(false, Compute(p => p.EndedAt != null && p.EndedAt > p.StartedAt, null, Noon));
        Assert.Equal(true, Compute(p => p.EndedAt == null || p.EndedAt > p.StartedAt, null, Noon));
        Assert.Equal(1, Compute(p => p.Count > 0 ? 1 : p.Spare!.Value, 2, null));
        // Evaluated, and missing.
        Assert.Null(Compute(p => p.EndedAt > p.StartedAt && p.EndedAt != null, null, Noon));
    }

    [Fact]
    public void Nothing_divided_by_zero_and_nothing_that_is_not_a_number()
    {
        Assert.Null(Compute(p => 10 / p.Count, 0));
        Assert.Null(Compute(p => 10 % p.Count, 0));
        Assert.Null(Compute(p => 1 / p.Weight, 0.0));
        Assert.Null(Compute(p => 1 / p.Price, 0m));
        Assert.Null(Compute(p => 1 / p.Weight > 5, 0.0));
        Assert.Null(Compute(p => (p.EndedAt!.Value - p.StartedAt) / (p.EndedAt.Value - p.StartedAt), Noon, Noon));
        Assert.Null(Compute(p => p.Weight * 10, double.MaxValue));
    }

    [Fact]
    public void An_integer_that_does_not_fit_fails_instead_of_wrapping_around()
    {
        Assert.Throws<OverflowException>(() => Compute(p => p.Count + 1, int.MaxValue));
        Assert.Throws<OverflowException>(() => Compute(p => (int)p.Weight, 1e12));
    }

    [Fact]
    public void A_fixed_value_is_read_when_the_column_is_declared()
    {
        var threshold = 5;
        var over = ColumnCalculation.Of((Expression<Func<Part, bool>>)(p => p.Count > threshold));
        threshold = 100;

        Assert.Equal(true, over.Compute([6]));
        Assert.Equal(true, Compute(p => p.StartedAt >= new DateTime(2026, 1, 1), Noon));
        Assert.Equal(true, Compute(p => p.Grade == Grade.High, Grade.High));
        Assert.Equal(true, Compute(p => p.StartedAt > DateTime.UnixEpoch, Noon));
    }

    [Fact]
    public void What_could_not_be_named_or_would_differ_later_is_refused()
    {
        Refused(p => p.StartedAt < DateTime.UtcNow);
        Refused(p => (DateTime.Now - p.StartedAt).TotalDays);
        Refused(p => p.Name.ToUpper());
        Refused(p => p.Name.Length);
        Refused(p => p.Name + "x");
        Refused(p => Math.Abs(p.Count));
        Refused(p => EF.Property<int>(p, "Count") + 1);
        Refused(p => ((Part)(object)p).Count + 1);
        Refused(p => p.Children.Count);
        Refused(p => p.Children.Count(c => c.Count > 1));
        Refused(p => p.Children.Select(c => c.Count).Sum());
        Refused(p => new { p.Count });
        Refused(p => p.PublicField + 1);
        Refused(p => (DateTimeOffset)p.StartedAt);
        Refused(p => p.Spare.GetValueOrDefault());
        Refused(p => 1);
        Refused(p => p);

        static void Refused<TValue>(Expression<Func<Part, TValue>> column) =>
            Assert.Throws<ArgumentException>(() => new MLDatasetBuilder<Part>().Feature(column, "column"));
    }

    [Fact]
    public void Anything_but_the_entitys_own_property_needs_a_name()
    {
        new MLDatasetBuilder<Part>().Feature(p => p.Count).Feature(p => p.Parent!.Count, "parent_count").Feature(p => p.Count + 1, "next");

        Assert.Throws<ArgumentException>(() => new MLDatasetBuilder<Part>().Feature(p => p.Parent!.Count));
        Assert.Throws<ArgumentException>(() => new MLDatasetBuilder<Part>().Feature(p => p.Count + 1));
    }

    [Fact]
    public void An_input_that_reads_the_answer_is_refused_whichever_is_declared_first()
    {
        Assert.Throws<ArgumentException>(() => new MLDatasetBuilder<Part>().Label(p => p.Weight).Feature(p => p.Weight * 2, "double"));
        Assert.Throws<ArgumentException>(() => new MLDatasetBuilder<Part>().Feature(p => p.Weight * 2, "double").Label(p => p.Weight));
        Assert.Throws<ArgumentException>(() => new MLDatasetBuilder<Part>()
            .Feature(p => (p.EndedAt!.Value - p.StartedAt).TotalMinutes, "minutes")
            .Label(q => (q.EndedAt!.Value - q.StartedAt).TotalMinutes, "answer"));
        // The hour it started is an honest input for how long it took.
        new MLDatasetBuilder<Part>().Feature(p => p.StartedAt.Hour, "hour").Label(p => (p.EndedAt!.Value - p.StartedAt).TotalMinutes, "minutes");
        // The same property of another entity is another value.
        new MLDatasetBuilder<Part>().Feature(p => p.Parent!.Weight, "parent_weight").Label(p => p.Weight);
    }
}
