using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Iyu.DocumentQuery.FluxIndex;

public static class IyuDocumentQueryFluxIndexServiceCollectionExtensions
{
    /// <summary>
    /// Registers the FluxIndex index (PostgreSQL store) as the <see cref="IDocumentIndex"/> of <c>AddIyuDocumentQuery</c>. One index per
    /// host, built on first use.
    /// </summary>
    public static IServiceCollection AddIyuDocumentQueryFluxIndex(this IServiceCollection services, Action<FluxIndexDocumentQueryOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new FluxIndexDocumentQueryOptions();
        configure(options);
        FluxIndexDocumentIndex.Validate(options);   // at registration, so a missing setting stops start-up
        services.TryAddSingleton<IDocumentIndex>(sp => new FluxIndexDocumentIndex(options, sp.GetService<ILoggerFactory>()));
        return services;
    }
}
