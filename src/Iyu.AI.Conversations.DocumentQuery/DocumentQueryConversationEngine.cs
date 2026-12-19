using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Iyu.DocumentQuery;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Iyu.AI.Conversations.DocumentQuery;

/// <summary>How an answer from the documents went. Every one of them ends the turn as completed.</summary>
public static class DocumentAnswerOutcome
{
    /// <summary>An answer written from the passages, which cites them.</summary>
    public const string Answered = "answered";

    /// <summary>Nothing the person may read came close to the question. No model was asked.</summary>
    public const string NoPassages = "no_passages";

    /// <summary>Passages were found, and the model said they do not answer the question. They are given all the same.</summary>
    public const string NotAnswered = "not_answered";

    /// <summary>
    /// The answer was withheld: it cited no passage, cited one that was not given, or held a number that is in none of the passages it
    /// cited. The passages are given, so the person can read them.
    /// </summary>
    public const string Unverified = "unverified";
}

/// <summary>Settings of the engine that answers from the application's documents.</summary>
public sealed class DocumentQueryEngineOptions
{
    /// <summary>
    /// The scopes whose documents the person who asks may read — the same keys the documents carry (<c>SourceDocument.Scope</c>). There
    /// is no default: the host does not start without it. A person with no scope is answered that nothing was found.
    /// </summary>
    public Func<ClaimsPrincipal, IServiceProvider, CancellationToken, ValueTask<IReadOnlyCollection<string>>>? Scopes { get; set; }

    /// <summary>
    /// The <c>AddIyuAI(name, …)</c> connection that writes the answer; unset, the host's own. It is sent the question and the passages
    /// found for it: the text of documents the person may read.
    /// </summary>
    public string? Connection { get; set; }

    /// <summary>How many passages are looked for; unset, what <c>DocumentQueryOptions.Top</c> says.</summary>
    public int? Top { get; set; }

    /// <summary>
    /// How many times the model is asked to write its answer again after one that did not keep to its passages — it cited none, or held a
    /// number they do not. The new answer is checked like the first. Default 1; zero withholds at once.
    /// </summary>
    public int AnswerRewrites { get; set; } = 1;

    /// <summary>
    /// What the model is told before the passages. How to reply and how to cite are not part of it: the engine adds those itself, and
    /// withholds a reply that does not keep to them.
    /// </summary>
    public string Instructions { get; set; } =
        "Answer the question from the numbered passages below and from nothing else. Keep the person's language. Say only what the "
        + "passages say: copy numbers, dates, names and conditions exactly as they are written there. After each statement put the number "
        + "of the passage it comes from in square brackets, like [1]. If the passages do not answer the question, do not answer it.";

    /// <summary>How the model replies — the engine's own, so that instructions in other words are read the same way.</summary>
    internal const string ReplyForm =
        "Reply with JSON only: {\"answered\": true, \"answer\": \"... [1]\"} — or {\"answered\": false} when the passages do not answer the question.";

    /// <summary>
    /// The text of an answer that is not the model's own, by its outcome (<see cref="DocumentAnswerOutcome"/>). Return
    /// <see langword="null"/> to leave it to the default, a plain English sentence. An application whose people read another language
    /// says the sentences here.
    /// </summary>
    public Func<string, string?>? Reply { get; set; }

    /// <summary>
    /// Makes a follow-up question («and for part-timers?») stand on its own before the documents are searched. It is sent the
    /// conversation's questions, never an answer or a passage. Default true.
    /// </summary>
    public bool RewriteFollowUps { get; set; } = true;
}

