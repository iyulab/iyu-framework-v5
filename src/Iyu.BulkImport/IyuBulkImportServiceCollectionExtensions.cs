using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.BulkImport;

/// <summary>The host's import settings: the templates, the limits and the worker.</summary>
public sealed class IyuBulkImportOptions
{
    private readonly List<ImportTemplate> _templates = [];

    /// <summary>The declared templates.</summary>
    public IReadOnlyList<ImportTemplate> Templates => _templates;

    /// <summary>Declares a template.</summary>
    /// <param name="template">The template.</param>
    public IyuBulkImportOptions AddTemplate(ImportTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        _templates.Add(template);
        return this;
    }

    /// <summary>The most data rows one input may have. Default 50,000.</summary>
    public int MaxRows { get; set; } = 50_000;

    /// <summary>The most characters one text input may have. Default 64 million (about a 100 MB file of mostly Hangul, less of Latin).</summary>
    public long MaxInputChars { get; set; } = 64_000_000;

    /// <summary>The most cells one row of an input may have. Default 1,000.</summary>
    public int MaxColumns { get; set; } = 1_000;

    /// <summary>How long a worker holds a job before another may take it over. Longer than the longest commit. Default 10 minutes.</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long the hosted worker waits after finding the queue empty. Default 2 seconds.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Whether this host runs the hosted worker. Turn it off in a host that only takes requests. Default true.</summary>
    public bool RunWorker { get; set; } = true;

    /// <summary>The name this host's worker writes on the jobs it holds. Default the machine name and process id.</summary>
    public string WorkerName { get; set; } = $"{Environment.MachineName}:{Environment.ProcessId}";
}

/// <summary>Turns bulk import on for a host.</summary>
public static class IyuBulkImportServiceCollectionExtensions
{
    /// <summary>
    /// Declares the templates <paramref name="configure"/> lists and registers <see cref="IyuImportService"/> and its worker. A host
    /// that declares no template and registers no <see cref="IImportTemplateSource"/>, declares two templates under one key, a template whose target is not registered, or no
    /// <see cref="IImportJobStore"/> or <see cref="IImportCommitter"/>, does not start; the message names what is missing.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Declares the templates and, optionally, the limits and the worker.</param>
    /// <remarks>
    /// The Entity Framework adapter provides the store and the committer over the application's own <c>DbContext</c>. The targets are
    /// always the application's: register each one as <see cref="IImportTarget"/> (scoped, when it uses the <c>DbContext</c>).
    /// </remarks>
    public static IServiceCollection AddIyuBulkImport(this IServiceCollection services, Action<IyuBulkImportOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.TryAddSingleton(TimeProvider.System);
        services.Configure(configure);
        services.AddSingleton<IValidateOptions<IyuBulkImportOptions>, IyuBulkImportOptionsValidator>();
        services.AddOptions<IyuBulkImportOptions>().ValidateOnStart();

        services.TryAddScoped<IyuImportService>();
        services.TryAddScoped<ImportTemplateCatalog>();
        services.AddHostedService<IyuBulkImportPortsCheck>();
        services.AddHostedService<IyuBulkImportWorker>();
        return services;
    }
}

internal sealed class IyuBulkImportOptionsValidator : IValidateOptions<IyuBulkImportOptions>
{
    public ValidateOptionsResult Validate(string? name, IyuBulkImportOptions options)
    {
        var problems = new List<string>();
        foreach (var key in options.Templates.GroupBy(t => t.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key))
            problems.Add($"the import template '{key}' is declared twice");
        if (options.MaxRows < 1)
            problems.Add("MaxRows must be at least 1");
        if (options.MaxInputChars < 1)
            problems.Add("MaxInputChars must be at least 1");
        if (options.MaxColumns < 1)
            problems.Add("MaxColumns must be at least 1");
        if (options.LeaseDuration <= TimeSpan.Zero)
            problems.Add("LeaseDuration must be positive");
        if (options.PollInterval <= TimeSpan.Zero)
            problems.Add("PollInterval must be positive");
        if (string.IsNullOrWhiteSpace(options.WorkerName))
            problems.Add("WorkerName must not be blank");
        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    }
}

/// <summary>
/// Fails the host's start when a port or a template's target was never registered — a message naming the missing piece, where an
/// error from inside the first worker step would not.
/// </summary>
internal sealed class IyuBulkImportPortsCheck : IHostedService
{
    public IyuBulkImportPortsCheck(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<IyuBulkImportOptions>>().Value;
        var problems = new List<string>();

        // The store, committer and targets may depend on scoped services (a DbContext), so they are looked for in a scope.
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        if (provider.GetService<IImportJobStore>() is null)
            problems.Add("register an IImportJobStore (the Entity Framework adapter keeps jobs in the application's tables)");
        if (provider.GetService<IImportCommitter>() is null)
            problems.Add("register an IImportCommitter (the Entity Framework adapter commits through the application's DbContext)");

        if (options.Templates.Count == 0 && provider.GetService<IImportTemplateSource>() is null)
            problems.Add("declare at least one import template (options.AddTemplate) or register an IImportTemplateSource");

        var targets = provider.GetServices<IImportTarget>().Select(t => t.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var template in options.Templates.Where(t => !targets.Contains(t.Target)))
            problems.Add($"register an IImportTarget with the key '{template.Target}' (template '{template.Key}' writes through it)");

        if (problems.Count > 0)
            throw new InvalidOperationException("Iyu.BulkImport cannot start: " + string.Join("; ", problems) + ".");
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Works the queue: takes queued jobs one at a time, each in its own scope, and waits when the queue is empty.</summary>
internal sealed class IyuBulkImportWorker(
    IServiceScopeFactory scopes, IOptions<IyuBulkImportOptions> options, TimeProvider time, ILogger<IyuBulkImportWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunWorker)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            bool worked;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                worked = await scope.ServiceProvider.GetRequiredService<IyuImportService>().ProcessNextAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // A store that cannot be reached must not end the worker for good; it tries again after the interval.
                logger.LogError(ex, "The bulk import worker failed to take a job; it tries again after {Interval}.", options.Value.PollInterval);
                worked = false;
            }

            if (!worked)
            {
                try
                {
                    await Task.Delay(options.Value.PollInterval, time, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
