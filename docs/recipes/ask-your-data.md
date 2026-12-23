# Questions about the application's data, kept as conversations

Start: an application generated from an M3L model that runs on `AddIyuMainServer` over PostgreSQL. End: a signed-in person asks
«spending by category last month?», gets an answer whose figures are the rows', asks a follow-up, and finds the conversation
again tomorrow. A model writes the SQL; the database decides what it can reach. On SQL Server the packages, the views and the
registration differ (`Iyu.DataQuery.SqlServer`): [Questions about data](../../README.md#questions-about-data-iyudataquery) shows them;
the rest of this page is the same.

## 1. Packages

`Iyu.DataQuery.PostgreSql`, `Iyu.AI.Conversations.DataQuery`, `Iyu.AI.Conversations.EntityFrameworkCore`, and `Iyu.AI.IronHive` for
the connection to a model.

## 2. Views

A statement may read registered views and nothing else. Make one per subject, filtered to the caller's scope and marked
`security_barrier`:

<!-- ask-your-data-view -->
```sql
CREATE VIEW q_expenses WITH (security_barrier = true) AS
SELECT e.spent_on, e.category, e.amount
FROM expenses e CROSS JOIN iyu_dataquery_scope sc
WHERE (sc.s -> 'departments') ? e.department;
```

`iyu_dataquery_scope` must exist before the view. Put the text of `PostgreSqlDataQuerySetup.ScopeObjectsSql(options)` in the
application's schema files ahead of its views.

## 3. Tables for the conversations

Two entities of the application's own, `Conversation` and `ConversationTurn`, with the fields of `IConversationRow` and
`IConversationTurnRow`. Add them to the model like any other entity and implement the interfaces in partial classes;
`Text`, `Data` and `Diagnostics` need columns without a length limit. Which fields, and what to index:
[Conversations with an AI](../../README.md#conversations-with-an-ai-iyuaiconversations).

## 4. Register

<!-- ask-your-data-recipe -->
```csharp
using System.Security.Claims;
using System.Text.Json.Nodes;
using Iyu.AI;
using Iyu.AI.Conversations;
using Iyu.AI.Conversations.DataQuery;
using Iyu.AI.Conversations.EntityFrameworkCore;
using Iyu.AI.IronHive;
using Iyu.DataQuery;
using Iyu.DataQuery.PostgreSql;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var database = builder.Configuration.GetConnectionString("Main");
builder.Services.AddIyuMainServer<AppDbContext>(db => db.UseNpgsql(database), ApiRegistration.RegisterGeneratedEntities);

builder.Services.AddIyuAI().UseIronHive(builder.Configuration.GetSection("Model").Bind);   // BaseUrl, ApiKey, Model

var views = new PostgreSqlGuardOptions { ViewPrefix = "q_" };
views.Views.UnionWith(["q_expenses"]);                         // every view a statement may name
builder.Services.AddSingleton<IDataViewAccess, ExpenseViews>();
builder.Services.AddSingleton<IDataQueryScope, Departments>();
builder.Services.AddIyuDataQueryPostgreSql(views, o =>
{
    o.ConnectionString = database;
    o.ReaderPassword = builder.Configuration["DataQuery:ReaderPassword"];   // a secret; without it nothing runs
});
builder.Services.AddIyuDataQuery();

builder.Services.AddIyuAIConversations<AppDbContext, Conversation, ConversationTurn>().AddDataQueryEngine();

var app = builder.Build();
app.UseAuthentication();
app.UseIyuMainServer();
app.UseAuthorization();
app.MapIyuAIConversations();
app.Run();

/// <summary>What the model is told about each view, and who may ask about it.</summary>
public sealed class ExpenseViews : IDataViewAccess
{
    private static readonly DataView Expenses = new("q_expenses", "Expenses", "One row is one expense that was paid.",
    [
        new("spent_on", "date", "The day it was spent."),
        new("category", "text", "What it was for.", new Dictionary<string, string> { ["TRAVEL"] = "Travel", ["MEALS"] = "Meals" }),
        new("amount", "number", "How much, in the company's currency."),
    ]);

    public ValueTask<IReadOnlyList<DataView>> ViewsForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<DataView>>(caller.IsInRole("finance") ? [Expenses] : []);
}

/// <summary>What the views filter rows by: the departments this person may see.</summary>
public sealed class Departments : IDataQueryScope
{
    public ValueTask<JsonObject> ScopeForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new JsonObject
        {
            ["departments"] = new JsonArray([.. caller.FindAll("department").Select(claim => (JsonNode)claim.Value)]),
        });
}
```

## 5. Ask

The page makes both ids, posts the question and reads the events until `answer` or `error`:

```http
POST /ai/conversations/0d5c…/turns
Content-Type: application/json

{ "id": "7b1e…", "question": "Spending by category last month?" }
```

The turn's `text` is the sentence to show and its `data` the rows behind it. Show `readAs` when it is not `null`: a follow-up was
understood as that question. Paths, events and members: [docs/http-api.md](../http-api.md#conversations-iyuaiconversations).

## What decides what a person sees

- **Which rows**: the views' own filter over `IDataQueryScope`. A person with no department sees none.
- **Which views**: `IDataViewAccess`; with none, nothing can be asked.
- **Whether the answer is shown**: an answer that states a number its rows do not hold is withheld with the outcome
  `unverified`, and the rows are there to show instead. The check reads numbers, not every word of the sentence.
- **What the model is sent**: the question, the descriptions of the caller's views, and the rows to write the answer from. To
  keep rows from the service that writes the SQL, give it a connection of its own:
  [Questions about data](../../README.md#questions-about-data-iyudataquery).
