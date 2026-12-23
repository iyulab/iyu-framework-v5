using System.Net;
using System.Text;
using Iyu.Tests.Server.OData;
using Iyu.VaultAI;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Iyu.Tests.VaultAI;

/// <summary>
/// The report module and the folder chatbot engine "can be added together or alone": both read the one <c>VaultAI</c> section, and adding
/// both - in either order, or one of them twice - binds it once. A list in it (the embed's allow list) is not doubled, and the embed works on
/// a host that added only the chatbot engine.
/// </summary>
public sealed class VaultAIRegistrationTogetherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "iyu-vaultai-together-" + Guid.NewGuid().ToString("N"));
    private readonly List<WebApplication> _apps = [];

    public VaultAIRegistrationTogetherTests() => Directory.CreateDirectory(_root);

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

    private Dictionary<string, string?> Settings() => new()
    {
        ["VaultAI:Url"] = "https://vault.example.test",
        ["VaultAI:Token"] = "server-key",
        ["VaultAI:ReportPath"] = _root,
        ["VaultAI:Chatbots:Enabled"] = "true",
        ["VaultAI:Chatbots:Path"] = Path.Combine(_root, "chatbots"),
        ["VaultAI:Chatbots:ManifestPath"] = Path.Combine(_root, "manifest.json"),
        ["VaultAI:EmbedChannels:0:Id"] = "chan-a",
        ["VaultAI:EmbedChannels:1:Id"] = "chan-b",
    };

    public static TheoryData<string> Orders => new() { "reports,chatbots", "chatbots,reports", "reports,reports", "chatbots,chatbots", "reports,chatbots,reports" };

    private static void Add(IServiceCollection services, IConfiguration configuration, string order)
    {
        foreach (var step in order.Split(','))
        {
            if (step == "reports") services.AddVaultAIReports(configuration);
            else services.AddVaultAIFolderChatbots(configuration);
        }
    }

    [Theory]
    [MemberData(nameof(Orders))]
    public void Adding_both_or_one_twice_binds_the_section_once(string order)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(Settings()).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        Add(services, configuration, order);
        using var provider = services.BuildServiceProvider();

        var settings = provider.GetRequiredService<IOptions<VaultAISettings>>().Value;

        Assert.Equal(["chan-a", "chan-b"], settings.EmbedChannels.Select(c => c.Id));
    }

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

    private async Task<HttpClient> Host(string order, Upstream upstream)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(Settings());
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderClaimAuthHandler>("Test", null);
        Add(builder.Services, builder.Configuration, order);
        builder.Services.AddHttpClient(VaultAIEmbedExtensions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => upstream);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapVaultAIEmbed();   // threw "lists the channel twice" when both were added
        await app.StartAsync();
        _apps.Add(app);
        return app.GetTestServer().CreateClient();
    }

    [Theory]
    [InlineData("reports,chatbots")]
    [InlineData("chatbots,reports")]
    [InlineData("chatbots")]
    public async Task The_embed_starts_and_issues_a_listed_channels_token(string order)
    {
        var upstream = new Upstream();
        var client = await Host(order, upstream);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/vault-ai-embed/channels/chan-b/token");
        request.Headers.Add("X-Test-Perm", "anyone");
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["https://vault.example.test/api/channels/chan-b/token"], upstream.Calls);
    }
}
