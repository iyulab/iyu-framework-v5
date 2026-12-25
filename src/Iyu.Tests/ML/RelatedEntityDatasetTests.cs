using System.Security.Claims;
using Iyu.ML;
using Iyu.ML.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Iyu.Tests.ML;

public class MLLine
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Secret { get; set; } = "";
}

public class MLMachine
{
    public int Id { get; set; }
    public int Age { get; set; }
    public int LineId { get; set; }
    public MLLine Line { get; set; } = null!;
}

public class MLJob
{
    public int Id { get; set; }
    public int? MachineId { get; set; }
    public MLMachine? Machine { get; set; }
    public int Quantity { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime EndedAt { get; set; }
}

public class MLJobDb(DbContextOptions<MLJobDb> options) : DbContext(options)
{
    public DbSet<MLJob> Jobs => Set<MLJob>();
}

/// <summary>A dataset whose row is made of more than one entity: what is read, what is computed, and that every road to a value is guarded.</summary>
public sealed class RelatedEntityDatasetTests : IDisposable
{
    private static readonly DateTime Eight = new(2026, 3, 2, 8, 0, 0);
    private static readonly ClaimsPrincipal Analyst = new(new ClaimsIdentity([new Claim("sub", "analyst")], "test"));

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"iyu-ml-{Guid.NewGuid():N}.db");
    private readonly List<string> _sql = [];

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    private sealed class Guard(params (Type, string)[] refused) : IMLReadGuard
    {
        public Type? Closed { get; init; }

        public List<Type> Asked { get; } = [];

        public string? RefusalFor(Type entity, string property) => refused.Contains((entity, property)) ? "a read policy guards it" : null;

        public ValueTask<bool> MayReadAsync(Type entity, ClaimsPrincipal caller, CancellationToken cancellationToken = default)
        {
            Asked.Add(entity);
            return ValueTask.FromResult(entity != Closed);
        }
    }

    private IHost Host(Action<MLDatasetBuilder<MLJob>> columns, IMLReadGuard? guard = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Services.AddDbContext<MLJobDb>(o => o.UseSqlite($"Data Source={_file}").LogTo(_sql.Add, LogLevel.Information));
        builder.Services.AddIyuMLEntityFramework<MLJobDb>(ef => ef.Dataset("jobs", columns));
        if (guard is not null) builder.Services.AddSingleton(guard);
        builder.Services.AddIyuML(o => { if (guard is null) o.NoReadPolicies(); });
        return builder.Build();
    }

    private static void Seed(IHost app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MLJobDb>();
        db.Database.EnsureCreated();
        var press = new MLMachine { Age = 4, Line = new MLLine { Name = "north", Secret = "s" } };
        db.Jobs.AddRange(
            new MLJob { Machine = press, Quantity = 10, StartedAt = Eight, EndedAt = Eight.AddMinutes(30) },
            new MLJob { Machine = null, Quantity = 0, StartedAt = Eight.AddHours(5), EndedAt = Eight.AddHours(6) });
        db.SaveChanges();
    }

