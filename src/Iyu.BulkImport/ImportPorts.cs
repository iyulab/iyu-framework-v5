namespace Iyu.BulkImport;

/// <summary>What a target is given besides the rows.</summary>
/// <param name="Job">The job (as the worker holds it).</param>
/// <param name="Template">Its template.</param>
public sealed record ImportTargetContext(ImportJob Job, ImportTemplate Template);

/// <summary>What a target is given when a revert asks it.</summary>
/// <param name="Job">The job (as the worker holds it).</param>
/// <param name="Effects">What its commit wrote, in that order.</param>
public sealed record ImportRevertContext(ImportJob Job, IReadOnlyList<ImportEffect> Effects);

/// <summary>
/// The application's part: what the rows of a template mean in its data. A target validates rows against the data (a code that
/// must exist, a period that must be open) and writes them. It writes through the application's own data access — under the
/// adapter that is the application's <c>DbContext</c>, so entity rules and write policies apply as they do anywhere else — and it
/// neither commits a transaction nor records how to undo what it wrote: the adapter does both.
/// </summary>
public interface IImportTarget
{
    /// <summary>The name templates point at (<see cref="ImportTemplate.Target"/>).</summary>
    string Key { get; }

    /// <summary>
    /// The issues the data finds in the rows. Called with the rows that converted cleanly, after every staging and every edit.
    /// Writes nothing. An issue with row 0 is about the input as a whole and stays on the job until the next validation.
    /// An error a person may let through, or a warning somebody has to have looked at, says so with <see cref="ImportIssue.Approvable"/>. The approval is kept by the import and
    /// found again by what the issue says, so its message should change only when what a person has to judge changes.
    /// </summary>
    /// <param name="context">The job and template.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="cancellationToken">Cancels the validation.</param>
    Task<IReadOnlyList<ImportIssue>> ValidateAsync(
        ImportTargetContext context, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the rows. Called inside the commit's one transaction with every row of the job, none with an error nobody approved — rows
    /// that had one were left out by the request (<see cref="ImportJob.ExcludeErrorRows"/>). A row let through carries the approved
    /// issue (<see cref="ImportRow.IsApproved"/>): a target that checks again here passes over it. An issue of
    /// <see cref="ImportIssueSeverity.Error"/> returned here (the data changed since validation) rolls the whole commit back and
    /// sends the job back to <see cref="ImportJobState.Validated"/> with that issue on its row; so does an exception, with the
    /// message kept in the host log.
    /// </summary>
    /// <param name="context">The job and template.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task<IReadOnlyList<ImportIssue>> WriteAsync(
        ImportTargetContext context, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the commit may still be undone. Called inside the revert's one transaction, before anything is undone: the adapter
    /// checks that the records are as the commit left them, and only the application knows what was built on them since (stock that
    /// was received by the import and has been issued). An issue of <see cref="ImportIssueSeverity.Error"/> refuses the revert and
    /// stays on the job. Writes nothing. By default nothing stands in the way.
    /// </summary>
    /// <param name="context">The job and what its commit wrote.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    Task<IReadOnlyList<ImportIssue>> CheckRevertAsync(ImportRevertContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ImportIssue>>([]);
}

/// <summary>Where jobs, their rows and their effects are kept. The Entity Framework adapter keeps them in the application's tables.</summary>
/// <remarks>
/// Every change is written over the version it was read at: <see cref="TryUpdateAsync"/> and <see cref="ClaimNextAsync"/> change a
/// job only when its stored <see cref="ImportJob.Version"/> is still the one given, so two workers, or a worker and a person,
/// never both win.
/// </remarks>
public interface IImportJobStore
{
    /// <summary>Adds a new job with its rows and the input they were read from.</summary>
    /// <param name="job">The job.</param>
    /// <param name="rows">Its rows; none while its columns are not linked.</param>
    /// <param name="input">The input's cells, row by row, as they came.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task AddAsync(
        ImportJob job, IReadOnlyList<ImportRow> rows, IReadOnlyList<IReadOnlyList<string?>> input, CancellationToken cancellationToken = default);

