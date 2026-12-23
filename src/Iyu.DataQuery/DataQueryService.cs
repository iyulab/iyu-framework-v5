using System.Runtime.ExceptionServices;
using System.Security.Claims;
using Iyu.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Iyu.DataQuery;

/// <summary>How a question ended.</summary>
public enum DataQueryOutcome
{
    /// <summary>The model answered from the result, and every number, date and code it stated is in the result.</summary>
    Answered,

    /// <summary>The statement found no rows; the answer was said without the model.</summary>
    Empty,

    /// <summary>The answer stated something the result does not hold, so it is withheld; show <see cref="DataQueryAnswer.Result"/> instead.</summary>
    Unverified,

    /// <summary>The model said the views cannot answer the question.</summary>
    CannotAnswer,

    /// <summary>The guard refused the statement, after a rewrite where one was worth asking for (<see cref="DataQueryAnswer.Code"/>).</summary>
    Refused,

    /// <summary>The statement could not run (<see cref="DataQueryAnswer.Code"/>, one of <see cref="DataQueryExecutionException"/>'s codes) — or,
    /// of one part of a <see cref="Branched"/> question, the model call did not give an answer (one of <see cref="AIAnswerException"/>'s codes).</summary>
    Failed,

    /// <summary>The caller may query no view.</summary>
    NoViews,

    /// <summary>The question asked several things; it was split and at least one part answered. <see cref="DataQueryAnswer.Parts"/> holds
    /// each part's own answer and <see cref="DataQueryAnswer.Text"/> joins the texts.</summary>
    Branched,

    /// <summary>The question asked several things and no part could be answered; <see cref="DataQueryAnswer.FollowUps"/> holds the parts, to
    /// be asked one at a time.</summary>
    AskSeparately,
}

/// <summary>What a question came to.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Text">The answer to show — on <see cref="DataQueryOutcome.Answered"/> and <see cref="DataQueryOutcome.Empty"/>; otherwise <c>null</c>.</param>
/// <param name="Sql">The statement that ran or was refused last; <c>null</c> when none was written.</param>
/// <param name="Views">The views the statement read.</param>
/// <param name="Result">The rows, when the statement ran.</param>
/// <param name="Code">The guard's or the executor's code, on <see cref="DataQueryOutcome.Refused"/> and <see cref="DataQueryOutcome.Failed"/>; the model call's on a part it failed.</param>
/// <param name="Unknown">On <see cref="DataQueryOutcome.Unverified"/>, what the withheld answer stated that the result does not hold — or holds of something else: a total it gave to one row.</param>
public sealed record DataQueryAnswer(
    DataQueryOutcome Outcome,
    string? Text,
    string? Sql,
    IReadOnlyList<string> Views,
    DataQueryResult? Result,
    string? Code,
    IReadOnlyList<string> Unknown)
{
    /// <summary>The application's statement the answer came from (<see cref="DataQueryShortcuts"/>); <c>null</c> when the model wrote it.</summary>
    public DataQueryShortcut? Shortcut { get; init; }

    /// <summary>The question's period, when the statement the model wrote filters by it — for a heading such as «period: …». <c>null</c>
    /// when the question names none, the statement does not filter by it, or the application's statement answered.</summary>
    public DataQueryPeriod? Period { get; init; }

    /// <summary>The question named a period that includes today, and the model said the statement rightly does not filter by it: the
    /// question asks about the state now («waiting for approval today»), so the result is not a total over the period.</summary>
    public bool PeriodIsNow { get; init; }

    /// <summary>The question named a period the statement does not filter by — no view could, or the model did not when asked again. The
    /// answer was told not to present the result as that period's; a screen should say so too.</summary>
    public bool PeriodIgnored { get; init; }

    /// <summary>On a part of a split question, the part's question; <c>null</c> on the answer to what was asked.</summary>
    public string? Question { get; init; }

    /// <summary>On <see cref="DataQueryOutcome.Branched"/> and <see cref="DataQueryOutcome.AskSeparately"/>, each part's answer; otherwise empty.</summary>
    public IReadOnlyList<DataQueryAnswer> Parts { get; init; } = [];

    /// <summary>What to offer the caller next: the parts to ask one at a time (<see cref="DataQueryOutcome.AskSeparately"/>), or choices
    /// that would answer when the question could not be (<see cref="DataQueryOutcome.CannotAnswer"/>, a made-up view) —
    /// <see cref="DataQueryPrompts.Suggestions"/>. Empty otherwise.</summary>
    public IReadOnlyList<string> FollowUps { get; init; } = [];
}

