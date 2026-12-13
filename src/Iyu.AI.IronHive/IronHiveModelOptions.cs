using System.Net;
using Microsoft.Extensions.Options;

namespace Iyu.AI.IronHive;

/// <summary>
/// The model service the host's connection reaches. The package reads nothing from the environment or configuration on its own:
/// what the host wants taken from there, it reads and sets here. A request from a page can name or change none of it.
/// </summary>
public sealed class IronHiveModelOptions
{
    /// <summary>The service's address: any OpenAI-compatible service (a gateway in front of a hosted model, vLLM, Ollama, LM Studio). Required; https, or http on this machine only.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>The key the service wants, if it wants one.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The model to ask for. Required.</summary>
    public string? Model { get; set; }

    /// <summary>The <c>User-Agent</c> sent to the service, which may refuse a client that names none.</summary>
    public string UserAgent { get; set; } = "Iyu.AI.IronHive";

    /// <summary>Further headers sent to the service with every request.</summary>
    public IDictionary<string, string> Headers { get; } = new Dictionary<string, string>();
}

internal sealed class IronHiveModelOptionsValidator : IValidateOptions<IronHiveModelOptions>
{
    public ValidateOptionsResult Validate(string? name, IronHiveModelOptions options)
    {
        var missing = new List<string>();
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var url) || !(url.Scheme == "https" || url.Scheme == "http" && IsLoopback(url)))
            missing.Add(nameof(IronHiveModelOptions.BaseUrl) + " (an https address, or http on this machine)");
        if (string.IsNullOrWhiteSpace(options.Model))
            missing.Add(nameof(IronHiveModelOptions.Model));

        // Names what is missing, never a value: the key and the address are the host's to keep out of its logs.
        return missing.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail("UseIronHive needs " + string.Join(", ", missing));
    }

    // A key sent in clear text across a network is a key given away; on this machine there is no network to cross.
    private static bool IsLoopback(Uri url) =>
        url.IsLoopback || IPAddress.TryParse(url.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);
}
