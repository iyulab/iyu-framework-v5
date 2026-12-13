using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Iyu.VaultAI;

/// <summary>
/// What the report module, the folder chatbot engine and the embedded widget share, registered once however many of them a host adds. Binding the
/// <c>VaultAI</c> section twice would not be harmless: the configuration binder appends to a list, so every entry of a list in it (the
/// embed's allow list) would be there twice.
/// </summary>
internal static class VaultAIRegistration
{
    private sealed class SettingsBound;

    private sealed class ConnectionAdded;

    /// <summary>Binds <see cref="VaultAISettings"/> to the <c>VaultAI</c> section - the first call does, later ones do nothing.</summary>
    public static void AddSettings(IServiceCollection services, IConfigurationSection vaultAI)
    {
        if (!Once<SettingsBound>(services)) return;
        services.Configure<VaultAISettings>(vaultAI);
    }

    /// <summary>
    /// What talking to vault-ai needs on a host where it is configured: the authorization services the module's routes are held to (the
    /// policy services have to be there even when the host registers none of its own), and the embed's token client - same certificate rule
    /// as the report client, no state of its own. The deadline is the module's own (<c>VaultAI:EmbedTokenTimeout</c>); the client's default
    /// hundred seconds would otherwise cut in first whenever a longer one is configured.
    /// </summary>
    public static void AddConnection(IServiceCollection services)
    {
        if (!Once<ConnectionAdded>(services)) return;

        services.AddAuthorization();

        // A limit that is not greater than zero would fail every call; say so at start, naming the key, not the value.
        services.AddOptions<VaultAISettings>()
            .Validate(s => s.RequestTimeout > TimeSpan.Zero, "VaultAI:RequestTimeout has to be greater than zero.")
            .ValidateOnStart();

        services.AddHttpClient(VaultAIEmbedExtensions.HttpClientName)
            .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(provider =>
                VaultAIClient.CreateHandler(provider.GetRequiredService<IOptions<VaultAISettings>>().Value));
    }

    /// <summary>Whether a host registered the settings — through any of the module's <c>Add…</c> calls.</summary>
    public static bool SettingsRegistered(IServiceProvider provider)
        => provider.GetService<IServiceProviderIsService>()?.IsService(typeof(SettingsBound)) == true;

    private static bool Once<TMarker>(IServiceCollection services) where TMarker : class
    {
        if (services.Any(d => d.ServiceType == typeof(TMarker))) return false;
        services.AddSingleton<TMarker>(_ => throw new InvalidOperationException("A registration marker is not a service."));
        return true;
    }
}
