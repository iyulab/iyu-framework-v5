namespace Iyu.BulkImport;

/// <summary>What a target is given besides the rows.</summary>
/// <param name="Job">The job (as the worker holds it).</param>
/// <param name="Template">Its template.</param>
public sealed record ImportTargetContext(ImportJob Job, ImportTemplate Template);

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
    /// Writes nothing.
    /// </summary>
    /// <param name="context">The job and template.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="cancellationToken">Cancels the validation.</param>
    Task<IReadOnlyList<ImportIssue>> ValidateAsync(
        ImportTargetContext context, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the rows. Called inside the commit's one transaction with every row of the job, none with an error. An issue of
    /// <see cref="ImportIssueSeverity.Error"/> returned here (the data changed since validation) rolls the whole commit back and
    /// sends the job back to <see cref="ImportJobState.Validated"/> with that issue on its row; so does an exception, with the
    /// message kept in the host log.
    /// </summary>
    /// <param name="context">The job and template.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task<IReadOnlyList<ImportIssue>> WriteAsync(
        ImportTargetContext context, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default);
}

/// <summary>Where jobs, their rows and their effects are kept. The Entity Framework adapter keeps them in the application's tables.</summary>
/// <remarks>
/// Every change is written over the version it was read at: <see cref="TryUpdateAsync"/> and <see cref="ClaimNextAsync"/> change a
/// job only when its stored <see cref="ImportJob.Version"/> is still the one given, so two workers, or a worker and a person,
/// never both win.
/// </remarks>
public interface IImportJobStore
{
    /// <summary>Adds a new job with its rows.</summary>
    /// <param name="job">The job.</param>
    /// <param name="rows">Its rows.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task AddAsync(ImportJob job, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default);

    /// <summary>The job, or null.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<ImportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>The job's rows, in row-number order.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<ImportRow>> RowsAsync(string jobId, CancellationToken cancellationToken = default);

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
    /// <param name="rows">The rows.</param>
    /// <param name="target">The target.</param>
    /// <param name="context">The context to give the target.</param>
    /// <param name="cancellationToken">Cancels the commit.</param>
    Task<ImportWorkOutcome> CommitAsync(
        ImportJob claimed, ImportJob committed, IReadOnlyList<ImportRow> rows, IImportTarget target, ImportTargetContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Undoes the effects in reverse order and stores <paramref name="reverted"/> over <paramref name="claimed"/>'s version — or
    /// nothing, when a record was changed by another write since the commit (an issue <see cref="ImportIssueCodes.ChangedSinceCommit"/>
    /// for each) or the version moved on. A revert is never partial.
    /// </summary>
    /// <param name="claimed">The job as the worker claimed it.</param>
    /// <param name="reverted">The job as it is to be stored when the revert succeeds.</param>
    /// <param name="effects">What the commit recorded.</param>
    /// <param name="cancellationToken">Cancels the revert.</param>
    Task<ImportWorkOutcome> RevertAsync(
        ImportJob claimed, ImportJob reverted, IReadOnlyList<ImportEffect> effects, CancellationToken cancellationToken = default);
}

/// <summary>Where the value rules are kept — the application's table, so a person can add one. Optional: without it there are none.</summary>
public interface IImportRuleSource
{
    /// <summary>The value rules of a template.</summary>
    /// <param name="templateKey">The template.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<ImportValueRule>> RulesAsync(string templateKey, CancellationToken cancellationToken = default);
}
