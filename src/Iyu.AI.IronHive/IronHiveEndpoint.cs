using System.Net;
using IronProw.IronHive;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Iyu.AI.IronHive;

/// <summary>
/// The model service a connection reaches when the call is made: an endpoint of one of IronProw's presets (<see cref="ByoPresets"/>)
/// and the model to ask it for — typically what an administrator entered on a settings page and the host keeps.
/// </summary>
/// <param name="Endpoint">The preset, address, key and headers. A blank address is the preset's own.</param>
/// <param name="Model">The model to ask for.</param>
public sealed record IronHiveEndpoint(ByoEndpoint Endpoint, string Model);

/// <summary>
/// Where a connection set up with <see cref="IyuAIIronHiveEndpointExtensions.UseIronHiveEndpoint{TSource}"/> reads its endpoint. It is
/// resolved in a scope of its own for every call, so it may read the host's database; the host keeps the row, its permissions and its
/// sealed key — the connection only holds the value in memory.
/// </summary>
public interface IIronHiveEndpointSource
{
    /// <summary>The endpoint to use now, or <see langword="null"/> when none is set (the call is then refused, nothing sent).</summary>
    ValueTask<IronHiveEndpoint?> CurrentAsync(CancellationToken cancellationToken);
}

/// <summary>How a connection whose endpoint is read when the call is made treats what it reads.</summary>
public sealed class IronHiveEndpointOptions
{
    /// <summary>The <c>User-Agent</c> sent to the service, unless the endpoint's own headers name one.</summary>
    public string UserAgent { get; set; } = "Iyu.AI.IronHive";

    /// <summary>
    /// Hosts that may be reached over plain <c>http</c> though they are not this machine — a model server on the host's own network.
    /// Empty by default: every other address must be <c>https</c>, because the key travels with each request.
    /// </summary>
    public ISet<string> AllowHttpHosts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The guard the gateway runs on every request and answer; <see langword="null"/> (the default) runs none. Set it with <see cref="UseGuard"/>.</summary>
    public IronHiveGuardOptions? Guard { get; private set; }

    /// <summary>The same guard <see cref="IronHiveModelOptions.UseGuard"/> runs, for this connection.</summary>
    public IronHiveEndpointOptions UseGuard(Action<IronHiveGuardOptions>? configure = null)
    {
        Guard ??= new IronHiveGuardOptions();
        configure?.Invoke(Guard);
        return this;
    }

    /// <summary>
    /// Why <paramref name="endpoint"/> cannot be used by this connection, or <see langword="null"/> when it can: the preset's own rules
    /// (<see cref="ByoPresets.Validate"/>), then the address rule — <c>https</c>, or <c>http</c> on this machine or on a host in
    /// <see cref="AllowHttpHosts"/>, and no query, fragment or user information. A settings page checks with this before it stores
    /// anything. The reason names the rule, never the address or the key.
    /// </summary>
    public string? Check(IronHiveEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (string.IsNullOrWhiteSpace(endpoint.Model))
            return "a model is required";
        if (ByoPresets.Validate(endpoint.Endpoint) is { } problem)
            return problem;
        var preset = ByoPresets.Find(endpoint.Endpoint.Preset)!;
        var address = string.IsNullOrWhiteSpace(endpoint.Endpoint.BaseUrl) ? preset.DefaultBaseUrl : endpoint.Endpoint.BaseUrl;
        if (address is null)
            return null; // the provider's own address, which its SDK reaches over https
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url))
            return "the address must be absolute";
        if (url.Query.Length > 0 || url.Fragment.Length > 0 || url.UserInfo.Length > 0)
            return "the address must carry no query, fragment or user information";
        if (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp && (IsLoopback(url) || AllowHttpHosts.Contains(url.Host)))
            return null;
        return "the address must be https, or http on this machine or on a host the connection allows";
    }

    /// <summary>
    /// Checks <paramref name="endpoint"/> for real, as a settings page does before it stores it: <see cref="Check"/> first (nothing is
    /// contacted when it fails — the result is <see cref="ByoProbeFailure.Invalid"/>), then one short chat on the model through the
    /// same provider a call takes (<see cref="ByoPresets.ProbeChatAsync(ByoEndpoint, string, TimeSpan?, CancellationToken)"/>).
    /// </summary>
    public async Task<ByoProbeResult> ProbeAsync(IronHiveEndpoint endpoint, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (Check(endpoint) is { } problem)
            return new ByoProbeResult(false, [], null, problem) { Failure = ByoProbeFailure.Invalid };
        return await ByoPresets.ProbeChatAsync(endpoint.Endpoint, endpoint.Model, timeout, cancellationToken).ConfigureAwait(false);
    }

    // A key sent in clear text across a network is a key given away; on this machine there is no network to cross.
    private static bool IsLoopback(Uri url) =>
        url.IsLoopback || IPAddress.TryParse(url.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);
}

