using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.DataQuery.SqlServer;

/// <summary>Registers the SQL Server guard and executor for <c>AddIyuDataQuery</c>.</summary>
public static class IyuDataQuerySqlServerServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="SqlServerGuard"/> as the <see cref="ISqlGuard"/> and <see cref="SqlServerDataQueryExecutor"/> as the
    /// <see cref="IDataQueryExecutor"/>, both over <paramref name="registry"/> — the views a statement may name are the views granted to the
    /// read user. The host also registers an <see cref="IDataQueryScope"/> — without it the host does not start, as with the other needs of
    /// <c>AddIyuDataQuery</c>; the functions and views that read it through <see cref="SqlServerDataQueryOptions.ScopeView"/> are the
    /// application's.
    /// </summary>
    /// <exception cref="ArgumentException">The connection string is missing, a limit is out of range, or a view named in
    /// <see cref="SqlServerDataQueryOptions.UnfilteredViews"/> is not registered.</exception>
    public static IServiceCollection AddIyuDataQuerySqlServer(this IServiceCollection services, SqlServerGuardOptions registry,
        Action<SqlServerDataQueryOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new SqlServerDataQueryOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new ArgumentException("AddIyuDataQuerySqlServer needs the application's ConnectionString.", nameof(configure));
        if (options.MaxRows < 1 || options.MaxConnections < 1 || options.StatementTimeout <= TimeSpan.Zero)
            throw new ArgumentException("MaxRows and MaxConnections must be one or more and StatementTimeout positive.", nameof(configure));
        if (options.UnfilteredViews.FirstOrDefault(v => !registry.Views.Contains(v)) is { } unknown)
            throw new ArgumentException($"UnfilteredViews names '{unknown}', which is not a registered view.", nameof(configure));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<DataQueryOptions>, SqlServerRegistrationCheck>());
        services.TryAddSingleton<ISqlGuard>(new SqlServerGuard(registry));
        services.TryAddSingleton<IDataQueryExecutor>(provider => new SqlServerDataQueryExecutor(options, registry,
            provider.GetRequiredService<IDataQueryScope>(), provider.GetService<ILogger<SqlServerDataQueryExecutor>>(),
            provider.GetService<TimeProvider>()));
        return services;
    }
}

internal sealed class SqlServerRegistrationCheck(IServiceProviderIsService services) : IValidateOptions<DataQueryOptions>
{
    public ValidateOptionsResult Validate(string? name, DataQueryOptions options) =>
        services.IsService(typeof(IDataQueryScope))
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("AddIyuDataQuerySqlServer needs " + nameof(IDataQueryScope) + " (the caller's scope the views read).");
}
