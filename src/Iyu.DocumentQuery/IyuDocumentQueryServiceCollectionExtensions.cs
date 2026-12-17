using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.DocumentQuery;

public static class IyuDocumentQueryServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="DocumentQueryService"/> over the application's documents (<typeparamref name="TSource"/>, scoped — it may use the
    /// application's DbContext) and a background reconcile that runs once after the host has started and then every
    /// <see cref="DocumentQueryOptions.ReconcileInterval"/>. An index adapter registers <see cref="IDocumentIndex"/>
    /// (<c>AddIyuDocumentQueryFluxIndex</c>); without one the host does not start, and the message names what is missing.
    /// </summary>
    public static IServiceCollection AddIyuDocumentQuery<TSource>(this IServiceCollection services, Action<DocumentQueryOptions>? configure = null)
        where TSource : class, IDocumentSource
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.AddOptions<DocumentQueryOptions>();
        if (configure is not null) options.Configure(configure);
        options.ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<DocumentQueryOptions>, DocumentQueryRegistrationCheck>());
        services.TryAddScoped<IDocumentSource, TSource>();
        services.TryAddSingleton<IDocumentChunker>(sp => new DocumentChunker(sp.GetRequiredService<IOptions<DocumentQueryOptions>>().Value.Chunking));
        services.TryAddScoped<DocumentQueryService>();
        services.AddHostedService<DocumentReconcileWorker>();
        return services;
    }
}

internal sealed class DocumentQueryRegistrationCheck(IServiceProviderIsService services) : IValidateOptions<DocumentQueryOptions>
{
    public ValidateOptionsResult Validate(string? name, DocumentQueryOptions options)
    {
        var missing = new List<string>();
        if (!services.IsService(typeof(IDocumentIndex))) missing.Add(nameof(IDocumentIndex) + " (an index adapter, for example AddIyuDocumentQueryFluxIndex(...))");
        if (options.Top < 1) missing.Add("Top of one or more");
        if (options.MinScore is < -1 or > 1) missing.Add("MinScore between -1 and 1");
        if (options.ReconcileInterval < TimeSpan.Zero) missing.Add("a ReconcileInterval that is not negative");
        if (options.ReconcileBatchSize < 1) missing.Add("ReconcileBatchSize of one or more");
        return missing.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("AddIyuDocumentQuery needs " + string.Join(", ", missing) + ".");
    }
}

/// <summary>
/// Runs the reconcile after the host has started (so a slow first pass never holds up start-up or a health probe), then on the interval.
/// A failing pass is logged and the next one tries again.
/// </summary>
internal sealed class DocumentReconcileWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly DocumentQueryOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<DocumentReconcileWorker> _log;

    public DocumentReconcileWorker(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, IOptions<DocumentQueryOptions> options,
        ILogger<DocumentReconcileWorker> log, TimeProvider? time = null)
    {
        _scopes = scopes;
        _lifetime = lifetime;
        _options = options.Value;
        _log = log;
        _time = time ?? TimeProvider.System;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.BackgroundReconcile) return;
        var started = new TaskCompletionSource();
        using (_lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        using (stoppingToken.Register(() => started.TrySetCanceled(stoppingToken)))
        {
            try { await started.Task; }
            catch (OperationCanceledException) { return; }
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<DocumentQueryService>().ReconcileAsync(stoppingToken);
                if (result.Skipped) _log.LogInformation("Document reconcile skipped: {Reason}", result.Reason);
                else if (result.Repaired + result.Removed + result.Failed > 0)
                    _log.Log(result.Failed > 0 ? LogLevel.Warning : LogLevel.Information,
                        "Document reconcile: {Checked} checked, {Repaired} indexed again, {Removed} removed, {Failed} failed",
                        result.Checked, result.Repaired, result.Removed, result.Failed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                _log.LogWarning(e, "Document reconcile failed; the next pass tries again");
            }
            if (_options.ReconcileInterval == TimeSpan.Zero) return;
            try { await Task.Delay(_options.ReconcileInterval, _time, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
