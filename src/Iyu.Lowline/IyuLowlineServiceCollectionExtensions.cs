using Lowline;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Iyu.Lowline;

/// <summary>Turns Lowline on for a host.</summary>
public static class IyuLowlineServiceCollectionExtensions
{
    /// <summary>
    /// Runs the Lowline engine for the forms <paramref name="configure"/> defines, over the engine's
    /// <see cref="ILowlineStore"/> the host registers for keeping its records.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This overload assumes no storage technology. A host that keeps its records in its own Entity Framework tables
    /// references <c>Iyu.Lowline.EntityFrameworkCore</c> and calls its overload, which registers the store and then this.
    /// </para>
    /// <para>
    /// Nothing is registered until this is called, and a host that calls it without defining a form, or without
    /// registering a store, does not start (the message names what is missing, never a value). Registers the engine's
    /// <see cref="LowlineForms"/> as a singleton; a <see cref="ILowlineModel"/> already in the container fills forms
    /// from what a person wrote.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddIyuLowline(
        this IServiceCollection services,
        Action<IyuLowlineOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.Configure(configure);
        services.AddSingleton<IValidateOptions<IyuLowlineOptions>, IyuLowlineOptionsValidator>();
        services.AddOptions<IyuLowlineOptions>().ValidateOnStart();
        // The passes below ask for the store, so a host that registered none fails when it starts. A stand-in that the host's
        // own registration replaces (whichever order the two are written in) makes that failure say what was forgotten.
        services.TryAddSingleton<ILowlineStore>(_ => throw new InvalidOperationException(
            $"AddIyuLowline needs the host to register {nameof(ILowlineStore)}. A host that keeps its records in " +
            "its own Entity Framework tables references Iyu.Lowline.EntityFrameworkCore and calls its AddIyuLowline<TContext, TRecord, TTuning>; " +
            "any other host registers a store of its own, or one of the engine's."));
        services.AddHostedService<IyuLowlinePolicyCheck>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddDistributedMemoryCache();
        services.TryAddSingleton<ILowlineRoll, HmacLowlineRoll>();
        services.AddSingleton<IyuLowlineRecheck>();
        // TryAdd: a service the host registered before this call is the one resolved.
        services.TryAddScoped<IyuLowlineSettleService>();
        services.TryAddScoped<IyuLowlineProposeService>();
        services.TryAddSingleton<IyuLowlineRecoveryService>();
        services.AddHostedService<IyuLowlineRecoveryWorker>();
        services.TryAddSingleton<IyuLowlineHistoryService>();
        services.AddHostedService<IyuLowlineHistoryWorker>();
        services.AddSingleton(provider =>
        {
            var engine = provider.GetRequiredService<IOptions<IyuLowlineOptions>>().Value.Engine;
            engine.UseStore(provider.GetRequiredService<ILowlineStore>());
            if (engine.Model is null && provider.GetService<ILowlineModel>() is { } model)
                engine.UseModel(model);
            return engine.Build(provider.GetService<TimeProvider>() ?? TimeProvider.System);
        });
        return services;
    }
}

/// <summary>
/// Refuses to start a host whose routes name an authorization policy nobody defined — the route group's
/// (<see cref="IyuLowlineOptions.Policy"/>) or a form's (<see cref="IyuLowlineOptions.FormPolicies"/>) — so the mistake is
/// found when the host starts rather than by the first person who opens the form.
/// </summary>
internal sealed class IyuLowlinePolicyCheck(IServiceProvider services, IOptions<IyuLowlineOptions> options) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var named = settings.FormPolicies.Select(p => (Setting: $"{nameof(IyuLowlineOptions.FormPolicies)}[\"{p.Key}\"]", Policy: p.Value)).ToList();
        if (settings.Policy is { } group) named.Insert(0, (nameof(IyuLowlineOptions.Policy), group));
        if (named.Count == 0) return;

        var provider = services.GetService<IAuthorizationPolicyProvider>()
            ?? throw new InvalidOperationException(
                $"{nameof(IyuLowlineOptions)} names authorization policies, but no authorization services are registered. Call AddAuthorization.");
        foreach (var (setting, policy) in named)
        {
            if (await provider.GetPolicyAsync(policy) is null)
            {
                throw new InvalidOperationException(
                    $"{nameof(IyuLowlineOptions)}.{setting} names the authorization policy '{policy}', which is not defined.");
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
