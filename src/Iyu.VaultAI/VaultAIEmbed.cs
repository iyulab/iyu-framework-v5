using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.VaultAI;

/// <summary>
/// The server half of embedding the chat widget in a host's own pages: the browser asks the host for the widget's
/// address and a short-lived token, and the host asks the chat service for that token with the key it holds. The key
/// stays on the server; the browser only ever receives the short-lived token.
/// </summary>
public static class VaultAIEmbedExtensions
{
    /// <summary>The named <c>HttpClient</c> the token call uses (its handler follows <c>AllowUntrustedServerCertificate</c>).</summary>
    internal const string HttpClientName = "Iyu.VaultAI.Embed";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Maps the routes the widget needs — <c>GET {pattern}/config</c> (where to load the widget from, and which
    /// channel) and <c>POST {pattern}/token</c> (a short-lived token, issued by the chat service with the server's key) —
    /// and, for a page that lets the user pick among several channels, <c>GET {pattern}/channels</c> (the allow list
    /// <c>VaultAI:EmbedChannels</c>) and <c>POST {pattern}/channels/{id}/token</c> (a token for a listed channel; any other
    /// id is <c>404</c> and the chat service is not asked). Held to the module's one authorization rule: <c>VaultAI:AuthorizationPolicy</c> when named, any signed-in user
    /// otherwise, and <c>VaultAI:AllowAnonymous</c> is the only way to open it. Nothing changes for a host that does not
    /// call this. Maps nothing when <c>VaultAI:Url</c> is blank, like the rest of the module.
    /// <para>
    /// Needs the module's settings registered — <see cref="AddVaultAIEmbed"/>, or the report module or folder chatbot engine, which
    /// register them too. A host that sets <c>VaultAI:Url</c> without any of them fails here rather than mapping nothing.
    /// </para>
    /// </summary>
    /// <param name="endpoints">The route builder (for example the <c>WebApplication</c>).</param>
    /// <param name="pattern">The path to mount under. The default does not fall under the report API's path.</param>
    /// <returns>The route group; add conventions to it (rate limiting, for instance) as for any group.</returns>
    public static RouteGroupBuilder MapVaultAIEmbed(this IEndpointRouteBuilder endpoints, string pattern = "/api/vault-ai-embed")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);

        var group = endpoints.MapGroup(pattern);
        if (!VaultAIRegistration.SettingsRegistered(endpoints.ServiceProvider))
        {
            // Unregistered settings read as defaults — a blank address — which used to map nothing in silence even where the host had
            // set one. Without an address configured there is nothing to say; with one, the registration is what is missing.
            var configured = endpoints.ServiceProvider.GetService<Microsoft.Extensions.Configuration.IConfiguration>()?["VaultAI:Url"];
            if (string.IsNullOrWhiteSpace(configured)) return group;
            throw new InvalidOperationException(
                "VaultAI:Url is set but the module's settings are not registered, so the widget's routes cannot be mapped. "
                + "Call services.AddVaultAIEmbed(configuration) (AddVaultAIReports or AddVaultAIFolderChatbots also register them).");
        }
        var settings = endpoints.ServiceProvider.GetRequiredService<IOptions<VaultAISettings>>().Value;
        if (string.IsNullOrWhiteSpace(settings.Url))
            return group;

        VaultAIAuthorization.EnsureConfigured(endpoints.ServiceProvider, settings);
        if (settings.AllowAnonymous)
            group.AllowAnonymous();
        else if (settings.AuthorizationPolicy is { Length: > 0 } policy)
            group.RequireAuthorization(policy);
        else
            group.RequireAuthorization();

        EnsureChannelsValid(settings);

