using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Iyu.DataQuery;

/// <summary>What the prompts of one question are built from.</summary>
/// <param name="Question">The question as asked.</param>
/// <param name="Views">The views this caller may query.</param>
/// <param name="Today">The date the question is asked on, in the host's time zone.</param>
/// <param name="Period">The period the question names, as the application's <see cref="IDataQueryPeriodReader"/> read it; <c>null</c> when none.</param>
/// <param name="Dialect">The SQL to write, from the guard that will read it (<see cref="ISqlGuard.Dialect"/>).</param>
/// <param name="DialectNotes">What to know about that SQL (<see cref="ISqlGuard.DialectNotes"/>); <c>null</c> when nothing.</param>
public sealed record DataQueryContext(string Question, IReadOnlyList<DataView> Views, DateOnly Today, DataQueryPeriod? Period = null, string Dialect = "SQL",
    string? DialectNotes = null);

/// <summary>
/// The words the flow says to the model. The defaults are plain English and name no domain; an application overrides what it needs — its
/// language, its vocabulary, how periods are read — by deriving from this class and registering the derived one.
/// </summary>
public class DataQueryPrompts
{
    // The default encoder writes every letter outside ASCII as a \uXXXX escape, and a model asked to repeat a name written so decodes it
    // into another word now and then. The text goes into a prompt, not into a page.
    private static readonly JsonSerializerOptions AsWritten = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What the model answers instead of SQL when the views cannot answer the question.</summary>
    public virtual string CannotAnswerMark => "CANNOT_ANSWER";

    /// <summary>The system prompt for writing SQL: the dialect, the rules, the views and their columns, today's date.</summary>
    public virtual string SqlInstructions(DataQueryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Write one {context.Dialect} SELECT statement that answers the user's question, using only the views below.");
        sb.AppendLine("Rules: one statement; SELECT or WITH only; only the views listed; aggregate functions, rounding, dates and text functions only; no schema names.");
        if (context.DialectNotes is { } notes) sb.AppendLine(notes);
        sb.AppendLine(CultureInfo.InvariantCulture, $"Today is {context.Today:yyyy-MM-dd}. Write coded columns with their codes, not their labels.");
        if (context.Period is { } period)
            sb.AppendLine(CultureInfo.InvariantCulture, $"The question's period is {period.From:yyyy-MM-dd} to {period.To:yyyy-MM-dd}, both days included; filter by these dates.");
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

    /// <summary>What the model answers to <see cref="PeriodRewrite"/> when the statement rightly does not filter by the period, because
    /// the question asks about the state now («waiting for approval today»).</summary>
    public virtual string KeepMark => "KEEP";

    /// <summary>
    /// The follow-up that asks for the statement again because it does not filter by the question's period.
    /// </summary>
    /// <param name="context">The question, with its period.</param>
    /// <param name="timeless">The views the statement read that have no date column — running totals or the current state, which no
    /// period can filter.</param>
    /// <param name="mayKeep">The period includes today, so the question may ask about the state now; <see cref="KeepMark"/> is accepted.</param>
    public virtual string PeriodRewrite(DataQueryContext context, IReadOnlyList<DataView> timeless, bool mayKeep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(timeless);
        var period = context.Period ?? throw new ArgumentException("The question has no period.", nameof(context));
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"That statement does not filter by the question's period ({period.From:yyyy-MM-dd} to {period.To:yyyy-MM-dd}).");
        if (timeless.Count > 0)
            sb.Append(" ").Append(string.Join(", ", timeless.Select(v => $"{v.Name} ({v.Label})"))).Append(" has no date column and cannot be filtered by a period — use a view with one.");
        if (mayKeep)
            sb.Append(CultureInfo.InvariantCulture, $" If the question asks about the state now (what is waiting or running now) and the statement already selects that state, reply exactly {KeepMark}.");
        sb.Append(CultureInfo.InvariantCulture, $" If no view can answer for that period, reply exactly {CannotAnswerMark}. Otherwise write it again in a ```sql block.");
        return sb.ToString();
    }

    /// <summary>Added to the answer's system prompt when the statement does not filter by the question's period: the result is not that
    /// period's.</summary>
    public virtual string PeriodNotApplied(DataQueryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var period = context.Period ?? throw new ArgumentException("The question has no period.", nameof(context));
        return string.Create(CultureInfo.InvariantCulture,
            $"The result is not limited to the question's period ({period.From:yyyy-MM-dd} to {period.To:yyyy-MM-dd}); do not present it as that period's values — say what it covers instead.");
    }

    /// <summary>Whether the model's reply says <see cref="KeepMark"/>, read like <see cref="SaysCannotAnswer"/>.</summary>
    public virtual bool SaysKeep(string reply) => StartsALine(reply, KeepMark);

