using Iyu.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Iyu.DataQuery;

/// <summary>Registers the question flow over the host's model connection.</summary>
public static class IyuDataQueryServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="DataQueryService"/>. The host also registers an <see cref="ISqlGuard"/>, an <see cref="IDataQueryExecutor"/> (an engine
    /// adapter), an <see cref="IDataViewAccess"/> (its own permissions) and a model connection (<c>AddIyuAI(…)</c>); without any of them the host
    /// does not start, and the message names what is missing. Different prompts: register a class derived from <see cref="DataQueryPrompts"/>
    /// before or after this call; the application's own statements (templates, shortcuts): one derived from <see cref="DataQueryShortcuts"/>;
    /// the periods questions name: an <see cref="IDataQueryPeriodReader"/> (without one, no period is read or checked).
    /// </summary>
    public static IServiceCollection AddIyuDataQuery(this IServiceCollection services, Action<DataQueryOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.AddOptions<DataQueryOptions>();
        if (configure is not null) options.Configure(configure);
        options.ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<DataQueryOptions>, DataQueryRegistrationCheck>());
        services.TryAddSingleton<DataQueryPrompts>();
        services.TryAddSingleton<DataQueryShortcuts>();
        services.TryAddSingleton<IDataQueryPeriodReader, NoDataQueryPeriod>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<DataQueryService>();
        return services;
    }
}

internal sealed class DataQueryRegistrationCheck(IServiceProviderIsService services) : IValidateOptions<DataQueryOptions>
{
    public ValidateOptionsResult Validate(string? name, DataQueryOptions options)
    {
        var missing = new List<string>();
        foreach (var connection in new[] { options.StatementConnection, options.AnswerConnection }.Select(c => c ?? "").Distinct(StringComparer.Ordinal))
        {
            if (services is IServiceProviderIsKeyedService keyed && keyed.IsKeyedService(typeof(IChatClient), IyuAI.KeyFor(connection))) continue;
            missing.Add(connection.Length == 0
                ? "a model connection (AddIyuAI(...) with a provider)"
                : $"the model connection \"{connection}\" it names (AddIyuAI(\"{connection}\", ...) with a provider)");
        }
        if (!services.IsService(typeof(ISqlGuard))) missing.Add(nameof(ISqlGuard));
        if (!services.IsService(typeof(IDataQueryExecutor))) missing.Add(nameof(IDataQueryExecutor) + " (an engine adapter)");
        if (!services.IsService(typeof(IDataViewAccess))) missing.Add(nameof(IDataViewAccess));
        if (options.Rewrites < 0) missing.Add("Rewrites of zero or more");
        if (options.AnswerRewrites < 0) missing.Add("AnswerRewrites of zero or more");
        if (options.RowsInAnswerPrompt < 1) missing.Add("RowsInAnswerPrompt of one or more");
        return missing.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("AddIyuDataQuery needs " + string.Join(", ", missing) + ".");
    }
}