        group.MapGet("config", Config);
        group.MapPost("token", IssueToken);
        group.MapGet("channels", Channels);
        group.MapPost("channels/{id}/token", IssueChannelToken);
        return group;
    }

    /// <summary>
    /// Registers what the widget's routes need — the <c>VaultAI</c> settings and the connection to the chat service — for a host that
    /// embeds the widget without the report module or the folder chatbot engine (which register the same, so adding them together is
    /// harmless). Registers no service of its own and starts nothing. With <c>VaultAI:Url</c> blank, only the settings are bound.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configuration">Configuration holding the <c>VaultAI</c> section.</param>
    public static IServiceCollection AddVaultAIEmbed(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var vaultAI = configuration.GetSection("VaultAI");
        VaultAIRegistration.AddSettings(services, vaultAI);
        if (string.IsNullOrWhiteSpace(vaultAI[nameof(VaultAISettings.Url)])) return services;
        VaultAIRegistration.AddConnection(services);
        return services;
    }

    private static bool Connected(VaultAISettings s) => !string.IsNullOrWhiteSpace(s.Url) && !string.IsNullOrWhiteSpace(s.Token);

    /// <summary>
    /// The channel the single-channel routes serve: <c>VaultAI:ChannelId</c> when the host names one; otherwise, with the folder chatbot
    /// engine registered, the channel the engine made and keeps in its record - read on each request, so a channel the engine makes again is
    /// the one used, and before the engine has one there is none. The engine's channel answers from every chatbot folder's documents, so it is
    /// given only to a signed-in caller (as the chatbots' status is), also where the module is open to anonymous callers.
    /// </summary>
    private static string? ChannelFor(HttpContext http, VaultAISettings s, FolderChatbots.FolderChatbotSyncService? engine)
    {
        if (!Connected(s)) return null;
        if (!string.IsNullOrWhiteSpace(s.ChannelId)) return s.ChannelId.Trim();
        if (engine is null || http.User.Identity?.IsAuthenticated != true) return null;
        return engine.ManifestSnapshot?.ChannelId?.ToString("D");
    }

    private static bool ChannelsEnabled(VaultAISettings s) =>
        Connected(s) && s.EmbedChannels.Count > 0;

    // The allow list is what keeps a caller from naming any channel and getting a token for it with the server's key, so a
    // list the module cannot read as written fails at start rather than being tidied into something the host did not say.
    private static void EnsureChannelsValid(VaultAISettings s)
    {
        // An id of "." or ".." is not a path segment once it is in the upstream address: the address is normalised and the segment
        // disappears, so the server's key would go to another endpoint of the chat service than the one the id names.
        if (s.ChannelId is { } single && IsDotSegment(single.Trim()))
            throw new InvalidOperationException("VaultAI:ChannelId is a dot segment, which cannot be a channel id.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < s.EmbedChannels.Count; i++)
        {
            var id = s.EmbedChannels[i]?.Id;
            if (string.IsNullOrWhiteSpace(id))
                throw new InvalidOperationException($"VaultAI:EmbedChannels:{i}:Id is blank. Every entry names the chat channel it allows.");
            if (id != id.Trim())
                throw new InvalidOperationException($"VaultAI:EmbedChannels:{i}:Id has leading or trailing whitespace. Write the id exactly as the chat service has it.");
            if (IsDotSegment(id))
                throw new InvalidOperationException($"VaultAI:EmbedChannels:{i}:Id is a dot segment, which cannot be a channel id.");
            if (!seen.Add(id))
                throw new InvalidOperationException($"VaultAI:EmbedChannels lists the channel \"{id}\" twice.");
        }
    }

    private static bool IsDotSegment(string id) => id is "." or "..";

    /// <remarks>
    /// The allow list as the page's channel picker needs it: <c>{enabled, origin, channels: [{id, label}]}</c>. Every entry of the list
    /// is shown to every caller the module's authorization admits - there is no per-channel rule - so the list is for channels the host
    /// is content to show to all of them. <c>label</c> is <c>null</c> for an entry without a name.
    /// </remarks>
    private static IResult Channels(IOptions<VaultAISettings> options)
    {
        var s = options.Value;
        if (!ChannelsEnabled(s))
            return Results.Ok(new { enabled = false, origin = "", channels = Array.Empty<object>() });

        var origin = string.IsNullOrWhiteSpace(s.EmbedOrigin) ? s.Url : s.EmbedOrigin;
        return Results.Ok(new
        {
            enabled = true,
            origin = origin.Trim().TrimEnd('/'),
            channels = s.EmbedChannels.Select(c => new { id = c.Id, label = string.IsNullOrEmpty(c.Label) ? null : c.Label }),
        });
    }

    /// <remarks>
    /// With the folder chatbot engine registered, a signed-in caller also gets <c>bots</c>: <c>[{name, state, indexed, total, inProgress,
    /// failed, notIndexable, skipped}]</c>, one per chatbot (<c>state</c> is a code such as <c>ready</c> or <c>indexing</c>) - also while the
    /// widget is off because the engine has not made its channel yet. An anonymous caller never gets it - the widget still works, and the
    /// names of the documents' folders are not for everyone. Nothing is added for a host that does not register the engine.
    /// </remarks>
    private static async Task<IResult> Config(
        HttpContext http, IOptions<VaultAISettings> options,
        [Microsoft.AspNetCore.Mvc.FromServices] FolderChatbots.FolderChatbotStatusReader? bots,
        [Microsoft.AspNetCore.Mvc.FromServices] FolderChatbots.FolderChatbotSyncService? engine,
        CancellationToken ct)
    {
        var s = options.Value;
        var channel = ChannelFor(http, s, engine);
        var origin = channel is null ? "" : (string.IsNullOrWhiteSpace(s.EmbedOrigin) ? s.Url : s.EmbedOrigin).Trim().TrimEnd('/');
        if (bots is null || !Connected(s) || http.User.Identity?.IsAuthenticated != true)
            return Results.Ok(new { enabled = channel is not null, origin, channelId = channel ?? "" });

        var statuses = await bots.GetAsync(ct);
        return Results.Ok(new
        {
            enabled = channel is not null,
            origin,
            channelId = channel ?? "",
            bots = statuses.Select(b => new
            {
                name = b.Name, state = b.State, indexed = b.Indexed, total = b.Total,
                inProgress = b.InProgress, failed = b.Failed, notIndexable = b.NotIndexable, skipped = b.Skipped,
            }),
        });
    }

    private static async Task<IResult> IssueToken(
        HttpContext http,
        IOptions<VaultAISettings> options,
        [Microsoft.AspNetCore.Mvc.FromServices] FolderChatbots.FolderChatbotSyncService? engine,
        IHttpClientFactory httpFactory,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        // The route mints a credential, so a page on another site must not be able to send the signed-in user here.
        if (VaultAIAuthorization.IsInitiatedByAnotherSite(http.Request))
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Cross-site request refused");

        var s = options.Value;
        if (ChannelFor(http, s, engine) is not { } channel)
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Chat embed is not configured",
                detail: engine is null
                    ? "VaultAI:ChannelId is not set."
                    : "VaultAI:ChannelId is not set, and the folder chatbot engine has no channel for this caller yet.");

        return await RequestToken(http, s, channel, httpFactory, loggers, ct);
    }

    private static async Task<IResult> IssueChannelToken(
        string id,
        HttpContext http,
        IOptions<VaultAISettings> options,
        IHttpClientFactory httpFactory,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        if (VaultAIAuthorization.IsInitiatedByAnotherSite(http.Request))
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Cross-site request refused");

        var s = options.Value;
        if (!ChannelsEnabled(s))
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Chat embed channels are not configured",
                detail: "VaultAI:EmbedChannels or VaultAI:Token is not set.");

        // The allow list is checked before the chat service is asked anything: the caller chooses the id, the server's key pays for it.
        // The same answer for an id that is not listed whatever it is - the list is not something to probe.
        if (!s.EmbedChannels.Any(c => string.Equals(c.Id, id, StringComparison.Ordinal)))
            return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Channel not found");

        return await RequestToken(http, s, id, httpFactory, loggers, ct);
    }

    private static async Task<IResult> RequestToken(
        HttpContext http, VaultAISettings s, string channelId, IHttpClientFactory httpFactory, ILoggerFactory loggers, CancellationToken ct)
    {
        var log = loggers.CreateLogger("Iyu.VaultAI.Embed");
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"{s.Url.Trim().TrimEnd('/')}/api/channels/{Uri.EscapeDataString(channelId)}/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.Token);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(s.EmbedTokenTimeout > TimeSpan.Zero ? s.EmbedTokenTimeout : DefaultTimeout);

        try
        {
            using var response = await httpFactory.CreateClient(HttpClientName).SendAsync(request, deadline.Token);
            if (!response.IsSuccessStatusCode)
            {
                // Status only: the body is the chat service's, not something to repeat to a browser or to scatter in logs.
                log.LogWarning("The chat service refused to issue an embed token (status {Status}).", (int)response.StatusCode);
                return Failed();
            }

            JsonNode? body;
            try { body = JsonNode.Parse(await response.Content.ReadAsStringAsync(deadline.Token)); }
            catch (JsonException) { body = null; }

            if (body?["token"] is not JsonValue value || !value.TryGetValue<string>(out var token) || string.IsNullOrEmpty(token))
            {
                log.LogWarning("The chat service answered the embed token request without a token.");
                return Failed();
            }

            // Only the two fields the widget needs leave the server — not whatever else the answer carried.
            var result = new JsonObject { ["token"] = token };
            if (body["expiresAt"] is { } expiresAt)
                result["expiresAt"] = expiresAt.DeepClone();

            http.Response.Headers.CacheControl = "no-store";
            return Results.Content(result.ToJsonString(), "application/json");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("The chat service did not issue an embed token within {Timeout}.", s.EmbedTokenTimeout);
            return Failed();
        }
        catch (HttpRequestException ex)
        {
            log.LogError(ex, "The chat service could not be reached for an embed token.");
            return Failed();
        }
    }

    // The same answer for every kind of failure: the caller learns that the widget cannot start, not why.
    private static IResult Failed() =>
        Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Chat embed token could not be issued");
}
