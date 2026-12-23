using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.BulkImport;

/// <summary>
/// The import's verbs: stage an input, read a job, edit a row, commit, revert, discard — and the worker's step that does the queued
/// work. A request never does the work itself: it moves the job into a queued state and returns, so an upload of fifty thousand
/// rows answers at once and the commit runs where a host decides workers run.
/// </summary>
public sealed class IyuImportService
{
    private readonly IImportJobStore _store;
    private readonly IImportCommitter _committer;
    private readonly IEnumerable<IImportTarget> _targets;
    private readonly IImportRuleSource? _rules;
    private readonly IImportValueReader? _reader;
    private readonly ImportTemplateCatalog _templates;
    private readonly IyuBulkImportOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<IyuImportService> _logger;

    /// <summary>Created by dependency injection.</summary>
    public IyuImportService(
        IImportJobStore store,
        IImportCommitter committer,
        IEnumerable<IImportTarget> targets,
        IOptions<IyuBulkImportOptions> options,
        TimeProvider time,
        ILogger<IyuImportService> logger,
        IImportRuleSource? rules = null,
        IImportTemplateSource? templates = null,
        IImportValueReader? reader = null)
    {
        _store = store;
        _committer = committer;
        _targets = targets;
        _rules = rules;
        _reader = reader;
        _templates = new ImportTemplateCatalog(options, templates);
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Stages <paramref name="table"/> against the template and queues its validation. The job is returned in
    /// <see cref="ImportJobState.Validating"/>; its conversion issues are already on its rows. When no row of the input links every
    /// required column it is returned in <see cref="ImportJobState.Mapping"/> instead, with the best guess in
    /// <see cref="ImportJob.Layout"/>, and waits for <see cref="MapAsync"/>.
    /// </summary>
    /// <param name="templateKey">A template, declared in code or kept by the <see cref="IImportTemplateSource"/>.</param>
    /// <param name="table">The cells, row by row.</param>
    /// <param name="source">The input's name, for a person (a file name); null for none.</param>
    /// <param name="userId">Who uploaded it; null when the host does not say.</param>
    /// <param name="cancellationToken">Cancels the staging.</param>
    /// <exception cref="ArgumentException">There is no template <paramref name="templateKey"/>.</exception>
    /// <exception cref="ImportInputException">The table has more rows than <see cref="IyuBulkImportOptions.MaxRows"/>, or a row more
    /// cells than <see cref="IyuBulkImportOptions.MaxColumns"/>. A reader that builds the table bounds its own input before this.</exception>
    public async Task<ImportJob> StageAsync(
        string templateKey, IReadOnlyList<IReadOnlyList<string?>> table, string? source = null, string? userId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        var template = await _templates.FindAsync(templateKey, null, cancellationToken) ?? throw NoTemplate(templateKey);
        Target(template.Target); // before anything is stored: a job no target writes could only fail later
        if (table.Any(r => r.Count > _options.MaxColumns))
            throw new ImportInputException(ImportInputException.TooLarge, $"A row has more than {_options.MaxColumns} cells.");

        var staged = ImportStager.Stage(template, table, await RulesAsync(template, cancellationToken), reader: _reader);
        if (table.Count - staged.Layout.HeaderRow > _options.MaxRows)
            throw new ImportInputException(ImportInputException.TooManyRows, $"The input has more than {_options.MaxRows} data rows.");
        var job = Staged(new ImportJob(Guid.NewGuid().ToString("N"), template.Key, ImportJobState.Validating, 1)
        {
            TemplateVersion = template.Version,
            Target = template.Target,
            CreatedBy = userId,
            CreatedAt = _time.GetUtcNow(),
            Source = source,
        }, staged);
        await _store.AddAsync(job, RowsOf(job, staged), table, cancellationToken);
        return job;
    }

    /// <summary>
    /// Reads the job's input again with the headers and columns where a person says they are, and queues its validation — for a job
    /// in <see cref="ImportJobState.Mapping"/>, or a validated one whose columns were linked wrongly. Rows edited before are read
    /// again from the input. When a required column is still not linked the job is in <see cref="ImportJobState.Mapping"/>, its issues
    /// naming the column.
    /// </summary>
    /// <param name="jobId">The job.</param>
    /// <param name="layout">Where the headers and the columns are.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ArgumentException">The layout names a column the template does not have, or a row or column the input does not have.</exception>
    /// <exception cref="ImportInputException">More rows follow the header row than <see cref="IyuBulkImportOptions.MaxRows"/>.</exception>
    /// <exception cref="InvalidOperationException">The job's template or its input is not there any more.</exception>
    public async Task<ImportRequestResult> MapAsync(string jobId, ImportLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var job = await _store.FindAsync(jobId, cancellationToken);
        if (job is null)
            return new(null, null);
        var (next, refusal) = ImportJobTransitions.Apply(job, ImportJobRequest.Map);
        if (next is null)
            return new(job, refusal);

        var template = await TemplateOfAsync(job, cancellationToken);
        var table = await _store.InputAsync(jobId, cancellationToken)
            ?? throw new InvalidOperationException($"The input of import job '{jobId}' was not kept; upload it again.");
        var staged = ImportStager.Stage(template, table, await RulesAsync(template, cancellationToken), layout, _reader);
        if (table.Count - staged.Layout.HeaderRow > _options.MaxRows)
            throw new ImportInputException(ImportInputException.TooManyRows, $"The input has more than {_options.MaxRows} data rows.");
        var mapped = Staged(Next(job, next.Value), staged);
        return await _store.TryReplaceRowsAsync(mapped, job.Version, RowsOf(mapped, staged), cancellationToken)
            ? new(mapped, null)
            : new(await _store.FindAsync(jobId, cancellationToken) ?? job, ImportRefusalCodes.Stale);
    }

    /// <summary>The first rows of the job's input as they came, for a person to point at the headers and columns; empty when there is none.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="rows">How many.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<IReadOnlyList<IReadOnlyList<string?>>> InputAsync(
        string jobId, int rows = ImportStager.HeaderSearchRows, CancellationToken cancellationToken = default) =>
        [.. (await _store.InputAsync(jobId, cancellationToken) ?? []).Take(rows)];

