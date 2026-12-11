using System.ComponentModel.DataAnnotations.Schema;
using Iyu.Data.ChangeFeed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.Data;

/// <summary>
/// The change record on SQLite. SQLite has no safe bound, so these tests read through a dialect they control: they pin what
/// the framework does with a read (the interceptor, the start check, the token, when the caught-up time moves), not the SQL
/// a database runs — that is proven against SQL Server and PostgreSQL themselves.
/// </summary>
public sealed class ChangeFeedTests : IDisposable
{
    private readonly SharedMemorySqlite _db = new();
    private readonly FakeDialect _dialect = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task A_save_records_each_added_changed_and_removed_row_and_the_record_leaves_the_tracker()
    {
        using var root = Services();
        var a = new CfItem { Id = Guid.NewGuid(), Name = "a" };
        var b = new CfItem { Id = Guid.NewGuid(), Name = "b" };
        using (var scope = root.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CfContext>();
            db.AddRange(a, b, new CfUntracked { Id = Guid.NewGuid() });
            await db.SaveChangesAsync();
            Assert.Empty(db.ChangeTracker.Entries<CfRecord>());
        }

        using (var scope = root.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CfContext>();
            (await db.Items.SingleAsync(x => x.Id == a.Id)).Name = "a2";
            db.Remove(await db.Items.SingleAsync(x => x.Id == b.Id));
            await db.SaveChangesAsync();
        }

        using (var scope = root.CreateScope())
        {
            var rows = await scope.ServiceProvider.GetRequiredService<CfContext>().Set<CfRecord>().AsNoTracking().ToListAsync();
            Assert.All(rows, r => Assert.Equal("items", r.Dataset));
            Assert.Equal(2, rows.Count(r => !r.Removed && r.Key == a.Id.ToString()));
            Assert.Single(rows, r => !r.Removed && r.Key == b.Id.ToString());
            Assert.Single(rows, r => r.Removed && r.Key == b.Id.ToString());
            Assert.Equal(4, rows.Count);
        }
    }

