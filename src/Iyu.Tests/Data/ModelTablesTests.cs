using Iyu.BulkImport.EntityFrameworkCore;
using Iyu.UBoard.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit;

namespace Iyu.Tests.Data;

/// <summary>
/// A generated context is not edited, so a package that ships tables adds them through the context's options. Two packages
/// doing so used to leave only the last one's tables in the model.
/// </summary>
public class ModelTablesTests
{
    private static readonly string[] Both =
        ["IyuBoardPublications", "IyuBoardRevisions", "IyuBoards", "IyuImportEffects", "IyuImportInputs", "IyuImportJobs", "IyuImportRows", "Notes"];

    private static string[] Tables(DbContextOptions<GeneratedDb> options)
    {
        using var db = new GeneratedDb(options);
        return [.. db.Model.GetEntityTypes().Select(e => e.GetTableName()!).Order(StringComparer.Ordinal)];
    }

    private static DbContextOptionsBuilder<GeneratedDb> Options() => new();

    [Fact]
    public void The_tables_of_two_packages_and_the_contexts_own_add_up_in_any_order()
    {
        Assert.Equal(Both, Tables(Options().UseSqlite("Data Source=:memory:").UseIyuBoardTables().UseIyuBulkImportTables().Options));
        Assert.Equal(Both, Tables(Options().UseSqlite("Data Source=:memory:").UseIyuBulkImportTables().UseIyuBoardTables().Options));
        Assert.Equal(Both, Tables(Options().UseIyuBoardTables().UseIyuBulkImportTables().UseSqlite("Data Source=:memory:").Options));
    }

    [Fact]
    public void Saying_it_twice_changes_nothing() =>
        Assert.Equal(Both, Tables(Options().UseSqlite("Data Source=:memory:")
            .UseIyuBoardTables().UseIyuBulkImportTables().UseIyuBoardTables().Options));

    [Fact]
    public void Contexts_with_and_without_the_tables_live_side_by_side()
    {
        Assert.Equal(Both, Tables(Options().UseSqlite("Data Source=:memory:").UseIyuBoardTables().UseIyuBulkImportTables().Options));
        Assert.Equal(["Notes"], Tables(Options().UseSqlite("Data Source=:memory:").Options));
        Assert.Equal(["IyuBoardPublications", "IyuBoardRevisions", "IyuBoards", "Notes"],
            Tables(Options().UseSqlite("Data Source=:memory:").UseIyuBoardTables().Options));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_host_that_replaces_the_customizer_is_told_what_to_call_instead(bool replacedFirst)
    {
        var options = Options().UseSqlite("Data Source=:memory:");
        if (replacedFirst) options.ReplaceService<IModelCustomizer, OwnCustomizer>();
        options.UseIyuBoardTables();
        if (!replacedFirst) options.ReplaceService<IModelCustomizer, OwnCustomizer>();

        var refused = Assert.Throws<InvalidOperationException>(() => Tables(options.Options));
        Assert.Contains("ApplyIyuBoardTables", refused.Message);
    }

    private sealed class OwnCustomizer(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies);

    public class Note
    {
        public int Id { get; set; }
    }

    public class GeneratedDb(DbContextOptions<GeneratedDb> options) : DbContext(options)
    {
        public DbSet<Note> Notes => Set<Note>();
    }
}