    // The job as an input was staged for it: queued for validation, or waiting for its columns — then without rows, which a wrong
    // column would have filled with issues that say nothing.
    private static ImportJob Staged(ImportJob job, ImportStageResult staged) => job with
    {
        State = staged.InputHasErrors ? ImportJobState.Mapping : ImportJobState.Validating,
        Layout = staged.Layout,
        RowCount = staged.InputHasErrors ? 0 : staged.Rows.Count,
        ErrorRowCount = staged.InputHasErrors ? 0 : staged.Rows.Count(r => r.HasErrors),
        JobIssues = staged.InputIssues,
    };

    private static IReadOnlyList<ImportRow> RowsOf(ImportJob job, ImportStageResult staged) =>
        job.State == ImportJobState.Mapping ? [] : staged.Rows;

    /// <summary>Stages comma-separated text — <see cref="CsvTable"/> then <see cref="StageAsync"/>.</summary>
    /// <param name="templateKey">A declared template.</param>
    /// <param name="csv">The text — a reader over an uploaded file or over a request body. It is read asynchronously.</param>
    /// <param name="source">The input's name; null for none.</param>
    /// <param name="userId">Who uploaded it; null when the host does not say.</param>
    /// <param name="separator">The cell separator.</param>
    /// <param name="cancellationToken">Cancels the staging.</param>
    public async Task<ImportJob> StageCsvAsync(
        string templateKey, TextReader csv, string? source = null, string? userId = null, char separator = ',',
        CancellationToken cancellationToken = default)
    {
        var limits = LimitsFor(templateKey);
        var table = await CsvTable.ReadAsync(csv, separator, limits.MaxRows, limits.MaxChars, limits.MaxColumns, cancellationToken);
        return await StageAsync(templateKey, table, source, userId, cancellationToken);
    }