    private static async Task<List<IReadOnlyDictionary<string, object?>>> Read(IHost app)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        await foreach (var row in app.Services.GetRequiredService<IMLDatasetSource>().ReadAsync("jobs", Analyst)) rows.Add(row);
        return rows;
    }

    [Fact]
    public async Task One_row_is_made_of_three_entities_and_calculations()
    {
        using var app = Host(d => d
            .Feature(j => j.Machine!.Age, "machine_age")
            .Feature(j => j.Machine!.Line.Name, "line")
            .Feature(j => (int?)j.Machine!.Age ?? -1, "age_or_unknown")
            .Feature(j => j.StartedAt.Hour, "hour")
            .Label(j => (j.EndedAt - j.StartedAt).TotalMinutes / j.Quantity, "minutes_each"));
        Seed(app);
        await app.StartAsync();

        var source = app.Services.GetRequiredService<IMLDatasetSource>();
        var text = new StringWriter();
        await MLCsv.WriteAsync(source.Datasets[0], source.ReadAsync("jobs", Analyst), text);

        // The rows come in no particular order.
        Assert.Equal([",,-1,13,", "4,north,4,8,3", "machine_age,line,age_or_unknown,hour,minutes_each"],
            text.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
        await app.StopAsync();
    }

    [Fact]
    public async Task The_database_selects_the_stored_values_and_computes_nothing()
    {
        using var app = Host(d => d.Feature(j => j.Quantity * 7919, "scaled").Feature(j => j.Machine!.Line.Name, "line"));
        Seed(app);
        _sql.Clear();

        await Read(app);

        var select = Assert.Single(_sql, s => s.Contains("SELECT", StringComparison.Ordinal));
        Assert.Contains("Quantity", select);
        Assert.DoesNotContain("7919", select);
        Assert.DoesNotContain("Secret", select);
        Assert.DoesNotContain("Age", select);
    }

    [Fact]
    public async Task A_filter_may_test_a_related_entity()
    {
        using var app = Host(d => d.Feature(j => j.Quantity).Where(j => j.Machine!.Line.Name == "north"));
        Seed(app);

        Assert.Equal(10, Assert.Single(await Read(app))["Quantity"]);
    }

    public static TheoryData<string, Type, string> Roads => new()
    {
        { "stored value", typeof(MLLine), "Secret" },
        { "calculation", typeof(MLLine), "Secret" },
        { "filter", typeof(MLLine), "Secret" },
        { "stored value", typeof(MLJob), "Machine" },
        { "stored value", typeof(MLJob), "MachineId" },
        { "calculation", typeof(MLMachine), "LineId" },
        { "filter", typeof(MLMachine), "Line" },
    };

    [Theory]
    [MemberData(nameof(Roads))]
    public async Task A_guarded_property_stops_the_host_on_every_road_to_it(string road, Type entity, string property)
    {
        using var app = Host(d =>
        {
            d.Feature(j => j.Quantity);
            if (road == "stored value") d.Feature(j => j.Machine!.Line.Secret, "s");
            if (road == "calculation") d.Feature(j => j.Machine!.Line.Secret == "x" ? 1 : 0, "s");
            if (road == "filter") d.Where(j => j.Machine!.Line.Secret != "x");
        }, new Guard((entity, property)));
        Seed(app);

        var atStart = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
        var atRead = await Assert.ThrowsAsync<InvalidOperationException>(() => Read(app));

        Assert.Contains($"{entity.Name}.{property}", atStart.Message);
        Assert.Contains($"{entity.Name}.{property}", atRead.Message);
    }

    [Theory]
    [InlineData(typeof(MLJob))]
    [InlineData(typeof(MLMachine))]
    [InlineData(typeof(MLLine))]
    public async Task A_caller_who_may_not_read_one_of_the_entities_gets_no_rows(Type closed)
    {
        using var app = Host(d => d.Feature(j => j.Machine!.Line.Name, "line"), new Guard { Closed = closed });
        Seed(app);
        _sql.Clear();

        Assert.Empty(await Read(app));
        Assert.DoesNotContain(_sql, s => s.Contains("SELECT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_entity_the_dataset_does_not_use_is_not_asked_about()
    {
        var guard = new Guard { Closed = typeof(MLLine) };
        using var app = Host(d => d.Feature(j => j.Machine!.Age, "age"), guard);
        Seed(app);

        Assert.Equal(2, (await Read(app)).Count);
        Assert.Equal([typeof(MLJob), typeof(MLMachine)], guard.Asked);
    }

    [Fact]
    public async Task A_value_that_does_not_fit_names_the_column()
    {
        using var app = Host(d => d.Feature(j => j.Quantity * int.MaxValue, "big"));
        Seed(app);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Read(app));

        Assert.Contains("'big'", failure.Message);
    }

    [Fact]
    public async Task A_path_that_ends_at_an_entity_is_not_a_column()
    {
        using var app = Host(d => d.Feature(j => j.Machine, "machine"));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());

        Assert.Contains("MLJob.Machine is not a mapped column", refusal.Message);
    }
}
