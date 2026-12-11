using Iyu.Data.ChangeFeed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Iyu.MainServer;

/// <summary>
/// Stops the host's start when <c>AddIyuChangeFeed</c> asks for what the context cannot record or read, so a wrong mapping is
/// a message at start and not a missing change later. Does nothing when the change record is off.
/// </summary>
internal sealed class ChangeFeedModelCheck(IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var registration in services.GetServices<ChangeFeedRegistration>())
        {
            using var scope = services.CreateScope();
            var context = (DbContext)scope.ServiceProvider.GetRequiredService(registration.ContextType);
            ChangeFeedServiceCollectionExtensions.Verify(context, registration);

            // A set over the record's table lets a caller write change rows, or read the keys of every dataset past their
            // policies. In an M3L model the record is declared @internal, which keeps it off the data surfaces.
            if (services.GetService<Iyu.Server.OData.IyuEntityPairRegistry>() is { } pairs
                && context.Model.FindEntityType(registration.RecordType) is { } record)
            {
                var table = (record.GetTableName(), record.GetSchema());
                foreach (var pair in pairs.All)
                {
                    var exposed = new[] { pair.ReadType, pair.WriteType }
                        .Select(t => t is null ? null : context.Model.FindEntityType(t))
                        .Any(e => e is not null && (e.GetTableName(), e.GetSchema()) == table);
                    if (exposed)
                        throw new InvalidOperationException(
                            $"AddIyuChangeFeed needs the host to keep {registration.RecordType.Name} off the data surfaces: the " +
                            $"set '{pair.SetName}' exposes its table. Declare the record @internal in the model, or do not " +
                            "register it.");
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Removes changes older than the change record's retention, every quarter of it (at most hourly, at least every minute).
/// Does nothing when the change record is off or keeps everything.
/// </summary>
internal sealed class ChangeFeedPurge(IServiceProvider services, Microsoft.Extensions.Logging.ILogger<ChangeFeedPurge> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<ChangeFeedRegistration>() is not { Retention: { } retention }) return;
        var every = TimeSpan.FromTicks(Math.Clamp(retention.Ticks / 4, TimeSpan.FromMinutes(1).Ticks, TimeSpan.FromHours(1).Ticks));
        using var timer = new PeriodicTimer(every);
        do
        {
            try
            {
                using var scope = services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IIyuChangeFeed>().PurgeAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(log, e, "The change record's purge failed; it is tried again in {Every}.", every);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
