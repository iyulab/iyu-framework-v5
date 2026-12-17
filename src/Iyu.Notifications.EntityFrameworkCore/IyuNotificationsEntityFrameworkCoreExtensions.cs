using Iyu.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Iyu.Notifications.EntityFrameworkCore;

/// <summary>Turns notification routing on for a host that keeps its tables in its own Entity Framework context.</summary>
public static class IyuNotificationsEntityFrameworkCoreExtensions
{
    /// <summary>
    /// Declares the events <paramref name="configure"/> lists and keeps the inbox, the record of unreached events and the
    /// administrators' target table in the application's own tables.
    /// </summary>
    /// <typeparam name="TContext">The application's <c>DbContext</c>, which holds the three tables.</typeparam>
    /// <typeparam name="TInbox">The entity of the inbox table.</typeparam>
    /// <typeparam name="TUnreached">The entity of the table of events that reached nobody.</typeparam>
    /// <typeparam name="TTarget">The entity of the administrators' target table.</typeparam>
    /// <remarks>
    /// Registers the three stores, scoped like the context, then everything
    /// <see cref="IyuNotificationsServiceCollectionExtensions.AddIyuNotifications"/> registers. A host that keeps its tables some
    /// other way calls that overload and registers its own ports. The host still registers an
    /// <see cref="INotificationIdentityDirectory"/>, and does not start when the context does not map the three entities with
    /// a single-column key on <c>Id</c> (the target table needs none). The inbox listing and the purge order and compare
    /// timestamps in SQL, which SQLite cannot do for a <c>DateTimeOffset</c> column: a host on SQLite maps those columns as a
    /// number (<c>DateTimeOffsetToBinaryConverter</c>); SQL Server and PostgreSQL need nothing.
    /// </remarks>
    public static IServiceCollection AddIyuNotifications<TContext, TInbox, TUnreached, TTarget>(
        this IServiceCollection services,
        Action<IyuNotificationsOptions> configure)
        where TContext : DbContext
        where TInbox : class, INotificationInboxRow, new()
        where TUnreached : class, INotificationUnreachedRow, new()
        where TTarget : class, INotificationTargetRow, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddScoped<INotificationTargetSource, EFNotificationTargetSource<TContext, TTarget>>();
        return services.AddStores<TContext, TInbox, TUnreached>(configure, typeof(TTarget), null);
    }

    /// <summary>
    /// As <see cref="AddIyuNotifications{TContext, TInbox, TUnreached, TTarget}"/>, with the administrators' per-event switches in a
    /// fourth table: an event whose switch row says it is off writes nothing when it is raised, and keeps its targets.
    /// </summary>
    /// <typeparam name="TContext">The application's <c>DbContext</c>, which holds the four tables.</typeparam>
    /// <typeparam name="TInbox">The entity of the inbox table.</typeparam>
    /// <typeparam name="TUnreached">The entity of the table of events that reached nobody.</typeparam>
    /// <typeparam name="TTarget">The entity of the administrators' target table.</typeparam>
    /// <typeparam name="TSwitch">The entity of the switch table, keyed on <c>EventKey</c>. An event with no row is on.</typeparam>
    public static IServiceCollection AddIyuNotifications<TContext, TInbox, TUnreached, TTarget, TSwitch>(
        this IServiceCollection services,
        Action<IyuNotificationsOptions> configure)
        where TContext : DbContext
        where TInbox : class, INotificationInboxRow, new()
        where TUnreached : class, INotificationUnreachedRow, new()
        where TTarget : class, INotificationTargetRow, new()
        where TSwitch : class, INotificationEventSwitchRow, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddScoped<INotificationTargetSource, EFNotificationTargetSource<TContext, TTarget, TSwitch>>();
        return services.AddStores<TContext, TInbox, TUnreached>(configure, typeof(TTarget), typeof(TSwitch));
    }

    private static IServiceCollection AddStores<TContext, TInbox, TUnreached>(
        this IServiceCollection services, Action<IyuNotificationsOptions> configure, Type target, Type? switches)
        where TContext : DbContext
        where TInbox : class, INotificationInboxRow, new()
        where TUnreached : class, INotificationUnreachedRow, new()
    {
        services.AddScoped<INotificationInbox, EFNotificationInbox<TContext, TInbox>>();
        services.AddScoped<INotificationUnreachedLog, EFNotificationUnreachedLog<TContext, TUnreached>>();
        services.AddHostedService(provider => new EFNotificationModelCheck(
            provider, typeof(TContext), typeof(TInbox), typeof(TUnreached), target, switches));
        return services.AddIyuNotifications(configure);
    }
}

