using System.Security.Claims;
using System.Text.RegularExpressions;
using Iyu.ML;
using Iyu.ML.EntityFrameworkCore;
using Iyu.Tests.DataQuery;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Iyu.Tests.ML;

public class MLSite
{
    public int Id { get; set; }
    public string Region { get; set; } = "";
}

public class MLWorker
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public MLSite Site { get; set; } = null!;
}

public class MLTask
{
    public int Id { get; set; }
    public string Kind { get; set; } = "";
    public int? WorkerId { get; set; }
    public MLWorker? Worker { get; set; }
    public int Quantity { get; set; }
    public decimal? Rate { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
}

public class MLTaskDb(DbContextOptions<MLTaskDb> options) : DbContext(options)
{
    public DbSet<MLTask> Tasks => Set<MLTask>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MLSite>().ToTable("ml_site");
        modelBuilder.Entity<MLWorker>().ToTable("ml_worker");
        modelBuilder.Entity<MLTask>().ToTable("ml_task");
    }
}

/// <summary>What was known at a row's time, and that a prediction is asked with the values a stored row would have.</summary>
public sealed class PastValuesTests(PostgreSqlDatabase postgres, SqlServerDatabase sqlServer)
    : IClassFixture<PostgreSqlDatabase>, IClassFixture<SqlServerDatabase>, IDisposable
{
    private static readonly DateTime Day = new(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly ClaimsPrincipal Analyst = new(new ClaimsIdentity([new Claim("sub", "analyst")], "test"));

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"iyu-ml-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    private static void Minutes(MLDatasetBuilder<MLTask> dataset) => dataset
        .AsOf(t => t.StartedAt)
        .Feature(t => t.Id, "id")
        .Past<MLTask>("known", p => p
            .KnownAt(t => t.EndedAt)
            .Same(t => t.Kind, t => t.Kind)
            .Mean(t => (t.EndedAt!.Value - t.StartedAt).TotalMinutes, "mean")
            .Median(t => (t.EndedAt!.Value - t.StartedAt).TotalMinutes, "median")
            .Min(t => t.Quantity, "least")
            .Max(t => t.Quantity, "most")
            .Last(t => t.WorkerId, "last_worker"));

    private IHost Host(Action<MLDatasetBuilder<MLTask>> dataset, IMLReadGuard? guard = null, Action<DbContextOptionsBuilder>? database = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Services.AddDbContext<MLTaskDb>(database ?? (o => o.UseSqlite($"Data Source={_file}")));
        builder.Services.AddIyuMLEntityFramework<MLTaskDb>(ef => ef.Dataset("tasks", dataset));
        if (guard is not null) builder.Services.AddSingleton(guard);
        builder.Services.AddIyuML(o => { if (guard is null) o.NoReadPolicies(); });
        return builder.Build();
    }

    private static MLTask Task(string kind, double start, double? end, int quantity = 1, int? worker = null) => new()
    {
        Kind = kind, StartedAt = Day.AddHours(start), EndedAt = end is { } e ? Day.AddHours(e) : null, Quantity = quantity, WorkerId = worker,
    };

    private static async Task SaveAsync(IHost app, params object[] entities)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MLTaskDb>();
        await db.Database.EnsureCreatedAsync();
        // One at a time, so the ids follow the order they are written in.
        foreach (var entity in entities)
        {
            db.Add(entity);
            await db.SaveChangesAsync();
        }
    }

    private static async Task<List<IReadOnlyDictionary<string, object?>>> Read(IHost app)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        await foreach (var row in app.Services.GetRequiredService<IMLDatasetSource>().ReadAsync("tasks", Analyst)) rows.Add(row);
        return rows;
    }

    private static Task<IReadOnlyDictionary<string, object?>?> Input(IHost app, object subject) =>
        app.Services.GetRequiredService<IMLDatasetSource>().InputAsync("tasks", subject, Analyst);

    [Fact]
    public async Task Only_what_was_known_before_a_row_began_counts()
    {
        using var app = Host(Minutes);
        await SaveAsync(app,
            new MLWorker { Site = new MLSite() }, new MLWorker { Site = new MLSite() },
            Task("a", 1, 2, quantity: 5, worker: 1),    // 1: nothing before it
            Task("a", 1.5, 4, quantity: 9, worker: 2),  // 2: 1 is still open
            Task("b", 1, 2),                            // 3: another kind
            Task("a", 2, 3, quantity: 7),               // 4: 1 ended at this very moment, which is not before
            Task("a", 3.5, 5),                          // 5: knows 1 and 4, not 2, which began earlier and is still open
            Task("a", 6, null));                        // 6: knows 1, 4, 2, 5

        var rows = (await Read(app)).ToDictionary(r => (int)r["id"]!);

        Assert.Equal([0, 0, 0, 0, 2, 4], Enumerable.Range(1, 6).Select(i => (int)rows[i]["known"]!));
        Assert.Null(rows[1]["mean"]);
        Assert.Null(rows[1]["median"]);
        Assert.Equal((60.0, 60.0, 5.0, 7.0), (rows[5]["mean"], rows[5]["median"], rows[5]["least"], rows[5]["most"]));
        // Minutes 60, 60, 150, 90.
        Assert.Equal((90.0, 75.0, 1.0, 9.0), (rows[6]["mean"], rows[6]["median"], rows[6]["least"], rows[6]["most"]));
        // The last one known has no worker, so the last worker is the one before it.
        Assert.Equal(2, rows[6]["last_worker"]);
    }

    [Fact]
    public async Task A_record_that_became_known_later_changes_no_earlier_row()
    {
        using var app = Host(Minutes);
        await SaveAsync(app, Task("a", 1, 2), Task("a", 3, 4), Task("a", 5, 6));
        var before = await Read(app);

        await SaveAsync(app, Task("a", 0, 5.5, quantity: 1000));
        var after = (await Read(app)).ToDictionary(r => r["id"]!);

        foreach (var row in before)
            Assert.Equal(row, after[row["id"]!]);
    }

    [Fact]
    public Task A_prediction_is_asked_with_the_values_a_stored_row_would_have() => Same(null);

    [PostgreSqlFact]
    public Task A_prediction_is_asked_with_the_values_a_stored_row_would_have_on_postgresql() => Same(o => o.UseNpgsql(postgres.ConnectionString));

    [SqlServerFact]
    public Task A_prediction_is_asked_with_the_values_a_stored_row_would_have_on_sql_server() => Same(o => o.UseSqlServer(sqlServer.ConnectionString));

    private async Task Same(Action<DbContextOptionsBuilder>? database)
    {
        using var app = Host(d => d
            .AsOf(t => t.StartedAt)
            .Feature(t => t.Kind)
            .Feature(t => t.Worker!.Site.Region, "region")
            .Feature(t => t.Rate)
            .Feature(t => t.StartedAt.Hour * 60 + t.StartedAt.Minute, "minute")
            .Feature(t => t.Rate / t.Quantity, "each")
            .Past<MLTask>("of_worker", p => p
                .KnownAt(t => t.EndedAt).Same(t => t.WorkerId, t => t.WorkerId)
                .Mean(t => (t.EndedAt!.Value - t.StartedAt).TotalMinutes / t.Quantity, "worker_mean")
                .Median(t => t.Rate, "worker_rate"))
            .Past<MLTask>("of_region", p => p
                .KnownAt(t => t.EndedAt).Same(t => t.Worker!.Site.Region, t => t.Worker!.Site.Region).Same(t => t.Kind, t => t.Kind)
                .Where(t => t.Quantity > 0)
                .Median(t => (t.EndedAt!.Value - t.StartedAt).TotalMinutes, "region_median")
                .Last(t => t.Kind, "region_last"))
            .Group(t => t.Worker!.SiteId, "site")
            .Key(t => t.WorkerId, "worker")
            .LabelKnownAt(t => t.EndedAt)
            .Label(t => (t.EndedAt!.Value - t.StartedAt).TotalMinutes, "minutes"), database: database);

        if (database is not null)
        {
            // The fixture's database holds other tables, so the context's own have to be made by script.
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MLTaskDb>();
            foreach (var batch in Regex.Split(db.Database.GenerateCreateScript(), @"^GO\s*$", RegexOptions.Multiline).Where(b => !string.IsNullOrWhiteSpace(b)))
                await db.Database.ExecuteSqlRawAsync(batch);
        }

        var random = new Random(7);
        var workers = Enumerable.Range(0, 5).Select(i => new MLWorker { Site = new MLSite { Region = i % 2 == 0 ? "north" : "south" } }).ToArray();
        var tasks = Enumerable.Range(0, 120).Select(_ =>
        {
            var start = Day.AddSeconds(random.Next(0, 400_000)).AddMicroseconds(random.Next(1_000_000));
            return new MLTask
            {
                Kind = random.Next(2) == 0 ? "a" : "A",
                Worker = random.Next(8) == 0 ? null : workers[random.Next(5)],
                Quantity = random.Next(0, 4),
                Rate = random.Next(5) == 0 ? null : random.Next(1, 1000) / 100m,
                StartedAt = start,
                EndedAt = random.Next(10) == 0 ? null : start.AddSeconds(random.Next(1, 40_000)),
            };
        }).ToArray();
        await SaveAsync(app, [.. workers, .. tasks]);

        var stored = await Read(app);
        Assert.Equal(120, stored.Count);
        Assert.Contains(stored, r => r["of_region"] is > 3);
        var inputs = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var task in tasks.OrderBy(t => t.StartedAt))
            inputs.Add((await Input(app, new MLTask
            {
                Kind = task.Kind, WorkerId = task.WorkerId, Quantity = task.Quantity, Rate = task.Rate, StartedAt = task.StartedAt,
            }))!);

        for (var i = 0; i < stored.Count; i++)
        {
            Assert.Equal(stored[i].Where(c => c.Key is not ("minutes" or "EndedAt")).ToDictionary(), inputs[i].ToDictionary());
            Assert.Equal(stored[i].Count - 2, inputs[i].Count);
        }
    }

    [Fact]
    public async Task An_entity_set_on_the_navigation_is_followed_without_its_key_on_the_subject()
    {
        using var app = Host(d => d.Feature(t => t.Worker!.Site.Region, "region"));
        var worker = new MLWorker { Site = new MLSite { Region = "east" } };
        await SaveAsync(app, worker);

        Assert.Equal("east", (await Input(app, new MLTask { Worker = new MLWorker { Id = worker.Id } }))!["region"]);
        Assert.Null((await Input(app, new MLTask()))!["region"]);
        Assert.Null((await Input(app, new MLTask { WorkerId = 999 }))!["region"]);
    }

    [Fact]
    public async Task A_subject_of_another_type_or_without_its_time_is_refused_at_the_call()
    {
        using var app = Host(Minutes);

        await Assert.ThrowsAsync<ArgumentException>(() => Input(app, new MLWorker()));
        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => Input(app, new MLTask { Kind = "a" }));
        Assert.Contains("StartedAt", refusal.Message);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            app.Services.GetRequiredService<IMLDatasetSource>().InputAsync("tasks", Task("a", 1, null), new ClaimsPrincipal(new ClaimsIdentity())));
    }

    private sealed class Guard(Type? closed, params (Type, string)[] refused) : IMLReadGuard
    {
        public string? RefusalFor(Type entity, string property) => refused.Contains((entity, property)) ? "a read policy guards it" : null;

        public ValueTask<bool> MayReadAsync(Type entity, ClaimsPrincipal caller, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(entity != closed);
    }

    [Theory]
    [InlineData(nameof(MLTask.EndedAt))]   // when it became known, and part of the value
    [InlineData(nameof(MLTask.Rate))]      // the value
    [InlineData(nameof(MLTask.WorkerId))]  // the key
    [InlineData(nameof(MLTask.Quantity))]  // the filter
    [InlineData(nameof(MLTask.StartedAt))] // the row's time
    public async Task A_guarded_property_stops_the_host_when_only_the_past_reads_it(string property)
    {
        using var app = Host(d => d
            .AsOf(t => t.StartedAt)
            .Feature(t => t.Kind)
            .Past<MLTask>("known", p => p
                .KnownAt(t => t.EndedAt).Same(t => t.WorkerId, t => t.WorkerId).Where(t => t.Quantity > 0).Max(t => t.Rate, "rate")),
            new Guard(null, (typeof(MLTask), property)));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());

        Assert.Contains($"MLTask.{property}", refusal.Message);
    }

    [Fact]
    public async Task A_guarded_property_stops_the_host_when_it_is_only_the_rows_side_of_a_key()
    {
        using var app = Host(d => d.AsOf(t => t.StartedAt)
            .Past<MLSite>("sites", p => p.KnownAt(s => s.Id > 0 ? new DateTime(2026, 1, 1) : DateTime.UnixEpoch).Same(t => t.Quantity, s => s.Id)),
            new Guard(null, (typeof(MLTask), nameof(MLTask.Quantity))));

        Assert.Contains("MLTask.Quantity", (await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync())).Message);
    }

    [Fact]
    public async Task A_caller_who_may_not_read_the_past_entity_gets_neither_rows_nor_an_input()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Services.AddDbContext<MLTaskDb>(o => o.UseSqlite($"Data Source={_file}"));
        builder.Services.AddIyuMLEntityFramework<MLTaskDb>(ef => ef.Dataset<MLTask>("tasks", d => d
            .AsOf(t => t.StartedAt).Feature(t => t.Kind)
            .Past<MLSite>("sites", p => p.KnownAt(s => s.Id > 0 ? new DateTime(2026, 1, 1) : DateTime.UnixEpoch).Same(t => t.Quantity, s => s.Id))));
        builder.Services.AddSingleton<IMLReadGuard>(new Guard(typeof(MLSite)));
        builder.Services.AddIyuML(_ => { });
        using var app = builder.Build();
        await SaveAsync(app, Task("a", 1, 2));

        Assert.Empty(await Read(app));
        Assert.Null(await Input(app, Task("a", 1, null)));
    }

    [Fact]
    public void A_look_at_the_past_says_when_whose_and_from_which_moment()
    {
        Assert.Contains("KnownAt", Refused(d => d.AsOf(t => t.StartedAt).Past<MLTask>("n", p => p.Same(t => t.Kind, t => t.Kind))));
        Assert.Contains("Same", Refused(d => d.AsOf(t => t.StartedAt).Past<MLTask>("n", p => p.KnownAt(t => t.EndedAt))));
        Assert.Contains("AsOf", Refused(d => d.Feature(t => t.Kind).Past<MLTask>("n", p => p.KnownAt(t => t.EndedAt).Same(t => t.Kind, t => t.Kind))));
        Assert.Contains("same type", Refused(d => d.AsOf(t => t.StartedAt).Past<MLTask>("n", p => p.KnownAt(t => t.Quantity).Same(t => t.Kind, t => t.Kind))));
        Assert.Contains("not a number", Refused(d => d.AsOf(t => t.StartedAt).Past<MLTask>("n", p => p.KnownAt(t => t.EndedAt).Same(t => t.Kind, t => t.Kind).Mean(t => t.Kind, "k"))));
        Refused(d => d.AsOf(t => t.Quantity));
        Refused(d => d.AsOf(t => t.StartedAt.AddDays(-1)));
        Refused(d => d.AsOf(t => t.StartedAt).AsOf(t => t.EndedAt));

        static string Refused(Action<MLDatasetBuilder<MLTask>> dataset) =>
            Assert.Throws<ArgumentException>(() => new MLEntityFrameworkBuilder<MLTaskDb>().Dataset("tasks", dataset)).Message;
    }

    [Fact]
    public async Task A_past_value_that_does_not_fit_its_type_names_the_column()
    {
        using var app = Host(d => d.AsOf(t => t.StartedAt)
            .Past<MLTask>("n", p => p.KnownAt(t => t.EndedAt).Same(t => t.Kind, t => t.Kind).Max(t => t.Quantity * 2, "doubled")));
        await SaveAsync(app, Task("a", 1, 2, quantity: int.MaxValue));

        Assert.Contains("'doubled'", (await Assert.ThrowsAsync<InvalidOperationException>(() => Read(app))).Message);
    }

    [Fact]
    public void Records_known_at_the_same_moment_give_the_same_numbers_in_any_order()
    {
        var random = new Random(3);
        var records = Enumerable.Range(0, 200)
            .Select(i => new PastRecord(Day.AddHours(i / 20), ["k"], [random.NextDouble() * 1e6, random.NextDouble(), random.Next(5)])).ToList();
        PastStatistic[] statistics = [PastStatistic.Mean, PastStatistic.Median, PastStatistic.Last];

        var expected = new PastFollower([.. records], statistics).Before(Day.AddDays(1), ["k"]);
        for (var i = 0; i < 20; i++)
            Assert.Equal(expected, new PastFollower([.. records.OrderBy(_ => random.Next())], statistics).Before(Day.AddDays(1), ["k"]));

        var sorted = records.Select(r => (double)r.Values[1]!).Order().ToList();
        Assert.Equal((sorted[99] + sorted[100]) / 2, (double)expected[2]!, 12);
        Assert.Equal(records.Average(r => (double)r.Values[0]!), (double)expected[1]!, 6);
    }

    [Fact]
    public void Times_that_cannot_be_compared_are_refused_and_so_are_rows_out_of_order()
    {
        var follower = new PastFollower([new PastRecord(Day, ["k"], [])], []);

        Assert.Throws<InvalidOperationException>(() => follower.Before(DateTime.SpecifyKind(Day.AddDays(1), DateTimeKind.Local), ["k"]));
        var other = new PastFollower([], []);
        other.Before(Day, ["k"]);
        Assert.Throws<InvalidOperationException>(() => other.Before(Day.AddTicks(-1), ["k"]));
    }
}
