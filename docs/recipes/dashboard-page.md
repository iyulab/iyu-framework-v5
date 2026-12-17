# A dashboard people build by talking and read by asking

Start: an application generated from an M3L model that already runs on `AddIyuMainServer` and serves its data over
OData. End: editors describe a dashboard and an assistant builds it from that data; readers open the published one
inside a page of the application and ask questions about it. Everyone sees only what their read policies allow.

A runnable version with sample data is [`samples/BoardChat`](../../samples/BoardChat/README.md).

## 1. Packages

`Iyu.UBoard`, `Iyu.UBoard.EntityFrameworkCore`, `Iyu.UBoard.MainServer` (boards read the host's OData model), and for
the assistant `Iyu.UBoard.IronHive` with `Iyu.AI.IronHive`. Take the versions released together.

## 2. Register

`Program.cs`, beside the `global using` lines a generated application already has («Namespaces a consumer needs» in the
[README](../../README.md#namespaces-a-consumer-needs)):

<!-- dashboard-recipe -->
```csharp
using System.Security.Claims;
using Iyu.AI;
using Iyu.AI.IronHive;
using Iyu.UBoard;
using Iyu.UBoard.EntityFrameworkCore;
using Iyu.UBoard.IronHive;
using Iyu.UBoard.MainServer;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddIyuMainServer<AppDbContext>(
    db => db.UseNpgsql(builder.Configuration.GetConnectionString("Main")).UseIyuBoardTables(),   // the generated context is not edited
    ApiRegistration.RegisterGeneratedEntities);

builder.Services.AddSingleton<IBoardAccess, DashboardAccess>();
builder.Services.AddIyuUBoard<AppDbContext>(boards => boards.Catalog().Screen());
builder.Services.AddIyuUBoardMainServerCatalog();

builder.Services.AddIyuAI().UseIronHive(builder.Configuration.GetSection("Model").Bind);   // BaseUrl, ApiKey, Model
builder.Services.AddIyuUBoardIronHive();

var app = builder.Build();
app.UseAuthentication();
app.UseIyuMainServer();
app.UseAuthorization();
app.MapIyuUBoard();
app.Run();

/// <summary>Planners make and change dashboards, managers review drafts, everybody signed in reads what is published.</summary>
public sealed class DashboardAccess : IBoardAccess
{
    public ValueTask<bool> AllowsAsync(ClaimsPrincipal user, BoardAction action, string? boardId, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(action switch
        {
            BoardAction.View => user.Identity?.IsAuthenticated == true,
            BoardAction.ViewDraft => user.IsInRole("manager") || user.IsInRole("planner"),
            _ => user.IsInRole("planner"),
        });

    public ValueTask CreatedAsync(ClaimsPrincipal user, string boardId, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}
```

Leave out the two assistant lines and everything else still works: the screen opens without its chat.

## 3. Tables

`UseIyuBoardTables()` adds `IyuBoards`, `IyuBoardRevisions` and `IyuBoardPublications` to the model, not to the
database. An application that keeps its schema as SQL files adds the three tables there; `db.Database.GenerateCreateScript()`
prints their definition for the database in use.

## 4. Open it

- `/uboard/ui` lists the boards. A planner makes one, says what to show, and publishes it.
- `/uboard/ui/boards/{id}` is the editor. Somebody who may only `View` is taken to the reader's page.
- `/uboard/ui/view/{id}` is the reader's page: the published board, and a panel that answers and changes nothing.

Put the reader's page inside a page of the application:

```html
<iframe src="/uboard/ui/view/sales-overview" title="Sales overview" style="width:100%;height:80vh;border:0"></iframe>
```

The page must come from the same origin as the host. Where a front end is served by a server of its own (a development
server included), have it forward `/uboard` and `/$data` to the host.

## What decides what a person sees

- **Which numbers**: the read policies of the OData sets. A tile and an answer are read as the person looking, so two
  people may see different totals on one board.
- **Which boards, and the draft or only the publication**: `IBoardAccess`.
- **What the assistant may read**: the same catalog and policies as the person asking.
