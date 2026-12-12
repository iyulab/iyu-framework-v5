using System.Net.Http.Json;
using System.Text.Json;
using Iyu.Core.Entities;
using Iyu.Data;
using Iyu.MainServer;
using Iyu.Server.OData;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Iyu.Tests.Server.OData;

public sealed class ShelvedBook : IyuEntity
{
    public string Title { get; set; } = "";
}

public sealed class ShelvedBookContext(DbContextOptions<ShelvedBookContext> options) : IyuDbContext(options)
{
    public DbSet<ShelvedBook> Books => Set<ShelvedBook>();
    public DbSet<PagedBook> Paged => Set<PagedBook>();
    public DbSet<PagedShelf> Shelves => Set<PagedShelf>();
    public DbSet<PagedShelfItem> ShelfItems => Set<PagedShelfItem>();
    public DbSet<StrictBook> Strict => Set<StrictBook>();
}

/// <summary>A query attribute of the application's own.</summary>
public sealed class ShelfQueryAttribute : IyuEnableQueryAttribute;

public sealed class PagedBook : IyuEntity
{
    public string Title { get; set; } = "";
}

public sealed class PagedShelf : IyuEntity
{
    public string Name { get; set; } = "";
    public List<PagedShelfItem> Items { get; set; } = [];
}

public sealed class PagedShelfItem : IyuEntity
{
    public Guid PagedShelfId { get; set; }
    public string Label { get; set; } = "";
}

public sealed class PagedShelvesController(ShelvedBookContext ctx) : IyuODataController<PagedShelf, PagedShelf>(ctx)
{
    [IyuEnableQuery(PageSize = 2)]
    public override IQueryable<PagedShelf> Get() => base.Get();
}

public sealed class PagedShelfItemsController(ShelvedBookContext ctx) : IyuODataController<PagedShelfItem, PagedShelfItem>(ctx);

public sealed class PagedBooksController(ShelvedBookContext ctx) : IyuODataController<PagedBook, PagedBook>(ctx)
{
    [IyuEnableQuery(PageSize = 2)]
    public override IQueryable<PagedBook> Get() => base.Get();
}

/// <summary>An application base whose Get validates more strictly than the framework's.</summary>
public abstract class StrictBooksControllerBase<T>(ShelvedBookContext ctx) : IyuODataController<T, T>(ctx) where T : IyuEntity, new()
{
    [IyuEnableQuery(MaxTop = 2)]
    public override IQueryable<T> Get() => base.Get();
}

public sealed class StrictBook : IyuEntity
{
    public string Title { get; set; } = "";
}

public sealed class StrictBooksController(ShelvedBookContext ctx) : StrictBooksControllerBase<StrictBook>(ctx)
{
    [ShelfQuery]
    public override IQueryable<StrictBook> Get() => base.Get();
}

public sealed class ShelvedBooksController(ShelvedBookContext ctx) : IyuODataController<ShelvedBook, ShelvedBook>(ctx)
{
    [ShelfQuery]
    public override IQueryable<ShelvedBook> Get() => base.Get();
}

/// <summary>
/// A query attribute an override of <c>Get</c> declares: it stands alone — attribute inheritance keeps the base method's
/// <c>[IyuEnableQuery]</c> beside one of another type, and both ran, applying every option twice — and the page size it
/// sets pages the query the database runs.
/// </summary>
public sealed class OverriddenGetQueryAttributeTests : IAsyncDisposable
{
    private static readonly Guid ShelfId = Guid.NewGuid();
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
        builder.Services.AddIyuMainServer<ShelvedBookContext>(
            configureDb: db => db.UseSqlite(_db.ConnectionString),
            configure: options =>
            {
                options.ControllerAssemblies.Add(typeof(ShelvedBooksController).Assembly);
                options.ODataModel.AddEntityPair<ShelvedBook, ShelvedBook>("ShelvedBooks");
                options.ODataModel.AddEntityPair<PagedBook, PagedBook>("PagedBooks");
                options.ODataModel.AddEntityPair<PagedShelf, PagedShelf>("PagedShelves");
                options.ODataModel.AddEntityPair<PagedShelfItem, PagedShelfItem>("PagedShelfItems");
                options.ODataModel.AddEntityPair<StrictBook, StrictBook>("StrictBooks");
            });
        _app = builder.Build();
        _app.UseIyuMainServer();
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShelvedBookContext>();
            await db.Database.EnsureCreatedAsync();
            db.Shelves.Add(new PagedShelf { Id = ShelfId, Name = "shelf" });
            for (var i = 1; i <= 4; i++)
            {
                db.Books.Add(new ShelvedBook { Title = $"b{i}" });
                db.Paged.Add(new PagedBook { Title = $"p{i}" });
                db.ShelfItems.Add(new PagedShelfItem { PagedShelfId = ShelfId, Label = $"i{i}" });
            }
            await db.SaveChangesAsync();
        }
        await _app.StartAsync();
        return _app.GetTestServer().CreateClient();
    }

    [Fact]
    public async Task The_query_options_are_applied_once()
    {
        var client = await HostAsync();

        var response = await client.GetAsync("/$data/ShelvedBooks?$orderby=Title&$skip=1&$count=true");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        var body = JsonDocument.Parse(text).RootElement;

        Assert.Equal(["b2", "b3", "b4"], body.GetProperty("value").EnumerateArray().Select(b => b.GetProperty("Title").GetString()));
        Assert.Equal(4, body.GetProperty("@odata.count").GetInt32());
    }

    [Fact]
    public async Task A_page_size_set_on_the_attribute_pages_the_query_the_database_runs()
    {
        var client = await HostAsync();

        var response = await client.GetAsync("/$data/PagedBooks?$orderby=Title&$count=true");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        var body = JsonDocument.Parse(text).RootElement;

        Assert.Equal(["p1", "p2"], body.GetProperty("value").EnumerateArray().Select(b => b.GetProperty("Title").GetString()));
        Assert.Equal(4, body.GetProperty("@odata.count").GetInt32());
        Assert.Contains("$skip=2", Uri.UnescapeDataString(body.GetProperty("@odata.nextLink").GetString()!));
    }

    [Fact]
    public async Task The_page_size_still_bounds_an_expanded_collection()
    {
        var client = await HostAsync();

        var response = await client.GetAsync("/$data/PagedShelves?$expand=Items");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        var shelf = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("value").EnumerateArray());
        Assert.Equal(2, shelf.GetProperty("Items").GetArrayLength());
    }

    [Fact]
    public async Task A_query_attribute_the_application_declared_keeps_running_beside_the_overrides()
    {
        var client = await HostAsync();

        // The application's base method limits $top to 2; the override's own attribute does not lift that.
        var response = await client.GetAsync("/$data/StrictBooks?$top=3");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }
}