/// <summary>A step of a question, reported as it happens — for a screen that shows progress, or a log.</summary>
/// <param name="Name">The step: <c>split</c>, <c>branch</c>, <c>shortcut</c>, <c>sql</c>, <c>guard</c>, <c>period</c>, <c>rewrite</c>, <c>run</c>, <c>answer</c>, <c>check</c>.</param>
/// <param name="Detail">What the step produced that is safe to show: the statement, a code, a row count. Never the scope.</param>
public sealed record DataQueryStage(string Name, string? Detail);

/// <summary>Limits and the language of a question's flow.</summary>
public sealed class DataQueryOptions
{
    /// <summary>How many times the model is asked again after the guard refused a statement for a reason worth a rewrite, or the database
    /// rejected it. Default 1.</summary>
    public int Rewrites { get; set; } = 1;

    /// <summary>How many times the model is asked to write its answer again after the answer stated a number the result does not hold — a
    /// difference it worked out, a subtotal. The new answer is checked like the first. An answer that gives a number to the wrong row is
    /// withheld without a second try. Default 1; zero withholds at once.</summary>
    public int AnswerRewrites { get; set; } = 1;

    /// <summary>The most rows the answer prompt carries. Default 50.</summary>
    public int RowsInAnswerPrompt { get; set; } = 50;

    /// <summary>The most parts a question that asks several things is split into; below 2, questions are never split. Default 3.</summary>
    public int MaxBranches { get; set; } = 3;

    /// <summary>
    /// The connection (<c>AddIyuAI(name, …)</c>) that writes the statement and splits a question; <c>null</c>, the default, is the host's
    /// own. It is sent the question, the descriptions of the caller's views, its own replies and what was wrong with a statement — never a
    /// row, a total or any other value of a result, nor that a statement failed on what the rows hold. So a model service outside may write the SQL while the data stays with
    /// <see cref="AnswerConnection"/>. Neither connection stands in for the other: one that cannot be reached ends the question.
    /// </summary>
    public string? StatementConnection { get; set; }

    /// <summary>The connection that writes the answer, the only one sent a result; <c>null</c>, the default, is the host's own.</summary>
    public string? AnswerConnection { get; set; }

    /// <summary>The written forms the evidence check reads besides the shared ones. Default <see cref="EvidenceLanguage.None"/>.</summary>
    public EvidenceLanguage Language { get; set; } = EvidenceLanguage.None;
}

