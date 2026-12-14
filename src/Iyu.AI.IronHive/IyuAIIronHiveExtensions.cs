using System.Runtime.CompilerServices;
using IronProw.Core;
using IronProw.FluxGuard;
using IronProw.IronHive;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Iyu.AI.IronHive;

/// <summary>Names IronProw over IronHive as the provider of the host's model connection.</summary>
public static class IyuAIIronHiveExtensions
{
    /// <summary>
    /// Reaches the model service <paramref name="configure"/> names through IronProw. A host that names no address or model does not
    /// start; the message names what is missing and never a value. A host that wants the settings from its configuration binds a
    /// section with <c>services.AddOptions&lt;IronHiveModelOptions&gt;().Bind(section)</c> before this call.
    /// </summary>
    /// <remarks>
    /// IronProw is built on a service provider of the connection's own, so its registrations do not land in the host's container;
    /// the host reaches the model only through <c>AddIyuAI</c>'s connection.
    /// </remarks>
    public static IyuAIBuilder UseIronHive(this IyuAIBuilder builder, Action<IronHiveModelOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var name = builder.Name;
        builder.Services.Configure(name, configure);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<IronHiveModelOptions>, IronHiveModelOptionsValidator>());
        builder.Services.AddOptions<IronHiveModelOptions>(name).ValidateOnStart();
        return builder.UseClient("ironhive", sp => new IronHiveChatClient(sp.GetRequiredService<IOptionsMonitor<IronHiveModelOptions>>().Get(name)));
    }
}

// The provider's client, owning the private service provider IronProw lives on.
internal sealed class IronHiveChatClient : DelegatingChatClient
{
    private readonly IServiceProvider _models;

    public IronHiveChatClient(IronHiveModelOptions settings) : this(Build(settings))
    {
    }

    private IronHiveChatClient(IServiceProvider models) : base(models.GetRequiredService<IChatClient>()) => _models = models;

    private static IServiceProvider Build(IronHiveModelOptions settings) =>
        IronHiveGateway.Build(settings.Guard, gateway => gateway.AddIronHiveOpenAICompatible("model", 10, settings.Model!, config =>
        {
            config.BaseUrl = settings.BaseUrl;
            config.ApiKey = settings.ApiKey;
            config.Headers = new Dictionary<string, string>(settings.Headers) { ["User-Agent"] = settings.UserAgent };
        }));

    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        IronHiveGateway.Answer(InnerClient, messages, options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        IronHiveGateway.Stream(InnerClient, messages, options, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            (_models as IDisposable)?.Dispose();
        base.Dispose(disposing);
    }
}

// What both providers share: IronProw on a container of its own, the guard the host turned on, and a guard refusal read as AIAnswerException.
internal static class IronHiveGateway
{
    public static IServiceProvider Build(IronHiveGuardOptions? guard, Action<IronProwBuilder> provider)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var gateway = services.AddIronProw();
        provider(gateway);
        if (guard is not null)
        {
            gateway.UseFluxGuard(guard.Configure, guard.FailMode, guard.FlaggedAction, guard.InputScope);
            gateway.Configure(o => o.GuardStreamingOutput = guard.StreamingOutput);
        }
        return services.BuildServiceProvider();
    }

    public static async Task<ChatResponse> Answer(IChatClient client, IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        try
        {
            return await client.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        }
        catch (GuardException ex)
        {
            throw Blocked(ex);
        }
    }

    public static async IAsyncEnumerable<ChatResponseUpdate> Stream(IChatClient client, IEnumerable<ChatMessage> messages, ChatOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var updates = client.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            try
            {
                if (!await updates.MoveNextAsync().ConfigureAwait(false))
                    yield break;
            }
            catch (GuardException ex)
            {
                throw Blocked(ex);
            }

            yield return updates.Current;
        }
    }

    // The reason names what the guard matched — possibly the text it exists to keep out — so it stays on the inner exception.
    private static AIAnswerException Blocked(GuardException ex) =>
        new(AIAnswerException.Blocked, null, null, "The model's guard refused the call.", ex);
}
