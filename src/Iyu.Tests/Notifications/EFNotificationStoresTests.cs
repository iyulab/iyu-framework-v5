using Iyu.Notifications;
using Iyu.Notifications.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Iyu.Tests.Notifications;

public class NotifInboxRow : INotificationInboxRow
{
    public string Id { get; set; } = "";

    public string RecipientId { get; set; } = "";

    public string EventKey { get; set; } = "";

    public NotificationKind Kind { get; set; }

    public string? Payload { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }

    public DateTimeOffset? HandledAt { get; set; }

    public string? Correlation { get; set; }

    public DateTimeOffset? WithdrawnAt { get; set; }
}

public class NotifSwitchRow : INotificationEventSwitchRow
{
    public string EventKey { get; set; } = "";

    public bool Enabled { get; set; }
}

public class NotifUnreachedRow : INotificationUnreachedRow
{
    public string Id { get; set; } = "";

    public string EventKey { get; set; } = "";

    public NotificationUnreachedReason Reason { get; set; }

    public string? Detail { get; set; }

    public string? Payload { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
}

public class NotifTargetRow : INotificationTargetRow
{
    public int Id { get; set; }

    public string EventKey { get; set; } = "";

    public string TargetKind { get; set; } = "";

    public string TargetValue { get; set; } = "";
}

public class NotifTestDb(DbContextOptions<NotifTestDb> options) : DbContext(options)
{
    public DbSet<NotifInboxRow> Inbox => Set<NotifInboxRow>();

    public DbSet<NotifUnreachedRow> Unreached => Set<NotifUnreachedRow>();

    public DbSet<NotifTargetRow> Targets => Set<NotifTargetRow>();

    public DbSet<NotifSwitchRow> Switches => Set<NotifSwitchRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NotifSwitchRow>().HasKey(s => s.EventKey);
        // SQLite stands in here for the servers that compare text without regard to case, as SQL Server does by default.
        if (Database.IsSqlite()) modelBuilder.Entity<NotifInboxRow>().Property(r => r.Correlation).UseCollation("NOCASE");
    }

    // A table of the application's own, in the same context: the routing's writes ride the same unit of work.
    public DbSet<WorkOrderRow> WorkOrders => Set<WorkOrderRow>();

    // SQLite cannot order or compare a DateTimeOffset column in SQL, which the inbox listing and the purge both do. Hosts on
    // SQLite map it as a number, as here; SQL Server and PostgreSQL need nothing, and the same suite runs on them unmapped.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        if (!Database.IsSqlite()) return;
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        configurationBuilder.Properties<DateTimeOffset?>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }
}

public class WorkOrderRow
{
    public int Id { get; set; }

    public string Title { get; set; } = "";
}

/// <summary>A context that maps none of the notification entities.</summary>
public class NotifBareDb(DbContextOptions<NotifBareDb> options) : DbContext(options)
{
    public DbSet<WorkOrderRow> WorkOrders => Set<WorkOrderRow>();
}

/// <summary>The inbox, the record of unreached events and the target table over the application's own tables, on SQLite.</summary>
public sealed class EFNotificationStoresTests : EFNotificationStoresContract
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"iyu-notifications-{Guid.NewGuid():N}.db");

    protected override void UseDatabase(DbContextOptionsBuilder options) => options.UseSqlite($"Data Source={_file}");

    protected override void DropDatabase()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }
}

