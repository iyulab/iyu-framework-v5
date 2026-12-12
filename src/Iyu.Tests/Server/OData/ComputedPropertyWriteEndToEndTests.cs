using System.ComponentModel.DataAnnotations.Schema;
using System.Net;
using System.Text;
using System.Text.Json;
using Iyu.Core.Entities;
using Iyu.Data;
using Iyu.MainServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Iyu.Tests.Server.OData;

public sealed class PricedLine : IyuEntity
{
    public int Quantity { get; set; }
    public int Price { get; set; }
    [DatabaseGenerated(DatabaseGeneratedOption.Computed)] public int Total { get; set; }
}

public sealed class PricedLineContext(DbContextOptions<PricedLineContext> options) : IyuDbContext(options)
{
    public DbSet<PricedLine> Lines => Set<PricedLine>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<PricedLine>().Property(l => l.Total).HasComputedColumnSql("Quantity * Price");
    }
}

public sealed class PricedLinesController(PricedLineContext ctx) : Iyu.Server.OData.IyuODataController<PricedLine, PricedLine>(ctx);

/// <summary>
/// A property the database computes is not the caller's to write, as the row's version is not: <c>$metadata</c> marks it
/// computed, a create stores what the database computes, and an update that sets only it is refused with the reason —
/// it was taken and then silently not stored.
/// </summary>
public sealed class ComputedPropertyWriteEndToEndTests : IAsyncDisposable
{
    private readonly SharedMemorySqlite _db = new();
    private WebApplication? _app;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        _db.Dispose();
    }

    private async Task<HttpClient> HostAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddIyuMainServer<PricedLineContext>(
            configureDb: db => db.UseSqlite(_db.ConnectionString),
            configure: options =>
            {
                options.ControllerAssemblies.Add(typeof(PricedLinesController).Assembly);
                options.ODataModel.AddEntityPair<PricedLine, PricedLine>("PricedLines");
            });
        _app = builder.Build();
        _app.UseIyuMainServer();
        using (var scope = _app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<PricedLineContext>().Database.EnsureCreatedAsync();
        await _app.StartAsync();
        return _app.GetTestServer().CreateClient();
    }

    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private async Task<int> StoredTotal(Guid id)
    {
        using var scope = _app!.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<PricedLineContext>().Lines.AsNoTracking().SingleAsync(l => l.Id == id)).Total;
    }

    [Fact]
    public async Task The_metadata_marks_the_computed_property()
    {
        var client = await HostAsync();
        var metadata = await client.GetStringAsync("/$data/$metadata");

        var property = metadata[metadata.IndexOf("<Property Name=\"Total\"", StringComparison.Ordinal)..];
        Assert.Contains("Org.OData.Core.V1.Computed", property[..property.IndexOf("</Property>", StringComparison.Ordinal)]);
    }

    [Fact]
    public async Task A_create_stores_what_the_database_computes_and_an_update_of_it_alone_is_refused()
    {
        var client = await HostAsync();
        var id = Guid.NewGuid();

        using (var created = await client.PostAsync("/$data/PricedLines", Json(new { Id = id, Quantity = 2, Price = 5, Total = 999 })))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(10, await StoredTotal(id));

        using var refused = await client.PatchAsync($"/$data/PricedLines({id})", Json(new { Total = 1 }));
        var body = await refused.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Total", body);
        Assert.Contains("computes", body);

        // Sent back beside a writable property, as a whole-object round trip does, it is dropped.
        using var applied = await client.PatchAsync($"/$data/PricedLines({id})", Json(new { Quantity = 3, Total = 1 }));
        Assert.Equal(HttpStatusCode.NoContent, applied.StatusCode);
        Assert.Equal(15, await StoredTotal(id));
    }
}
