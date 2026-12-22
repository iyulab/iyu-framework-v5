using System.Net;
using Iyu.Core.Entities;
using Iyu.Data;
using Iyu.MainServer;
using Iyu.Server.OData;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.Server.OData;

// Top-level public types for the reason ODataTestServerRoutingTests documents.

public sealed class DeepOrder : IyuEntity { public string Name { get; set; } = ""; public Guid? LineId { get; set; } }
public sealed class DeepOrderExt : IyuEntity
{
    public string Name { get; set; } = "";
    public Guid? LineId { get; set; }
    public DeepLineExt? Line { get; set; }
}

public sealed class DeepLine : IyuEntity { public string Name { get; set; } = ""; public Guid? PartId { get; set; } }
public sealed class DeepLineExt : IyuEntity
{
    public string Name { get; set; } = "";
    public Guid? PartId { get; set; }
    public DeepPartExt? Part { get; set; }
}

public sealed class DeepPart : IyuEntity { public string Name { get; set; } = ""; public Guid? CostId { get; set; } }
public sealed class DeepPartExt : IyuEntity
{
    public string Name { get; set; } = "";
    public Guid? CostId { get; set; }
    public DeepCostExt? Cost { get; set; }
}

public sealed class DeepCost : IyuEntity { public string Code { get; set; } = ""; }
public sealed class DeepCostExt : IyuEntity { public string Code { get; set; } = ""; }

public sealed class DeepContext(DbContextOptions<DeepContext> options) : IyuDbContext(options)
{
    public DbSet<DeepOrder> Orders => Set<DeepOrder>();
    public DbSet<DeepOrderExt> OrdersExt => Set<DeepOrderExt>();
    public DbSet<DeepLine> Lines => Set<DeepLine>();
    public DbSet<DeepLineExt> LinesExt => Set<DeepLineExt>();
    public DbSet<DeepPart> Parts => Set<DeepPart>();
    public DbSet<DeepPartExt> PartsExt => Set<DeepPartExt>();
    public DbSet<DeepCost> Costs => Set<DeepCost>();
    public DbSet<DeepCostExt> CostsExt => Set<DeepCostExt>();
}

public sealed class DeepOrdersController(DeepContext ctx) : IyuODataController<DeepOrderExt, DeepOrder>(ctx);
public sealed class DeepLinesController(DeepContext ctx) : IyuODataController<DeepLineExt, DeepLine>(ctx);
public sealed class DeepPartsController(DeepContext ctx) : IyuODataController<DeepPartExt, DeepPart>(ctx);
public sealed class DeepCostsController(DeepContext ctx) : IyuODataController<DeepCostExt, DeepCost>(ctx);

