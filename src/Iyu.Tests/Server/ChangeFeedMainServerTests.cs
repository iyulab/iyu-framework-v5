using Iyu.Core.Entities;
using Iyu.Data;
using Iyu.Data.ChangeFeed;
using Iyu.MainServer;
using Iyu.Tests.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Iyu.Tests.Server;

public sealed class ChangeFeedHostThing : IyuEntity
{
    public string Name { get; set; } = "";
}

public sealed class ChangeFeedHostContext(DbContextOptions<ChangeFeedHostContext> options) : IyuDbContext(options)
{
    public DbSet<ChangeFeedHostThing> Things => Set<ChangeFeedHostThing>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        var record = model.Entity<CfRecord>();
        record.Property(x => x.Id).ValueGeneratedNever();
        record.Property(x => x.Seq).HasDefaultValueSql("0");
        record.HasIndex(x => new { x.Dataset, x.Seq });
    }
}

/// <summary>A record shaped as a generated entity: an <c>IyuEntity</c> that implements the contract.</summary>
public sealed class ChangeFeedExposedRecord : IyuEntity, IIyuChangeRecord
{
    public string Dataset { get; set; } = "";

    public string Key { get; set; } = "";

    public bool Removed { get; set; }

    public DateTimeOffset At { get; set; }

    [System.ComponentModel.DataAnnotations.Schema.DatabaseGenerated(System.ComponentModel.DataAnnotations.Schema.DatabaseGeneratedOption.Computed)]
    public long Seq { get; set; }
}

public sealed class ChangeFeedExposedContext(DbContextOptions<ChangeFeedExposedContext> options) : IyuDbContext(options)
{
    public DbSet<ChangeFeedHostThing> Things => Set<ChangeFeedHostThing>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        var record = model.Entity<ChangeFeedExposedRecord>();
        record.Property(x => x.Seq).HasDefaultValueSql("0");
        record.HasIndex(x => x.Seq);
    }
}

/// <summary>What <c>AddIyuMainServer</c> does with a change record: attaches its interceptor and checks the model at start.</summary>
public sealed class ChangeFeedMainServerTests : IDisposable
{
    private readonly SharedMemorySqlite _db = new();

    public void Dispose() => _db.Dispose();

    private WebApplication Host(ChangeFeedDialect? dialect)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddIyuMainServer<ChangeFeedHostContext>(
            configureDb: db => db.UseSqlite(_db.ConnectionString),
            configure: _ => { });
        builder.Services.AddIyuChangeFeed<ChangeFeedHostContext, CfRecord>(o =>
        {
            o.Track<ChangeFeedHostThing>("things");
            o.Dialect = dialect;
        });
        return builder.Build();
    }

    [Fact]
    public async Task A_save_through_the_hosts_context_writes_the_record()
    {
        await using var app = Host(new NoBound());
        await app.StartAsync();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ChangeFeedHostContext>();
            await db.Database.EnsureCreatedAsync();
            db.Add(new ChangeFeedHostThing { Id = Guid.NewGuid(), Name = "x" });
            await db.SaveChangesAsync();
        }

        using (var scope = app.Services.CreateScope())
        {
            var rows = await scope.ServiceProvider.GetRequiredService<ChangeFeedHostContext>().Set<CfRecord>().ToListAsync();
            Assert.Equal("things", Assert.Single(rows).Dataset);
        }
    }

    [Fact]
    public async Task A_database_with_no_safe_bound_stops_the_start()
    {
        await using var app = Host(dialect: null);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
        Assert.Contains("use SQL Server or PostgreSQL", error.Message);
    }

    [Fact]
    public async Task A_record_exposed_on_the_data_surface_stops_the_start()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddIyuMainServer<ChangeFeedExposedContext>(
            configureDb: db => db.UseSqlite(_db.ConnectionString),
            configure: options => options.ODataModel.AddEntityPair<ChangeFeedExposedRecord, ChangeFeedExposedRecord>("ChangeRecords"));
        builder.Services.AddIyuChangeFeed<ChangeFeedExposedContext, ChangeFeedExposedRecord>(o =>
        {
            o.Track<ChangeFeedHostThing>("things");
            o.Dialect = new NoBound();
        });
        await using var app = builder.Build();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
        Assert.Contains("off the data surfaces", error.Message);
        Assert.Contains("ChangeRecords", error.Message);
    }

    private sealed class NoBound : ChangeFeedDialect
    {
        public override Task<ChangeFeedRead> ReadAsync(
            DbContext context, ChangeFeedTable table, string dataset, ChangeFeedPosition? after, int limit,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
