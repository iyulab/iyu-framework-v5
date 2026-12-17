using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Iyu.AI;

/// <summary>
/// The policy every call through the host's model connection runs under. A caller that sets a value on its own
/// <see cref="ChatOptions"/> keeps it; what it leaves unset comes from here.
/// </summary>
public sealed class IyuAIOptions
{
    /// <summary>The most a reply may take, in tokens, when the call does not say. At least 1.</summary>
    public int MaxOutputTokens { get; set; } = 4096;

    /// <summary>
    /// How much the model thinks before it answers, when the call does not say. <see cref="ReasoningEffort.None"/> by default: a
    /// model that thinks first spends the reply's tokens on it and can end with nothing said. <see langword="null"/> leaves it to
    /// the model service.
    /// </summary>
    public ReasoningEffort? ReasoningEffort { get; set; } = Microsoft.Extensions.AI.ReasoningEffort.None;

    /// <summary>The longest one call may take, a streamed one included, before it is given up as <see cref="AIAnswerException.TimedOut"/>.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);

    // Set by IyuAIBuilder.UseClient: the provider that reaches the model service. Unset, the host does not start.
    internal Func<IServiceProvider, IChatClient>? Client { get; set; }

    internal string? ClientName { get; set; }

    // Set by IyuAIBuilder.Wrap: what stands in front of the provider, the first nearest to it.
    internal List<(string Name, Func<IServiceProvider, IChatClient, IChatClient> Wrap)> Wraps { get; } = [];
}

internal sealed class IyuAIOptionsValidator : IValidateOptions<IyuAIOptions>
{
    public ValidateOptionsResult Validate(string? name, IyuAIOptions options)
    {
        var missing = new List<string>();
        if (options.Client is null)
            missing.Add("a model provider (UseIronHive, UseScripted, or UseClient from a provider package)");
        if (options.MaxOutputTokens < 1)
            missing.Add(nameof(IyuAIOptions.MaxOutputTokens) + " (at least 1)");
        if (options.Timeout <= TimeSpan.Zero)
            missing.Add(nameof(IyuAIOptions.Timeout) + " (longer than zero)");

        // Names what is missing, never a value.
        return missing.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail((string.IsNullOrEmpty(name) ? "AddIyuAI" : $"AddIyuAI(\"{name}\")") + " needs " + string.Join(", ", missing));
    }
}
