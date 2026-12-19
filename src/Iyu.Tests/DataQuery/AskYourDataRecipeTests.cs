using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Iyu.DataQuery;
using Iyu.DataQuery.PostgreSql;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Iyu.Tests.DataQuery;

/// <summary>
/// The recipe for questions about the application's data, read from the document itself: its registration compiled against the
/// packages as they are, and its view created and queried through the read role.
/// </summary>
public sealed class AskYourDataRecipeTests(PostgreSqlDatabase db) : IClassFixture<PostgreSqlDatabase>
{
    // What the web SDK adds to every file of a project with implicit usings.
    private const string Implicit = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Microsoft.AspNetCore.Builder;
        global using Microsoft.Extensions.Configuration;
        global using Microsoft.Extensions.DependencyInjection;

        """;

    // What a generated application brings, with the two entities the recipe asks for.
    private const string Generated = """
        public class AppDbContext(Microsoft.EntityFrameworkCore.DbContextOptions<AppDbContext> options) : Iyu.Data.IyuDbContext(options);

        public static class ApiRegistration
        {
            public static void RegisterGeneratedEntities(Iyu.MainServer.IyuMainServerOptions options) { }
        }

        public class Conversation : Iyu.AI.Conversations.EntityFrameworkCore.IConversationRow
        {
            public Guid Id { get; set; }
            public string OwnerId { get; set; } = "";
            public string Title { get; set; } = "";
            public DateTimeOffset LastAskedAt { get; set; }
            public DateTimeOffset? DeletedAt { get; set; }
        }

        public class ConversationTurn : Iyu.AI.Conversations.EntityFrameworkCore.IConversationTurnRow
        {
            public Guid Id { get; set; }
            public Guid ConversationId { get; set; }
            public string Question { get; set; } = "";
            public DateTimeOffset AskedAt { get; set; }
            public string State { get; set; } = "";
            public string? ReadAs { get; set; }
            public string? Engine { get; set; }
            public string? Text { get; set; }
            public string? Kind { get; set; }
            public string? Data { get; set; }
            public string? Outcome { get; set; }
            public string? Diagnostics { get; set; }
            public DateTimeOffset? EndedAt { get; set; }
            public string? Rating { get; set; }
            public string? RatingReason { get; set; }
        }
        """;

    private static string Block(string marker, string language)
    {
        var recipe = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "guidance", "recipes", "ask-your-data.md"));
        var match = Regex.Match(recipe, $@"<!-- {marker} -->\r?\n```{language}\r?\n(?<code>.*?)\r?\n```", RegexOptions.Singleline);
        Assert.True(match.Success, $"the block «{marker}» was not found in the recipe; keep its marker when rewording.");
        return match.Groups["code"].Value;
    }

    [Fact]
    public void The_registration_in_the_recipe_compiles_against_these_packages()
    {
        var globals = Implicit + string.Join('\n', ReadmeCompilation.PublishedGlobalUsings());
        var errors = ReadmeCompilation.Errors("AskYourDataRecipe", [Block("ask-your-data-recipe", "csharp"), globals, Generated], OutputKind.ConsoleApplication);

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    private sealed class Scope : IDataQueryScope
    {
        public ValueTask<JsonObject> ScopeForAsync(ClaimsPrincipal caller, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new JsonObject { ["departments"] = new JsonArray([.. caller.FindAll("department").Select(c => (JsonNode)c.Value)]) });
    }

    [PostgreSqlFact]
    public async Task The_view_in_the_recipe_shows_a_person_the_rows_of_their_departments()
    {
        await db.ExecuteAsync("""
            CREATE TABLE expenses (spent_on date NOT NULL, category text NOT NULL, amount numeric NOT NULL, department text NOT NULL);
            INSERT INTO expenses VALUES ('2026-11-02', 'TRAVEL', 120, 'sales'), ('2026-11-03', 'MEALS', 30, 'sales'), ('2026-11-04', 'MEALS', 70, 'plant');
            """);
        await db.ExecuteAsync(Block("ask-your-data-view", "sql"));
        var views = new PostgreSqlGuardOptions { ViewPrefix = "q_" };
        views.Views.UnionWith(["q_expenses"]);
        await using var executor = new PostgreSqlDataQueryExecutor(db.Options(), views, new Scope());

        async Task<object?> Total(params string[] departments) =>
            (await executor.RunAsync("SELECT sum(amount) AS total FROM q_expenses",
                new ClaimsPrincipal(new ClaimsIdentity(departments.Select(d => new Claim("department", d)), "test")), CancellationToken.None)).Rows[0]["total"];

        Assert.Equal(150m, await Total("sales"));
        Assert.Equal(220m, await Total("sales", "plant"));
        Assert.Null(await Total());
    }
}
