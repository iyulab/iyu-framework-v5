using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Iyu.Data.ChangeFeed;

/// <summary>Turns the change record on for a context.</summary>
public static class ChangeFeedServiceCollectionExtensions
{
    /// <summary>
    /// Records the changes of the datasets <paramref name="configure"/> tracks in <typeparamref name="TRecord"/> rows of
    /// <typeparamref name="TContext"/>, and registers <see cref="IIyuChangeFeed"/> to read them.
    /// </summary>
    /// <remarks>
    /// <c>AddIyuMainServer</c> attaches the <see cref="IyuChangeFeedInterceptor"/> to its context and checks the model when the
    /// host starts. A host that builds its context another way attaches the interceptor (after any other that changes what is
    /// saved) and calls <see cref="Verify"/> itself.
    /// </remarks>
    public static IServiceCollection AddIyuChangeFeed<TContext, TRecord>(
        this IServiceCollection services, Action<IyuChangeFeedOptions> configure)
        where TContext : DbContext
        where TRecord : class, IIyuChangeRecord, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        if (services.Any(d => d.ServiceType == typeof(ChangeFeedRegistration)))
            throw new InvalidOperationException(
                "AddIyuChangeFeed is already called: track every dataset in one call, so one interceptor writes one record.");

        var options = new IyuChangeFeedOptions();
        configure(options);
        var registration = new ChangeFeedRegistration(typeof(TContext), typeof(TRecord), options);

        services.AddSingleton(registration);
        services.TryAddScoped(sp => new IyuChangeFeedInterceptor(registration, sp.GetService<TimeProvider>()));
        services.TryAddScoped<IIyuChangeFeed>(sp => new IyuChangeFeed<TContext, TRecord>(sp.GetRequiredService<TContext>(), registration, sp.GetService<TimeProvider>()));
        return services;
    }

    /// <summary>
    /// Throws when <paramref name="context"/> cannot record or read the changes <paramref name="registration"/> asks for: the
    /// record entity or a tracked entity unmapped or mapped wrongly, a key the database generates, a query filter not
    /// declared safe, or a database with no safe bound.
    /// </summary>
    public static void Verify(DbContext context, ChangeFeedRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(registration);

        var problems = ChangeFeedModel.Problems(context, registration);
        if (problems.Count > 0)
            throw new InvalidOperationException("AddIyuChangeFeed needs the host to " + string.Join("; and to ", problems) + ".");
    }
}
