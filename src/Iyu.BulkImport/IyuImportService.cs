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
        IImportRuleSource? rules = null)
    {
        _store = store;
        _committer = committer;
        _targets = targets;
        _rules = rules;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Stages <paramref name="table"/> against the template and queues its validation. The job is returned in
    /// <see cref="ImportJobState.Validating"/>; its conversion issues are already on its rows.
    /// </summary>
    /// <param name="templateKey">A declared template.</param>
    /// <param name="table">The cells, row by row.</param>
    /// <param name="source">The input's name, for a person (a file name); null for none.</param>
    /// <param name="userId">Who uploaded it; null when the host does not say.</param>
    /// <param name="cancellationToken">Cancels the staging.</param>
    /// <exception cref="ArgumentException">No template is declared under <paramref name="templateKey"/>.</exception>
    /// <exception cref="ImportInputException">The table has more rows than <see cref="IyuBulkImportOptions.MaxRows"/>, or a row more
    /// cells than <see cref="IyuBulkImportOptions.MaxColumns"/>. A reader that builds the table bounds its own input before this.</exception>
    public async Task<ImportJob> StageAsync(
        string templateKey, IReadOnlyList<IReadOnlyList<string?>> table, string? source = null, string? userId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        var template = Template(templateKey);
        if (table.Count - template.HeaderRow > _options.MaxRows)
            throw new ImportInputException(ImportInputException.TooManyRows, $"The input has more than {_options.MaxRows} data rows.");
        if (table.Any(r => r.Count > _options.MaxColumns))
            throw new ImportInputException(ImportInputException.TooLarge, $"A row has more than {_options.MaxColumns} cells.");

        var staged = ImportStager.Stage(template, table, await RulesAsync(template, cancellationToken));
        var job = new ImportJob(Guid.NewGuid().ToString("N"), template.Key, ImportJobState.Validating, 1)
        {
            CreatedBy = userId,
            CreatedAt = _time.GetUtcNow(),
            Source = source,
            RowCount = staged.Rows.Count,
            ErrorRowCount = staged.Rows.Count(r => r.HasErrors),
            JobIssues = staged.InputIssues,
        };
        await _store.AddAsync(job, staged.Rows, cancellationToken);
        return job;
    }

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

    /// <summary>Queues the commit. Refused unless the job is validated with no error.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="userId">Who commits it.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<ImportRequestResult> CommitAsync(string jobId, string? userId = null, CancellationToken cancellationToken = default) =>
        RequestAsync(jobId, ImportJobRequest.Commit, job => job with { CommittedBy = userId }, null, cancellationToken);

    /// <summary>Queues the revert. Refused unless the job is committed — in particular while its commit is still running.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="userId">Who reverts it.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<ImportRequestResult> RevertAsync(string jobId, string? userId = null, CancellationToken cancellationToken = default) =>
        RequestAsync(jobId, ImportJobRequest.Revert, job => job with { RevertedBy = userId }, null, cancellationToken);

    /// <summary>Throws a validated job away. Refused once it is committed.</summary>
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
        var template = Template(job.TemplateKey);
        var rows = await _store.RowsAsync(jobId, cancellationToken);
        var row = rows.FirstOrDefault(r => r.Number == rowNumber)
            ?? throw new ArgumentException($"The job has no row {rowNumber}.", nameof(rowNumber));

        var merged = new Dictionary<string, string?>(row.Raw, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in raw)
            merged[key] = value;
        var restaged = ImportStager.Restage(template, rowNumber, merged, await RulesAsync(template, cancellationToken));
        return await RequestAsync(jobId, ImportJobRequest.EditRow, j => j, [restaged], cancellationToken, job);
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
        var template = Template(job.TemplateKey);
        var rules = await RulesAsync(template, cancellationToken);
        // Converted again from the raw text: rules may have changed since the upload, and the conversion is the same function.
        var rows = (await _store.RowsAsync(job.Id, cancellationToken)).Select(r => ImportStager.Restage(template, r.Number, r.Raw, rules)).ToList();

        var clean = rows.Where(r => !r.HasErrors).ToList();
        if (clean.Count > 0)
        {
            var issues = await Target(template).ValidateAsync(new(job, template), clean, cancellationToken);
            rows = AttachIssues(rows, issues);
        }

        var validated = Next(job, ImportJobState.Validated) with
        {
            ErrorRowCount = rows.Count(r => r.HasErrors),
            JobIssues = WithoutWorkIssues(job.JobIssues),
        };
        if (!await _store.TryUpdateAsync(validated, job.Version, rows, cancellationToken))
            _logger.LogInformation("Import job {JobId} changed while it was validated; the next worker validates it again.", job.Id);
    }

    private async Task CommitClaimedAsync(ImportJob job, CancellationToken cancellationToken)
    {
        var template = Template(job.TemplateKey);
        var rows = await _store.RowsAsync(job.Id, cancellationToken);
        var committed = Next(job, ImportJobState.Committed) with { CommittedAt = _time.GetUtcNow(), JobIssues = [] };

        ImportWorkOutcome outcome;
        try
        {
            outcome = await _committer.CommitAsync(job, committed, rows, Target(template), new(job, template), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Import job {JobId} failed to commit; it is back to validated.", job.Id);
            outcome = new(ImportWorkResult.Refused, [new(0, null, ImportIssueSeverity.Error, ImportIssueCodes.Failed, "The commit failed; nothing was written. The host log has the cause.")]);
        }

        if (outcome.Result != ImportWorkResult.Refused)
            return;

        var touched = outcome.Issues.Where(i => i.Row > 0).Select(i => i.Row).ToHashSet();
        var merged = AttachIssues(rows, outcome.Issues);
        var back = Next(job, ImportJobState.Validated) with
        {
            CommittedBy = null,
            JobIssues = [.. job.JobIssues, .. outcome.Issues.Where(i => i.Row <= 0)],
            ErrorRowCount = merged.Count(r => r.HasErrors),
        };
        await _store.TryUpdateAsync(back, job.Version, merged.Where(r => touched.Contains(r.Number)).ToList(), cancellationToken);
    }

    private async Task RevertClaimedAsync(ImportJob job, CancellationToken cancellationToken)
    {
        var effects = await _store.EffectsAsync(job.Id, cancellationToken);
        var reverted = Next(job, ImportJobState.Reverted) with { RevertedAt = _time.GetUtcNow(), JobIssues = [] };

        ImportWorkOutcome outcome;
        try
        {
            outcome = await _committer.RevertAsync(job, reverted, effects, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Import job {JobId} failed to revert; it is back to committed.", job.Id);
            outcome = new(ImportWorkResult.Refused, [new(0, null, ImportIssueSeverity.Error, ImportIssueCodes.Failed, "The revert failed; nothing was undone. The host log has the cause.")]);
        }

        if (outcome.Result != ImportWorkResult.Refused)
            return;

        var back = Next(job, ImportJobState.Committed) with { RevertedBy = null, JobIssues = outcome.Issues };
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

    private static List<ImportIssue> WithoutWorkIssues(IReadOnlyList<ImportIssue> issues) =>
        issues.Where(i => i.Code is not (ImportIssueCodes.Failed or ImportIssueCodes.ChangedSinceCommit)).ToList();

    private static ImportJob Next(ImportJob job, ImportJobState state) =>
        job with { State = state, Version = job.Version + 1, LeaseOwner = null, LeaseUntil = null };

    private static List<ImportRow> AttachIssues(IReadOnlyList<ImportRow> rows, IReadOnlyList<ImportIssue> issues)
    {
        var byRow = issues.Where(i => i.Row > 0).ToLookup(i => i.Row);
        return rows.Select(r => byRow[r.Number].Any() ? r with { Issues = [.. r.Issues, .. byRow[r.Number]] } : r).ToList();
    }

    /// <summary>
    /// The limits a reader applies while it builds the table for <paramref name="templateKey"/> — the same ones
    /// <see cref="StageCsvAsync"/> uses — so a reader in another package (a spreadsheet reader) stops at a limit instead of after it.
    /// </summary>
    /// <param name="templateKey">A declared template.</param>
    /// <exception cref="ArgumentException">No template is declared under <paramref name="templateKey"/>.</exception>
    public ImportReadLimits LimitsFor(string templateKey) =>
        new(_options.MaxRows + Template(templateKey).HeaderRow, _options.MaxInputChars, _options.MaxColumns);

    private ImportTemplate Template(string templateKey) =>
        _options.Templates.FirstOrDefault(t => string.Equals(t.Key, templateKey, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"No import template '{templateKey}' is declared.", nameof(templateKey));

    private IImportTarget Target(ImportTemplate template) =>
        _targets.LastOrDefault(t => string.Equals(t.Key, template.Target, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"No import target '{template.Target}' is registered for template '{template.Key}'.");

    private async Task<IReadOnlyList<ImportValueRule>> RulesAsync(ImportTemplate template, CancellationToken cancellationToken) =>
        _rules is null ? [] : await _rules.RulesAsync(template.Key, cancellationToken);
}

/// <summary>What a reader may take from an input for one template.</summary>
/// <param name="MaxRows">The most rows, the header rows included.</param>
/// <param name="MaxChars">The most characters of text — a reader of a binary format reads it as bytes of the file, and of what it unpacks to.</param>
/// <param name="MaxColumns">The most cells in one row.</param>
public sealed record ImportReadLimits(int MaxRows, long MaxChars, int MaxColumns);