    /// <summary>The cells <see cref="AddAsync"/> was given, or null when the job (or its input) is not there.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<IReadOnlyList<string?>>?> InputAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>The job, or null.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<ImportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>The job's rows, in row-number order.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<ImportRow>> RowsAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The issues of the jobs <paramref name="query"/> asks for, oldest job first (by <see cref="ImportJob.CreatedAt"/>, then id): the job's
    /// own issues, then its rows' by number, each in the order it is kept. Read as it is consumed, so a caller that stops early has not
    /// paid for the rest.
    /// </summary>
    /// <remarks>
    /// The jobs have to be the right ones (<see cref="ImportIssueQuery.States"/>, <see cref="ImportIssueQuery.TemplateKey"/>,
    /// <see cref="ImportIssueQuery.CreatedBy"/>). The rest of the query may be used to read less; the caller applies it again.
    /// </remarks>
    /// <param name="query">What is asked.</param>
    /// <param name="after">The place to go on after; null from the start.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    IAsyncEnumerable<ImportIssueEntry> IssuesAsync(
        ImportIssueQuery query, ImportIssuePosition? after = null, CancellationToken cancellationToken = default);

    /// <summary>The effects the job's commit recorded, in the order they were written.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<ImportEffect>> EffectsAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes <paramref name="job"/> over the stored job when its version is still <paramref name="expectedVersion"/>, and in the
    /// same write replaces the rows given in <paramref name="rows"/> (matched by number). Returns false, changing nothing, when the
    /// stored version moved on.
    /// </summary>
    /// <param name="job">The job as it is to be stored (its version already the next one).</param>
    /// <param name="expectedVersion">The version it was read at.</param>
    /// <param name="rows">Rows to replace; null or empty for none.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task<bool> TryUpdateAsync(
        ImportJob job, long expectedVersion, IReadOnlyList<ImportRow>? rows = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// As <see cref="TryUpdateAsync"/>, with <paramref name="rows"/> in place of every row the job has.
    /// </summary>
    /// <param name="job">The job as it is to be stored (its version already the next one).</param>
    /// <param name="expectedVersion">The version it was read at.</param>
    /// <param name="rows">All its rows.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task<bool> TryReplaceRowsAsync(
        ImportJob job, long expectedVersion, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the oldest job that waits for a worker — in a queued state (<see cref="ImportJobTransitions.IsQueued"/>) with no
    /// lease or a lease that ran out by <paramref name="now"/> — by writing <paramref name="owner"/> and
    /// <paramref name="leaseUntil"/> on it over the version it was read at, and returns it as stored. Null when there is none.
    /// </summary>
    /// <param name="owner">The worker.</param>
    /// <param name="now">Now.</param>
    /// <param name="leaseUntil">Until when the worker holds it.</param>
    /// <param name="cancellationToken">Cancels the claim.</param>
    Task<ImportJob?> ClaimNextAsync(string owner, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken cancellationToken = default);
}

/// <summary>What a commit or revert came to.</summary>
public enum ImportWorkResult
{
    /// <summary>Done, and the job is stored in its new state.</summary>
    Done,

    /// <summary>Refused for the issues returned; nothing was written.</summary>
    Refused,

    /// <summary>The job moved on under the worker (its lease ran out and another worker took it); nothing was written.</summary>
    Lost,
}

/// <summary>The outcome of a commit or revert.</summary>
/// <param name="Result">What it came to.</param>
/// <param name="Issues">Why it was refused (<see cref="ImportWorkResult.Refused"/>); empty otherwise.</param>
public sealed record ImportWorkOutcome(ImportWorkResult Result, IReadOnlyList<ImportIssue> Issues)
{
    /// <summary>Done.</summary>
    public static ImportWorkOutcome Done { get; } = new(ImportWorkResult.Done, []);

    /// <summary>Lost.</summary>
    public static ImportWorkOutcome Lost { get; } = new(ImportWorkResult.Lost, []);
}

