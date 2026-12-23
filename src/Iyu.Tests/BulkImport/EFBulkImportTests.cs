using Iyu.BulkImport;
using Iyu.BulkImport.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.BulkImport;

public class ImportTestDb(DbContextOptions<ImportTestDb> options) : DbContext(options)
{
    public DbSet<ImportItem> Items => Set<ImportItem>();
    public DbSet<ImportPlace> Places => Set<ImportPlace>();
    public DbSet<StampedItem> Stamped => Set<StampedItem>();
    public DbSet<ImportLog> Logs => Set<ImportLog>();

    public bool ApplyTables { get; init; } = true;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImportItem>().HasKey(i => i.Code);
        // A column that keeps less than the value it is given, as a decimal(18,2), a timestamp in microseconds or a char(n) does.
        modelBuilder.Entity<ImportItem>().Property(i => i.Weight).HasConversion(v => Math.Round(v, 2), v => v);
        modelBuilder.Entity<ImportPlace>().HasKey(x => new { x.Shelf, x.Code });
        modelBuilder.Entity<ImportPlace>().Property(i => i.Weight).HasConversion(v => Math.Round(v, 2), v => v);
        modelBuilder.Entity<StampedItem>().HasKey(i => i.Code);
        modelBuilder.Entity<StampedItem>().Property(i => i.Stamp).IsConcurrencyToken();
        modelBuilder.ApplyIyuBulkImportTables();
    }

    // SQLite cannot compare a DateTimeOffset column in SQL, which the worker's queue read does; hosts on SQLite map it as a number.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        configurationBuilder.Properties<DateTimeOffset?>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }
}

public class ImportItem
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal Qty { get; set; }
    public decimal Weight { get; set; }
}

/// <summary>A table keyed on two columns.</summary>
public class ImportPlace
{
    public int Shelf { get; set; }
    public string Code { get; set; } = "";
    public decimal Weight { get; set; }
}

public class StampedItem
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public Guid Stamp { get; set; }
}

/// <summary>A table with a key the database makes — a created record's key is known only after the save.</summary>
public class ImportLog
{
    public int Id { get; set; }
    public string Text { get; set; } = "";
}

/// <summary>
/// The application's target: «code, name, qty» upserts an item, «-» as the name deletes it, and each write adds a log line. It saves
/// once per row on purpose — a target may save as often as it likes inside the commit.
/// </summary>
internal sealed class ItemsTarget(ImportTestDb db) : IImportTarget
{
    public static string? RefuseCode { get; set; }

    /// <summary>The application's own reason against a revert: an item that was used since.</summary>
    public static string? UsedCode { get; set; }

    public string Key => "items";

    public async Task<IReadOnlyList<ImportIssue>> ValidateAsync(ImportTargetContext context, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default)
    {
        var codes = rows.Select(r => r.Get<string>("code")!).ToList();
        var stamped = await db.Stamped.Where(s => codes.Contains(s.Code)).Select(s => s.Code).ToListAsync(cancellationToken);
        return rows.Where(r => stamped.Contains(r.Get<string>("code")!))
            .Select(r => new ImportIssue(r.Number, "code", ImportIssueSeverity.Warning, "stamped", "Also a stamped item.") { Approvable = true })
            .Concat(rows.Where(r => r.Get<decimal>("qty") > 1000)
                .Select(r => new ImportIssue(r.Number, "qty", ImportIssueSeverity.Error, "over_limit", "More than 1,000.") { Approvable = true }))
            .ToList();
    }

    public async Task<IReadOnlyList<ImportIssue>> CheckRevertAsync(ImportRevertContext context, CancellationToken cancellationToken = default)
    {
        Assert.NotNull(db.Database.CurrentTransaction);
        Assert.NotEmpty(context.Effects);
        var used = await db.Items.Where(i => i.Code == UsedCode).ToListAsync(cancellationToken);
        return used.Select(i => new ImportIssue(0, null, ImportIssueSeverity.Error, "used", $"{i.Code} was used since.")).ToList();
    }

