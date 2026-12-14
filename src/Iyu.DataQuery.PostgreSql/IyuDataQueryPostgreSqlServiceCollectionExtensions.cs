using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.DataQuery.PostgreSql;

/// <summary>Registers the PostgreSQL guard and executor for <c>AddIyuDataQuery</c>.</summary>
public static class IyuDataQueryPostgreSqlServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgreSqlGuard"/> as the <see cref="ISqlGuard"/> and <see cref="PostgreSqlDataQueryExecutor"/> as the
    /// <see cref="IDataQueryExecutor"/>, both over <paramref name="registry"/> — the views a statement may name are the views granted to the
    /// read role. The host also registers an <see cref="IDataQueryScope"/> — without it the host does not start, as with the other needs of
    /// <c>AddIyuDataQuery</c>; the scoped views that read it through <see cref="PostgreSqlDataQueryOptions.ScopeView"/> are the application's.
    /// </summary>
    /// <exception cref="ArgumentException">The connection string or the read role's password is missing, or a limit is out of range.</exception>
    public static IServiceCollection AddIyuDataQueryPostgreSql(this IServiceCollection services, PostgreSqlGuardOptions registry,
        Action<PostgreSqlDataQueryOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new PostgreSqlDataQueryOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new ArgumentException("AddIyuDataQueryPostgreSql needs the application's ConnectionString.", nameof(configure));
        if (string.IsNullOrEmpty(options.ReaderPassword))
            throw new ArgumentException("AddIyuDataQueryPostgreSql needs the read role's ReaderPassword.", nameof(configure));
        if (options.MaxRows < 1 || options.MaxConnections < 1 || options.StatementTimeout <= TimeSpan.Zero)
            throw new ArgumentException("MaxRows and MaxConnections must be one or more and StatementTimeout positive.", nameof(configure));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<DataQueryOptions>, PostgreSqlRegistrationCheck>());
        services.TryAddSingleton<ISqlGuard>(new PostgreSqlGuard(registry));
        services.TryAddSingleton<IDataQueryExecutor>(provider => new PostgreSqlDataQueryExecutor(options, registry,
            provider.GetRequiredService<IDataQueryScope>(), provider.GetService<ILogger<PostgreSqlDataQueryExecutor>>(),
            provider.GetService<TimeProvider>()));
        return services;
    }
}

internal sealed class PostgreSqlRegistrationCheck(IServiceProviderIsService services) : IValidateOptions<DataQueryOptions>
{
    public ValidateOptionsResult Validate(string? name, DataQueryOptions options) =>
        services.IsService(typeof(IDataQueryScope))
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("AddIyuDataQueryPostgreSql needs " + nameof(IDataQueryScope) + " (the caller's scope the views read).");
}