    [Fact]
    public async Task A_failed_save_leaves_no_record_rows_behind_and_the_retry_records_once()
    {
        using var root = Services();
        var id = Guid.NewGuid();
        using (var scope = root.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CfContext>();
            db.Add(new CfItem { Id = id, Name = "first" });
            await db.SaveChangesAsync();
        }

        using (var scope = root.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CfContext>();
            var duplicate = new CfItem { Id = id, Name = "duplicate" };
            db.Add(duplicate);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Empty(db.ChangeTracker.Entries<CfRecord>());

            db.Entry(duplicate).State = EntityState.Detached;
            db.Add(new CfItem { Id = Guid.NewGuid(), Name = "second" });
            await db.SaveChangesAsync();
        }

        using (var scope = root.CreateScope())
            Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<CfContext>().Set<CfRecord>().CountAsync());
    }

    [Fact]
    public async Task The_caught_up_time_moves_only_on_a_read_that_reaches_the_end_while_nothing_holds_the_bound()
    {
        using var root = Services();
        using var scope = root.CreateScope();
        var feed = scope.ServiceProvider.GetRequiredService<IIyuChangeFeed>();

        _dialect.Rows = [Row(1), Row(2), Row(3)];
        _dialect.At = T(10);
        _dialect.Above = true;
        var held = await feed.ReadAsync("items", null, 10);
        Assert.Equal(3, held.Changes.Count);
        Assert.Null(held.CaughtUpTo);

        _dialect.Rows = [Row(4)];
        _dialect.At = T(20);
        _dialect.Above = false;
        var moved = await feed.ReadAsync("items", held.Token, 10);
        Assert.Equal(T(20), moved.CaughtUpTo);
        Assert.Equal(new ChangeFeedPosition(3, Id(3)), _dialect.LastAfter);

        _dialect.Rows = [Row(5), Row(6), Row(7)];
        _dialect.At = T(30);
        var cut = await feed.ReadAsync("items", moved.Token, 2);
        Assert.True(cut.More);
        Assert.Equal(2, cut.Changes.Count);
        Assert.Equal(T(20), cut.CaughtUpTo);

        _dialect.Rows = [];
        _dialect.At = T(40);
        _dialect.Above = true;
        var stalled = await feed.ReadAsync("items", cut.Token, 2);
        Assert.Equal(T(20), stalled.CaughtUpTo);
        Assert.Equal(new ChangeFeedPosition(6, Id(6)), _dialect.LastAfter);
    }

    [Fact]
    public async Task A_token_from_now_stands_just_below_the_bound_and_a_token_of_another_dataset_is_refused()
    {
        using var root = Services(o => o.Track<CfUntracked>("other"));
        using var scope = root.CreateScope();
        var feed = scope.ServiceProvider.GetRequiredService<IIyuChangeFeed>();

        _dialect.Bound = 100;
        var now = await feed.StartFromNowAsync("items");
        _dialect.Rows = [];
        _dialect.Above = false;
        await feed.ReadAsync("items", now, 10);
        Assert.Equal(99, _dialect.LastAfter!.Value.Seq);

        await Assert.ThrowsAsync<ArgumentException>(() => feed.ReadAsync("other", now, 10));
        await Assert.ThrowsAsync<ArgumentException>(() => feed.ReadAsync("items", "not-a-token", 10));
        await Assert.ThrowsAsync<ArgumentException>(() => feed.ReadAsync("missing", null, 10));
    }

    [Fact]
    public async Task A_change_to_an_owned_part_only_is_recorded_as_a_change_of_its_owner()
    {
        using var root = Services(o => o.Track<CfWithPart>("parts"));
        var id = Guid.NewGuid();
        using (var scope = root.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CfContext>();
            db.Add(new CfWithPart { Id = id, Part = new CfPart { City = "a" } });
            await db.SaveChangesAsync();
        }

        using (var scope = root.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CfContext>();
            var owner = await db.Set<CfWithPart>().SingleAsync();
            owner.Part.City = "b";
            Assert.Equal(EntityState.Unchanged, db.Entry(owner).State);
            await db.SaveChangesAsync();
        }

        using (var scope = root.CreateScope())
        {
            var rows = await scope.ServiceProvider.GetRequiredService<CfContext>().Set<CfRecord>()
                .Where(r => r.Dataset == "parts").ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.Equal(id.ToString(), r.Key));
            Assert.All(rows, r => Assert.False(r.Removed));
        }
    }

    [Fact]
    public async Task A_read_inside_an_ambient_transaction_scope_is_refused()
    {
        using var root = Services();
        using var scope = root.CreateScope();
        var feed = scope.ServiceProvider.GetRequiredService<IIyuChangeFeed>();
        _dialect.ThroughConnection = true;
        await feed.ReadAsync("items", null, 10);

        using var ambient = new System.Transactions.TransactionScope(System.Transactions.TransactionScopeAsyncFlowOption.Enabled);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => feed.ReadAsync("items", null, 10));
        Assert.Contains("outside a transaction", error.Message);
    }

    [Fact]
    public void Registering_twice_and_a_dataset_name_the_token_cannot_carry_are_refused()
    {
        var services = new ServiceCollection();
        services.AddIyuChangeFeed<CfContext, CfRecord>(o => o.Track<CfItem>());
        Assert.Throws<InvalidOperationException>(() =>
            services.AddIyuChangeFeed<CfContext, CfRecord>(o => o.Track<CfUntracked>()));
        Assert.Throws<ArgumentException>(() => new IyuChangeFeedOptions().Track<CfItem>("a|b"));
        Assert.Throws<ArgumentException>(() => new IyuChangeFeedOptions().Track<CfItem>("$items"));
    }

    [Fact]
    public async Task A_token_that_stands_before_the_purge_floor_is_expired_and_one_at_or_past_it_reads_on()
    {
        using var root = Services();
        using var scope = root.CreateScope();
        var feed = scope.ServiceProvider.GetRequiredService<IIyuChangeFeed>();

        _dialect.Rows = [Row(5)];
        var first = await feed.ReadAsync("items", null, 10);
        _dialect.Rows = [];
        _dialect.Floor = 5;
        await feed.ReadAsync("items", first.Token, 10);

        _dialect.Floor = 6;
        var error = await Assert.ThrowsAsync<ChangeFeedTokenExpiredException>(() => feed.ReadAsync("items", first.Token, 10));
        Assert.Equal("items", error.Dataset);
        await Assert.ThrowsAsync<ChangeFeedTokenExpiredException>(() => feed.ReadAsync("items", null, 10));
        Assert.Equal(new ChangeFeedDatasetInfo("items", false), feed.FindDataset(typeof(CfItem)));
        Assert.Null(feed.FindDataset(typeof(CfUntracked)));
    }

    [Fact]
    public void The_start_check_passes_a_correct_mapping()
    {
        using var root = Services();
        using var scope = root.CreateScope();
        ChangeFeedServiceCollectionExtensions.Verify(
            scope.ServiceProvider.GetRequiredService<CfContext>(), root.GetRequiredService<ChangeFeedRegistration>());
    }

    [Theory]
    [InlineData("no-dialect", "use SQL Server or PostgreSQL")]
    [InlineData("seq-not-computed", "Seq as computed by the database")]
    [InlineData("seq-not-indexed", "index CfRecord.Seq")]
    [InlineData("generated-key", "a key the application sets")]
    [InlineData("query-filter", "keys past its query filter")]
    [InlineData("derived-filter", "keys past its query filter")]
    public void The_start_check_refuses_what_would_lose_or_leak_changes(string flaw, string expected)
    {
        CfContext.Flaw = flaw;
        try
        {
            using var root = Services(o =>
            {
                if (flaw == "generated-key") o.Track<CfNumbered>();
                if (flaw == "derived-filter") o.Track<CfFilteredDerived>();
            }, dialect: flaw != "no-dialect");
            using var scope = root.CreateScope();
            var error = Assert.Throws<InvalidOperationException>(() => ChangeFeedServiceCollectionExtensions.Verify(
                scope.ServiceProvider.GetRequiredService<CfContext>(), root.GetRequiredService<ChangeFeedRegistration>()));
            Assert.Contains(expected, error.Message);
        }
        finally
        {
            CfContext.Flaw = null;
        }
    }

    private ServiceProvider Services(Action<IyuChangeFeedOptions>? more = null, bool dialect = true)
    {
        var services = new ServiceCollection();
        services.AddIyuChangeFeed<CfContext, CfRecord>(o =>
        {
            o.Track<CfItem>("items");
            more?.Invoke(o);
            if (dialect) o.Dialect = _dialect;
        });
        services.AddDbContext<CfContext>((sp, db) =>
        {
            db.UseSqlite(_db.ConnectionString);
            db.AddInterceptors(sp.GetRequiredService<IyuChangeFeedInterceptor>());
        });
        var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        scope.ServiceProvider.GetRequiredService<CfContext>().Database.EnsureCreated();
        return root;
    }

    private static DateTimeOffset T(int second) => new(2026, 12, 12, 0, 0, second, TimeSpan.Zero);

    private static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static ChangeFeedRow Row(int n) => new(Id(n), n.ToString(), false, T(n), n);

    private sealed class FakeDialect : ChangeFeedDialect
    {
        public IReadOnlyList<ChangeFeedRow> Rows { get; set; } = [];

        public DateTimeOffset At { get; set; }

        public bool Above { get; set; }

        public long Bound { get; set; } = 1000;

        public ChangeFeedPosition? LastAfter { get; private set; }

        public bool ThroughConnection { get; set; }

        public long? Floor { get; set; }

        public override Task<ChangeFeedRead> ReadAsync(
            DbContext context, ChangeFeedTable table, string dataset, ChangeFeedPosition? after, int limit,
            CancellationToken cancellationToken)
        {
            LastAfter = after;
            var read = new ChangeFeedRead(Rows.Take(limit).ToList(), Bound, At, Above);
            read = read with { Floor = Floor };
            return ThroughConnection
                ? RunAsync(context, "SELECT 1", [], (_, _) => Task.FromResult(read), cancellationToken)
                : Task.FromResult(read);
        }
    }
}