    /// <summary>The job, or null.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public Task<ImportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default) =>
        _store.FindAsync(jobId, cancellationToken);

    /// <summary>The job's rows with their issues.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public Task<IReadOnlyList<ImportRow>> RowsAsync(string jobId, CancellationToken cancellationToken = default) =>
        _store.RowsAsync(jobId, cancellationToken);

    /// <summary>
    /// The issues of many jobs in one list, page by page: what waits for a person, whichever upload it came with. Oldest job first, a
    /// job's own issues before its rows'. Which jobs a person may see is the host's to decide before it calls this.
    /// </summary>
    /// <param name="query">What to list; null for every issue of the jobs before their commit.</param>
    /// <param name="take">The most issues on the page.</param>
    /// <param name="after">The <see cref="ImportIssuePage.Next"/> of the page before; null for the first.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException"><paramref name="after"/> is not what a page gave.</exception>
    public async Task<ImportIssuePage> IssuesAsync(
        ImportIssueQuery? query = null, int take = 100, string? after = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        query ??= new();
        var items = new List<ImportIssueEntry>();
        await foreach (var entry in _store.IssuesAsync(query, after is null ? null : ImportIssuePosition.Parse(after), cancellationToken))
        {
            if (!query.Matches(entry))
                continue;
            if (items.Count == take)
                return new(items, items[^1].Position.ToString()); // there is one more, so there is a next page
            items.Add(entry);
        }
        return new(items, null);
    }

