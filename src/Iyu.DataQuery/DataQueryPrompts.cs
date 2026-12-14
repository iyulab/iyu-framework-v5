using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Iyu.DataQuery;

/// <summary>What the prompts of one question are built from.</summary>
/// <param name="Question">The question as asked.</param>
/// <param name="Views">The views this caller may query.</param>
/// <param name="Today">The date the question is asked on, in the host's time zone.</param>
public sealed record DataQueryContext(string Question, IReadOnlyList<DataView> Views, DateOnly Today);

/// <summary>
/// The words the flow says to the model. The defaults are plain English and name no domain; an application overrides what it needs — its
/// language, its vocabulary, how periods are read — by deriving from this class and registering the derived one.
/// </summary>
public class DataQueryPrompts
{
    /// <summary>What the model answers instead of SQL when the views cannot answer the question.</summary>
    public virtual string CannotAnswerMark => "CANNOT_ANSWER";

    /// <summary>The system prompt for writing SQL: the dialect, the rules, the views and their columns, today's date.</summary>
    public virtual string SqlInstructions(DataQueryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sb = new StringBuilder();
        sb.AppendLine("Write one PostgreSQL SELECT statement that answers the user's question, using only the views below.");
        sb.AppendLine("Rules: one statement; SELECT or WITH only; only the views listed; aggregate functions, rounding, dates and text functions only; no schema names.");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Today is {context.Today:yyyy-MM-dd}. Write coded columns with their codes, not their labels.");
        sb.AppendLine(CultureInfo.InvariantCulture, $"If the views cannot answer the question, reply exactly {CannotAnswerMark}. Reply with the SQL in a ```sql block and nothing else.");
        sb.AppendLine();
        sb.AppendLine("Views:");
        foreach (var v in context.Views) sb.AppendLine(Describe(v));
        return sb.ToString();
    }

    /// <summary>The follow-up that asks for the statement again after the guard refused it or the database rejected it.</summary>
    /// <param name="code">The guard's code or the executor's.</param>
    /// <param name="message">What was wrong, in words.</param>
    public virtual string Rewrite(string code, string message) =>
        $"That statement cannot run ({code}): {message} Write it again following the rules, in a ```sql block.";

    /// <summary>The system prompt for writing the answer from the result.</summary>
    public virtual string AnswerInstructions(DataQueryContext context) =>
        "Answer the user's question from the query result below, in a few sentences. State only numbers, dates and codes that appear in the "
        + "result or the totals given; do not compute new ones. Use the labels of coded values. If the result was cut off, say the answer covers "
        + "the rows shown and state no total or count of the whole.";

    /// <summary>Whether the model's reply to the SQL prompt says the views cannot answer: <see cref="CannotAnswerMark"/> as the first word of
    /// a line, whatever comes before or after it — a model often explains first and gives the mark last.</summary>
    public virtual bool SaysCannotAnswer(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        foreach (var line in reply.Split('\n'))
        {
            var text = line.TrimStart();
            if (text.StartsWith(CannotAnswerMark, StringComparison.Ordinal)
                && (text.Length == CannotAnswerMark.Length || !(char.IsLetterOrDigit(text[CannotAnswerMark.Length]) || text[CannotAnswerMark.Length] == '_')))
                return true;
        }
        return false;
    }

    /// <summary>The user prompt carrying the question, the result (at most <paramref name="rowsShown"/> rows) and the totals of columns that add up.</summary>
    public virtual string AnswerPrompt(DataQueryContext context, DataQueryResult result, int rowsShown, IReadOnlyDictionary<string, decimal> totals)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(totals);
        var shown = result.Rows.Take(rowsShown).ToList();
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Question: {context.Question}");
        sb.AppendLine(result.Truncated
            ? string.Create(CultureInfo.InvariantCulture, $"Rows: the first {result.Rows.Count} only — the result has more (cut off)")
            : string.Create(CultureInfo.InvariantCulture, $"Rows: {result.Rows.Count}{(shown.Count < result.Rows.Count ? $", the first {shown.Count} shown (cut off)" : "")}"));
        sb.AppendLine("Result (JSON):");
        sb.AppendLine(JsonSerializer.Serialize(shown));
        if (totals.Count > 0) sb.AppendLine(CultureInfo.InvariantCulture, $"Totals: {JsonSerializer.Serialize(totals)}");
        return sb.ToString();
    }

    /// <summary>The answer when the statement found no rows — said without the model.</summary>
    public virtual string EmptyAnswer(DataQueryContext context) => "No data matches the question.";

    /// <summary>One view as the model reads it.</summary>
    protected static string Describe(DataView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"- {view.Name} ({view.Label}): {view.Description}");
        foreach (var c in view.Columns)
        {
            sb.Append(CultureInfo.InvariantCulture, $"\n    {c.Name} {c.Type} — {c.Description}");
            if (c.Codes is { Count: > 0 } codes) sb.Append(" [").Append(string.Join(", ", codes.Select(kv => $"{kv.Key}={kv.Value}"))).Append(']');
            if (!c.Additive) sb.Append(" (do not add up)");
        }
        return sb.ToString();
    }
}