/// <summary>Names an endpoint the host reads when the call is made as the provider of a connection.</summary>
public static class IyuAIIronHiveEndpointExtensions
{
    /// <summary>
    /// Reaches, on every call, the endpoint <typeparamref name="TSource"/> returns then — so a key or model an administrator changes
    /// takes effect on the next call, on every copy of the host, without a restart. The same endpoint reuses one gateway; a changed
    /// one builds a new gateway. A call with no endpoint, or one <see cref="IronHiveEndpointOptions.Check"/> refuses, ends in
    /// <see cref="AIAnswerException"/> <see cref="AIAnswerException.NotConfigured"/> and sends nothing.
    /// </summary>
    /// <remarks>
    /// Usually on a named connection (<c>AddIyuAI("external", …).UseIronHiveEndpoint&lt;…&gt;()</c>), so the feature that sends to
    /// the administrator's service never reaches the host's own one by mistake, nor the other way round.
    /// </remarks>
    public static IyuAIBuilder UseIronHiveEndpoint<TSource>(this IyuAIBuilder builder, Action<IronHiveEndpointOptions>? configure = null)
        where TSource : class, IIronHiveEndpointSource
    {
        ArgumentNullException.ThrowIfNull(builder);
        var name = builder.Name;
        if (configure is not null)
            builder.Services.Configure(name, configure);
        builder.Services.TryAddKeyedScoped<IIronHiveEndpointSource, TSource>(builder.Key);
        var key = builder.Key;
        return builder.UseClient("ironhive-endpoint", sp => new IronHiveEndpointChatClient(
            sp.GetRequiredService<IServiceScopeFactory>(), key, sp.GetRequiredService<IOptionsMonitor<IronHiveEndpointOptions>>().Get(name)));
    }
}

// Reads the endpoint for each call and keeps one gateway per distinct endpoint it has seen.
internal sealed class IronHiveEndpointChatClient(IServiceScopeFactory scopes, string key, IronHiveEndpointOptions options) : IChatClient
{
    private readonly Lock _gate = new();
    private readonly List<IServiceProvider> _built = [];
    private (IronHiveEndpoint Endpoint, IChatClient Client)? _current;

    // How many gateways have been built — one per distinct endpoint seen.
    internal int Gateways
    {
        get
        {
            lock (_gate) return _built.Count;
        }
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var client = await ClientAsync(cancellationToken).ConfigureAwait(false);
        return await IronHiveGateway.Answer(client, messages, chatOptions, cancellationToken).ConfigureAwait(false);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var client = await ClientAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var update in IronHiveGateway.Stream(client, messages, chatOptions, cancellationToken).ConfigureAwait(false))
            yield return update;
    }

    private async Task<IChatClient> ClientAsync(CancellationToken cancellationToken)
    {
        IronHiveEndpoint? endpoint;
        await using (var scope = scopes.CreateAsyncScope())
            endpoint = await scope.ServiceProvider.GetRequiredKeyedService<IIronHiveEndpointSource>(key).CurrentAsync(cancellationToken).ConfigureAwait(false);
        if (endpoint is null)
            throw new AIAnswerException(AIAnswerException.NotConfigured, null, null, "The connection has no endpoint set.");
        if (options.Check(endpoint) is { } problem)
            throw new AIAnswerException(AIAnswerException.NotConfigured, null, null, $"The connection's endpoint cannot be used: {problem}.");
        lock (_gate)
        {
            if (_current is { } current && Same(current.Endpoint, endpoint))
                return current.Client;
            // A replaced gateway may still be answering a call that began before the change, so it is disposed with the connection.
            var models = IronHiveGateway.Build(options.Guard, gateway => gateway.AddIronHiveByo("endpoint", 10, endpoint.Model, WithUserAgent(endpoint.Endpoint)));
            _built.Add(models);
            var client = models.GetRequiredService<IChatClient>();
            _current = (endpoint, client);
            return client;
        }
    }

    private ByoEndpoint WithUserAgent(ByoEndpoint endpoint)
    {
        if (endpoint.Headers?.Keys.Any(h => string.Equals(h, "User-Agent", StringComparison.OrdinalIgnoreCase)) == true)
            return endpoint;
        var headers = new Dictionary<string, string>(endpoint.Headers ?? new Dictionary<string, string>()) { ["User-Agent"] = options.UserAgent };
        return endpoint with { Headers = headers };
    }

    // Records compare their headers by reference; an endpoint read again from storage is a new dictionary with the same entries.
    private static bool Same(IronHiveEndpoint a, IronHiveEndpoint b) =>
        a.Model == b.Model
        && a.Endpoint.Preset == b.Endpoint.Preset && a.Endpoint.BaseUrl == b.Endpoint.BaseUrl && a.Endpoint.ApiKey == b.Endpoint.ApiKey
        && Equals(a.Endpoint.ApiKeyPlacement, b.Endpoint.ApiKeyPlacement)
        && (a.Endpoint.Headers ?? new Dictionary<string, string>()).OrderBy(h => h.Key, StringComparer.Ordinal)
            .SequenceEqual((b.Endpoint.Headers ?? new Dictionary<string, string>()).OrderBy(h => h.Key, StringComparer.Ordinal));

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var models in _built)
                (models as IDisposable)?.Dispose();
            _built.Clear();
            _current = null;
        }
    }
}