    /// <summary>
    /// The same issues counted by what would settle them together — template, column, code, severity and the cell's text (compared as a
    /// value rule compares: trimmed, case ignored) — the most frequent first. Reads every issue the query asks for.
    /// </summary>
    /// <param name="query">What to count; null for every issue of the jobs before their commit.</param>
    /// <param name="take">The most groups.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<IReadOnlyList<ImportIssueGroup>> IssueGroupsAsync(
        ImportIssueQuery? query = null, int take = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        query ??= new();
        var groups = new Dictionary<(string, string?, string, ImportIssueSeverity, string?), (string? Text, int Count, List<string> Jobs)>();
        await foreach (var entry in _store.IssuesAsync(query, null, cancellationToken))
        {
            if (!query.Matches(entry))
                continue;
            var text = entry.Text?.Trim() is { Length: > 0 } written ? written : null;
            var key = (entry.Job.TemplateKey, entry.Issue.Column, entry.Issue.Code, entry.Issue.Severity, text?.ToUpperInvariant());
            var group = groups.TryGetValue(key, out var known) ? known : (Text: text, Count: 0, Jobs: []);
            if (group.Jobs.Count == 0 || group.Jobs[^1] != entry.Job.Id) // a job's issues come together
                group.Jobs.Add(entry.Job.Id);
            groups[key] = group with { Count = group.Count + 1 };
        }
        return [.. groups.OrderByDescending(g => g.Value.Count).Take(take)
            .Select(g => new ImportIssueGroup(g.Key.Item1, g.Key.Item2, g.Key.Item3, g.Key.Item4, g.Value.Text, g.Value.Count, g.Value.Jobs))];
    }

    /// <summary>
    /// Queues the commit. Refused unless the job is validated with no error — or, with <paramref name="excludeErrorRows"/>, unless it
    /// is validated with at least one row that has none.
    /// </summary>
    /// <param name="jobId">The job.</param>
    /// <param name="userId">Who commits it.</param>
    /// <param name="excludeErrorRows">
    /// Leaves out the rows with an error instead of refusing. They stay on the job with their issues, counted by
    /// <see cref="ImportJob.ExcludedRowCount"/>, and are not written later: a person uploads them again.
    /// </param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<ImportRequestResult> CommitAsync(
        string jobId, string? userId = null, bool excludeErrorRows = false, CancellationToken cancellationToken = default) =>
        RequestAsync(jobId, excludeErrorRows ? ImportJobRequest.CommitWithoutErrorRows : ImportJobRequest.Commit,
            job => job with { CommittedBy = userId, ExcludeErrorRows = excludeErrorRows }, null, cancellationToken);

    /// <summary>
    /// Queues the validation of a validated job again, as it stands: after a value rule or the application's data changed, or its
    /// template came back.
    /// </summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<ImportRequestResult> RevalidateAsync(string jobId, CancellationToken cancellationToken = default) =>
        RequestAsync(jobId, ImportJobRequest.Validate, job => job, null, cancellationToken);

    /// <summary>Queues the revert. Refused unless the job is committed — in particular while its commit is still running.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="userId">Who reverts it.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<ImportRequestResult> RevertAsync(string jobId, string? userId = null, CancellationToken cancellationToken = default) =>
        RequestAsync(jobId, ImportJobRequest.Revert, job => job with { RevertedBy = userId }, null, cancellationToken);

    /// <summary>Throws a job away before its commit. Refused once it is committed.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<ImportRequestResult> DiscardAsync(string jobId, CancellationToken cancellationToken = default) =>
        RequestAsync(jobId, ImportJobRequest.Discard, job => job, null, cancellationToken);

    /// <summary>
    /// Replaces a row's text with what a person corrected, converts it again and queues the job's validation. Refused unless the job
    /// is validated (not committed).
    /// </summary>
    /// <param name="jobId">The job.</param>
    /// <param name="rowNumber">The row's number.</param>
    /// <param name="raw">The cell text by column key; a column left out keeps its text.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ArgumentException">The job has no such row, or <paramref name="raw"/> names a column the template does not have.</exception>
    public async Task<ImportRequestResult> EditRowAsync(
        string jobId, int rowNumber, IReadOnlyDictionary<string, string?> raw, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var job = await _store.FindAsync(jobId, cancellationToken);
        if (job is null)
            return new(null, null);
        if (ImportJobTransitions.Apply(job, ImportJobRequest.EditRow).Refusal is { } refusal)
            return new(job, refusal);
        var template = await TemplateOfAsync(job, cancellationToken);
        var rows = await _store.RowsAsync(jobId, cancellationToken);
        var row = rows.FirstOrDefault(r => r.Number == rowNumber)
            ?? throw new ArgumentException($"The job has no row {rowNumber}.", nameof(rowNumber));

        var merged = new Dictionary<string, string?>(OfTemplate(template, row.Raw), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in raw)
            merged[key] = value;
        var restaged = ImportStager.Restage(template, rowNumber, merged, await RulesAsync(template, cancellationToken), _reader);
        // What was approved about the input as a whole was approved of the input as it was.
        return await RequestAsync(jobId, ImportJobRequest.EditRow, j => j with { JobIssues = [.. j.JobIssues.Select(NotApproved)] },
            [restaged], cancellationToken, job);
    }

    /// <summary>
    /// Lets issues through with a reason: a row whose errors are all approved is committed like a clean one. A warning is approved the same
    /// way, which says who looked at it and changes nothing about the commit. All of <paramref name="issues"/> or none. Who may approve is the host's to decide before it calls this.
    /// </summary>
    /// <remarks>
    /// The approval stays on the issue, also after the commit, and through later validations as long as the target says the same about
    /// the same values. Editing the row, linking the columns again or a value rule that changes the row's values drops it, and so does
    /// a message that reads differently: a person approved what they read. One about the input as a whole (row 0) is dropped by a change to any row.
    /// </remarks>
    /// <param name="jobId">The job.</param>
    /// <param name="issues">The issues as they were read from the job or its rows, compared by row, column, severity, code and message.</param>
    /// <param name="reason">Why; kept with the issue.</param>
    /// <param name="userId">Who approves; null when the host does not say.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>
    /// Refused with <see cref="ImportRefusalCodes.NotApprovable"/> when the target does not let an issue be approved, and with
    /// <see cref="ImportRefusalCodes.Stale"/> when the job does not have it (any more). One approved before keeps that approval.
    /// </returns>
    /// <exception cref="ArgumentException">There is no reason, or no issue.</exception>
    public Task<ImportRequestResult> ApproveAsync(
        string jobId, IReadOnlyCollection<ImportIssue> issues, string reason, string? userId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var approval = new ImportApproval(userId, _time.GetUtcNow(), reason);
        return SetApprovalAsync(jobId, issues, issue => issue with { Approval = issue.Approval ?? approval }, cancellationToken);
    }

    /// <summary>Takes approvals back before the commit; an error stands in the way again. All of <paramref name="issues"/> or none.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="issues">The issues, as for <see cref="ApproveAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ArgumentException">There is no issue.</exception>
    public Task<ImportRequestResult> WithdrawApprovalAsync(
        string jobId, IReadOnlyCollection<ImportIssue> issues, CancellationToken cancellationToken = default) =>
        SetApprovalAsync(jobId, issues, NotApproved, cancellationToken);

    private async Task<ImportRequestResult> SetApprovalAsync(
        string jobId, IReadOnlyCollection<ImportIssue> issues, Func<ImportIssue, ImportIssue> set, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(issues);
        if (issues.Count == 0)
            throw new ArgumentException("No issue is given.", nameof(issues));
        var job = await _store.FindAsync(jobId, cancellationToken);
        if (job is null)
            return new(null, null);
        var (next, refusal) = ImportJobTransitions.Apply(job, ImportJobRequest.Approve);
        if (next is null)
            return new(job, refusal);

        var rows = await _store.RowsAsync(jobId, cancellationToken);
        var held = rows.SelectMany(r => r.Issues).Concat(job.JobIssues).ToLookup(i => (i.Row, i.Code));
        foreach (var issue in issues)
        {
            var same = held[(issue.Row, issue.Code)].Where(issue.SaysWhat).ToList();
            if (same.Count == 0)
                return new(job, ImportRefusalCodes.Stale);
            if (same.Any(i => !i.Approvable))
                return new(job, ImportRefusalCodes.NotApprovable);
        }

        var wanted = issues.ToLookup(i => (i.Row, i.Code));
        IReadOnlyList<ImportIssue> Set(IReadOnlyList<ImportIssue> of) => [.. of.Select(i => wanted[(i.Row, i.Code)].Any(i.SaysWhat) ? set(i) : i)];
        var after = rows.Select(r => r with { Issues = Set(r.Issues) }).ToList();
        var changed = Next(job, next.Value) with { ErrorRowCount = after.Count(r => r.HasErrors), JobIssues = Set(job.JobIssues) };
        return await _store.TryUpdateAsync(changed, job.Version, after.Where((r, i) => !SaysTheSame(r, rows[i])).ToList(), cancellationToken)
            ? new(changed, null)
            : new(await _store.FindAsync(jobId, cancellationToken) ?? job, ImportRefusalCodes.Stale);
    }

    /// <summary>
    /// Takes one queued job and does its work: validates, commits or reverts it. Returns false when no job was waiting. The hosted
    /// worker calls this in a loop; a host that runs work elsewhere (a separate process, a scheduler) calls it there and turns the
    /// hosted worker off (<see cref="IyuBulkImportOptions.RunWorker"/>).
    /// </summary>
    /// <param name="cancellationToken">Cancels the work; the job is left queued for the next worker.</param>
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var job = await _store.ClaimNextAsync(_options.WorkerName, now, now + _options.LeaseDuration, cancellationToken);
        if (job is null)
            return false;

        switch (job.State)
        {
            case ImportJobState.Validating:
                await ValidateAsync(job, cancellationToken);
                break;
            case ImportJobState.Committing:
                await CommitClaimedAsync(job, cancellationToken);
                break;
            case ImportJobState.Reverting:
                await RevertClaimedAsync(job, cancellationToken);
                break;
            default:
                _logger.LogWarning("The store handed out import job {JobId} in state {State}, which has no queued work.", job.Id, job.State);
                break;
        }
        return true;
    }

    private async Task ValidateAsync(ImportJob job, CancellationToken cancellationToken)
    {
        var stored = await _store.RowsAsync(job.Id, cancellationToken);
        List<ImportRow> rows;
        IReadOnlyList<ImportIssue> issues = [];
        try
        {
            var template = await _templates.FindAsync(job.TemplateKey, job.TemplateVersion, cancellationToken);
            if (template is null)
            {
                await StopAsync(TemplateMissing(job));
                return;
            }
            var rules = await RulesAsync(template, cancellationToken);
            // Converted again from the raw text: rules may have changed since the upload, and the conversion is the same function.
            rows = stored.Select(r => ImportStager.Restage(template, r.Number, OfTemplate(template, r.Raw), rules, _reader)).ToList();

            var clean = rows.Where(r => !r.HasErrors).ToList();
            if (clean.Count > 0)
            {
                issues = [.. (await Target(template.Target).ValidateAsync(new(job, template), clean, cancellationToken)).Select(NotApproved)];
                rows = AttachIssues(rows, issues);
            }
            // What a person approved holds as long as the values it was approved for do.
            var moved = rows.Where((r, i) => !SameValues(r, stored[i])).Select(r => r.Number).ToHashSet();
            rows = [.. rows.Select((r, i) => moved.Contains(r.Number) ? r : r with { Issues = Approved(r.Issues, stored[i].Issues) })];
            if (moved.Count == 0)
                issues = Approved(issues, job.JobIssues);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Left as it was, the job would be taken again after every lease and no person could correct or discard it.
            _logger.LogError(ex, "Import job {JobId} could not be validated.", job.Id);
            await StopAsync(new(0, null, ImportIssueSeverity.Error, ImportIssueCodes.ValidationFailed, "The validation failed. The host log has the cause."));
            return;
        }

        Task<bool> StopAsync(ImportIssue why) => _store.TryUpdateAsync(
            Next(job, ImportJobState.Validated) with { JobIssues = [.. OfLayout(job.JobIssues), why] }, job.Version, null, cancellationToken);

        var validated = Next(job, ImportJobState.Validated) with
        {
            ErrorRowCount = rows.Count(r => r.HasErrors),
            JobIssues = [.. OfLayout(job.JobIssues), .. issues.Where(i => i.Row <= 0)],
        };
        // Only what this validation changed: most rows come out as they were staged, and a store writes them one by one.
        var changed = rows.Where((r, i) => !SaysTheSame(r, stored[i])).ToList();
        if (!await _store.TryUpdateAsync(validated, job.Version, changed, cancellationToken))
            _logger.LogInformation("Import job {JobId} changed while it was validated; the next worker validates it again.", job.Id);
    }

    private async Task CommitClaimedAsync(ImportJob job, CancellationToken cancellationToken)
    {
        var rows = await _store.RowsAsync(job.Id, cancellationToken);
        var committed = Next(job, ImportJobState.Committed) with { CommittedAt = _time.GetUtcNow(), JobIssues = [.. ApprovedOf(job)] };

        ImportWorkOutcome outcome;
        try
        {
            var template = await _templates.FindAsync(job.TemplateKey, job.TemplateVersion, cancellationToken);
            outcome = template is null
                ? new(ImportWorkResult.Refused, [TemplateMissing(job)])
                : await _committer.CommitAsync(job, committed, job.ExcludeErrorRows ? [.. rows.Where(r => !r.HasErrors)] : rows,
                    Target(template.Target), new(job, template), cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)   // a timeout of the target's own is a failure too
        {
            _logger.LogError(ex, "Import job {JobId} failed to commit; it is back to validated.", job.Id);
            outcome = new(ImportWorkResult.Refused, [new(0, null, ImportIssueSeverity.Error, ImportIssueCodes.Failed, "The commit failed; nothing was written. The host log has the cause.")]);
        }

        if (outcome.Result != ImportWorkResult.Refused)
            return;

        var touched = outcome.Issues.Where(i => i.Row > 0).Select(i => i.Row).ToHashSet();
        var merged = AttachIssues(rows, [.. outcome.Issues.Select(NotApproved)]);
        var back = Next(job, ImportJobState.Validated) with
        {
            CommittedBy = null,
            ExcludeErrorRows = false,
            JobIssues = [.. job.JobIssues, .. outcome.Issues.Where(i => i.Row <= 0).Select(NotApproved)],
            ErrorRowCount = merged.Count(r => r.HasErrors),
        };
        await _store.TryUpdateAsync(back, job.Version, merged.Where(r => touched.Contains(r.Number)).ToList(), cancellationToken);
    }

    private async Task RevertClaimedAsync(ImportJob job, CancellationToken cancellationToken)
    {
        var effects = await _store.EffectsAsync(job.Id, cancellationToken);
        var reverted = Next(job, ImportJobState.Reverted) with { RevertedAt = _time.GetUtcNow(), JobIssues = [.. ApprovedOf(job)] };

        ImportWorkOutcome outcome;
        try
        {
            // By the name the job kept: its template may be gone since, and what was committed can still be undone.
            var target = job.Target ?? (await TemplateOfAsync(job, cancellationToken)).Target;
            outcome = await _committer.RevertAsync(job, reverted, effects, Target(target), cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Import job {JobId} failed to revert; it is back to committed.", job.Id);
            outcome = new(ImportWorkResult.Refused, [new(0, null, ImportIssueSeverity.Error, ImportIssueCodes.Failed, "The revert failed; nothing was undone. The host log has the cause.")]);
        }

        if (outcome.Result != ImportWorkResult.Refused)
            return;

        var back = Next(job, ImportJobState.Committed) with { RevertedBy = null, JobIssues = [.. ApprovedOf(job), .. outcome.Issues.Select(NotApproved)] };
        await _store.TryUpdateAsync(back, job.Version, null, cancellationToken);
    }

    private async Task<ImportRequestResult> RequestAsync(
        string jobId, ImportJobRequest request, Func<ImportJob, ImportJob> stamp, IReadOnlyList<ImportRow>? rows,
        CancellationToken cancellationToken, ImportJob? read = null)
    {
        var job = read ?? await _store.FindAsync(jobId, cancellationToken);
        if (job is null)
            return new(null, null);

        var (next, refusal) = ImportJobTransitions.Apply(job, request);
        if (next is null)
            return new(job, refusal);

        // A new attempt clears what the last failed one left; the header's issues stay.
        var changed = stamp(Next(job, next.Value) with { JobIssues = WithoutWorkIssues(job.JobIssues) });
        return await _store.TryUpdateAsync(changed, job.Version, rows, cancellationToken)
            ? new(changed, null)
            : new(await _store.FindAsync(jobId, cancellationToken) ?? job, ImportRefusalCodes.Stale);
    }

    // What a validation says is said anew by the next one; what was read from the header stays with the layout.
    private static IEnumerable<ImportIssue> OfLayout(IReadOnlyList<ImportIssue> issues) => issues.Where(i => ImportIssueCodes.IsOfLayout(i.Code));

    private static ImportIssue TemplateMissing(ImportJob job) => new(0, null, ImportIssueSeverity.Error, ImportIssueCodes.TemplateMissing,
        $"The template '{job.TemplateKey}'{(job.TemplateVersion is { } v ? $" version '{v}'" : "")} is not there any more.");

    private static List<ImportIssue> WithoutWorkIssues(IReadOnlyList<ImportIssue> issues) =>
        issues.Where(i => i.Code is not (ImportIssueCodes.Failed or ImportIssueCodes.ChangedSinceCommit)).ToList();

    private static ImportJob Next(ImportJob job, ImportJobState state) =>
        job with { State = state, Version = job.Version + 1, LeaseOwner = null, LeaseUntil = null };

    /// <summary>The stored text of the columns the template has: one it lost since the upload is passed over.</summary>
    private static Dictionary<string, string?> OfTemplate(ImportTemplate template, IReadOnlyDictionary<string, string?> raw) =>
        raw.Where(kv => template.Columns.Any(c => string.Equals(c.Key, kv.Key, StringComparison.OrdinalIgnoreCase)))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

    // What was let through on the way to the commit is part of what happened to the job, and stays with it.
    private static IEnumerable<ImportIssue> ApprovedOf(ImportJob job) => job.JobIssues.Where(i => i.Approval is not null);

    private static ImportIssue NotApproved(ImportIssue issue) => issue.Approval is null ? issue : issue with { Approval = null };

    // The issues with the approvals given to those that said the same before; an issue that may not be approved any more loses its.
    private static IReadOnlyList<ImportIssue> Approved(IReadOnlyList<ImportIssue> issues, IReadOnlyList<ImportIssue> before)
    {
        var approved = before.Where(b => b.Approval is not null).ToList();
        return approved.Count == 0 ? issues
            : [.. issues.Select(i => i.Approvable && approved.Find(i.SaysWhat) is { } b ? i with { Approval = b.Approval } : i)];
    }

    private static bool SaysTheSame(ImportRow a, ImportRow b) => a.Issues.SequenceEqual(b.Issues) && SameValues(a, b);

    private static bool SameValues(ImportRow a, ImportRow b) =>
        a.Values.Count == b.Values.Count
        && a.Values.All(v => b.Values.TryGetValue(v.Key, out var other) && Equals(v.Value, other));

    private static List<ImportRow> AttachIssues(IReadOnlyList<ImportRow> rows, IReadOnlyList<ImportIssue> issues)
    {
        var byRow = issues.Where(i => i.Row > 0).ToLookup(i => i.Row);
        return rows.Select(r => byRow[r.Number].Any() ? r with { Issues = [.. r.Issues, .. byRow[r.Number]] } : r).ToList();
    }

    /// <summary>
    /// The limits a reader applies while it builds the table for <paramref name="templateKey"/> — the same ones
    /// <see cref="StageCsvAsync"/> uses — so a reader in another package (a spreadsheet reader) stops at a limit instead of after it.
    /// </summary>
    /// <param name="templateKey">The template.</param>
    /// <exception cref="ArgumentException">There is no template <paramref name="templateKey"/>, as far as is known without asking an
    /// <see cref="IImportTemplateSource"/>.</exception>
    public ImportReadLimits LimitsFor(string templateKey)
    {
        var declared = _templates.Declared(templateKey);
        if (declared is null && !_templates.HasSource)
            throw NoTemplate(templateKey);
        // Room for the rows above the data, wherever the headers turn out to be; staging counts the data rows themselves.
        return new(_options.MaxRows + Math.Max(declared?.HeaderRow ?? 1, ImportStager.HeaderSearchRows), _options.MaxInputChars, _options.MaxColumns);
    }

    private static ArgumentException NoTemplate(string templateKey) => new($"There is no import template '{templateKey}'.", nameof(templateKey));

    private async Task<ImportTemplate> TemplateOfAsync(ImportJob job, CancellationToken cancellationToken) =>
        await _templates.FindAsync(job.TemplateKey, job.TemplateVersion, cancellationToken)
        ?? throw new InvalidOperationException(TemplateMissing(job).Message);

    private IImportTarget Target(string key) =>
        _targets.LastOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"No import target '{key}' is registered.");

    private async Task<IReadOnlyList<ImportValueRule>> RulesAsync(ImportTemplate template, CancellationToken cancellationToken) =>
        _rules is null ? [] : await _rules.RulesAsync(template.Key, cancellationToken);
}

/// <summary>What a reader may take from an input for one template.</summary>
/// <param name="MaxRows">The most rows, the header rows included.</param>
/// <param name="MaxChars">The most characters of text — a reader of a binary format reads it as bytes of the file, and of what it unpacks to.</param>
/// <param name="MaxColumns">The most cells in one row.</param>
public sealed record ImportReadLimits(int MaxRows, long MaxChars, int MaxColumns);
