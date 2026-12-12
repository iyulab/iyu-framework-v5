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

/// <summary>
/// An inbox row whose generated entity has <c>Guid</c> keys, written as the README says: the typed properties stay the
/// application's, and the string members of the contract are implemented explicitly over them.
/// </summary>
public class NotifGuidInboxRow : INotificationInboxRow
{
    public Guid Id { get; set; }

    public Guid RecipientId { get; set; }

    string INotificationInboxRow.Id { get => Id.ToString("N"); set => Id = Guid.Parse(value); }

    string INotificationInboxRow.RecipientId { get => RecipientId.ToString("N"); set => RecipientId = Guid.Parse(value); }

    public string EventKey { get; set; } = "";

    public NotificationKind Kind { get; set; }

    public string? Payload { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }

    public DateTimeOffset? HandledAt { get; set; }

    public string? Correlation { get; set; }

    public DateTimeOffset? WithdrawnAt { get; set; }
}

/// <summary>The record of unreached events with a <c>Guid</c> key, the same way.</summary>
public class NotifGuidUnreachedRow : INotificationUnreachedRow
{
    public Guid Id { get; set; }

    string INotificationUnreachedRow.Id { get => Id.ToString("N"); set => Id = Guid.Parse(value); }

    public string EventKey { get; set; } = "";

    public NotificationUnreachedReason Reason { get; set; }

    public string? Detail { get; set; }

    public string? Payload { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
}

/// <summary>
/// An inbox row that keeps its kind as text but writes every kind as the same text, so an action request cannot be told from a
/// notice once stored.
/// </summary>
public class NotifTextKindInboxRow : NotifGuidInboxRow, INotificationInboxRow
{
    public new string Kind { get; set; } = "";

    NotificationKind INotificationInboxRow.Kind { get => NotificationKind.Notice; set => Kind = "notice"; }
}

public class NotifTextKindDb(DbContextOptions<NotifTextKindDb> options) : DbContext(options)
{
    public DbSet<NotifTextKindInboxRow> Inbox => Set<NotifTextKindInboxRow>();

    public DbSet<NotifGuidUnreachedRow> Unreached => Set<NotifGuidUnreachedRow>();

    public DbSet<NotifTargetRow> Targets => Set<NotifTargetRow>();
}

public class NotifGuidDb(DbContextOptions<NotifGuidDb> options) : DbContext(options)
{
    public DbSet<NotifGuidInboxRow> Inbox => Set<NotifGuidInboxRow>();

    public DbSet<NotifGuidUnreachedRow> Unreached => Set<NotifGuidUnreachedRow>();

    public DbSet<NotifTargetRow> Targets => Set<NotifTargetRow>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        if (!Database.IsSqlite()) return;
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        configurationBuilder.Properties<DateTimeOffset?>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }
}

/// <summary>The inbox over rows with <c>Guid</c> keys: the listing, reading, handling and withdrawing find them.</summary>
public sealed class EFNotificationGuidKeyTests : IDisposable
{
    private static readonly Guid Ana = Guid.Parse("0e4c2a51-6f1b-4f8e-9a51-3c2b7d9e1f00");

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"iyu-notifications-guid-{Guid.NewGuid():N}.db");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero));
    private readonly MemoryDirectory _directory = new();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    private ServiceProvider Start()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddDbContext<NotifGuidDb>(o => o.UseSqlite($"Data Source={_file}"));
        services.AddSingleton<INotificationIdentityDirectory>(_directory);
        services.AddIyuNotifications<NotifGuidDb, NotifGuidInboxRow, NotifGuidUnreachedRow, NotifTargetRow>(o =>
            o.Event("quality.hold", NotificationKind.ActionRequest));
        var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotifGuidDb>();
        db.Database.EnsureCreated();
        db.Targets.Add(new NotifTargetRow { EventKey = "quality.hold", TargetKind = "user", TargetValue = Ana.ToString() });
        db.SaveChanges();
        return provider;
    }

    private static async Task<T> InScope<T>(ServiceProvider provider, Func<IyuNotificationService, Task<T>> work)
    {
        using var scope = provider.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<IyuNotificationService>());
    }

    [Fact]
    public async Task Rows_with_guid_keys_are_listed_read_handled_and_withdrawn()
    {
        _directory.User(Ana.ToString());
        using var provider = Start();
        foreach (var hosted in provider.GetServices<IHostedService>()) await hosted.StartAsync(CancellationToken.None);

        var raised = await InScope(provider, s => s.RaiseAsync("quality.hold", "{}", correlation: "WO-1"));
        Assert.Single(raised.Recipients);

        // Asked for in the form the host knows the user by, which need not be the one the row's string member writes.
        var listed = await InScope(provider, s => s.ListAsync(Ana.ToString()));
        var item = Assert.Single(listed);
        Assert.True(await InScope(provider, s => s.MarkReadAsync(item.Id, Ana.ToString())));
        Assert.Equal(NotificationHandleResult.Handled, await InScope(provider, s => s.MarkHandledAsync(item.Id, Ana.ToString("N"))));

        var open = await InScope(provider, s => s.RaiseAsync("quality.hold", "{}", correlation: "WO-2"));
        Assert.Equal(1, await InScope(provider, s => s.WithdrawAsync("quality.hold", "WO-2")));
        var after = await InScope(provider, s => s.ListAsync(Ana.ToString(), new NotificationInboxFilter { OpenActionRequestsOnly = true }));
        Assert.Empty(after);
        Assert.Equal(2, (await InScope(provider, s => s.ListAsync(Ana.ToString()))).Count);
    }

    [Fact]
    public async Task An_occurrence_stands_for_a_guid_keyed_recipient_named_in_any_format()
    {
        _directory.User(Ana.ToString()).User(Ana.ToString("N"));
        using var provider = Start();
        foreach (var hosted in provider.GetServices<IHostedService>()) await hosted.StartAsync(CancellationToken.None);

        Assert.Single((await InScope(provider, s => s.RaiseAsync("quality.hold", "{}", correlation: "WO-1"))).Recipients);
        var again = await InScope(provider, s => s.RaiseAsync("quality.hold", "{}", correlation: "WO-1"));
        Assert.Empty(again.Recipients);
        Assert.Single(again.AlreadyStanding);
        Assert.Single(await InScope(provider, s => s.ListAsync(Ana.ToString())));

        // The user still meant, named in another format, keeps the item.
        Assert.Equal(0, await InScope(provider, s => s.WithdrawAsync("quality.hold", "WO-1", [Ana.ToString("N")])));
        Assert.Equal(1, await InScope(provider, s => s.WithdrawAsync("quality.hold", "WO-1", [])));
    }

    [Fact]
    public void A_row_whose_kind_does_not_come_back_as_written_does_not_start()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<NotifTextKindDb>(o => o.UseSqlite($"Data Source={_file}"));
        services.AddSingleton<INotificationIdentityDirectory>(_directory);
        services.AddIyuNotifications<NotifTextKindDb, NotifTextKindInboxRow, NotifGuidUnreachedRow, NotifTargetRow>(o =>
            o.Event("quality.hold", NotificationKind.ActionRequest));
        using var provider = services.BuildServiceProvider();

        var failure = Assert.Throws<InvalidOperationException>(() => provider.GetServices<IHostedService>().ToList());

        Assert.Contains("NotifTextKindInboxRow.Kind (the inbox)", failure.Message);
        Assert.DoesNotContain(".Id ", failure.Message);
        Assert.DoesNotContain("RecipientId", failure.Message);
    }
}