/// <summary>Finds passages with <see cref="DocumentQueryService"/>, as the person who asked, and has a model answer from them.</summary>
internal sealed partial class DocumentQueryConversationEngine(
    DocumentQueryService documents, IChatClient client, DocumentQueryEngineOptions options, IServiceProvider services, ILogger<DocumentQueryConversationEngine> logger)
    : IConversationEngine
{
    internal const string Kind = "document-query";

    /// <summary>The purpose its calls are marked with (<see cref="IyuAI.WithPurpose"/>).</summary>
    internal const string Purpose = "conversation-documents";

    public string Name => "document-query";

    public async Task<ConversationAnswer> AnswerAsync(ConversationQuestion question, IConversationProgress progress, CancellationToken cancellationToken)
    {
        var asked = question.ReadAs ?? question.Text;
        var scopes = await options.Scopes!(question.Caller, services, cancellationToken).ConfigureAwait(false);
        progress.Stage("search");
        var found = await documents.SearchAsync(asked, scopes, options.Top, cancellationToken).ConfigureAwait(false);
        if (found.Count == 0) return Answer(DocumentAnswerOutcome.NoPassages, null, found, [], scopes, null);

        progress.Stage("answer", found.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var given = new StringBuilder("Passages:\n");
        for (var i = 0; i < found.Count; i++)
            given.Append('[').Append(i + 1).Append("] ").Append(found[i].Title).Append(found[i].Heading is { Length: > 0 } h ? " — " + h : "").Append('\n')
                .Append(found[i].Content.Trim()).Append("\n\n");
        given.Append("Question:\n").Append(asked);
        List<ChatMessage> messages = [new(ChatRole.System, options.Instructions + " " + DocumentQueryEngineOptions.ReplyForm), new(ChatRole.User, given.ToString())];
        for (var rewrites = 0; ; rewrites++)
        {
            var reply = await client.GetResponseAsync(messages, new ChatOptions().WithPurpose(Purpose), cancellationToken).ConfigureAwait(false);
            var (answered, text) = Read(reply.Text);
            if (answered is false)
            {
                progress.Stage("check");
                return Answer(DocumentAnswerOutcome.NotAnswered, null, found, [], scopes, null);
            }
            var (cited, withheld) = answered is null || text.Length == 0 ? ([], "The reply was not in the form asked for.") : Check(asked, text, found);
            if (withheld is null)
            {
                progress.Stage("check");
                return Answer(DocumentAnswerOutcome.Answered, text, found, cited, scopes, null);
            }
            if (rewrites >= options.AnswerRewrites)
            {
                progress.Stage("check");
                logger.LogInformation("An answer from the documents did not keep to them and is withheld.");
                return Answer(DocumentAnswerOutcome.Unverified, null, found, cited, scopes, withheld);
            }
            // Often the answer is right and one figure in it is the model's own — the question's «5 million» written out, a sum.
            progress.Stage("check", "rewrite");
            messages.AddRange(reply.Messages);
            messages.Add(new(ChatRole.User, "That answer cannot be used. " + withheld + " Write it again from the passages alone: numbers only as the "
                + "passages write them, nothing worked out, and after each statement the number of its passage, like [1]."
                + DocumentQueryEngineOptions.ReplyForm));
        }
    }

    /// <summary>The passages an answer cites, and why it cannot be given — <see langword="null"/> when it can.</summary>
    private static (int[] Cited, string? Withheld) Check(string asked, string text, IReadOnlyList<DocumentCitation> found)
    {
        int[] cited = [.. Marks().Matches(text).Select(m => int.Parse(m.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture)).Distinct().Order()];
        if (cited.Length == 0) return ([], "The answer cites no passage.");
        if (cited.Any(n => n < 1 || n > found.Count)) return ([], "The answer cites a passage that was not given.");
        // A number is the part of an answer a person acts on. One that is in none of the passages the answer cites — nor in the
        // question — is the model's own.
        var known = Numbers(asked + "\n" + string.Join('\n', cited.Select(n => found[n - 1].Title + "\n" + found[n - 1].Heading + "\n" + found[n - 1].Content)));
        string[] unknown = [.. Numbers(WithoutListNumbers(Marks().Replace(text, " "))).Where(n => !known.Contains(n)).Order(StringComparer.Ordinal)];
        return (cited, unknown.Length == 0 ? null : $"It holds numbers that the cited passages do not: {string.Join(", ", unknown)}.");
    }

    private ConversationAnswer Answer(
        string outcome, string? text, IReadOnlyList<DocumentCitation> found, int[] cited, IReadOnlyCollection<string> scopes, string? withheld) =>
        new(text ?? options.Reply?.Invoke(outcome) ?? Said(outcome))
        {
            Kind = Kind,
            Outcome = outcome,
            // What the person who asked is given, member by member: the passages are of documents they may read. No scope key, no score.
            Data = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["outcome"] = outcome,
                ["citations"] = found.Select((c, i) => new Dictionary<string, object?>
                {
                    ["n"] = i + 1, ["documentId"] = c.DocumentId, ["title"] = c.Title, ["heading"] = c.Heading, ["content"] = c.Content,
                }).ToList(),
                ["cited"] = cited,
            }, Wire),
            Diagnostics = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["outcome"] = outcome,
                ["scopes"] = scopes.Order(StringComparer.Ordinal).ToList(),
                ["passages"] = found.Select((c, i) => new Dictionary<string, object?>
                {
                    ["n"] = i + 1, ["documentId"] = c.DocumentId, ["scope"] = c.Scope, ["seq"] = c.Seq, ["score"] = c.Score,
                }).ToList(),
                ["withheld"] = withheld,
            }, Wire),
        };

    // Its own, so that a host's JSON settings do not rename what a page reads.
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    private static string Said(string outcome) => outcome switch
    {
        DocumentAnswerOutcome.NoPassages => "Nothing in the documents you may read is close to this question.",
        DocumentAnswerOutcome.NotAnswered => "The documents found do not answer this question. The closest passages are shown.",
        _ => "The answer could not be checked against the documents. The passages found are shown.",
    };

    /// <summary>Whether the reply says it answered, and the answer; no verdict when the reply is not in the form: a model that explains
    /// itself instead is not guessed at.</summary>
    private static (bool? Answered, string Text) Read(string reply)
    {
        var (from, to) = (reply.IndexOf('{', StringComparison.Ordinal), reply.LastIndexOf('}'));
        if (from < 0 || to < from) return (null, "");
        try
        {
            using var json = JsonDocument.Parse(reply[from..(to + 1)]);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("answered", out var answered)) return (null, "");
            if (answered.ValueKind == JsonValueKind.False) return (false, "");
            if (answered.ValueKind != JsonValueKind.True) return (null, "");
            return (true, root.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString()!.Trim() : "");
        }
        catch (JsonException)
        {
            return (null, "");
        }
    }

    /// <summary>The numbers of a text, as their digits: «10,000» and «10000» are one number.</summary>
    private static HashSet<string> Numbers(string text) =>
        [.. Digits().Matches(text).Select(m => m.Value.Replace(",", "", StringComparison.Ordinal).TrimEnd('.'))];

    /// <summary>
    /// The text without the numbers that only count its own list («1. … 2. … 3. …»): they say nothing about the documents. A number is
    /// one of them when it stands before a full stop or a bracket, and they count up from one, two of them at least.
    /// </summary>
    private static string WithoutListNumbers(string text)
    {
        List<Group> counted = [];
        foreach (Match m in ListNumbers().Matches(text))
            if (int.Parse(m.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture) == counted.Count + 1) counted.Add(m.Groups[1]);
        if (counted.Count < 2) return text;
        var without = new StringBuilder(text);
        for (var i = counted.Count - 1; i >= 0; i--) without.Remove(counted[i].Index, counted[i].Length);
        return without.ToString();
    }

    [GeneratedRegex(@"(?<=^|\s)(\d{1,2})[.)](?=\s)", RegexOptions.Multiline)]
    private static partial Regex ListNumbers();

    [GeneratedRegex(@"\[(\d{1,3})\]")]
    private static partial Regex Marks();

    [GeneratedRegex(@"\d[\d,]*(?:\.\d+)?")]
    private static partial Regex Digits();
}
