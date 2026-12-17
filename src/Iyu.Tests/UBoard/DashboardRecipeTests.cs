using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Iyu.Tests.UBoard;

/// <summary>The registration the dashboard recipe shows, compiled against the packages as they are, read from the recipe itself.</summary>
public sealed class DashboardRecipeTests
{
    // What the web SDK adds to every file of a project with implicit usings.
    private const string Implicit = """
        global using System;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Microsoft.AspNetCore.Builder;
        global using Microsoft.Extensions.Configuration;
        global using Microsoft.Extensions.DependencyInjection;

        """;

    // What a generated application brings.
    private const string Generated = """
        public class AppDbContext(Microsoft.EntityFrameworkCore.DbContextOptions<AppDbContext> options) : Iyu.Data.IyuDbContext(options);

        public static class ApiRegistration
        {
            public static void RegisterGeneratedEntities(Iyu.MainServer.IyuMainServerOptions options) { }
        }
        """;

    [Fact]
    public void The_registration_in_the_recipe_compiles_against_these_packages()
    {
        var recipe = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "guidance", "recipes", "dashboard-page.md"));
        var match = Regex.Match(recipe, @"<!-- dashboard-recipe -->\r?\n```csharp\r?\n(?<code>.*?)\r?\n```", RegexOptions.Singleline);
        Assert.True(match.Success, "the registration block was not found in the recipe; keep its marker when rewording.");

        var globals = Implicit + string.Join('\n', ReadmeCompilation.PublishedGlobalUsings());
        var errors = ReadmeCompilation.Errors("DashboardRecipe", [match.Groups["code"].Value, globals, Generated], OutputKind.ConsoleApplication);

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }
}