/// <summary>
/// A set's read policy holds however many navigations away the set is and whichever option names it: the order, its line and the
/// line's part are open, and the part's cost, three steps from the addressed set, is not.
/// </summary>
public class DeepExpandAuthorizationEndToEndTests
{
    private const string Orders = "/$data/DeepOrders";
    private const string Lines = "/$data/DeepLines";
    private const string CostsRead = "costs.read";
    private const string CostCode = "the-cost-behind-the-policy";
    private const string FailedPolicyHeader = "X-Failed-Policy";
    private static readonly Guid LineId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderClaimAuthHandler>("Test", null);
        builder.Services.AddAuthorization(o => o.AddPolicy(CostsRead, p => p.RequireClaim("perm", CostsRead)));
        var dbName = "deep-" + Guid.NewGuid().ToString("N");
        builder.Services.AddIyuMainServer<DeepContext>(
            configureDb: db => db.UseInMemoryDatabase(dbName),
            configure: options =>
            {
                options.ControllerAssemblies.Add(typeof(DeepOrdersController).Assembly);
                options.ODataModel.AddEntityPair<DeepOrderExt, DeepOrder>("DeepOrders");
                options.ODataModel.AddEntityPair<DeepLineExt, DeepLine>("DeepLines");
                options.ODataModel.AddEntityPair<DeepPartExt, DeepPart>("DeepParts");
                options.ODataModel.AddEntityPair<DeepCostExt, DeepCost>("DeepCosts");
                options.ODataModel.RestrictPolicy("DeepCosts", readPolicy: CostsRead, writePolicy: CostsRead);
            });

        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            http.Response.OnStarting(() =>
            {
                if (http.Features.Get<IIyuAuthorizationFailureFeature>() is { } failure)
                    http.Response.Headers[FailedPolicyHeader] = $"{failure.Policy}|{failure.EntitySet}";
                return Task.CompletedTask;
            });
            await next();
        });
        app.UseAuthentication();
        app.UseIyuMainServer();
        await app.StartAsync();

        using var scope = app.Services.CreateScope();
        var ctx = scope.ServiceProvider.GetRequiredService<DeepContext>();
        var cost = new DeepCostExt { Id = Guid.NewGuid(), Code = CostCode };
        var part = new DeepPartExt { Id = Guid.NewGuid(), Name = "part", CostId = cost.Id };
        var line = new DeepLineExt { Id = LineId, Name = "line", PartId = part.Id };
        ctx.AddRange(cost, part, line, new DeepOrderExt { Id = Guid.NewGuid(), Name = "order", LineId = line.Id });
        await ctx.SaveChangesAsync();
        return app;
    }

    private static HttpRequestMessage Get(string url, string? perm)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (perm is not null) request.Headers.Add("X-Test-Perm", perm);
        return request;
    }

    /// <summary>Expands go two sets deep, which is as far as the query layer lets one nest; paths go three.</summary>
    public static TheoryData<string> WaysToReachTheCost => new()
    {
        $"{Lines}?$expand=Part($expand=Cost)",
        $"{Lines}?$select=Id&$expand=Part($select=Id;$expand=Cost($select=Code))",
        $"{Lines}?expand=Part(expand=Cost)",
        $"{Lines}({LineId})?$expand=Part($expand=Cost)",
        $"{Lines}?$expand=Part($select=Name;$expand=Cost($select=Id))",
        $"{Orders}?$filter=startswith(Line/Part/Cost/Code,'the-')",
        $"{Orders}/$count?$filter=startswith(Line/Part/Cost/Code,'the-')",
        $"{Orders}?$orderby=Line/Part/Cost/Code",
        $"{Orders}?$apply=groupby((Line/Part/Cost/Code),aggregate($count as n))",
    };

    [Theory]
    [MemberData(nameof(WaysToReachTheCost))]
    public async Task A_set_several_navigations_away_is_held_to_its_read_policy(string url)
    {
        await using var app = await StartAsync();
        var http = app.GetTestServer().CreateClient();

        using var signedIn = await http.SendAsync(Get(url, "something.else"));
        using var anonymous = await http.SendAsync(Get(url, null));

        // The protected value first: it is what a bypass would carry.
        Assert.DoesNotContain(CostCode, await signedIn.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain(CostCode, await anonymous.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, signedIn.StatusCode);
        Assert.Equal($"{CostsRead}|DeepCosts", signedIn.Headers.GetValues(FailedPolicyHeader).Single());
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    /// <summary>The other direction: the refusals above are the policy's, not queries the server cannot answer.</summary>
    [Theory]
    [MemberData(nameof(WaysToReachTheCost))]
    public async Task A_caller_who_may_read_the_far_set_reaches_it(string url)
    {
        await using var app = await StartAsync();

        using var response = await app.GetTestServer().CreateClient().SendAsync(Get(url, CostsRead));

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task What_lies_before_the_far_set_stays_open()
    {
        await using var app = await StartAsync();

        using var response = await app.GetTestServer().CreateClient().SendAsync(Get($"{Orders}?$expand=Line($expand=Part)", "something.else"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"part\"", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