public class CfItem
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";
}

public class CfUntracked
{
    public Guid Id { get; set; }
}

public class CfWithPart
{
    public Guid Id { get; set; }

    public CfPart Part { get; set; } = new();
}

public class CfPart
{
    public string City { get; set; } = "";
}

public class CfFiltered
{
    public Guid Id { get; set; }

    public bool Hidden { get; set; }
}

public class CfFilteredDerived : CfFiltered;

public class CfNumbered
{
    public int Id { get; set; }
}

public class CfRecord : IIyuChangeRecord
{
    public Guid Id { get; set; }

    public string Dataset { get; set; } = "";

    public string Key { get; set; } = "";

    public bool Removed { get; set; }

    public DateTimeOffset At { get; set; }

    [DatabaseGenerated(DatabaseGeneratedOption.Computed)]
    public long Seq { get; set; }
}

public class CfContext(DbContextOptions<CfContext> options) : DbContext(options)
{
    public static string? Flaw;

    public DbSet<CfItem> Items => Set<CfItem>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<CfItem>().Property(x => x.Id).ValueGeneratedNever();
        model.Entity<CfUntracked>();
        model.Entity<CfNumbered>();
        if (Flaw == "query-filter") model.Entity<CfItem>().HasQueryFilter(x => x.Name != "hidden");
        model.Entity<CfWithPart>().OwnsOne(x => x.Part);
        if (Flaw == "derived-filter")
        {
            model.Entity<CfFiltered>().HasQueryFilter(x => !x.Hidden);
            model.Entity<CfFilteredDerived>();
        }

        var record = model.Entity<CfRecord>();
        record.Property(x => x.Id).ValueGeneratedNever();
        // SQLite has no engine sequence; a constant stands in, which the tests' dialect never reads.
        record.Property(x => x.Seq).HasDefaultValueSql("0");
        if (Flaw == "seq-not-computed") record.Property(x => x.Seq).ValueGeneratedNever();
        if (Flaw != "seq-not-indexed") record.HasIndex(x => new { x.Dataset, x.Seq });
    }

    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, FlawKey>();

    private sealed class FlawKey : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), Flaw, designTime);
    }
}