/// <summary>
/// Fails the host's start when the application's context does not map what the stores read and write, so a missing table is a
/// message at start and not an error from the first request that raises an event.
/// </summary>
internal sealed class EFNotificationModelCheck : IHostedService
{
    public EFNotificationModelCheck(IServiceProvider services, Type context, Type inbox, Type unreached, Type target, Type? switches)
    {
        using var scope = services.CreateScope();
        var model = ((DbContext)scope.ServiceProvider.GetRequiredService(context)).Model;
        var problems = new List<string>();

        var tables = new List<(Type Entity, Type Contract, string Role, string? Key)>
        {
            (inbox, typeof(INotificationInboxRow), "the inbox", "Id"),
            (unreached, typeof(INotificationUnreachedRow), "the unreached-event record", "Id"),
            (target, typeof(INotificationTargetRow), "the target table", null),
        };
        if (switches is not null) tables.Add((switches, typeof(INotificationEventSwitchRow), "the event switches", "EventKey"));

        foreach (var (entity, contract, role, keyName) in tables)
        {
            var mapped = model.FindEntityType(entity);
            if (mapped is null)
            {
                problems.Add($"map {entity.Name} in {context.Name} ({role})");
                continue;
            }

            if (keyName is not null)
            {
                var key = mapped.FindPrimaryKey();
                if (key is null || key.Properties.Count != 1 || key.Properties[0].Name != keyName)
                    problems.Add($"give {entity.Name} ({role}) a single-column key on {keyName}");
            }

            // The stores filter and order by the contract's member names, which the database answers through the mapped property
            // of the same name. A member implemented over a property of another type (or over none) would be compared as something
            // the column is not, and answer with nothing rather than an error — so it stops the start instead.
            foreach (var member in contract.GetProperties())
            {
                var property = mapped.FindProperty(member.Name);
                if (property is null)
                    problems.Add($"map {entity.Name}.{member.Name} ({role})");
                else if (property.ClrType == member.PropertyType)
                    continue;
                else if (RowValues.Members.Contains(member.Name))
                {
                    // A kind of the application's own (its enum, or text) stands for the contract's when the row's implementation
                    // writes each contract value as a value of its own and reads it back as itself.
                    if (RowValues.Problem(entity, property, member) is { } why)
                        problems.Add($"implement {entity.Name}.{member.Name} ({role}) over its {property.ClrType.Name} so that {why}");
                }
                else if (!(KeyMembers.Contains(member.Name) && RowKeys.Supported.Contains(property.ClrType)))
                    problems.Add($"map {entity.Name}.{member.Name} ({role}) as {Describe(member.PropertyType, member.Name)}, not {property.ClrType.Name}");
            }
        }

        if (problems.Count == 0) return;
        throw new InvalidOperationException("AddIyuNotifications needs the host to " + string.Join("; and to ", problems) + ".");
    }

    // The members a row may keep in its own key type and implement as a string over it.
    private static readonly IReadOnlySet<string> KeyMembers = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(INotificationInboxRow.Id), nameof(INotificationInboxRow.RecipientId),
    };

    private static string Describe(Type type, string member) =>
        KeyMembers.Contains(member)
            ? string.Join(", ", RowKeys.Supported.Select(t => t.Name))
            : Nullable.GetUnderlyingType(type) is { } inner ? inner.Name + "?" : type.Name;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
