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
    public static IyuAIBuilder AddIyuAI(this IServiceCollection services, Action<IyuAIOptions>? configure = null) =>
        Add(services, Options.DefaultName, configure);

    /// <summary>
    /// Registers a further model connection, <paramref name="name"/>, beside the host's own: its own policy, its own provider, and the
    /// key <see cref="IyuAI.KeyFor"/> gives for the name. It never stands in for the host's connection, nor that one for it — a feature
    /// that must reach one model service and never the other (a connection an administrator enters for one feature) resolves it by
    /// that key.
    /// </summary>
    /// <remarks>A named connection that names no provider, or a limit out of range, stops the host the same way, naming the connection.</remarks>
    public static IyuAIBuilder AddIyuAI(this IServiceCollection services, string name, Action<IyuAIOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Add(services, name, configure);
    }

    private static IyuAIBuilder Add(IServiceCollection services, string name, Action<IyuAIOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (configure is not null)
            services.Configure(name, configure);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<IyuAIOptions>, IyuAIOptionsValidator>());
        services.AddOptions<IyuAIOptions>(name).ValidateOnStart();
        services.TryAddKeyedSingleton<IChatClient>(IyuAI.KeyFor(name), (sp, _) =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<IyuAIOptions>>().Get(name);
            var provider = options.Client ?? throw new InvalidOperationException("AddIyuAI needs a model provider.");
            var reached = provider(sp);
            var client = options.Wraps.Aggregate(reached, (inner, w) => w.Wrap(sp, inner));
            return new IyuAIChatClient(client, options, keepPurpose: reached is ScriptedChatClient);
        });
        if (name == Options.DefaultName)
            services.TryAddSingleton<IChatClient>(sp => new HostAlias(sp.GetRequiredKeyedService<IChatClient>(IyuAI.ServiceKey)));
        return new IyuAIBuilder(services, name);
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
    internal IyuAIBuilder(IServiceCollection services, string name)
    {
        Services = services;
        Name = name;
    }

    /// <summary>The service collection the connection is registered in.</summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// The connection's name: <see cref="Options.DefaultName"/> (empty) for the host's own, or the name given to
    /// <c>AddIyuAI(name, …)</c>. A provider package configures its options under this name.
    /// </summary>
    public string Name { get; }

    /// <summary>The key the connection is registered under — <see cref="IyuAI.KeyFor"/> of <see cref="Name"/>.</summary>
    public string Key => IyuAI.KeyFor(Name);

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
        Services.Configure<IyuAIOptions>(Name, o =>
        {
            o.Client = client;
            o.ClientName = name;
        });
        return this;
    }

    /// <summary>
    /// Puts a client in front of the provider, whichever it is — a guard, a log of your own. It sees every call after the connection's
    /// policy is applied and inside its time limit, and may throw <see cref="AIAnswerException"/> to refuse one. Wraps stand in the order
    /// they are added, the first nearest the provider; a name used again replaces the wrap that had it, where it stood.
    /// </summary>
    /// <param name="name">The wrap's name.</param>
    /// <param name="wrap">Builds the client around the one it is given, once, when the connection is first resolved. It passes
    /// disposal on to that client (<see cref="DelegatingChatClient"/> does).</param>
    public IyuAIBuilder Wrap(string name, Func<IServiceProvider, IChatClient, IChatClient> wrap)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(wrap);
        Services.Configure<IyuAIOptions>(Name, o =>
        {
            var at = o.Wraps.FindIndex(w => w.Name == name);
            if (at < 0) o.Wraps.Add((name, wrap));
            else o.Wraps[at] = (name, wrap);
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