/// <summary>
/// Writes and unwrites in one transaction — the part only a data-access adapter can do. The Entity Framework adapter implements it
/// over the application's <c>DbContext</c>.
/// </summary>
/// <remarks>
/// Each call is all or nothing, and the job's own move is inside it: the writes, the effect record and the job's new state commit
/// together, written over the version the worker claimed. A worker that dies half-way leaves the job in its queued state with the
/// data untouched, and the next worker starts it again.
/// </remarks>
public interface IImportCommitter
{
    /// <summary>
    /// Calls the target's <see cref="IImportTarget.WriteAsync"/>, records what it wrote as <see cref="ImportEffect"/>s, and stores
    /// <paramref name="committed"/> over <paramref name="claimed"/>'s version — or nothing, if the target returns an error or the
    /// version moved on.
    /// </summary>
    /// <param name="claimed">The job as the worker claimed it.</param>
    /// <param name="committed">The job as it is to be stored when the commit succeeds.</param>
    /// <param name="rows">The rows to write.</param>
    /// <param name="target">The target.</param>
    /// <param name="context">The context to give the target.</param>
    /// <param name="cancellationToken">Cancels the commit.</param>
    Task<ImportWorkOutcome> CommitAsync(
        ImportJob claimed, ImportJob committed, IReadOnlyList<ImportRow> rows, IImportTarget target, ImportTargetContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks the target (<see cref="IImportTarget.CheckRevertAsync"/>), undoes the effects in reverse order and stores <paramref name="reverted"/> over <paramref name="claimed"/>'s version — or
    /// nothing, when the target returns an error, when a record was changed by another write since the commit (an issue <see cref="ImportIssueCodes.ChangedSinceCommit"/>
    /// for each) or the version moved on. A revert is never partial.
    /// </summary>
    /// <param name="claimed">The job as the worker claimed it.</param>
    /// <param name="reverted">The job as it is to be stored when the revert succeeds.</param>
    /// <param name="effects">What the commit recorded.</param>
    /// <param name="target">The target.</param>
    /// <param name="cancellationToken">Cancels the revert.</param>
    Task<ImportWorkOutcome> RevertAsync(
        ImportJob claimed, ImportJob reverted, IReadOnlyList<ImportEffect> effects, IImportTarget target, CancellationToken cancellationToken = default);
}

/// <summary>
/// Where templates are kept that people change while the host runs. Optional: without it the templates are the ones declared in code
/// (<see cref="IyuBulkImportOptions.AddTemplate"/>), and one declared in code goes before one of the same key here.
/// </summary>
/// <remarks>
/// A version, once an input was staged against it, has to stay readable and unchanged: the job is validated and committed with it,
/// however many versions came after.
/// </remarks>
public interface IImportTemplateSource
{
    /// <summary>A template, with its <see cref="ImportTemplate.Version"/> set; null when there is none.</summary>
    /// <param name="templateKey">The template.</param>
    /// <param name="version">The version a job was staged against; null for the one new inputs use.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<ImportTemplate?> FindAsync(string templateKey, string? version, CancellationToken cancellationToken = default);
}

/// <summary>Finds a template among the declared ones and those of the <see cref="IImportTemplateSource"/>. Created by dependency injection.</summary>
/// <param name="options">The declared templates.</param>
/// <param name="source">The host's source, when it has one.</param>
public sealed class ImportTemplateCatalog(Microsoft.Extensions.Options.IOptions<IyuBulkImportOptions> options, IImportTemplateSource? source = null)
{
    /// <summary>Whether the host keeps templates outside its code.</summary>
    public bool HasSource => source is not null;

    /// <summary>The template declared in code under <paramref name="templateKey"/>, or null.</summary>
    /// <param name="templateKey">The template.</param>
    public ImportTemplate? Declared(string templateKey) =>
        options.Value.Templates.FirstOrDefault(t => string.Equals(t.Key, templateKey, StringComparison.OrdinalIgnoreCase));

    /// <summary>The template, or null. One declared in code has one version, the running one, whatever <paramref name="version"/> says.</summary>
    /// <param name="templateKey">The template.</param>
    /// <param name="version">The version a job was staged against; null for the one new inputs use.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">The source gave a template without a version, or another one than was asked for.</exception>
    public async Task<ImportTemplate?> FindAsync(string templateKey, string? version, CancellationToken cancellationToken = default)
    {
        if (Declared(templateKey) is { } declared)
            return declared;
        if (source is null)
            return null;
        var found = await source.FindAsync(templateKey, version, cancellationToken);
        if (found is null)
            return null;
        if (string.IsNullOrWhiteSpace(found.Version))
            throw new InvalidOperationException($"The template source gave '{templateKey}' without a version; a job has to remember which one it was staged against.");
        if (version is not null && found.Version != version)
            throw new InvalidOperationException($"The template source gave version '{found.Version}' of '{templateKey}' for version '{version}'.");
        return found;
    }
}

/// <summary>Where the value rules are kept — the application's table, so a person can add one. Optional: without it there are none.</summary>
public interface IImportRuleSource
{
    /// <summary>The value rules of a template.</summary>
    /// <param name="templateKey">The template.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<ImportValueRule>> RulesAsync(string templateKey, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads the written forms the conversion does not know — a date as «2026년 10월 13일», an amount as «₩1,200» or «(1,200)». Optional:
/// without it a cell is read in the forms <see cref="ImportValueKind"/> lists.
/// </summary>
/// <remarks>
/// It rewrites text and does not convert: what it returns goes through the same conversion as any cell, so a column's values keep
/// the type of its <see cref="ImportColumn.Kind"/> and what does not convert is an issue as before. It is asked for every cell
/// that is not empty, after the value rules, at every staging, edit and validation — so it is quick, gives the same answer for
/// the same text and does not throw.
/// </remarks>
public interface IImportValueReader
{
    /// <summary>
    /// The cell in a form the conversion reads (<c>2026-10-13</c>, <c>-1200</c>), or null to leave the text as it is.
    /// </summary>
    /// <param name="template">The template.</param>
    /// <param name="column">The column; its <see cref="ImportColumn.Kind"/> says what the text has to become.</param>
    /// <param name="text">The cell's text, trimmed, after the value rules; never empty.</param>
    string? Read(ImportTemplate template, ImportColumn column, string text);
}
