using Iyu.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Iyu.UBoard.IronHive;

/// <summary>Turns the assistant of a board's chat on, answered by IronHive.Agent over the host's <c>Iyu.AI</c> model connection.</summary>
public static class IyuUBoardIronHiveExtensions
{
    /// <summary>
    /// Registers the <see cref="IBoardAssistant"/> that <see cref="IyuUBoardEndpoints.MapIyuUBoard"/> serves at
    /// <c>POST {prefix}/boards/{id}/turn</c>. Without this call (or another <see cref="IBoardAssistant"/>) the assistant is off: the route
    /// is not mapped and <c>GET {prefix}/access</c> says so.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <remarks>
    /// The model is the host's connection — <c>services.AddIyuAI(…).UseIronHive(…)</c> or another provider — with its output limit,
    /// reasoning effort, time limit and guard. A host that connected none does not start, and the message names the call it is missing.
    /// </remarks>
    public static IServiceCollection AddIyuUBoardIronHive(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<BoardAssistantConnection>, BoardAssistantConnectionCheck>());
        services.AddOptions<BoardAssistantConnection>().ValidateOnStart();
        services.TryAddSingleton<IBoardAssistant, IronHiveBoardAssistant>();
        return services;
    }
}

// Carries the start-up check that the host connected a model; it holds nothing.
internal sealed class BoardAssistantConnection;

internal sealed class BoardAssistantConnectionCheck(IServiceProviderIsKeyedService services) : IValidateOptions<BoardAssistantConnection>
{
    public ValidateOptionsResult Validate(string? name, BoardAssistantConnection options) =>
        services.IsKeyedService(typeof(IChatClient), IyuAI.ServiceKey)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("AddIyuUBoardIronHive needs a model connection: call AddIyuAI(...) and name its provider (UseIronHive, UseScripted).");
}
