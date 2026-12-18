using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.AI.Conversations;

/// <summary>Settings of the selector that asks a model which engine answers (<see cref="IyuAIConversationsBuilder.SelectEngineByModel"/>).</summary>
public sealed class ModelEngineSelectorOptions
{
    /// <summary>
    /// The <c>AddIyuAI(name, …)</c> connection that is asked; unset, the host's own. It is sent the question and what is said of the
    /// engines here, and nothing else — no earlier question, no answer, and so no value an answer holds.
    /// </summary>
    public string? Connection { get; set; }

    /// <summary>What each engine answers, by its name, in words a model can tell questions apart by. Every engine of the host is in it.</summary>
    public IDictionary<string, string> Engines { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Says what the engine named <paramref name="name"/> answers.</summary>
    public ModelEngineSelectorOptions Engine(string name, string answers)
    {
        Engines[name] = answers;
        return this;
    }

    /// <summary>
    /// The engine that answers when the model could not be asked, took too long, or named none of the engines. Name the one whose wrong
    /// answer costs least: an engine that checks what it says against the application's data, or that declines what it cannot answer,
    /// rather than one that only talks.
    /// </summary>
    public string Otherwise { get; set; } = "";

    /// <summary>
    /// What the model is told before the engines are listed. How to reply is not part of it: the selector adds that itself, and a reply
    /// that is not in that form goes to <see cref="Otherwise"/>.
    /// </summary>
    public string Instructions { get; set; } =
        "A person asked a question, and one of the engines below is to answer it. Choose the engine whose description fits what the "
        + "question asks for. When the question asks for a fact, a figure or a record that one of the engines can look up, choose that "
        + "engine, also when you are not sure it will find it — never one that can only talk. Do not answer the question.";

    /// <summary>How the model replies — the selector's own, so that instructions in other words are read the same way.</summary>
    internal const string ReplyForm = "Reply with JSON only: {\"engine\": \"<one of the names above>\"}";

    /// <summary>The longest the choice may take; after it <see cref="Otherwise"/> answers. Default 10 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Asks a model which engine answers a question, from what the application says each engine answers. A reply that names none of them,
/// or none at all, goes to the engine the application named for that.
/// </summary>
internal sealed class ModelEngineSelector(
    IServiceProvider services, IOptions<ModelEngineSelectorOptions> options, TimeProvider time, ILogger<ModelEngineSelector> logger) : IConversationEngineSelector
{
    /// <summary>The purpose its calls are marked with (<see cref="IyuAI.WithPurpose"/>).</summary>
    internal const string Purpose = "conversation-engine";

    public async ValueTask<string> SelectAsync(ConversationQuestion question, IReadOnlyList<string> engines, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var told = new StringBuilder(settings.Instructions).Append("\n\nEngines:\n");
        foreach (var name in engines) told.Append("- ").Append(name).Append(": ").Append(settings.Engines[name].ReplaceLineEndings(" ")).Append('\n');
        told.Append('\n').Append(ModelEngineSelectorOptions.ReplyForm);

        using var limit = new CancellationTokenSource(settings.Timeout, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        try
        {
            var client = services.GetRequiredKeyedService<IChatClient>(IyuAI.KeyFor(settings.Connection));
            // The question as it was read where it was rewritten: that one stands on its own. Nothing of the turns before goes along.
            List<ChatMessage> messages = [new(ChatRole.System, told.ToString()), new(ChatRole.User, question.ReadAs ?? question.Text)];
            var reply = await client.GetResponseAsync(messages, new ChatOptions().WithPurpose(Purpose), either.Token).WaitAsync(either.Token);
            var named = Named(reply.Text);
            if (engines.Contains(named)) return named;
            logger.LogInformation("The model named no engine of the host for a question; \"{Otherwise}\" answers it.", settings.Otherwise);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "The model could not be asked which engine answers a question; \"{Otherwise}\" answers it.", settings.Otherwise);
        }
        return settings.Otherwise;
    }

    /// <summary>The name in the reply, or nothing: a model that explains itself instead of answering in the form is not guessed at.</summary>
    private static string Named(string reply)
    {
        var (from, to) = (reply.IndexOf('{', StringComparison.Ordinal), reply.LastIndexOf('}'));
        if (from < 0 || to < from) return "";
        try
        {
            using var json = JsonDocument.Parse(reply[from..(to + 1)]);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("engine", out var e) && e.ValueKind == JsonValueKind.String
                ? e.GetString()!.Trim()
                : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }
}

/// <summary>What a selector needs of the host's engines, looked at once they can be named: when the host starts.</summary>
internal interface IEngineNamesCheck
{
    /// <summary>What is wrong with <paramref name="engines"/> for this selector, or <see langword="null"/>.</summary>
    string? Check(IReadOnlyList<string> engines);
}

internal sealed class ModelEngineSelectorCheck(IServiceProviderIsService registered) : IValidateOptions<ModelEngineSelectorOptions>
{
    public ValidateOptionsResult Validate(string? name, ModelEngineSelectorOptions options)
    {
        var missing = new List<string>();
        if (registered is not IServiceProviderIsKeyedService keyed || !keyed.IsKeyedService(typeof(IChatClient), IyuAI.KeyFor(options.Connection)))
            missing.Add(string.IsNullOrEmpty(options.Connection)
                ? "a model connection (AddIyuAI(...) with a provider)"
                : $"the model connection \"{options.Connection}\" it names (AddIyuAI(\"{options.Connection}\", ...) with a provider)");
        if (string.IsNullOrWhiteSpace(options.Instructions)) missing.Add("Instructions");
        if (string.IsNullOrWhiteSpace(options.Otherwise)) missing.Add("Otherwise, the engine that answers when the model names none");
        if (options.Engines.Any(e => string.IsNullOrWhiteSpace(e.Value))) missing.Add("what each engine in Engines answers");
        if (options.Timeout <= TimeSpan.Zero) missing.Add("a Timeout longer than zero");
        return missing.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("SelectEngineByModel needs " + string.Join(", ", missing) + ".");
    }
}

internal sealed class ModelEngineSelectorNames(IOptions<ModelEngineSelectorOptions> options) : IEngineNamesCheck
{
    public string? Check(IReadOnlyList<string> engines)
    {
        var settings = options.Value;
        var wrong = new List<string>();
        string[] unsaid = [.. engines.Where(e => !settings.Engines.ContainsKey(e))];
        string[] unknown = [.. settings.Engines.Keys.Where(e => !engines.Contains(e))];
        if (unsaid.Length > 0) wrong.Add("what " + Quoted(unsaid) + " answers (Engine(name, answers))");
        if (unknown.Length > 0) wrong.Add("an engine of the host for " + Quoted(unknown) + ", which it describes");
        if (!engines.Contains(settings.Otherwise)) wrong.Add($"an engine of the host as Otherwise, not \"{settings.Otherwise}\"");
        return wrong.Count == 0 ? null : $"SelectEngineByModel needs {string.Join(", ", wrong)}. The host's engines: {Quoted(engines)}.";
    }

    private static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"\"{n}\""));
}
