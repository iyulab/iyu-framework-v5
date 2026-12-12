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

/// <summary>The kind as a generated entity spells it: an enum of the application's own, with names of its own.</summary>
public enum NotifAppKind
{
    info = 1,
    action = 2,
}

/// <summary>The unreached reason the same way — names that do not match the contract's.</summary>
public enum NotifAppReason
{
    no_targets = 10,
    unknown_kind = 11,
    nobody = 12,
    failed = 13,
}

/// <summary>
/// An inbox row whose generated entity keeps <see cref="NotifAppKind"/> and implements the contract's kind over it, as the README
/// says for keys.
/// </summary>
public class NotifOwnKindInboxRow : NotifGuidInboxRow, INotificationInboxRow
{
    public new NotifAppKind Kind { get; set; }

    NotificationKind INotificationInboxRow.Kind
    {
        get => Kind == NotifAppKind.action ? NotificationKind.ActionRequest : NotificationKind.Notice;
        set => Kind = value == NotificationKind.ActionRequest ? NotifAppKind.action : NotifAppKind.info;
    }
}

/// <summary>An unreached row that keeps <see cref="NotifAppReason"/>.</summary>
public class NotifOwnReasonUnreachedRow : INotificationUnreachedRow
{
    public string Id { get; set; } = "";

    public string EventKey { get; set; } = "";

    public NotifAppReason Reason { get; set; }

    NotificationUnreachedReason INotificationUnreachedRow.Reason
    {
        get => (NotificationUnreachedReason)((int)Reason - 10);
        set => Reason = (NotifAppReason)((int)value + 10);
    }

    public string? Detail { get; set; }

    public string? Payload { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
}

/// <summary>An inbox row that keeps its kind as text.</summary>
public class NotifTextOwnKindInboxRow : NotifGuidInboxRow, INotificationInboxRow
{
    public new string Kind { get; set; } = "";

    NotificationKind INotificationInboxRow.Kind
    {
        get => Kind == "action" ? NotificationKind.ActionRequest : NotificationKind.Notice;
        set => Kind = value == NotificationKind.ActionRequest ? "action" : "info";
    }
}

public class NotifOwnKindDb(DbContextOptions<NotifOwnKindDb> options) : DbContext(options)
{
    public DbSet<NotifOwnKindInboxRow> Inbox => Set<NotifOwnKindInboxRow>();

    public DbSet<NotifOwnReasonUnreachedRow> Unreached => Set<NotifOwnReasonUnreachedRow>();

    public DbSet<NotifTargetRow> Targets => Set<NotifTargetRow>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        configurationBuilder.Properties<DateTimeOffset?>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }
}

public class NotifTextOwnKindDb(DbContextOptions<NotifTextOwnKindDb> options) : DbContext(options)
{
    public DbSet<NotifTextOwnKindInboxRow> Inbox => Set<NotifTextOwnKindInboxRow>();

    public DbSet<NotifOwnReasonUnreachedRow> Unreached => Set<NotifOwnReasonUnreachedRow>();

    public DbSet<NotifTargetRow> Targets => Set<NotifTargetRow>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        configurationBuilder.Properties<DateTimeOffset?>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }
}

