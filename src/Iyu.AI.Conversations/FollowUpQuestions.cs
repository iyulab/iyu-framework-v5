using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.AI.Conversations;

/// <summary>Settings of the step that makes a follow-up question stand on its own (<see cref="IyuAIConversationsBuilder.RewriteFollowUps"/>).</summary>
public sealed class FollowUpOptions
{
    /// <summary>
    /// The <c>AddIyuAI(name, …)</c> connection that rewrites; unset, the host's own. It is sent the conversation's questions and nothing
    /// else — no answer, and so no value an answer holds.
    /// </summary>
    public string? Connection { get; set; }

    /// <summary>
    /// What the model is told. An application says it in its users' language when that reads better to its model. How to reply is not
    /// part of it: the reader adds that itself, and drops a reply that is not in that form, that repeats an earlier question, or that
    /// holds a number nobody wrote.
    /// </summary>
    public string Instructions { get; set; } =
        "A person asks questions one after another, and the last one may lean on the one just before it. Write the last question so that it "
        + "can be understood alone. Start from the question just before it: carry over its subject, its period and its other conditions, and "
        + "change only what the last question changes. What the last question names takes the place of the matching part of the one before — "
        + "another period, place or item replaces the old one; never keep both. «Of those», «only», «by group» and the like keep all the "
        + "conditions of the question just before. A question further back counts only when the last one points to it. If the last question "
        + "changes the subject altogether, or already says everything itself, give the last question exactly as it is — never a question "
        + "from before. Keep the person's language. Keep words such as \"last month\" as they are; write no date, number or name that is not "
        + "in the questions. Do not answer it.";

    /// <summary>How the model replies — the reader's own, so that instructions in other words are read the same way.</summary>
    internal const string ReplyForm = " Reply with JSON only: {\"question\": \"...\"}";

    /// <summary>The longest the rewriting may take; after it the question is asked as it was written. Default 20 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);
}

/// <summary>
/// Makes a question that leans on the ones before it («and last month?») stand on its own, for an engine that answers one question at a
/// time. A rewriting that fails, or that brings in a number nobody wrote, is dropped: the question is then asked as it was written.
/// </summary>
internal sealed partial class FollowUpReader(
    IServiceProvider services, IOptions<FollowUpOptions> options, IOptions<ConversationsOptions> conversations, TimeProvider time, ILogger<FollowUpReader> logger)
{
    /// <summary>The purpose its calls are marked with (<see cref="IyuAI.WithPurpose"/>).</summary>
    internal const string Purpose = "conversation-follow-up";

    /// <summary>The question as it stands on its own, or <see langword="null"/> when it is to be asked as it was written.</summary>
    internal async Task<string?> ReadAsync(string question, IReadOnlyList<ConversationTurn> earlier, CancellationToken cancellationToken)
    {
        if (earlier.Count == 0) return null;
        string[] before = [.. earlier.Select(t => t.ReadAs ?? t.Question)];
        // The question just before is set apart: in one list with the others, a model mixes their conditions («this month» into a follow-up
        // to a question about last month).
        var asked = new StringBuilder();
        if (before.Length > 1) asked.Append("Questions before, the oldest first:\n");
        foreach (var one in before[..^1]) asked.Append("- ").Append(one.ReplaceLineEndings(" ")).Append('\n');
        if (before.Length > 1) asked.Append('\n');
        asked.Append("The question just before:\n").Append(before[^1].ReplaceLineEndings(" ")).Append("\n\nLast question:\n").Append(question);

        using var limit = new CancellationTokenSource(options.Value.Timeout, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        string read;
        try
        {
            var client = services.GetRequiredKeyedService<IChatClient>(IyuAI.KeyFor(options.Value.Connection));
            List<ChatMessage> messages = [new(ChatRole.System, options.Value.Instructions + FollowUpOptions.ReplyForm), new(ChatRole.User, asked.ToString())];
            var reply = await client.GetResponseAsync(messages, new ChatOptions().WithPurpose(Purpose), either.Token).WaitAsync(either.Token);
            read = Question(reply.Text);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "A follow-up question could not be rewritten; it is asked as it was written.");
            return null;
        }
        if (read.Length == 0 || read.Length > conversations.Value.MaxQuestionLength || string.Equals(read, question.Trim(), StringComparison.Ordinal)) return null;
        // A model told to repeat a question that needs no rewriting sometimes repeats an earlier one: that would answer the wrong question.
        if (before.Any(b => string.Equals(b.Trim(), read, StringComparison.Ordinal)))
        {
            logger.LogInformation("A rewritten follow-up question was an earlier question again; the question is asked as it was written.");
            return null;
        }

        // An engine may take a question's numbers as given. One the model made up would pass for the person's.
        var known = Numbers().Matches(string.Join('\n', before.Append(question))).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        if (Numbers().Matches(read).Any(m => !known.Contains(m.Value)))
        {
            logger.LogInformation("A rewritten follow-up question held a number nobody wrote; the question is asked as it was written.");
            return null;
        }
        return read;
    }

    /// <summary>The question in the reply, or nothing: a model that explains itself instead of answering in the form is not guessed at.</summary>
    private static string Question(string reply)
    {
        var (from, to) = (reply.IndexOf('{', StringComparison.Ordinal), reply.LastIndexOf('}'));
        if (from < 0 || to < from) return "";
        try
        {
            using var json = JsonDocument.Parse(reply[from..(to + 1)]);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("question", out var q) && q.ValueKind == JsonValueKind.String
                ? q.GetString()!.ReplaceLineEndings(" ").Trim()
                : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Numbers();
}

internal sealed class FollowUpCheck(IServiceProviderIsService registered) : IValidateOptions<FollowUpOptions>
{
    public ValidateOptionsResult Validate(string? name, FollowUpOptions options)
    {
        var missing = new List<string>();
        if (registered is not IServiceProviderIsKeyedService keyed || !keyed.IsKeyedService(typeof(IChatClient), IyuAI.KeyFor(options.Connection)))
            missing.Add(string.IsNullOrEmpty(options.Connection)
                ? "a model connection (AddIyuAI(...) with a provider)"
                : $"the model connection \"{options.Connection}\" it names (AddIyuAI(\"{options.Connection}\", ...) with a provider)");
        if (string.IsNullOrWhiteSpace(options.Instructions)) missing.Add("Instructions");
        if (options.Timeout <= TimeSpan.Zero) missing.Add("a Timeout longer than zero");
        return missing.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("Rewriting follow-up questions needs " + string.Join(", ", missing) + ".");
    }
}
