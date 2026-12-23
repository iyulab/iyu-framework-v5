using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Iyu.Tests.Server.OData;
using Iyu.VaultAI;
using Iyu.VaultAI.FolderChatbots;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.VaultAI;

/// <summary>
/// The embed on a host that runs the folder chatbot engine and names no <c>VaultAI:ChannelId</c>: the widget talks to the channel the
/// engine made and keeps in its record, read when each request comes in - so a channel the engine makes again is the one used, and the
/// host never copies an id out of the record. A channel the host names still wins. The engine's channel answers from every chatbot
/// folder's documents, so it is for signed-in callers only, like the chatbots' status; a module opened to anonymous callers does not open it.
/// </summary>
public sealed class VaultAIEmbedEngineChannelTests : IDisposable
{
    private const string ConfigPath = "/api/vault-ai-embed/config";
    private const string TokenPath = "/api/vault-ai-embed/token";
    private const string VaultUrl = "https://vault.example.test";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "iyu-vaultai-engine-channel-" + Guid.NewGuid().ToString("N"));
    private readonly List<WebApplication> _apps = [];

    public VaultAIEmbedEngineChannelTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "chatbots", "handbook"));
    }

    public void Dispose()
    {
        // Stopped first: disposing a host does not wait for its background services, and one may still be writing under _root.
        foreach (var app in _apps)
        {
            app.StopAsync().GetAwaiter().GetResult();
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string ManifestPath => Path.Combine(_root, "manifest.json");

    /// <summary>The record an engine keeps once it has made its shared objects - bound to this prefix and address.</summary>
    private void Record(Guid? channel) => File.WriteAllText(ManifestPath, new FolderChatbotManifest
    {
        Owner = Guid.NewGuid(),
        Prefix = VaultAIFolderChatbotOptions.DefaultPrefix,
        Url = VaultUrl,
        ChannelId = channel,
    }.ToJson());

    private sealed class Upstream : HttpMessageHandler
    {
        public List<string?> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Calls) Calls.Add(request.RequestUri?.OriginalString);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"token":"short-lived-token"}""", Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed record Rig(HttpClient Client, Upstream Upstream, FolderChatbotSyncService Engine);

    private async Task<Rig> Host(params (string Key, string? Value)[] vaultAI)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        var settings = new Dictionary<string, string?>
        {
            ["VaultAI:Url"] = VaultUrl,
            ["VaultAI:Token"] = "server-key",
            ["VaultAI:Chatbots:Enabled"] = "true",
            ["VaultAI:Chatbots:Path"] = Path.Combine(_root, "chatbots"),
            ["VaultAI:Chatbots:ManifestPath"] = ManifestPath,
        };
        foreach (var (key, value) in vaultAI) settings["VaultAI:" + key] = value;
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderClaimAuthHandler>("Test", null);

        // vault-ai without models: a check reads the record and stops before it changes anything remotely.
        builder.Services.AddSingleton<IFolderChatbotAdmin>(new FakeFolderChatbotAdmin());
        builder.Services.AddVaultAIFolderChatbots(builder.Configuration);
        var upstream = new Upstream();
        builder.Services.AddHttpClient(VaultAIEmbedExtensions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => upstream);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapVaultAIEmbed();
        await app.StartAsync();
        _apps.Add(app);

        var engine = app.Services.GetRequiredService<FolderChatbotSyncService>();
        await engine.RunOnceAsync(default);
        return new Rig(app.GetTestServer().CreateClient(), upstream, engine);
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, bool signedIn = true)
    {
        var req = new HttpRequestMessage(method, path);
        if (signedIn) req.Headers.Add("X-Test-Perm", "anyone");
        return req;
    }

    private static async Task<JsonObject> Json(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();

    [Fact]
    public async Task With_no_channel_named_the_widget_uses_the_engines_channel()
    {
        var channel = Guid.NewGuid();
        Record(channel);
        var rig = await Host();

        using var config = await rig.Client.SendAsync(Request(HttpMethod.Get, ConfigPath));
        using var token = await rig.Client.SendAsync(Request(HttpMethod.Post, TokenPath));

        var body = await Json(config);
        Assert.True(body["enabled"]!.GetValue<bool>());
        Assert.Equal(channel.ToString("D"), body["channelId"]!.GetValue<string>());
        Assert.NotNull(body["bots"]);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        Assert.Equal([$"{VaultUrl}/api/channels/{channel:D}/token"], rig.Upstream.Calls);
    }

    [Fact]
    public async Task A_channel_the_host_names_wins_over_the_engines()
    {
        Record(Guid.NewGuid());
        var rig = await Host(("ChannelId", "chan-named"));

        using var config = await rig.Client.SendAsync(Request(HttpMethod.Get, ConfigPath));
        using var token = await rig.Client.SendAsync(Request(HttpMethod.Post, TokenPath));

        Assert.Equal("chan-named", (await Json(config))["channelId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        Assert.Equal([$"{VaultUrl}/api/channels/chan-named/token"], rig.Upstream.Calls);
    }

    [Fact]
    public async Task Before_the_engine_has_a_channel_the_widget_is_off_but_the_chatbots_status_is_there()
    {
        Record(channel: null);
        var rig = await Host();

        using var config = await rig.Client.SendAsync(Request(HttpMethod.Get, ConfigPath));
        using var token = await rig.Client.SendAsync(Request(HttpMethod.Post, TokenPath));

        var body = await Json(config);
        Assert.False(body["enabled"]!.GetValue<bool>());
        Assert.Equal("handbook", body["bots"]!.AsArray().Single()!["name"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, token.StatusCode);
        Assert.Empty(rig.Upstream.Calls);
    }

    [Fact]
    public async Task A_channel_the_engine_makes_again_is_the_one_used_without_a_restart()
    {
        Record(Guid.NewGuid());
        var rig = await Host();
        var again = Guid.NewGuid();
        Record(again);
        await rig.Engine.RunOnceAsync(default);

        using var token = await rig.Client.SendAsync(Request(HttpMethod.Post, TokenPath));

        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        Assert.Equal([$"{VaultUrl}/api/channels/{again:D}/token"], rig.Upstream.Calls);
    }

    [Fact]
    public async Task An_anonymous_caller_of_a_module_opened_to_anonymous_callers_does_not_get_the_engines_channel()
    {
        Record(Guid.NewGuid());
        var rig = await Host(("AllowAnonymous", "true"));

        using var config = await rig.Client.SendAsync(Request(HttpMethod.Get, ConfigPath, signedIn: false));
        using var token = await rig.Client.SendAsync(Request(HttpMethod.Post, TokenPath, signedIn: false));

        var body = await Json(config);
        Assert.False(body["enabled"]!.GetValue<bool>());
        Assert.Equal("", body["channelId"]!.GetValue<string>());
        Assert.Null(body["bots"]);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, token.StatusCode);
        Assert.Empty(rig.Upstream.Calls);
    }

    [Fact]
    public async Task An_anonymous_caller_still_gets_a_channel_the_host_named()
    {
        Record(Guid.NewGuid());
        var rig = await Host(("AllowAnonymous", "true"), ("ChannelId", "chan-public"));

        using var token = await rig.Client.SendAsync(Request(HttpMethod.Post, TokenPath, signedIn: false));

        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        Assert.Equal([$"{VaultUrl}/api/channels/chan-public/token"], rig.Upstream.Calls);
    }
}