/// <summary>
/// What the stores must do against a real database, written once for the engine to be chosen: a subclass says how to reach an
/// empty database and how to drop it, and the same facts are then held on each engine.
/// </summary>
public abstract class EFNotificationStoresContract : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.Zero));
    private readonly MemoryDirectory _directory = new();

    /// <summary>Points the options at a database of this test's own, empty and not yet created.</summary>
    protected abstract void UseDatabase(DbContextOptionsBuilder options);

    /// <summary>Removes that database.</summary>
    protected abstract void DropDatabase();

    public void Dispose() => DropDatabase();

    private ServiceProvider Start(bool switches = false, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection();
        more?.Invoke(services);
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddDbContext<NotifTestDb>(UseDatabase);
        services.AddSingleton<INotificationIdentityDirectory>(_directory);
        void Events(IyuNotificationsOptions o)
        {
            o.Event("work-order.delayed", NotificationKind.Notice);
            o.Event("quality.hold", NotificationKind.ActionRequest);
        }
        if (switches) services.AddIyuNotifications<NotifTestDb, NotifInboxRow, NotifUnreachedRow, NotifTargetRow, NotifSwitchRow>(Events);
        else services.AddIyuNotifications<NotifTestDb, NotifInboxRow, NotifUnreachedRow, NotifTargetRow>(Events);
        var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<NotifTestDb>().Database.EnsureCreated();
        return provider;
    }

    private static async Task<T> InScope<T>(ServiceProvider provider, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = provider.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private static Task Seed(ServiceProvider provider, Action<NotifTestDb> add) =>
        InScope(provider, async sp =>
        {
            var db = sp.GetRequiredService<NotifTestDb>();
            add(db);
            await db.SaveChangesAsync();
            return 0;
        });

    private static Task<List<T>> Read<T>(ServiceProvider provider, Func<NotifTestDb, IQueryable<T>> query) where T : class =>
        InScope(provider, sp => query(sp.GetRequiredService<NotifTestDb>()).AsNoTracking().ToListAsync());

    [Fact]
    public async Task An_event_raised_over_the_application_tables_reaches_the_inbox_the_target_table_names()
    {
        _directory.User("ana", true, "planner").User("bo", true, "planner");
        using var provider = Start();
        await Seed(provider, db =>
        {
            db.Targets.Add(new NotifTargetRow { EventKey = "work-order.delayed", TargetKind = "role", TargetValue = "planner" });
            db.Targets.Add(new NotifTargetRow { EventKey = "quality.hold", TargetKind = "user", TargetValue = "ana" });
        });

        var result = await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().RaiseAsync("work-order.delayed", "payload-1"));

        Assert.Equal(["ana", "bo"], result.Recipients.Order().ToArray());
        var rows = await Read(provider, db => db.Inbox);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal("work-order.delayed", r.EventKey);
            Assert.Equal(NotificationKind.Notice, r.Kind);
            Assert.Equal("payload-1", r.Payload);
            Assert.Equal(_time.GetUtcNow(), r.CreatedAt);
            Assert.Null(r.ReadAt);
        });
    }

    [Fact]
    public async Task An_event_nobody_could_be_reached_for_is_kept_in_the_applications_own_table()
    {
        using var provider = Start();
        await Seed(provider, db => db.Targets.Add(new NotifTargetRow { EventKey = "work-order.delayed", TargetKind = "department", TargetValue = "welding" }));

        var result = await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().RaiseAsync("work-order.delayed", "{\"workOrder\":\"WO-7\"}"));
        var listed = await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().UnreachedAsync());

        Assert.False(result.Reached);
        var row = Assert.Single(await Read(provider, db => db.Unreached));
        Assert.Equal(NotificationUnreachedReason.UnknownTargetKind, row.Reason);
        Assert.Equal("department", row.Detail);
        Assert.Equal(_time.GetUtcNow(), row.OccurredAt);
        Assert.Equal(row.EventKey, Assert.Single(listed).EventKey);
        // Which occurrence reached nobody, not only which event: the payload is kept as the raise gave it.
        Assert.Equal("{\"workOrder\":\"WO-7\"}", row.Payload);
        Assert.Equal(row.Payload, listed[0].Payload);
        Assert.Equal(row.Payload, Assert.Single(result.Unreached).Payload);
        Assert.Empty(await Read(provider, db => db.Inbox));
    }

    [Fact]
    public async Task An_item_raised_inside_the_hosts_transaction_is_rolled_back_with_it()
    {
        _directory.User("ana");
        using var provider = Start();
        await Seed(provider, db => db.Targets.Add(new NotifTargetRow { EventKey = "work-order.delayed", TargetKind = "user", TargetValue = "ana" }));

        await InScope(provider, async sp =>
        {
            var db = sp.GetRequiredService<NotifTestDb>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.WorkOrders.Add(new WorkOrderRow { Title = "WO-1" });
            await db.SaveChangesAsync();
            await sp.GetRequiredService<IyuNotificationService>().RaiseAsync("work-order.delayed");
            await transaction.RollbackAsync();
            return 0;
        });

        Assert.Empty(await Read(provider, db => db.Inbox));
        Assert.Empty(await Read(provider, db => db.WorkOrders));
    }

    [Fact]
    public async Task Reading_and_handling_are_stored_and_keep_the_first_time()
    {
        _directory.User("ana");
        using var provider = Start();
        await Seed(provider, db =>
        {
            db.Targets.Add(new NotifTargetRow { EventKey = "work-order.delayed", TargetKind = "user", TargetValue = "ana" });
            db.Targets.Add(new NotifTargetRow { EventKey = "quality.hold", TargetKind = "user", TargetValue = "ana" });
        });
        await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().RaiseAsync("work-order.delayed"));
        await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().RaiseAsync("quality.hold"));
        var rows = await Read(provider, db => db.Inbox);
        var notice = rows.Single(r => r.Kind == NotificationKind.Notice);
        var request = rows.Single(r => r.Kind == NotificationKind.ActionRequest);
        var firstRead = _time.GetUtcNow() + TimeSpan.FromMinutes(1);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().MarkReadAsync(notice.Id, "ana")));
        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.True(await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().MarkReadAsync(notice.Id, "ana")));
        Assert.Equal(NotificationHandleResult.NotAnActionRequest,
            await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().MarkHandledAsync(notice.Id, "ana")));
        var handledAt = _time.GetUtcNow();
        Assert.Equal(NotificationHandleResult.Handled,
            await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().MarkHandledAsync(request.Id, "ana")));
        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(NotificationHandleResult.Handled,
            await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().MarkHandledAsync(request.Id, "ana")));

        var after = await Read(provider, db => db.Inbox);
        Assert.Equal(firstRead, after.Single(r => r.Id == notice.Id).ReadAt);
        Assert.Null(after.Single(r => r.Id == notice.Id).HandledAt);
        Assert.Equal(handledAt, after.Single(r => r.Id == request.Id).HandledAt);
        Assert.Equal(handledAt, after.Single(r => r.Id == request.Id).ReadAt);
        Assert.Equal(NotificationHandleResult.NotFound,
            await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().MarkHandledAsync(request.Id, "bo")));
    }

    [Fact]
    public async Task The_listing_is_a_recipients_own_newest_first_and_narrows_to_unread_or_open_requests()
    {
        using var provider = Start();
        var t0 = _time.GetUtcNow();
        await Seed(provider, db => db.Inbox.AddRange(
            Row("a-old-notice", "ana", NotificationKind.Notice, t0 - TimeSpan.FromHours(3), readAt: t0),
            Row("b-new-notice", "ana", NotificationKind.Notice, t0 - TimeSpan.FromHours(1)),
            Row("c-open-request", "ana", NotificationKind.ActionRequest, t0 - TimeSpan.FromHours(2)),
            Row("d-done-request", "ana", NotificationKind.ActionRequest, t0 - TimeSpan.FromHours(4), readAt: t0, handledAt: t0),
            Row("e-someone-elses", "bo", NotificationKind.Notice, t0)));

        async Task<string[]> Ids(NotificationInboxFilter? filter) =>
            (await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().ListAsync("ana", filter))).Select(i => i.Id).ToArray();

        Assert.Equal(["b-new-notice", "c-open-request", "a-old-notice", "d-done-request"], await Ids(null));
        Assert.Equal(["b-new-notice", "c-open-request"], await Ids(new NotificationInboxFilter { UnreadOnly = true }));
        Assert.Equal(["c-open-request"], await Ids(new NotificationInboxFilter { OpenActionRequestsOnly = true }));
        Assert.Equal(["b-new-notice"], await Ids(new NotificationInboxFilter { Take = 1 }));
    }

    // The invariant the port states, held against a real database: no cut-off reaches a request nobody handled.
    [Fact]
    public async Task The_purge_removes_old_notices_and_handled_requests_and_never_an_open_action_request()
    {
        using var provider = Start();
        var now = _time.GetUtcNow();
        var old = now - TimeSpan.FromDays(400);
        await Seed(provider, db => db.Inbox.AddRange(
            Row("old-notice", "ana", NotificationKind.Notice, old),
            Row("new-notice", "ana", NotificationKind.Notice, now - TimeSpan.FromDays(2)),
            Row("old-open-request", "ana", NotificationKind.ActionRequest, old, readAt: old),
            Row("old-handled-request", "ana", NotificationKind.ActionRequest, old, readAt: old, handledAt: old),
            Row("recently-handled-request", "ana", NotificationKind.ActionRequest, old, readAt: old, handledAt: now - TimeSpan.FromDays(1))));

        var removed = await InScope(provider, sp => sp.GetRequiredService<INotificationInbox>().PurgeAsync(now - TimeSpan.FromDays(365)));
        var everything = await InScope(provider, sp => sp.GetRequiredService<INotificationInbox>().PurgeAsync(now + TimeSpan.FromDays(3650)));

        Assert.Equal(2, removed);
        Assert.Equal(2, everything); // even a cut-off in the far future removes only the new notice and the recently handled request
        Assert.Equal(["old-open-request"], (await Read(provider, db => db.Inbox)).Select(r => r.Id).ToArray());
    }

    // What the layer's start-up check does with the real table: the hosted services are the ones a host would start.
    private static async Task StartHostedServices(ServiceProvider provider)
    {
        foreach (var hosted in provider.GetServices<IHostedService>()) await hosted.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_host_starts_when_every_event_the_target_table_names_is_declared()
    {
        using var provider = Start();
        await Seed(provider, db =>
        {
            db.Targets.Add(new NotifTargetRow { EventKey = "work-order.delayed", TargetKind = "role", TargetValue = "planner" });
            db.Targets.Add(new NotifTargetRow { EventKey = "work-order.delayed", TargetKind = "user", TargetValue = "ana" });
            db.Targets.Add(new NotifTargetRow { EventKey = "quality.hold", TargetKind = "role", TargetValue = "quality" });
        });

        await StartHostedServices(provider);
    }

    [Fact]
    public async Task A_module_that_is_switched_off_declares_its_events_on_its_own_and_the_rows_set_up_for_it_keep_the_host_starting()
    {
        // The module adds none of its services in this installation, only its declaration — before or after AddIyuNotifications.
        using var provider = Start(more: services =>
            services.Configure<IyuNotificationsOptions>(o => o.Event("maintenance.due", NotificationKind.ActionRequest)));
        await Seed(provider, db =>
        {
            db.Targets.Add(new NotifTargetRow { EventKey = "maintenance.due", TargetKind = "role", TargetValue = "maintenance" });
            db.Targets.Add(new NotifTargetRow { EventKey = "quality.hold", TargetKind = "role", TargetValue = "quality" });
        });

        await StartHostedServices(provider);
        var declared = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<IyuNotificationsOptions>>().Value.Events.Select(e => e.Key);
        Assert.Equal(["maintenance.due", "work-order.delayed", "quality.hold"], declared.ToArray());
    }

    [Fact]
    public async Task A_host_does_not_start_when_the_target_table_names_an_event_nothing_declares()
    {
        using var provider = Start();
        await Seed(provider, db =>
        {
            db.Targets.Add(new NotifTargetRow { EventKey = "work-order.delayed", TargetKind = "role", TargetValue = "planner" });
            db.Targets.Add(new NotifTargetRow { EventKey = "work-order.delyed", TargetKind = "user", TargetValue = "secret-user" });
            db.Targets.Add(new NotifTargetRow { EventKey = "work-order.delyed", TargetKind = "user", TargetValue = "another" });
        });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => StartHostedServices(provider));

        Assert.Contains("'work-order.delyed'", failure.Message);
        Assert.Equal(1, failure.Message.Split("'work-order.delyed'").Length - 1); // named once, though two rows name it
        Assert.DoesNotContain("secret-user", failure.Message);
    }

    [Fact]
    public async Task A_context_that_does_not_map_the_notification_entities_does_not_start()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<NotifBareDb>(UseDatabase);
        services.AddSingleton<INotificationIdentityDirectory>(_directory);
        // The adapter is typed to a context that must map the entities; a context that maps none is the application's mistake.
        services.AddIyuNotifications<NotifBareDb, NotifInboxRow, NotifUnreachedRow, NotifTargetRow>(o => o.Event("work-order.delayed", NotificationKind.Notice));
        using var provider = services.BuildServiceProvider();

        var failure = Assert.Throws<InvalidOperationException>(() => provider.GetServices<IHostedService>().ToList());

        Assert.Contains("NotifInboxRow in NotifBareDb", failure.Message);
        Assert.Contains("NotifUnreachedRow in NotifBareDb", failure.Message);
        Assert.Contains("NotifTargetRow in NotifBareDb", failure.Message);
    }

    // ---- withdrawing an occurrence, and switching an event off ----

    [Fact]
    public async Task A_withdrawn_occurrence_keeps_its_items_and_its_requests_are_no_longer_open_or_handleable()
    {
        _directory.User("ana").User("bo");
        using var provider = Start();
        await Seed(provider, db =>
        {
            db.Targets.Add(new NotifTargetRow { EventKey = "quality.hold", TargetKind = "user", TargetValue = "ana" });
            db.Targets.Add(new NotifTargetRow { EventKey = "quality.hold", TargetKind = "user", TargetValue = "bo" });
        });

        // Raised and withdrawn in one unit of work, inside the transaction of the change that decided both.
        var withdrawn = await InScope(provider, async sp =>
        {
            var db = sp.GetRequiredService<NotifTestDb>();
            var service = sp.GetRequiredService<IyuNotificationService>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await service.RaiseAsync("quality.hold", correlation: "lot-7");
            await service.RaiseAsync("quality.hold", correlation: "lot-8");
            var count = await service.WithdrawAsync("quality.hold", "lot-7");
            await transaction.CommitAsync();
            return count;
        });

        Assert.Equal(2, withdrawn);
        var rows = await Read(provider, db => db.Inbox);
        Assert.Equal(4, rows.Count); // nothing removed: the record of what each person was told stays
        Assert.All(rows.Where(r => r.Correlation == "lot-7"), r => Assert.Equal(_time.GetUtcNow(), r.WithdrawnAt));
        Assert.All(rows.Where(r => r.Correlation == "lot-8"), r => Assert.Null(r.WithdrawnAt));

        var open = await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>()
            .ListAsync("ana", new NotificationInboxFilter { OpenActionRequestsOnly = true }));
        Assert.Equal(["lot-8"], open.Select(i => i.Correlation ?? "").ToArray());
        Assert.All(open, i => Assert.True(i.IsOpenActionRequest));

        var withdrawnItem = rows.First(r => r.Correlation == "lot-7" && r.RecipientId == "ana");
        Assert.Equal(NotificationHandleResult.Withdrawn, await InScope(provider, sp =>
            sp.GetRequiredService<IyuNotificationService>().MarkHandledAsync(withdrawnItem.Id, "ana")));

        // Already withdrawn: nothing more to mark.
        Assert.Equal(0, await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().WithdrawAsync("quality.hold", "lot-7")));
    }

    [Fact]
    public async Task Occurrences_that_differ_only_in_case_are_told_and_withdrawn_apart()
    {
        _directory.User("ana");
        using var provider = Start();
        await Seed(provider, db => db.Targets.Add(new NotifTargetRow { EventKey = "quality.hold", TargetKind = "user", TargetValue = "ana" }));
        Task<NotificationRaiseResult> Raise(string lot) => InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().RaiseAsync("quality.hold", correlation: lot));

        Assert.Equal(["ana"], (await Raise("lot-a")).Recipients);
        Assert.Equal(["ana"], (await Raise("LOT-A")).Recipients);
        Assert.Equal(1, await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>().WithdrawAsync("quality.hold", "lot-a")));

        Assert.Equal(["LOT-A"], (await Read(provider, db => db.Inbox)).Where(r => r.WithdrawnAt is null).Select(r => r.Correlation ?? ""));
    }

    [Fact]
    public async Task A_periodic_engine_tells_the_people_of_an_occurrence_once_while_it_stands()
    {
        _directory.User("ana").User("bo").User("cy");
        using var provider = Start();
        await Seed(provider, db =>
            db.Targets.Add(new NotifTargetRow { EventKey = "quality.hold", TargetKind = NotificationTargetKinds.Occurrence, TargetValue = "approver" }));

        Task<NotificationRaiseResult> Judge(params string[] approvers) => InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>()
            .RaiseAsync("quality.hold", "{}", "lot-7", new Dictionary<string, IReadOnlyCollection<string>> { ["approver"] = approvers }));

        Assert.Equal(["ana", "bo"], (await Judge("ana", "bo")).Recipients.Order());
        var again = await Judge("ana", "bo");
        Assert.Empty(again.Recipients);
        Assert.Equal(["ana", "bo"], again.AlreadyStanding.Order());
        Assert.Equal(2, (await Read(provider, db => db.Inbox)).Count);

        // bo is replaced by cy: cy is told, bo's item is withdrawn, ana's stands.
        var now = await Judge("ana", "cy");
        Assert.Equal(["cy"], now.Recipients);
        Assert.Equal(1, await InScope(provider, sp => sp.GetRequiredService<IyuNotificationService>()
            .WithdrawAsync("quality.hold", "lot-7", now.Recipients.Concat(now.AlreadyStanding).ToList())));

        var rows = await Read(provider, db => db.Inbox);
        Assert.Equal(3, rows.Count);
        Assert.Equal(["bo"], rows.Where(r => r.WithdrawnAt != null).Select(r => r.RecipientId));
    }

    [Fact]
    public async Task A_withdrawn_request_is_purged_by_when_it_was_withdrawn()
    {
        using var provider = Start();
        var now = _time.GetUtcNow();
        var old = now - TimeSpan.FromDays(400);
        await Seed(provider, db => db.Inbox.AddRange(
            new NotifInboxRow { Id = "old-withdrawn", RecipientId = "ana", EventKey = "e", Kind = NotificationKind.ActionRequest, CreatedAt = old, WithdrawnAt = old },
            new NotifInboxRow { Id = "recently-withdrawn", RecipientId = "ana", EventKey = "e", Kind = NotificationKind.ActionRequest, CreatedAt = old, WithdrawnAt = now },
            Row("old-open-request", "ana", NotificationKind.ActionRequest, old)));

        Assert.Equal(1, await InScope(provider, sp => sp.GetRequiredService<INotificationInbox>().PurgeAsync(now - TimeSpan.FromDays(365))));
        Assert.Equal(["old-open-request", "recently-withdrawn"], (await Read(provider, db => db.Inbox)).Select(r => r.Id).Order().ToArray());
    }

    [Fact]
    public async Task An_event_switched_off_writes_nothing_and_keeps_its_targets_for_when_it_is_switched_back_on()
    {
        _directory.User("ana");
        using var provider = Start(switches: true);
        await Seed(provider, db =>
        {
            db.Targets.Add(new NotifTargetRow { EventKey = "quality.hold", TargetKind = "user", TargetValue = "ana" });
            db.Switches.Add(new NotifSwitchRow { EventKey = "quality.hold", Enabled = false });
            // Switched off with no targets: still nothing to record as unreached.
            db.Switches.Add(new NotifSwitchRow { EventKey = "work-order.delayed", Enabled = false });
        });
        var service = (IServiceProvider sp) => sp.GetRequiredService<IyuNotificationService>();

        var off = await InScope(provider, sp => service(sp).RaiseAsync("quality.hold"));
        var offWithoutTargets = await InScope(provider, sp => service(sp).RaiseAsync("work-order.delayed"));

        Assert.True(off.Disabled);
        Assert.True(offWithoutTargets.Disabled);
        Assert.Empty(off.Recipients);
        Assert.Empty(offWithoutTargets.Unreached);
        Assert.Empty(await Read(provider, db => db.Inbox));
        Assert.Empty(await Read(provider, db => db.Unreached));

        await Seed(provider, db => db.Switches.Single(s => s.EventKey == "quality.hold").Enabled = true);
        var on = await InScope(provider, sp => service(sp).RaiseAsync("quality.hold"));

        Assert.False(on.Disabled);
        Assert.Equal(["ana"], on.Recipients.ToArray());
    }

    [Fact]
    public async Task A_host_does_not_start_when_a_switch_names_an_event_nothing_declares()
    {
        using var provider = Start(switches: true);
        await Seed(provider, db => db.Switches.Add(new NotifSwitchRow { EventKey = "quality.hodl", Enabled = false }));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => StartHostedServices(provider));

        Assert.Contains("'quality.hodl'", failure.Message);
    }

    private static NotifInboxRow Row(
        string id, string recipient, NotificationKind kind, DateTimeOffset createdAt, DateTimeOffset? readAt = null, DateTimeOffset? handledAt = null) =>
        new() { Id = id, RecipientId = recipient, EventKey = "e", Kind = kind, CreatedAt = createdAt, ReadAt = readAt, HandledAt = handledAt };
}
