using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Iyu.BulkImport.EntityFrameworkCore;

/// <summary>Turns bulk import on over the application's own Entity Framework context.</summary>
public static class IyuBulkImportEntityFrameworkCoreExtensions
{
    /// <summary>
    /// Registers <see cref="IyuBulkImportServiceCollectionExtensions.AddIyuBulkImport"/> with the job store and committer over
    /// <typeparamref name="TContext"/>. The context's model has to contain the import tables: it calls
    /// <see cref="IyuBulkImportTablesExtensions.ApplyIyuBulkImportTables"/>, or its options call
    /// <see cref="IyuBulkImportTablesExtensions.UseIyuBulkImportTables(DbContextOptionsBuilder)"/>. The targets are registered by the
    /// application, scoped, so they write through the same context the committer's transaction runs on.
    /// </summary>
    /// <typeparam name="TContext">The application's context.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Declares the templates and, optionally, the limits and the worker.</param>
    /// <returns>The service collection.</returns>
    public static IServiceCollection AddIyuBulkImport<TContext>(this IServiceCollection services, Action<IyuBulkImportOptions> configure)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddIyuBulkImport(configure);
        services.TryAddScoped<IImportJobStore, EFImportJobStore<TContext>>();
        services.TryAddScoped<IImportCommitter, EFImportCommitter<TContext>>();
        return services;
    }
}
