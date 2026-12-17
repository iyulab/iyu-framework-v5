using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Iyu.DataQuery;

namespace Iyu.AI.Conversations.DataQuery;

/// <summary>Settings of the engine that answers from the application's data.</summary>
public sealed class DataQueryEngineOptions
{
    /// <summary>
    /// The text of an answer, for a page that shows text only and above the rows of one that shows more. Return <see langword="null"/>
    /// to leave it to the default: the answer's own text where it has one, otherwise a plain English sentence. An application whose people read another language says the
    /// sentences here, by <see cref="DataQueryAnswer.Outcome"/>.
    /// </summary>
    public Func<DataQueryAnswer, string?>? Reply { get; set; }

    /// <summary>
    /// Makes a follow-up question («and last month?») stand on its own before it is asked. It is sent the conversation's questions, never an
    /// answer, over <see cref="DataQueryOptions.StatementConnection"/> unless <see cref="FollowUpOptions.Connection"/> names another. Default true.
    /// </summary>
    public bool RewriteFollowUps { get; set; } = true;
}

/// <summary>Answers a question with <see cref="DataQueryService"/>, as the person who asked.</summary>
internal sealed class DataQueryConversationEngine(DataQueryService queries, DataQueryEngineOptions options) : IConversationEngine
{
    internal const string Kind = "data-query";

    public string Name => "data-query";

    public async Task<ConversationAnswer> AnswerAsync(ConversationQuestion question, IConversationProgress progress, CancellationToken cancellationToken)
    {
        var answer = await queries.AskAsync(question.ReadAs ?? question.Text, question.Caller, new Steps(progress), cancellationToken).ConfigureAwait(false);
        return new ConversationAnswer(options.Reply?.Invoke(answer) ?? Said(answer))
        {
            Kind = Kind,
            Outcome = Code(answer.Outcome),
            Data = JsonSerializer.SerializeToElement(Shown(answer), Wire),
            Diagnostics = JsonSerializer.SerializeToElement(Kept(answer), Wire),
        };
    }

    // Its own, so that a host's JSON settings do not rename what a page reads.
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    /// <summary>What the person who asked is given, member by member: a member added to the answer reaches nobody until it is put here.
    /// No statement, no view's name, no reason a statement was refused.</summary>
    private static Dictionary<string, object?> Shown(DataQueryAnswer answer)
    {
        var shown = new Dictionary<string, object?>
        {
            ["outcome"] = Code(answer.Outcome),
            ["columns"] = answer.Result?.Columns ?? [],
            ["rows"] = answer.Result?.Rows ?? [],
            ["truncated"] = answer.Result?.Truncated ?? false,
            ["period"] = answer.Period is { } p ? new { from = Iso(p.From), to = Iso(p.To) } : null,
            ["periodIsNow"] = answer.PeriodIsNow,
            ["periodIgnored"] = answer.PeriodIgnored,
            ["followUps"] = answer.FollowUps,
        };
        if (answer.Question is { } part)
        {
            shown["question"] = part;
            shown["text"] = answer.Text;
        }
        else
        {
            shown["parts"] = answer.Parts.Select(Shown).ToList();
        }
        return shown;
    }

    /// <summary>What an operator needs to see why the answer is what it is.</summary>
    private static Dictionary<string, object?> Kept(DataQueryAnswer answer)
    {
        var kept = new Dictionary<string, object?>
        {
            ["outcome"] = Code(answer.Outcome),
            ["statement"] = answer.Sql,
            ["views"] = answer.Views,
            ["code"] = answer.Code,
            ["unknown"] = answer.Unknown,
            ["shortcut"] = answer.Shortcut?.Name,
        };
        if (answer.Question is { } part) kept["question"] = part;
        else kept["parts"] = answer.Parts.Select(Kept).ToList();
        return kept;
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static string Code(DataQueryOutcome outcome) => JsonNamingPolicy.SnakeCaseLower.ConvertName(outcome.ToString());

    private static string Said(DataQueryAnswer answer) => answer.Text ?? answer.Outcome switch
    {
        DataQueryOutcome.Unverified => "The answer could not be checked against the result. The result itself is shown.",
        DataQueryOutcome.CannotAnswer => "The data available to you cannot answer this question.",
        DataQueryOutcome.NoViews => "There is no data you may ask about.",
        DataQueryOutcome.AskSeparately => "This asks several things at once. Ask them one at a time.",
        _ => "The question could not be answered. Try asking it another way.",
    };

    /// <summary>Hands the steps on as they happen — <see cref="Progress{T}"/> would post them, out of order with the answer. What a step
    /// produced is told only where it is the person's to see: the statement and the guard's reasons are not.</summary>
    private sealed class Steps(IConversationProgress progress) : IProgress<DataQueryStage>
    {
        public void Report(DataQueryStage value) =>
            progress.Stage(value.Name, value.Name is "split" or "branch" or "run" ? value.Detail : null);
    }
}