/// <summary>
/// Rows that keep the kind and the unreached reason in the application's own type: the host starts, the stores write and filter
/// through the row's own correspondence, and the purge tells a notice from an action request.
/// </summary>
public sealed class EFNotificationOwnKindTests : IDisposable
{
    private static readonly Guid Ana = Guid.Parse("0e4c2a51-6f1b-4f8e-9a51-3c2b7d9e1f00");

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"iyu-notifications-kind-{Guid.NewGuid():N}.db");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));
    private readonly MemoryDirectory _directory = new();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    private async Task<ServiceProvider> StartAsync<TDb, TInbox>()
        where TDb : DbContext
        where TInbox : class, INotificationInboxRow, new()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddDbContext<TDb>(o => o.UseSqlite($"Data Source={_file}"));
        services.AddSingleton<INotificationIdentityDirectory>(_directory);
        services.AddIyuNotifications<TDb, TInbox, NotifOwnReasonUnreachedRow, NotifTargetRow>(o =>
        {
            o.Event("quality.hold", NotificationKind.ActionRequest);
            o.Event("quality.note", NotificationKind.Notice);
            o.Event("quality.orphan", NotificationKind.Notice);
        });
        var provider = services.BuildServiceProvider(validateScopes: true);
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TDb>();
            db.Database.EnsureCreated();
            db.Set<NotifTargetRow>().AddRange(
                new NotifTargetRow { EventKey = "quality.hold", TargetKind = "user", TargetValue = Ana.ToString() },
                new NotifTargetRow { EventKey = "quality.note", TargetKind = "user", TargetValue = Ana.ToString() });
            db.SaveChanges();
        }

        foreach (var hosted in provider.GetServices<IHostedService>()) await hosted.StartAsync(CancellationToken.None);
        return provider;
    }

    private static async Task<T> InScope<T>(ServiceProvider provider, Func<IyuNotificationService, Task<T>> work)
    {
        using var scope = provider.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<IyuNotificationService>());
    }

    [Fact]
    public async Task A_kind_of_the_applications_own_enum_is_written_filtered_and_read_through_the_rows_correspondence()
    {
        _directory.User(Ana.ToString());
        await using var provider = await StartAsync<NotifOwnKindDb, NotifOwnKindInboxRow>();

        await InScope(provider, s => s.RaiseAsync("quality.hold", "{}", correlation: "WO-1"));
        await InScope(provider, s => s.RaiseAsync("quality.note", "{}"));

        using (var scope = provider.CreateScope())
        {
            var stored = scope.ServiceProvider.GetRequiredService<NotifOwnKindDb>().Inbox.Select(r => r.Kind).OrderBy(k => k).ToList();
            Assert.Equal([NotifAppKind.info, NotifAppKind.action], stored);
        }

        var open = await InScope(provider, s => s.ListAsync(Ana.ToString(), new NotificationInboxFilter { OpenActionRequestsOnly = true }));
        Assert.Equal(NotificationKind.ActionRequest, Assert.Single(open).Kind);
        Assert.Equal(
            [NotificationKind.ActionRequest, NotificationKind.Notice],
            (await InScope(provider, s => s.ListAsync(Ana.ToString()))).Select(i => i.Kind).OrderByDescending(k => k).ToList());
    }

    [Fact]
    public async Task An_occurrence_raised_again_stands_in_the_applications_own_kind()
    {
        _directory.User(Ana.ToString());
        await using var provider = await StartAsync<NotifOwnKindDb, NotifOwnKindInboxRow>();

        await InScope(provider, s => s.RaiseAsync("quality.hold", "{}", correlation: "WO-1"));
        var again = await InScope(provider, s => s.RaiseAsync("quality.hold", "{}", correlation: "WO-1"));

        Assert.Single(again.AlreadyStanding);
        Assert.Single(await InScope(provider, s => s.ListAsync(Ana.ToString())));
    }

    [Fact]
    public async Task The_purge_tells_a_notice_from_an_open_action_request_in_the_applications_own_kind()
    {
        _directory.User(Ana.ToString());
        await using var provider = await StartAsync<NotifOwnKindDb, NotifOwnKindInboxRow>();
        await InScope(provider, s => s.RaiseAsync("quality.hold", "{}", correlation: "WO-1"));
        await InScope(provider, s => s.RaiseAsync("quality.note", "{}"));

        using var scope = provider.CreateScope();
        var purged = await scope.ServiceProvider.GetRequiredService<INotificationInbox>().PurgeAsync(_time.GetUtcNow().AddDays(1));

        Assert.Equal(1, purged);
        var left = await InScope(provider, s => s.ListAsync(Ana.ToString()));
        Assert.Equal(NotificationKind.ActionRequest, Assert.Single(left).Kind);
    }

    [Fact]
    public async Task A_kind_kept_as_text_is_filtered_through_the_rows_correspondence()
    {
        _directory.User(Ana.ToString());
        await using var provider = await StartAsync<NotifTextOwnKindDb, NotifTextOwnKindInboxRow>();

        await InScope(provider, s => s.RaiseAsync("quality.hold", "{}"));
        await InScope(provider, s => s.RaiseAsync("quality.note", "{}"));

        var open = await InScope(provider, s => s.ListAsync(Ana.ToString(), new NotificationInboxFilter { OpenActionRequestsOnly = true }));
        Assert.Equal(NotificationKind.ActionRequest, Assert.Single(open).Kind);
    }

    [Fact]
    public async Task An_unreached_reason_of_the_applications_own_enum_is_written_and_read_back()
    {
        await using var provider = await StartAsync<NotifOwnKindDb, NotifOwnKindInboxRow>();

        await InScope(provider, s => s.RaiseAsync("quality.orphan", "{}"));

        using var scope = provider.CreateScope();
        Assert.Equal(NotifAppReason.no_targets, scope.ServiceProvider.GetRequiredService<NotifOwnKindDb>().Unreached.Single().Reason);
        var logged = await scope.ServiceProvider.GetRequiredService<INotificationUnreachedLog>().ListAsync(10);
        Assert.Equal(NotificationUnreachedReason.NoTargets, Assert.Single(logged).Reason);
    }
}
