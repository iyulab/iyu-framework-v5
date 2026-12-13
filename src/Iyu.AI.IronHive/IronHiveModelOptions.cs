using System.Net;
using FluxGuard;
using IronProw.Core;
using IronProw.FluxGuard;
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

    /// <summary>The guard the gateway runs on every request and answer; <see langword="null"/> (the default) runs none. Set it with <see cref="UseGuard"/>.</summary>
    public IronHiveGuardOptions? Guard { get; private set; }

    /// <summary>
    /// Runs FluxGuard on every request before it leaves and on every answer before it returns — the Standard preset (in-process
    /// pattern rules, no network), adjusted by <paramref name="configure"/>. A refusal is <c>AIAnswerException</c> <c>blocked</c>.
    /// </summary>
    public IronHiveModelOptions UseGuard(Action<IronHiveGuardOptions>? configure = null)
    {
        Guard ??= new IronHiveGuardOptions();
        configure?.Invoke(Guard);
        return this;
    }
}

/// <summary>How the gateway's guard judges. The defaults are FluxGuard's own.</summary>
public sealed class IronHiveGuardOptions
{
    /// <summary>
    /// Which request messages are judged. <see cref="FluxGuardInputScope.ExceptSystemMessages"/> suits an application whose system
    /// prompt it writes alone and that holds a schema or examples the input rules can mistake for a payload; text that arrives from
    /// outside must then never be put in a system message.
    /// </summary>
    public FluxGuardInputScope InputScope { get; set; } = FluxGuardInputScope.AllMessages;

    /// <summary>What an uncertain verdict does: <see cref="FluxGuardFailMode.Closed"/> (blocks) by default.</summary>
    public FluxGuardFailMode FailMode { get; set; } = FluxGuardFailMode.Closed;

    /// <summary>What a match FluxGuard flagged but passed does: <see cref="FluxGuardFlaggedAction.Allow"/> by default.</summary>
    public FluxGuardFlaggedAction FlaggedAction { get; set; } = FluxGuardFlaggedAction.Allow;

    /// <summary>
    /// When a streamed answer reaches the caller relative to the output verdict. <see cref="GuardedStreamingOutput.HoldUntilJudged"/>
    /// by default: nothing is delivered until the whole answer has been judged, so a refused answer is never shown. Choose
    /// <see cref="GuardedStreamingOutput.AfterDelivery"/> to stream as it arrives — then a refusal comes after the text it refused, and
    /// the caller must take back what it showed.
    /// </summary>
    public GuardedStreamingOutput StreamingOutput { get; set; } = GuardedStreamingOutput.HoldUntilJudged;

    /// <summary>Adds or overrides FluxGuard settings after the Standard preset: thresholds, guards of the host's own.</summary>
    public Action<FluxGuardBuilder>? Configure { get; set; }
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