    public async Task<IReadOnlyList<ImportIssue>> WriteAsync(ImportTargetContext context, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default)
    {
        foreach (var row in rows)
        {
            var code = row.Get<string>("code")!;
            if (code == RefuseCode)
                return [new(row.Number, "code", ImportIssueSeverity.Error, "taken", "Taken since validation.")];

            var item = await db.Items.FindAsync([code], cancellationToken);
            if (row.Get<string>("name") == "-")
            {
                if (item is not null) db.Items.Remove(item);
            }
            else if (item is null)
            {
                db.Items.Add(new ImportItem { Code = code, Name = row.Get<string>("name") ?? "", Qty = row.Get<decimal>("qty"), Weight = row.Get<decimal>("qty") });
                db.Places.Add(new ImportPlace { Shelf = row.Number, Code = code, Weight = row.Get<decimal>("qty") });
            }
            else
            {
                item.Name = row.Get<string>("name") ?? item.Name;
                item.Qty = row.Get<decimal>("qty");
                item.Weight = row.Get<decimal>("qty");
            }

            var stamped = await db.Stamped.FindAsync([code], cancellationToken);
            if (stamped is not null)
            {
                stamped.Name = row.Get<string>("name") ?? "";
                stamped.Stamp = Guid.NewGuid();
            }

            db.Logs.Add(new ImportLog { Text = $"row {row.Number}" });
            await db.SaveChangesAsync(cancellationToken);
        }
        return [];
    }
}

public sealed class EFBulkImportTests : IDisposable
{
    private static readonly ImportTemplate Template = new("items-upload", "items",
    [
        new("code", "Code", Required: true),
        new("name", "Name"),
        new("qty", "Qty", ImportValueKind.Decimal),
        new("day", "Day", ImportValueKind.Date),
    ]);

    private static ImportTemplateCatalog Templates => new(Microsoft.Extensions.Options.Options.Create(new IyuBulkImportOptions().AddTemplate(Template)));

    private readonly SharedMemorySqlite _sqlite = new();
    private readonly ServiceProvider _provider;

    public EFBulkImportTests()
    {
        ItemsTarget.RefuseCode = null;
        ItemsTarget.UsedCode = null;
        var services = new ServiceCollection().AddLogging();
        services.AddDbContext<ImportTestDb>(o => o.UseSqlite(_sqlite.ConnectionString));
        services.AddScoped<IImportTarget, ItemsTarget>();
        services.AddIyuBulkImport<ImportTestDb>(o => { o.AddTemplate(Template); o.RunWorker = false; });
        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<ImportTestDb>().Database.EnsureCreated();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _sqlite.Dispose();
    }

