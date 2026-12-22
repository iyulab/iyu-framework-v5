using Iyu.BulkImport;
using Iyu.BulkImport.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.BulkImport;

/// <summary>What a commit records when the target does not load what it changes, or the database changes more than the target named.</summary>
public sealed class ImportRevertCompletenessTests : IDisposable
{
    public sealed class Shelf
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public List<Box> Boxes { get; set; } = [];
    }

    public sealed class Box
    {
        public int Id { get; set; }
        public int ShelfId { get; set; }
        public string Name { get; set; } = "";
    }

    /// <summary>Refers to a shelf by a reference the database empties.</summary>
    public sealed class Note
    {
        public int Id { get; set; }
        public int? ShelfId { get; set; }
    }

    public sealed class Tag
    {
        public int Id { get; set; }
        public List<Shop> Shops { get; set; } = [];
    }

    public sealed class Shop
    {
        public int Id { get; set; }
        public Address Address { get; set; } = new();
        public List<Tag> Tags { get; set; } = [];
    }

    public sealed class Yard
    {
        public int Id { get; set; }
        public Address Address { get; set; } = new();
    }

    public sealed class Address
    {
        public string City { get; set; } = "";
    }

    public sealed class Db(DbContextOptions<Db> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Shelf>().Property(s => s.Id).ValueGeneratedNever();
            modelBuilder.Entity<Shelf>().HasMany(s => s.Boxes).WithOne().HasForeignKey(b => b.ShelfId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<Box>().Property(b => b.Id).ValueGeneratedNever();
            modelBuilder.Entity<Note>().HasOne<Shelf>().WithMany().HasForeignKey(n => n.ShelfId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Shop>().OwnsOne(s => s.Address);
            modelBuilder.Entity<Shop>().HasMany(s => s.Tags).WithMany(t => t.Shops);
            modelBuilder.Entity<Yard>().ComplexProperty(y => y.Address);
            modelBuilder.ApplyIyuBulkImportTables();
        }

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        {
            configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
            configurationBuilder.Properties<DateTimeOffset?>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        }
    }

    /// <summary>A target whose write is the test's.</summary>
    private sealed class Target(Db db, Holder holder) : IImportTarget
    {
        public string Key => "any";

        public Task<IReadOnlyList<ImportIssue>> ValidateAsync(ImportTargetContext context, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImportIssue>>([]);

        public async Task<IReadOnlyList<ImportIssue>> WriteAsync(ImportTargetContext context, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default)
        {
            holder.Writes++;
            await holder.Write(db);
            return [];
        }
    }

    private sealed class Holder
    {
        public Func<Db, Task> Write { get; set; } = _ => Task.CompletedTask;
        public int Writes { get; set; }
    }

    private sealed class Transient : Exception;

    /// <summary>What a host's «retry on failure» is to EF: a strategy that refuses a transaction begun outside it.</summary>
    private sealed class Retrying(ExecutionStrategyDependencies dependencies) : ExecutionStrategy(dependencies, 3, TimeSpan.FromMilliseconds(1))
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is Transient;
    }

    private readonly SharedMemorySqlite _sqlite = new();
    private readonly Holder _holder = new();
    private readonly ServiceProvider _provider;

    public ImportRevertCompletenessTests()
    {
        var services = new ServiceCollection().AddLogging().AddSingleton(_holder);
        services.AddDbContext<Db>(o => o.UseSqlite(_sqlite.ConnectionString, s => s.ExecutionStrategy(d => new Retrying(d))));
        services.AddScoped<IImportTarget, Target>();
        services.AddIyuBulkImport<Db>(o =>
        {
            o.AddTemplate(new("t", "any", [new("code", "Code", Required: true), new("name", "Name")]));
            o.RunWorker = false;
        });
        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<Db>().Database.EnsureCreated();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _sqlite.Dispose();
    }

    private async Task<T> In<T>(Func<IyuImportService, Db, Task<T>> work)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<IyuImportService>(), scope.ServiceProvider.GetRequiredService<Db>());
    }

    private Task<int> Save(Action<Db> work) => In((_, db) => { work(db); return db.SaveChangesAsync(); });

    private async Task<ImportJob> Drained(string id)
    {
        while (await In((s, _) => s.ProcessNextAsync())) { }
        return (await In((s, _) => s.FindAsync(id)))!;
    }

    private async Task<ImportJob> Committed(Func<Db, Task> write)
    {
        _holder.Write = write;
        var job = await In((s, _) => s.StageCsvAsync("t", new StringReader("Code\nA\n")));
        await Drained(job.Id);
        Assert.Null((await In((s, _) => s.CommitAsync(job.Id))).Refusal);
        return await Drained(job.Id);
    }

    private async Task<ImportJob> Reverted(ImportJob job)
    {
        Assert.Equal(ImportJobState.Committed, job.State);
        Assert.Null((await In((s, _) => s.RevertAsync(job.Id))).Refusal);
        return await Drained(job.Id);
    }

    [Fact]
    public async Task A_record_updated_without_being_read_goes_back_to_what_was_stored()
    {
        await Save(db => db.Add(new Shelf { Id = 1, Name = "before" }));

        var job = await Reverted(await Committed(async db =>
        {
            db.Update(new Shelf { Id = 1, Name = "middle" });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            db.Update(new Shelf { Id = 1, Name = "after" });
        }));

        Assert.Equal(ImportJobState.Reverted, job.State);
        Assert.Equal("before", (await In((_, db) => db.Set<Shelf>().SingleAsync())).Name);
    }

    [Fact]
    public async Task A_record_deleted_by_its_key_alone_comes_back_whole()
    {
        await Save(db => db.Add(new Shelf { Id = 1, Name = "before" }));

        var job = await Reverted(await Committed(db => { db.Remove(new Shelf { Id = 1 }); return Task.CompletedTask; }));

        Assert.Equal(ImportJobState.Reverted, job.State);
        Assert.Equal("before", (await In((_, db) => db.Set<Shelf>().SingleAsync())).Name);
    }

    [Fact]
    public async Task What_the_database_deletes_or_empties_along_with_a_record_comes_back_with_it()
    {
        await Save(db => db.AddRange(
            new Shelf { Id = 1, Name = "s", Boxes = [new() { Id = 10, Name = "b10" }, new() { Id = 11, Name = "b11" }] },
            new Note { Id = 5, ShelfId = 1 }));

        var committed = await Committed(async db => db.Remove(await db.Set<Shelf>().SingleAsync()));
        Assert.Equal((0, (int?)null), await In(async (_, db) => (await db.Set<Box>().CountAsync(), (await db.Set<Note>().SingleAsync()).ShelfId)));

        Assert.Equal(ImportJobState.Reverted, (await Reverted(committed)).State);
        Assert.Equal(["b10", "b11"], await In((_, db) => db.Set<Box>().OrderBy(b => b.Id).Select(b => b.Name).ToListAsync()));
        Assert.Equal(1, (await In((_, db) => db.Set<Note>().SingleAsync())).ShelfId);
    }

    [Fact]
    public async Task A_record_added_later_under_a_created_one_refuses_the_revert()
    {
        var committed = await Committed(db => { db.Add(new Shelf { Id = 1, Name = "s", Boxes = [new() { Id = 10 }] }); return Task.CompletedTask; });
        await Save(db => db.Add(new Box { Id = 11, ShelfId = 1 }));

        var job = await Reverted(committed);

        Assert.Equal(ImportJobState.Committed, job.State);
        Assert.Equal(ImportIssueCodes.ChangedSinceCommit, Assert.Single(job.JobIssues).Code);
        Assert.Equal(2, await In((_, db) => db.Set<Box>().CountAsync()));

        await Save(db => db.Remove(new Box { Id = 11 }));
        Assert.Equal(ImportJobState.Reverted, (await Reverted(job)).State);
        Assert.Equal(0, await In((_, db) => db.Set<Shelf>().CountAsync()));
    }

    [Theory]
    [InlineData("owned")]
    [InlineData("link")]
    [InlineData("complex")]
    public async Task A_write_that_could_not_be_reverted_refuses_the_commit_and_leaves_nothing(string what)
    {
        await Save(db => db.AddRange(new Tag { Id = 1 }, new Shop { Id = 1, Address = new() { City = "a" } }, new Yard { Id = 1, Address = new() { City = "a" } }));

        var job = await Committed(async db =>
        {
            switch (what)
            {
                case "owned": (await db.Set<Shop>().SingleAsync()).Address.City = "b"; break;
                case "link": (await db.Set<Shop>().SingleAsync()).Tags.Add(await db.Set<Tag>().SingleAsync()); break;
                default: (await db.Set<Yard>().SingleAsync()).Address.City = "b"; break;
            }
        });

        Assert.Equal(ImportJobState.Validated, job.State);
        Assert.Equal(ImportIssueCodes.NotRevertible, Assert.Single(job.JobIssues).Code);
        await In(async (_, db) =>
        {
            var shop = await db.Set<Shop>().Include(s => s.Tags).SingleAsync();
            Assert.Equal(("a", 0, "a"), (shop.Address.City, shop.Tags.Count, (await db.Set<Yard>().SingleAsync()).Address.City));
            return 0;
        });
    }

    [Fact]
    public async Task A_transient_failure_is_tried_again_from_nothing()
    {
        var job = await Committed(async db =>
        {
            db.Add(new Shelf { Id = 1, Name = "s" });
            await db.SaveChangesAsync();
            if (_holder.Writes == 1)
                throw new Transient();
        });

        Assert.Equal((ImportJobState.Committed, 2), (job.State, _holder.Writes));
        Assert.Single(await In((_, db) => db.Set<IyuImportEffectRow>().ToListAsync()));
        Assert.Equal(ImportJobState.Reverted, (await Reverted(job)).State);
        Assert.Equal(0, await In((_, db) => db.Set<Shelf>().CountAsync()));
    }
}