    /// <summary>The system prompt for writing the answer from the result.</summary>
    public virtual string AnswerInstructions(DataQueryContext context) =>
        "Answer the user's question from the query result below, in a few sentences and in the language of the question. State only numbers, dates and codes that appear in the "
        + "result or the totals given; do not compute new ones. Use the labels of coded values. If the result was cut off, say the answer covers "
        + "the rows shown and state no total or count of the whole.";

    /// <summary>Whether the model's reply to the SQL prompt says the views cannot answer: <see cref="CannotAnswerMark"/> as the first word of
    /// a line, whatever comes before or after it — a model often explains first and gives the mark last.</summary>
    public virtual bool SaysCannotAnswer(string reply) => StartsALine(reply, CannotAnswerMark);

    /// <summary>Whether <paramref name="mark"/> is the first word of a line of <paramref name="reply"/>.</summary>
    protected static bool StartsALine(string reply, string mark)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentException.ThrowIfNullOrEmpty(mark);
        foreach (var line in reply.Split('\n'))
        {
            var text = line.TrimStart();
            if (text.StartsWith(mark, StringComparison.Ordinal)
                && (text.Length == mark.Length || !(char.IsLetterOrDigit(text[mark.Length]) || text[mark.Length] == '_')))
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
        sb.AppendLine("Result:");
        AppendTable(sb, result.Columns, shown);
        if (totals.Count > 0) sb.AppendLine(CultureInfo.InvariantCulture, $"Totals: {JsonSerializer.Serialize(totals, AsWritten)}");
        return sb.ToString();
    }

    // A table, not JSON: asked for the smallest or the largest row, a model reads a column of figures more reliably than the same figures
    // spread over objects.
    private static void AppendTable(StringBuilder sb, IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        if (columns.Count == 0) return;
        sb.Append("| ").AppendJoin(" | ", columns.Select(Cell)).AppendLine(" |");
        sb.Append('|').AppendJoin('|', columns.Select(_ => "---")).AppendLine("|");
        foreach (var row in rows)
            sb.Append("| ").AppendJoin(" | ", columns.Select(c => Cell(row.GetValueOrDefault(c)))).AppendLine(" |");
    }

    // Text as it is, anything else as JSON writes it; a value cannot end its cell or its row.
    private static string Cell(object? value) =>
        (value as string ?? JsonSerializer.Serialize(value, AsWritten)).ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal);

    /// <summary>Whether <paramref name="question"/> plainly asks several things at once («progress, delays and costs last week») — then it is
    /// split before a statement is written. Telling so is a language's: the default says no, and a question is split only when the model
    /// says the views cannot answer it.</summary>
    public virtual bool LooksCompound(string question) => false;

    /// <summary>The system prompt that splits a question asking several things into questions asking one each.</summary>
    public virtual string SplitInstructions(DataQueryContext context, int maxParts)
    {
        ArgumentNullException.ThrowIfNull(context);
        return string.Create(CultureInfo.InvariantCulture,
            $"If the user's question about data asks several different things at once, split it into at most {maxParts} short questions that each ask one thing. ")
            + "Name in each the data it reads, by one of these: " + string.Join(", ", context.Views.Select(v => v.Label)) + ". "
            + "Keep conditions such as periods and subjects in every question. If it asks one thing, give an empty list. "
            + "Reply with JSON only: {\"questions\": [\"...\"]}";
    }

    /// <summary>The questions in the model's reply to <see cref="SplitInstructions"/>; empty when it gave none or none can be read.</summary>
    public virtual IReadOnlyList<string> ParseSplit(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        try
        {
            using var json = JsonDocument.Parse(CodeBlock.Extract(reply, "json"));
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("questions", out var list) && list.ValueKind == JsonValueKind.Array
                ? [.. list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>What to offer a caller whose question could not be answered — choices that would be. The default: the names of the views
    /// they may query. An application offers whole questions in its own words.</summary>
    public virtual IReadOnlyList<string> Suggestions(DataQueryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [.. context.Views.Select(v => v.Label).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The follow-up that asks for the answer again, because it stated numbers the result does not hold.</summary>
    /// <param name="unknown">The numbers, as the check read them.</param>
    public virtual string AnswerRewrite(IReadOnlyList<string> unknown)
    {
        ArgumentNullException.ThrowIfNull(unknown);
        return "That answer states numbers the result does not hold: " + string.Join(", ", unknown) + ". Write it again without them: only "
            + "numbers that appear in the result or the totals given, each said of the row it belongs to. Do not work out differences, sums, "
            + "shares or averages; to compare, state each figure as it is.";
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
            sb.Append(CultureInfo.InvariantCulture, $"\n    {c.Name} ({c.Type}) — {c.Description}");
            if (c.Codes is { Count: > 0 } codes) sb.Append(" [").Append(string.Join(", ", codes.Select(kv => $"{kv.Key}={kv.Value}"))).Append(']');
            if (!c.Additive) sb.Append(" (do not add up)");
        }
        return sb.ToString();
    }
}