    private async Task<T> In<T>(Func<IyuImportService, ImportTestDb, Task<T>> work)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<IyuImportService>(), scope.ServiceProvider.GetRequiredService<ImportTestDb>());
    }

    private Task In(Func<IyuImportService, ImportTestDb, Task> work) => In<bool>(async (s, db) => { await work(s, db); return true; });

    private async Task Drain()
    {
        while (await In((s, _) => s.ProcessNextAsync())) { }
    }

    private async Task<string> Validated(string csv)
    {
        var job = await In((s, _) => s.StageCsvAsync("items-upload", new StringReader(csv), "upload.csv", "kim"));
        await Drain();
        return job.Id;
    }

    private async Task Seed(params object[] entities) => await In(async (_, db) =>
    {
        db.AddRange(entities);
        await db.SaveChangesAsync();
    });

    private Task<ImportIssuePage> Issues(ImportIssueQuery? query = null, int take = 1000, string? after = null) =>
        In((s, _) => s.IssuesAsync(query, take, after));

    [Fact]
    public async Task The_issues_of_every_job_before_its_commit_are_one_list_with_the_text_they_are_about()
    {
        await Seed(new StampedItem { Code = "S", Name = "Stamped" });
        var first = await Validated("Code,Name,Qty,Extra\nA,Apple,two\nS,Pear,1\nB,Plum,3\n");
        var second = await Validated("Code,Name,Qty\nC,Fig,5000\nD,Kiwi, Two \n");
        var committed = await Validated("Code,Name,Qty\nS,Pear,1\n");
        await In((s, _) => s.CommitAsync(committed));
        await Drain();
        await In((s, _) => s.StageCsvAsync("items-upload", new StringReader("Name\nNo code\n"))); // waits for its columns

        var all = (await Issues()).Items;

        Assert.Equal(
            [(first, 1, ImportIssueCodes.UnknownColumn, null), (first, 2, ImportIssueCodes.InvalidValue, "two"), (first, 3, "stamped", "S"),
             (second, 2, "over_limit", "5000"), (second, 3, ImportIssueCodes.InvalidValue, " Two ")],
            all.Take(5).Select(e => (e.Job.Id, e.Issue.Row, e.Issue.Code, e.Text)));
        Assert.Equal((ImportJobState.Mapping, ImportIssueCodes.MissingColumn), (all[5].Job.State, all[5].Issue.Code));
        Assert.Equal(6, all.Count);
        Assert.Equal(("upload.csv", "kim", "Apple"), (all[1].Job.Source, all[1].Job.CreatedBy, all[1].Raw!["name"]));

        async Task<string[]> Where(ImportIssueQuery query) => [.. (await Issues(query)).Items.Select(e => $"{(e.Job.Id == first ? 1 : e.Job.Id == second ? 2 : 3)}:{e.Issue.Row}")];
        Assert.Equal(["1:2", "2:3"], await Where(new() { Code = ImportIssueCodes.InvalidValue }));
        Assert.Equal(["1:1", "1:3"], await Where(new() { Severity = ImportIssueSeverity.Warning }));
        Assert.Equal(["1:3", "2:2"], await Where(new() { Approvable = true }));
        Assert.Equal(["1:2", "2:2", "2:3"], await Where(new() { Column = "QTY" }));
        Assert.Equal(["1:2", "2:3"], await Where(new() { Text = "TWO" }));
        Assert.Equal(["3:1"], await Where(new() { States = [ImportJobState.Mapping] }));
        Assert.Equal(["3:2"], await Where(new() { States = [ImportJobState.Committed] }));
        Assert.Empty(await Where(new() { TemplateKey = "another" }));
        Assert.Equal(["1:3"], await Where(new() { CreatedBy = "kim", Code = "stamped" }));
        Assert.Empty(await Where(new() { CreatedBy = "lee" }));

        // An entry is what an approval takes, and the list says who is still to look.
        var warning = all[2];
        Assert.True((await In((s, _) => s.ApproveAsync(warning.Job.Id, [warning.Issue], "Known", "lee"))).Accepted);
        Assert.Equal(["2:2"], await Where(new() { Approvable = true, Approved = false }));
        Assert.Equal(["1:3"], await Where(new() { Approved = true }));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(100)]
    public async Task Pages_put_together_are_the_whole_list(int take)
    {
        for (var i = 0; i < 3; i++)
            await Validated("Code,Name,Qty,Day,Extra,More\nA,Apple,x,y\nB,Pear,1\n,Plum,z\n");
        var whole = (await Issues()).Items;
        Assert.Equal(18, whole.Count);

        var pages = new List<ImportIssueEntry>();
        string? next = null;
        do
        {
            var page = await Issues(take: take, after: next);
            Assert.InRange(page.Items.Count, 1, take);
            pages.AddRange(page.Items);
            next = page.Next;
        } while (next is not null);

        Assert.Equal(whole.Select(e => e.Position), pages.Select(e => e.Position));
        await Assert.ThrowsAsync<ArgumentException>(() => Issues(after: "nonsense"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task No_row_is_lost_or_read_twice_where_one_read_ends(int more)
    {
        var rows = EFImportJobStore<ImportTestDb>.IssueRowsPerRead + more;
        await Validated("Code,Name,Qty\n" + string.Concat(Enumerable.Range(0, rows).Select(i => $"C{i},Name,x\n")));

        Assert.Equal(Enumerable.Range(2, rows), (await Issues(take: 5000)).Items.Select(e => e.Issue.Row));
    }

    [Fact]
    public async Task Issues_are_counted_by_what_would_settle_them_together()
    {
        var first = await Validated("Code,Name,Qty\nA,Apple,many\nB,Pear,few\nC,Fig,Many \n");
        var second = await Validated("Code,Name,Qty\nD,Plum,MANY\n");

        var groups = await In((s, _) => s.IssueGroupsAsync());

        Assert.Equal([("many", 3), ("few", 1)], groups.Select(g => (g.Text!, g.Count)));
        Assert.Equal([first, second], groups[0].JobIds);
        Assert.Equal(("items-upload", "qty", ImportIssueCodes.InvalidValue), (groups[0].TemplateKey, groups[0].Column, groups[0].Code));
        Assert.Single(await In((s, _) => s.IssueGroupsAsync(take: 1)));
    }

    /// <summary>The database looks for the code in the stored text; what a person typed must not pass for one, nor hide one.</summary>
    [Fact]
    public async Task A_cell_that_looks_like_the_stored_form_is_not_taken_for_it_and_older_rows_are_listed()
    {
        var id = await Validated("Code,Name,Qty\nA,Apple,\"\"\"code\"\":\"\"stamped\"\"\"\n");
        Assert.Empty((await Issues(new() { Code = "stamped" })).Items);
        Assert.Single((await Issues(new() { Code = ImportIssueCodes.InvalidValue })).Items);

        // As a version before approvals stored it.
        await In((_, db) => db.Set<IyuImportRowRow>().Where(r => r.JobId == id).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Issues, """[{"row":2,"column":"qty","severity":1,"code":"old","message":"Old."}]""")));
        Assert.Single((await Issues(new() { Code = "old", Severity = ImportIssueSeverity.Error, Approved = false, Approvable = false })).Items);
    }

    private Task<List<ImportItem>> Items() => In((_, db) => db.Items.AsNoTracking().OrderBy(i => i.Code).ToListAsync());

    /// <summary>
    /// The database keeps less than it was given (1.005 in a column of two decimals), so what the entity held at the commit is not
    /// what a revert reads back. Nobody changed those records, and the revert must not say so.
    /// </summary>
    [Fact]
    public async Task A_revert_goes_through_when_the_database_rounded_what_the_commit_wrote()
    {
        await Seed(new ImportItem { Code = "B", Name = "Before", Qty = 1, Weight = 1 });
        var id = await Validated("Code,Name,Qty\nA,Apple,1.00456\nB,Banana,2.00456\n");
        await In((s, _) => s.CommitAsync(id));
        await Drain();
        Assert.Equal([1.00m, 2.00m], (await Items()).Select(i => i.Weight));

        await In((s, _) => s.RevertAsync(id));
        await Drain();

        Assert.Equal(ImportJobState.Reverted, (await In((s, _) => s.FindAsync(id)))!.State);
        var left = Assert.Single(await Items());
        Assert.Equal(("B", "Before", 1m), (left.Code, left.Name, left.Weight));
        Assert.Empty(await In((_, db) => db.Places.ToListAsync()));
    }

    /// <summary>Reading back what was stored must not hide a change made after the commit, however small.</summary>
    [Fact]
    public async Task A_change_after_a_rounded_commit_still_refuses_the_revert()
    {
        var id = await Validated("Code,Name,Qty\nA,Apple,1.00456\n");
        await In((s, _) => s.CommitAsync(id));
        await Drain();
        await In(async (_, db) => { (await db.Items.SingleAsync()).Weight = 1.01m; await db.SaveChangesAsync(); });

        await In((s, _) => s.RevertAsync(id));
        await Drain();

        var job = (await In((s, _) => s.FindAsync(id)))!;
        Assert.Equal(ImportJobState.Committed, job.State);
        Assert.Contains(job.JobIssues, i => i.Code == ImportIssueCodes.ChangedSinceCommit);
    }

    [Fact]
    public async Task Rows_keep_their_typed_values_and_issues_across_the_store()
    {
        await Seed(new StampedItem { Code = "S", Name = "s", Stamp = Guid.NewGuid() });
        var id = await Validated("Code,Name,Qty,Day\nA,Apple,1.5,2026-12-13\nS,Stamped,2,\nB,,x,\n");

        var (job, rows) = await In(async (s, _) => ((await s.FindAsync(id))!, await s.RowsAsync(id)));

        Assert.Equal((ImportJobState.Validated, 3, 1, "kim", "upload.csv"), (job.State, job.RowCount, job.ErrorRowCount, job.CreatedBy, job.Source));
        Assert.Equal(1.5m, rows[0].Get<decimal>("qty"));
        Assert.Equal(new DateOnly(2026, 12, 13), rows[0].Get<DateOnly>("day"));
        Assert.Contains(rows[1].Issues, i => i.Code == "stamped" && i.Severity == ImportIssueSeverity.Warning);
        Assert.Contains(rows[2].Issues, i => i.Code == ImportIssueCodes.InvalidValue && i.Column == "qty");
        Assert.Equal("x", rows[2].Raw["qty"]);
    }

    [Fact]
    public async Task Commit_writes_and_revert_puts_back_created_updated_and_deleted_records()
    {
        await Seed(new ImportItem { Code = "U", Name = "Old", Qty = 1 }, new ImportItem { Code = "D", Name = "Doomed", Qty = 2 });
        var id = await Validated("Code,Name,Qty\nN,New,3\nU,Updated,4\nD,-,0\n");

        Assert.True((await In((s, _) => s.CommitAsync(id, "lee"))).Accepted);
        await Drain();

        Assert.Equal(["New", "Updated"], (await Items()).Select(i => i.Name));
        var job = await In((s, _) => s.FindAsync(id));
        Assert.Equal((ImportJobState.Committed, "lee"), (job!.State, job.CommittedBy));
        Assert.Equal(3, await In((_, db) => db.Logs.CountAsync()));

        Assert.True((await In((s, _) => s.RevertAsync(id, "park"))).Accepted);
        await Drain();

        var items = await Items();
        Assert.Equal([("D", "Doomed", 2m), ("U", "Old", 1m)], items.Select(i => (i.Code, i.Name, i.Qty)));
        Assert.Equal(0, await In((_, db) => db.Logs.CountAsync())); // created with keys the database made, removed by those keys
        Assert.Equal(ImportJobState.Reverted, (await In((s, _) => s.FindAsync(id)))!.State);
    }

    [Fact]
    public async Task A_refused_write_rolls_back_every_row_already_saved_and_keeps_the_issue_on_its_row()
    {
        ItemsTarget.RefuseCode = "B";
        var id = await Validated("Code,Name,Qty\nA,Apple,1\nB,Banana,2\n");

        await In((s, _) => s.CommitAsync(id));
        await Drain();

        Assert.Empty(await Items()); // A was saved by the target before B refused: the transaction took it back
        Assert.Equal(0, await In((_, db) => db.Logs.CountAsync()));
        var (job, rows) = await In(async (s, _) => ((await s.FindAsync(id))!, await s.RowsAsync(id)));
        Assert.Equal((ImportJobState.Validated, 1), (job.State, job.ErrorRowCount));
        Assert.Contains(rows.Single(r => r.Number == 3).Issues, i => i.Code == "taken");
        Assert.Empty(await In((_, db) => db.Set<IyuImportEffectRow>().ToListAsync()));
    }

    [Fact]
    public async Task A_record_changed_after_the_commit_refuses_the_whole_revert_by_its_values()
    {
        var id = await Validated("Code,Name,Qty\nA,Apple,1\nB,Banana,2\n");
        await In((s, _) => s.CommitAsync(id));
        await Drain();
        await In(async (_, db) =>
        {
            (await db.Items.FindAsync("B"))!.Qty = 99;
            await db.SaveChangesAsync();
        });

        await In((s, _) => s.RevertAsync(id));
        await Drain();

        var job = (await In((s, _) => s.FindAsync(id)))!;
        Assert.Equal(ImportJobState.Committed, job.State);
        var issue = Assert.Single(job.JobIssues);
        Assert.Equal(ImportIssueCodes.ChangedSinceCommit, issue.Code);
        Assert.Contains("ImportItem", issue.Message);
        Assert.Equal(["A", "B"], (await Items()).Select(i => i.Code)); // never partial
    }

    [Fact]
    public async Task A_record_with_a_concurrency_token_is_checked_by_its_token()
    {
        await Seed(new StampedItem { Code = "S", Name = "before", Stamp = Guid.NewGuid() });
        var id = await Validated("Code,Name,Qty\nS,after,1\n");
        await In((s, _) => s.CommitAsync(id));
        await Drain();

        // Another write changes the token (and nothing else the commit wrote would tell).
        await In(async (_, db) =>
        {
            (await db.Stamped.FindAsync("S"))!.Stamp = Guid.NewGuid();
            await db.SaveChangesAsync();
        });
        await In((s, _) => s.RevertAsync(id));
        await Drain();
        Assert.Equal(ImportJobState.Committed, (await In((s, _) => s.FindAsync(id)))!.State);
    }

    [Fact]
    public async Task Revert_restores_a_token_tracked_record_when_nothing_moved()
    {
        await Seed(new StampedItem { Code = "S", Name = "before", Stamp = Guid.NewGuid() });
        var id = await Validated("Code,Name,Qty\nS,after,1\n");
        await In((s, _) => s.CommitAsync(id));
        await Drain();

        await In((s, _) => s.RevertAsync(id));
        await Drain();

        Assert.Equal(ImportJobState.Reverted, (await In((s, _) => s.FindAsync(id)))!.State);
        Assert.Equal("before", await In((_, db) => db.Stamped.Select(s => s.Name).SingleAsync()));
    }

    [Fact]
    public async Task A_worker_whose_claim_went_stale_writes_nothing()
    {
        var id = await Validated("Code,Name,Qty\nA,Apple,1\n");
        await In((s, _) => s.CommitAsync(id));
        var claimed = (await In((_, db) => new EFImportJobStore<ImportTestDb>(db, Templates)
            .ClaimNextAsync("w1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1))))!;

        // A second claim on the same version loses at the database.
        var store = (ImportTestDb db) => new EFImportJobStore<ImportTestDb>(db, Templates);
        Assert.False(await In((_, db) => store(db).TryUpdateAsync(claimed with { LeaseOwner = "w2" }, claimed.Version - 1)));

        // Someone takes it over (the lease lapsed); w1 finishing with its version writes nothing at all.
        Assert.True(await In((_, db) => store(db).TryUpdateAsync(claimed with { LeaseOwner = "w2", Version = claimed.Version + 1 }, claimed.Version)));
        var outcome = await In(async (s, db) => await new EFImportCommitter<ImportTestDb>(db).CommitAsync(
            claimed, claimed with { State = ImportJobState.Committed, Version = claimed.Version + 1 },
            await s.RowsAsync(id), new ItemsTarget(db), new(claimed, Template)));

        Assert.Equal(ImportWorkResult.Lost, outcome.Result);
        Assert.Empty(await Items());
        Assert.Equal(0, await In((_, db) => db.Logs.CountAsync()));
    }

    [Fact]
    public async Task Two_claims_of_the_same_queued_job_give_it_to_one_worker()
    {
        var job = await In((s, _) => s.StageCsvAsync("items-upload", new StringReader("Code\nA\n")));
        var store = (ImportTestDb db) => new EFImportJobStore<ImportTestDb>(db, Templates);
        var now = DateTimeOffset.UtcNow;

        var first = await In((_, db) => store(db).ClaimNextAsync("w1", now, now.AddMinutes(1)));
        var second = await In((_, db) => store(db).ClaimNextAsync("w2", now, now.AddMinutes(1)));
        var later = await In((_, db) => store(db).ClaimNextAsync("w2", now.AddMinutes(2), now.AddMinutes(3)));

        Assert.Equal((job.Id, "w1"), (first!.Id, first.LeaseOwner));
        Assert.Null(second);
        Assert.Equal("w2", later!.LeaseOwner); // the lease lapsed
    }

    [Fact]
    public async Task The_target_refuses_a_revert_inside_its_transaction_and_nothing_is_undone()
    {
        var id = await Validated("Code,Name,Qty\nA,Apple,1\n");
        await In((s, _) => s.CommitAsync(id));
        await Drain();
        ItemsTarget.UsedCode = "A";

        await In((s, _) => s.RevertAsync(id));
        await Drain();

        var job = (await In((s, _) => s.FindAsync(id)))!;
        Assert.Equal((ImportJobState.Committed, "used"), (job.State, Assert.Single(job.JobIssues).Code));
        Assert.Single(await Items());

        ItemsTarget.UsedCode = null;
        await In((s, _) => s.RevertAsync(id));
        await Drain();
        Assert.Equal(ImportJobState.Reverted, (await In((s, _) => s.FindAsync(id)))!.State);
        Assert.Empty(await Items());
    }

    [Fact]
    public async Task A_commit_without_the_wrong_rows_writes_the_others_and_says_how_many_it_left_out()
    {
        var id = await Validated("Code,Name,Qty\nA,Apple,1\nB,Banana,many\nC,Cherry,3\n");

        Assert.Equal(ImportRefusalCodes.HasErrors, (await In((s, _) => s.CommitAsync(id))).Refusal);
        Assert.True((await In((s, _) => s.CommitAsync(id, "lee", excludeErrorRows: true))).Accepted);
        await Drain();

        var job = (await In((s, _) => s.FindAsync(id)))!;
        Assert.Equal((ImportJobState.Committed, 1), (job.State, job.ExcludedRowCount));
        Assert.Equal(["A", "C"], (await Items()).Select(i => i.Code));
        Assert.Equal([3], (await In((s, _) => s.RowsAsync(id))).Where(r => r.HasErrors).Select(r => r.Number));
    }

    [Fact]
    public async Task An_approved_error_is_kept_by_the_store_through_a_validation_and_its_row_is_committed()
    {
        var id = await Validated("Code,Name,Qty,Day\nA,Apple,1,2026-12-01\nB,Banana,5000.50,2026-12-02\n");
        var row = (await In((s, _) => s.RowsAsync(id))).Single(r => r.Number == 3);
        Assert.True(row.HasErrors);

        Assert.True((await In((s, _) => s.ApproveAsync(id, row.Issues, "A one-off order", "lee"))).Accepted);
        Assert.False(await In((_, db) => db.Set<IyuImportRowRow>().AnyAsync(r => r.JobId == id && r.HasErrors)));

        await In((s, _) => s.RevalidateAsync(id));
        await Drain();
        var approval = Assert.Single((await In((s, _) => s.RowsAsync(id))).Single(r => r.Number == 3).Issues).Approval;
        Assert.Equal(("lee", "A one-off order"), (approval!.By, approval.Reason));

        Assert.True((await In((s, _) => s.CommitAsync(id))).Accepted);
        await Drain();
        Assert.Equal(["A", "B"], (await Items()).Select(i => i.Code));
        Assert.NotNull(Assert.Single((await In((s, _) => s.RowsAsync(id))).Single(r => r.Number == 3).Issues).Approval);

        await In((s, _) => s.RevertAsync(id));
        await Drain();
        Assert.Empty(await Items());
    }

    [Fact]
    public async Task An_input_whose_columns_are_not_found_waits_for_a_person_and_goes_on_from_the_stored_cells()
    {
        var staged = await In((s, _) => s.StageCsvAsync("items-upload", new StringReader("Monthly list,\nProduct,Label\nA,\nB,\"Ba,na\"\n")));
        Assert.Equal(ImportJobState.Mapping, staged.State);
        Assert.False(await In((s, _) => s.ProcessNextAsync()));   // nothing for a worker to do

        var input = await In((s, _) => s.InputAsync(staged.Id));
        Assert.Equal(["Product", "Label"], input[1]);
        Assert.Equal("Ba,na", input[3][1]);

        var mapped = await In((s, _) => s.MapAsync(staged.Id, new(2, new Dictionary<string, int> { ["CODE"] = 1, ["name"] = 2 })));
        Assert.Equal(ImportJobState.Validating, mapped.Job!.State);
        await Drain();
        var job = (await In((s, _) => s.FindAsync(staged.Id)))!;
        Assert.Equal((ImportJobState.Validated, 2, 2, 1), (job.State, job.RowCount, job.Layout!.HeaderRow, job.Layout.Columns["code"]));

        // Linked again the other way round: the rows are replaced, not added to.
        await In((s, _) => s.MapAsync(staged.Id, new(3, new Dictionary<string, int> { ["code"] = 2 })));
        Assert.Equal([4], (await In((s, _) => s.RowsAsync(staged.Id))).Select(r => r.Number));
    }

    [Fact]
    public async Task The_tables_can_be_added_to_a_context_the_host_does_not_edit()
    {
        using var sqlite = new SharedMemorySqlite();
        var options = new DbContextOptionsBuilder<PlainDb>().UseSqlite(sqlite.ConnectionString).UseIyuBulkImportTables().Options;
        await using var db = new PlainDb(options);

        Assert.NotNull(db.Model.FindEntityType(typeof(IyuImportJobRow)));
        Assert.NotNull(db.Model.FindEntityType(typeof(IyuImportInputRow)));
        Assert.Equal("IyuImportEffects", db.Model.FindEntityType(typeof(IyuImportEffectRow))!.GetTableName());
        Assert.NotNull(db.Model.FindEntityType(typeof(ImportItem)));
    }

    public class PlainDb(DbContextOptions<PlainDb> options) : DbContext(options)
    {
        public DbSet<ImportItem> Items => Set<ImportItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<ImportItem>().HasKey(i => i.Code);
    }
}