/// <summary>
/// One question about the application's data, end to end: the views the caller may query, a statement the model writes over them, the
/// guard, a rewrite when the refusal or the database's rejection is worth one, the run as the caller, and an answer the model writes from
/// the result — kept only when every number, date and code it states is in the result.
/// </summary>
/// <remarks>
/// The model is the host's <c>Iyu.AI</c> connection, or the ones <see cref="DataQueryOptions.StatementConnection"/> and
/// <see cref="DataQueryOptions.AnswerConnection"/> name; calls are marked with <see cref="SqlPurpose"/> and <see cref="AnswerPurpose"/>. A refusal
/// of the connection itself (an empty or cut-off answer, its guard) is the connection's <see cref="AIAnswerException"/> and reaches the caller.
/// </remarks>
public sealed class DataQueryService(
    IServiceProvider services,
    ISqlGuard guard,
    IDataQueryExecutor executor,
    IDataViewAccess access,
    DataQueryPrompts prompts,
    DataQueryShortcuts shortcuts,
    IDataQueryPeriodReader periods,
    IOptions<DataQueryOptions> options,
    TimeProvider clock)
{
    // Two fields, so that what each is sent can be read here: only AnswerAsync, which carries the result, uses _answers.
    private readonly IChatClient _statements = services.GetRequiredKeyedService<IChatClient>(IyuAI.KeyFor(options.Value.StatementConnection));
    private readonly IChatClient _answers = services.GetRequiredKeyedService<IChatClient>(IyuAI.KeyFor(options.Value.AnswerConnection));

    /// <summary>The purpose of the call that writes SQL.</summary>
    public const string SqlPurpose = "data-query-sql";

    /// <summary>The purpose of the call that writes the answer.</summary>
    public const string AnswerPurpose = "data-query-answer";

    /// <summary>The purpose of the call that splits a question asking several things.</summary>
    public const string SplitPurpose = "data-query-split";

    // Refusals a second try can fix: a made-up view, something unreadable, a function off the list, a second statement, a locking or INTO clause.
    // A reach for a table, a view outside the caller's set, a write or a catalog lookup is the question's intent, not a slip.
    private static readonly HashSet<string> Rewritable = new(StringComparer.Ordinal)
    {
        SqlGuardCodes.UnknownView, SqlGuardCodes.ParseError, SqlGuardCodes.FunctionNotAllowed, SqlGuardCodes.MultiStatement, SqlGuardCodes.ForbiddenClause,
    };

    /// <summary>Answers <paramref name="question"/> for <paramref name="caller"/>.</summary>
    public async Task<DataQueryAnswer> AskAsync(string question, ClaimsPrincipal caller, IProgress<DataQueryStage>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentNullException.ThrowIfNull(caller);
        var settings = options.Value;

        var views = await access.ViewsForAsync(caller, cancellationToken).ConfigureAwait(false);
        if (views.Count == 0) return Ended(DataQueryOutcome.NoViews);
        var allowed = views.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        return await AskOneAsync(question, caller, views, allowed, settings, progress, Math.Max(0, settings.MaxBranches) >= 2, cancellationToken).ConfigureAwait(false);
    }

    private async Task<DataQueryAnswer> AskOneAsync(string question, ClaimsPrincipal caller, IReadOnlyList<DataView> views, HashSet<string> allowed,
        DataQueryOptions settings, IProgress<DataQueryStage>? progress, bool maySplit, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var context = new DataQueryContext(question, views, today, periods.Read(question, today), guard.Dialect, guard.DialectNotes);

        // A question the application says asks several things is split before anything else; a split that finds one thing leaves it whole.
        if (maySplit && prompts.LooksCompound(question))
        {
            maySplit = false;
            if (await BranchAsync(context, caller, allowed, settings, progress, cancellationToken).ConfigureAwait(false) is { } branched) return branched;
        }

        if (await shortcuts.BeforeModelAsync(context, caller, cancellationToken).ConfigureAwait(false) is { } first)
            return await RunShortcutAsync(context, first, allowed, caller, settings, progress, cancellationToken).ConfigureAwait(false);

        List<ChatMessage> conversation = [new(ChatRole.System, prompts.SqlInstructions(context)), new(ChatRole.User, question)];
        var rewritesLeft = Math.Max(0, settings.Rewrites);
        var period = new PeriodReading(context.Period);
        while (true)
        {
            var reply = await _statements.GetResponseAsync(conversation, new ChatOptions().WithPurpose(SqlPurpose), cancellationToken).ConfigureAwait(false);
            var sql = CodeBlock.Extract(reply.Text, "sql");
            progress?.Report(new DataQueryStage("sql", sql));
            if (prompts.SaysCannotAnswer(sql))
            {
                if (await shortcuts.InsteadOfCannotAnswerAsync(context, caller, cancellationToken).ConfigureAwait(false) is { } instead)
                    return await RunShortcutAsync(context, instead, allowed, caller, settings, progress, cancellationToken).ConfigureAwait(false);
                // One statement cannot answer a question that asks several things — the commonest reason a model gives up.
                if (maySplit && await BranchAsync(context, caller, allowed, settings, progress, cancellationToken).ConfigureAwait(false) is { } branched)
                    return branched;
                return Ended(DataQueryOutcome.CannotAnswer) with { FollowUps = prompts.Suggestions(context) };
            }

            var check = guard.Check(sql, allowed);
            progress?.Report(new DataQueryStage("guard", check.Code ?? "ok"));
            if (!check.Ok)
            {
                if (Rewritable.Contains(check.Code!) && rewritesLeft-- > 0)
                {
                    AskAgain(conversation, reply, check.Code!, check.Message ?? "");
                    progress?.Report(new DataQueryStage("rewrite", check.Code));
                    continue;
                }
                return Ended(DataQueryOutcome.Refused, sql: sql, views: check.Views, code: check.Code)
                    with { FollowUps = check.Code == SqlGuardCodes.UnknownView ? prompts.Suggestions(context) : [] };
            }

            // A period the statement does not filter by is asked about once: a total over all time read as one period's is the wrong
            // answer that looks most right. Only a statement that names the period and passes the guard replaces the first one.
            if (period.Pending(sql))
            {
                var timeless = views.Where(v => check.Views.Contains(v.Name) && !v.Columns.Any(c => c.Type == "date")).ToList();
                var mayKeep = context.Period!.Covers(today);
                List<ChatMessage> asked = [.. conversation, .. reply.Messages, new(ChatRole.User, prompts.PeriodRewrite(context, timeless, mayKeep))];
                var again = await _statements.GetResponseAsync(asked, new ChatOptions().WithPurpose(SqlPurpose), cancellationToken).ConfigureAwait(false);
                var other = CodeBlock.Extract(again.Text, "sql");
                if (mayKeep && prompts.SaysKeep(again.Text))
                {
                    period.Keep();
                }
                else if (!prompts.SaysCannotAnswer(other) && context.Period.IsUsedBy(other) && guard.Check(other, allowed) is { Ok: true } recheck)
                {
                    (conversation, reply, sql, check) = (asked, again, other, recheck);
                    period.Applied();
                }
                else
                {
                    period.Ignore();
                }
                progress?.Report(new DataQueryStage("period", period.Name));
            }

            DataQueryResult result;
            try
            {
                result = await executor.RunAsync(sql, caller, cancellationToken).ConfigureAwait(false);
            }
            // To a connection that may not see the data, a failure the rows decided is an answer about them — one bit a statement.
            catch (DataQueryExecutionException e) when (e.Code == DataQueryExecutionException.InvalidQuery
                && (e.FromStatementAlone || SameConnection(settings)) && rewritesLeft-- > 0)
            {
                AskAgain(conversation, reply, e.Code, e.Message);
                progress?.Report(new DataQueryStage("rewrite", e.Code));
                continue;
            }
            catch (DataQueryExecutionException e)
            {
                return Ended(DataQueryOutcome.Failed, sql: sql, views: check.Views, code: e.Code);
            }
            progress?.Report(new DataQueryStage("run", result.Rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));

            // Judged on the statement that ran: a later rewrite (after the database rejected one) may drop the period the checked one had.
            var ignored = period.IgnoredBy(sql);
            var answer = result.Rows.Count == 0
                ? new DataQueryAnswer(DataQueryOutcome.Empty, prompts.EmptyAnswer(context), sql, check.Views, result, null, [])
                : await AnswerAsync(context, sql, check.Views, result, settings, progress, cancellationToken, ignored).ConfigureAwait(false);
            return answer with { Period = period.Used(sql) ? context.Period : null, PeriodIsNow = period.IsNow, PeriodIgnored = ignored };
        }
    }

    // Splits the question once and answers each part on its own road — the same flow, without another split. Null when the split found
    // fewer than two parts.
    private async Task<DataQueryAnswer?> BranchAsync(DataQueryContext context, ClaimsPrincipal caller, HashSet<string> allowed, DataQueryOptions settings,
        IProgress<DataQueryStage>? progress, CancellationToken cancellationToken)
    {
        List<ChatMessage> messages = [new(ChatRole.System, prompts.SplitInstructions(context, settings.MaxBranches)), new(ChatRole.User, context.Question)];
        var reply = await _statements.GetResponseAsync(messages, new ChatOptions().WithPurpose(SplitPurpose), cancellationToken).ConfigureAwait(false);
        var questions = prompts.ParseSplit(reply.Text)
            .Select(q => q.Trim()).Where(q => q.Length > 0 && !string.Equals(q, context.Question.Trim(), StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).Take(settings.MaxBranches).ToList();
        progress?.Report(new DataQueryStage("split", questions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (questions.Count < 2) return null;

        var parts = new List<DataQueryAnswer>(questions.Count);
        ExceptionDispatchInfo? modelFailure = null;
        foreach (var part in questions)
        {
            progress?.Report(new DataQueryStage("branch", part));
            DataQueryAnswer answer;
            try
            {
                answer = await AskOneAsync(part, caller, context.Views, allowed, settings, progress: null, maySplit: false, cancellationToken).ConfigureAwait(false);
            }
            // A call that gave no answer says nothing about the other parts. A refusal by the guard and a missing model service do: they
            // are the host's to handle, for the whole question.
            catch (AIAnswerException e) when (e.Code is AIAnswerException.Empty or AIAnswerException.Truncated or AIAnswerException.TimedOut)
            {
                modelFailure ??= ExceptionDispatchInfo.Capture(e);
                answer = Ended(DataQueryOutcome.Failed, code: e.Code);
            }
            parts.Add(answer with { Question = part });
        }
        var answered = parts.Any(p => p.Outcome is DataQueryOutcome.Answered or DataQueryOutcome.Empty);
        // Asking the parts one at a time is no advice when the model service is what failed.
        if (!answered) modelFailure?.Throw();
        return answered
            ? new DataQueryAnswer(DataQueryOutcome.Branched, string.Join("\n\n", parts.Where(p => p.Text is not null).Select(p => p.Text)), null, [.. parts.SelectMany(p => p.Views).Distinct(StringComparer.Ordinal)], null, null, []) { Parts = parts }
            : Ended(DataQueryOutcome.AskSeparately) with { Parts = parts, FollowUps = questions };
    }

    // What became of the question's period: checked once, then kept as the state now, applied by a rewrite, or ignored.
    private sealed class PeriodReading(DataQueryPeriod? period)
    {
        private bool _checked;

        public bool IsNow { get; private set; }

        private bool Ignored { get; set; }

        public string Name => IsNow ? "now" : Ignored ? "ignored" : "applied";

        public bool Pending(string sql) => period is not null && !_checked && !period.IsUsedBy(sql);

        public bool Used(string sql) => period is not null && period.IsUsedBy(sql);

        // A question with a period, answered by a statement that does not filter by it, unless the model said the state now is meant.
        public bool IgnoredBy(string sql) => period is not null && !IsNow && !period.IsUsedBy(sql);

        public void Keep() => (_checked, IsNow) = (true, true);

        public void Applied() => _checked = true;

        public void Ignore() => (_checked, Ignored) = (true, true);
    }

    // The application's statement takes the model's road from the guard on: refused or rejected, it ends there — no model wrote it, so none
    // is asked to write it again.
    private async Task<DataQueryAnswer> RunShortcutAsync(DataQueryContext context, DataQueryShortcut shortcut, HashSet<string> allowed, ClaimsPrincipal caller,
        DataQueryOptions settings, IProgress<DataQueryStage>? progress, CancellationToken cancellationToken)
    {
        var sql = shortcut.Statement.Sql;
        progress?.Report(new DataQueryStage("shortcut", shortcut.Name));
        var check = guard.Check(sql, allowed);
        progress?.Report(new DataQueryStage("guard", check.Code ?? "ok"));
        if (!check.Ok) return Ended(DataQueryOutcome.Refused, sql: sql, views: check.Views, code: check.Code) with { Shortcut = shortcut };
        DataQueryResult result;
        try
        {
            result = await executor.RunAsync(shortcut.Statement, caller, cancellationToken).ConfigureAwait(false);
        }
        catch (DataQueryExecutionException e)
        {
            return Ended(DataQueryOutcome.Failed, sql: sql, views: check.Views, code: e.Code) with { Shortcut = shortcut };
        }
        progress?.Report(new DataQueryStage("run", result.Rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var answer = result.Rows.Count == 0
            ? new DataQueryAnswer(DataQueryOutcome.Empty, prompts.EmptyAnswer(context), sql, check.Views, result, null, [])
            : await AnswerAsync(context, sql, check.Views, result, settings, progress, cancellationToken).ConfigureAwait(false);
        return answer with { Shortcut = shortcut };
    }

    private async Task<DataQueryAnswer> AnswerAsync(DataQueryContext context, string sql, IReadOnlyList<string> read, DataQueryResult result,
        DataQueryOptions settings, IProgress<DataQueryStage>? progress, CancellationToken cancellationToken, bool periodIgnored = false)
    {
        // A result the executor cut off holds the first rows only: their sums, counts and number are not the whole's, so they are neither
        // offered to the model nor accepted from it. Below the cap the totals are of every row, also those the prompt does not carry.
        var totals = result.Truncated ? new Dictionary<string, decimal>() : AnswerEvidence.TotalsOf(result.Rows);
        // The prompt names only totals that mean something; the check accepts any right value.
        var notAdditive = context.Views.Where(v => read.Contains(v.Name)).SelectMany(v => v.Columns).Where(c => !c.Additive).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var shownTotals = totals.Where(t => !notAdditive.Contains(t.Key)).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);
        var rowsInPrompt = Math.Max(1, settings.RowsInAnswerPrompt);
        List<ChatMessage> messages =
        [
            new(ChatRole.System, periodIgnored ? prompts.AnswerInstructions(context) + "\n" + prompts.PeriodNotApplied(context) : prompts.AnswerInstructions(context)),
            new(ChatRole.User, prompts.AnswerPrompt(context, result, rowsInPrompt, shownTotals)),
        ];
        // The prompt says how many rows it shows when that is not all of them, so an answer may repeat it.
        int? shown = result.Rows.Count > rowsInPrompt ? rowsInPrompt : null;
        // The question's own period may be restated; its days are not the result's, but they are not invented either.
        var period = context.Period is { } p ? new { from = p.From.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), to = p.To.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) } : null;
        object evidence = result.Truncated
            ? new { question = context.Question, period, rows = new PartialList(result.Rows) }
            : new { question = context.Question, period, rows = result.Rows, count = result.Rows.Count, shown, totals, counted = AnswerEvidence.CountsOf(result.Rows) };
        for (var rewrites = 0; ; rewrites++)
        {
            var reply = await _answers.GetResponseAsync(messages, new ChatOptions().WithPurpose(AnswerPurpose), cancellationToken).ConfigureAwait(false);
            progress?.Report(new DataQueryStage("answer", null));
            var notHeld = AnswerEvidence.Check(reply.Text, evidence, settings.Language).Unknown;
            // A number the result holds may still be said of the wrong thing: the total of all rows as the value of one, or one row's
            // value as another's.
            IReadOnlyList<string> misplaced = result.Truncated
                ? []
                : [.. AnswerEvidence.TotalsGivenToOneRow(reply.Text, result.Rows, settings.Language)
                    .Concat(AnswerEvidence.ValuesGivenToAnotherRow(reply.Text, result.Rows, settings.Language))];
            // A number the result does not hold is most often arithmetic beside figures that are right, and the model can leave it out.
            // A number said of the wrong row is not asked for again: told which one, the model could keep the claim and drop the number,
            // and nothing here reads a claim without one.
            if (notHeld.Count > 0 && misplaced.Count == 0 && rewrites < settings.AnswerRewrites)
            {
                progress?.Report(new DataQueryStage("check", "rewrite"));
                messages.AddRange(reply.Messages);
                messages.Add(new ChatMessage(ChatRole.User, prompts.AnswerRewrite(notHeld)));
                continue;
            }
            IReadOnlyList<string> unknown = [.. notHeld.Concat(misplaced).Distinct()];
            progress?.Report(new DataQueryStage("check", unknown.Count == 0 ? "ok" : "unverified"));
            return unknown.Count == 0
                ? new DataQueryAnswer(DataQueryOutcome.Answered, reply.Text, sql, read, result, null, [])
                : new DataQueryAnswer(DataQueryOutcome.Unverified, null, sql, read, result, null, unknown);
        }
    }

    private static bool SameConnection(DataQueryOptions settings) =>
        IyuAI.KeyFor(settings.StatementConnection) == IyuAI.KeyFor(settings.AnswerConnection);

    private void AskAgain(List<ChatMessage> conversation, ChatResponse reply, string code, string message)
    {
        conversation.AddRange(reply.Messages);
        conversation.Add(new ChatMessage(ChatRole.User, prompts.Rewrite(code, message)));
    }

    private static DataQueryAnswer Ended(DataQueryOutcome outcome, string? sql = null, IReadOnlyList<string>? views = null, string? code = null) =>
        new(outcome, null, sql, views ?? [], null, code, []);
}
