using System.Security.Claims;
using Iyu.ML;
using Iyu.ML.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Iyu.Tests.ML;

/// <summary>Columns that say when, whose and which a row is, declared over the application's entities.</summary>
public sealed class ColumnRoleDatasetTests : IDisposable
{
    private static readonly DateTime Day = new(2026, 3, 2, 0, 0, 0, DateTimeKind.Unspecified);
    private static readonly ClaimsPrincipal Analyst = new(new ClaimsIdentity([new Claim("sub", "analyst")], "test"));

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"iyu-ml-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    private IHost Host(Action<MLDatasetBuilder<MLTask>> dataset, IMLReadGuard? guard = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Services.AddDbContext<MLTaskDb>(o => o.UseSqlite($"Data Source={_file}"));
        builder.Services.AddIyuMLEntityFramework<MLTaskDb>(ef => ef.Dataset("tasks", dataset));
        if (guard is not null) builder.Services.AddSingleton(guard);
        builder.Services.AddIyuML(o => { if (guard is null) o.NoReadPolicies(); });
        return builder.Build();
    }

    private static void Roles(MLDatasetBuilder<MLTask> dataset) => dataset
        .Key(t => t.Id)
        .AsOf(t => t.StartedAt, "asked")
        .Group(t => t.Kind, "batch")
        .Feature(t => t.Kind, "kind")
        .Feature(t => t.StartedAt.Hour, "hour")
        .Label(t => (t.EndedAt!.Value - t.StartedAt).TotalMinutes, "minutes")
        .LabelKnownAt(t => t.EndedAt);

    [Fact]
    public async Task A_dataset_is_exported_with_its_roles_and_split_at_a_moment()
    {
        using var app = Host(Roles);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MLTaskDb>();
            await db.Database.EnsureCreatedAsync();
            foreach (var (kind, start, end) in new[] { ("a", 1, 2), ("b", 2, 9), ("a", 6, 7), ("b", 6, 8) })
            {
                db.Add(new MLTask { Kind = kind, StartedAt = Day.AddHours(start), EndedAt = Day.AddHours(end) });
                await db.SaveChangesAsync();
            }
        }
        var source = app.Services.GetRequiredService<IMLDatasetSource>();
        var definition = Assert.Single(source.Datasets);

        var file = new StringWriter();
        await MLCsv.WriteAsync(definition, source.ReadAsync("tasks", Analyst), file);
        var split = await MLTimeSplit.AtAsync(definition, source.ReadAsync("tasks", Analyst), Day.AddHours(5));

        Assert.StartsWith("Id,asked,batch,kind,hour,minutes,EndedAt\r\n1,2026-03-02T01:00:00.0000000,a,a,1,60,2026-03-02T02:00:00.0000000\r\n", file.ToString(), StringComparison.Ordinal);
        Assert.Equal(["kind", "hour"], definition.Features);
        Assert.Equal([1], split.Training.Select(r => r["Id"]));
        Assert.Equal([4], split.Test.Select(r => r["Id"]));
        Assert.Equal((1, 1), (split.LabelNotKnownYet, split.GroupInTraining));
    }

    [Fact]
    public async Task An_input_says_which_and_whose_but_not_when_the_answer_became_known()
    {
        using var app = Host(Roles);

        var input = await app.Services.GetRequiredService<IMLDatasetSource>()
            .InputAsync("tasks", new MLTask { Id = 12, Kind = "a", StartedAt = Day.AddHours(3), EndedAt = Day.AddHours(4) }, Analyst);

        Assert.Equal(["Id", "asked", "batch", "kind", "hour"], input!.Keys);
        Assert.Equal(12, input["Id"]);
    }

    private sealed class Guard(string refused) : IMLReadGuard
    {
        public string? RefusalFor(Type entity, string property) => property == refused ? "a read policy guards it" : null;

        public ValueTask<bool> MayReadAsync(Type entity, ClaimsPrincipal caller, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
    }

    [Theory]
    [InlineData(nameof(MLTask.Id), "as a key")]
    [InlineData(nameof(MLTask.StartedAt), "as a row's time")]
    [InlineData(nameof(MLTask.Kind), "as a group")]
    [InlineData(nameof(MLTask.EndedAt), "as a time the label became known")]
    public async Task A_guarded_property_stops_the_host_in_any_role(string property, string use)
    {
        using var app = Host(d => d
            .Key(t => t.Id).AsOf(t => t.StartedAt).Group(t => t.Kind).Feature(t => t.Rate).Label(t => t.Quantity).LabelKnownAt(t => t.EndedAt), new Guard(property));

        Assert.Contains($"MLTask.{property} cannot be read {use}", (await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync())).Message);
    }

    [Fact]
    public void The_answer_is_in_no_other_column_but_may_be_the_moment_it_became_known()
    {
        Assert.Contains("which is the answer", Refused(d => d.Feature(t => t.Kind).Label(t => t.Quantity).Key(t => t.Quantity, "which")));
        Assert.Contains("which is the answer", Refused(d => d.Feature(t => t.Kind).Group(t => t.Quantity / 10, "whose").Label(t => t.Quantity)));
        Assert.Contains("which is the answer", Refused(d => d.Feature(t => t.Kind).Label(t => t.StartedAt).AsOf(t => t.StartedAt, "asked")));

        new MLEntityFrameworkBuilder<MLTaskDb>().Dataset<MLTask>("tasks", d => d
            .Feature(t => t.Kind).AsOf(t => t.StartedAt).Label(t => t.EndedAt, "finished").LabelKnownAt(t => t.EndedAt));
        new MLEntityFrameworkBuilder<MLTaskDb>().Dataset<MLTask>("tasks", d => d
            .Feature(t => t.Kind).AsOf(t => t.StartedAt).LabelKnownAt(t => t.EndedAt).Label(t => t.EndedAt, "finished"));
    }

    [Fact]
    public void A_role_is_said_once_with_a_name_of_its_own_and_times_of_one_type()
    {
        Assert.Contains("one group", Refused(d => d.Feature(t => t.Rate).Group(t => t.Kind).Group(t => t.WorkerId)));
        Assert.Contains("once", Refused(d => d.Label(t => t.Quantity).LabelKnownAt(t => t.EndedAt).LabelKnownAt(t => t.EndedAt, "again")));
        Assert.Contains("more than once", Refused(d => d.Feature(t => t.Kind).Group(t => t.Kind)));
        Assert.Contains("no label column", Refused(d => d.Feature(t => t.Kind).LabelKnownAt(t => t.EndedAt)));
        Assert.Contains("same type", Refused(d => d.AsOf(t => t.StartedAt).LabelKnownAt(t => t.Quantity)));
        Assert.Contains("same type", Refused(d => d.LabelKnownAt(t => t.Quantity).AsOf(t => t.StartedAt)));
    }

    private static string Refused(Action<MLDatasetBuilder<MLTask>> dataset) =>
        Assert.Throws<ArgumentException>(() => new MLEntityFrameworkBuilder<MLTaskDb>().Dataset("tasks", dataset)).Message;
}
