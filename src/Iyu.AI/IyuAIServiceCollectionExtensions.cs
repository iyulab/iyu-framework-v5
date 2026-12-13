using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Iyu.AI;

/// <summary>Sets up the host's model connection, which every AI feature of the host uses.</summary>
public static class IyuAIServiceCollectionExtensions
{
    /// <summary>
    /// Registers the host's model connection: an <see cref="IChatClient"/> under <see cref="IyuAI.ServiceKey"/>, running every call
    /// under <see cref="IyuAIOptions"/>, and — unless the host already registered one — the unkeyed <see cref="IChatClient"/> too.
    /// Name the provider on the returned builder (<c>UseIronHive</c> from Iyu.AI.IronHive, or <see cref="IyuAIBuilder.UseScripted"/>).
    /// </summary>
    /// <remarks>
    /// A host that names no provider, or a limit out of range, does not start; the message names what is missing and never a value.
    /// Features resolve the keyed client, so a host's own unkeyed <see cref="IChatClient"/> registered for something else neither
    /// replaces this connection nor is replaced by it.
    /// </remarks>
    public static IyuAIBuilder AddIyuAI(this IServiceCollection services, Action<IyuAIOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configure is not null)
            services.Configure(configure);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<IyuAIOptions>, IyuAIOptionsValidator>());
        services.AddOptions<IyuAIOptions>().ValidateOnStart();

        services.TryAddKeyedSingleton<IChatClient>(IyuAI.ServiceKey, (sp, _) =>
        {
            var options = sp.GetRequiredService<IOptions<IyuAIOptions>>().Value;
            var provider = options.Client ?? throw new InvalidOperationException("AddIyuAI needs a model provider.");
            return new IyuAIChatClient(provider(sp), options);
        });
        services.TryAddSingleton<IChatClient>(sp => new HostAlias(sp.GetRequiredKeyedService<IChatClient>(IyuAI.ServiceKey)));
        return new IyuAIBuilder(services);
    }

    // The unkeyed registration hands out the keyed connection without owning it, so the container disposes it once.
    private sealed class HostAlias(IChatClient connection) : DelegatingChatClient(connection)
    {
        protected override void Dispose(bool disposing)
        {
        }
    }
}

/// <summary>Names the provider of the host's model connection.</summary>
public sealed class IyuAIBuilder
{
    internal IyuAIBuilder(IServiceCollection services) => Services = services;

    /// <summary>The service collection the connection is registered in.</summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Names the provider: <paramref name="client"/> builds the client that reaches the model service, once, when the connection is
    /// first resolved. A provider package wraps this in its own <c>Use…</c>. The last call wins.
    /// </summary>
    /// <param name="name">The provider's name, for messages.</param>
    /// <param name="client">Builds the provider's client. The connection owns it and disposes it with the host.</param>
    public IyuAIBuilder UseClient(string name, Func<IServiceProvider, IChatClient> client)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(client);
        Services.Configure<IyuAIOptions>(o =>
        {
            o.Client = client;
            o.ClientName = name;
        });
        return this;
    }

    /// <summary>
    /// A model that answers by script — for tests, and for running the application with no model service. The same turn always gets
    /// the same answer; return <see langword="null"/> to answer empty.
    /// </summary>
    public IyuAIBuilder UseScripted(Func<ScriptedTurn, string?> answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return UseClient("scripted", _ => new ScriptedChatClient(answer));
    }
}
