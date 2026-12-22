namespace Iyu.BulkImport;

/// <summary>
/// Where a job is. The three «-ing» states are the queue: a worker takes a job in one of them, does the work, and moves it on.
/// </summary>
public enum ImportJobState
{
    /// <summary>Staged; the target's validation is queued.</summary>
    Validating,

    /// <summary>Validated. A person reads the issues, fixes rows, and commits when no row has an error.</summary>
    Validated,

    /// <summary>The commit is queued or running.</summary>
    Committing,

    /// <summary>Written. The job can be reverted.</summary>
    Committed,

    /// <summary>The revert is queued or running.</summary>
    Reverting,

    /// <summary>Reverted — everything the commit wrote is undone. Final.</summary>
    Reverted,

    /// <summary>Thrown away before a commit. Final.</summary>
    Discarded,

    /// <summary>
    /// Waits for a person to say where the headers are and which column of the input is which: no row links every required column.
    /// It has no rows yet; <see cref="IyuImportService.MapAsync"/> moves it on.
    /// </summary>
    Mapping,
}

/// <summary>What a person asks of a job.</summary>
public enum ImportJobRequest
{
    /// <summary>Write the rows. Refused while a row has an error.</summary>
    Commit,

    /// <summary>Write the rows without an error and leave the others out.</summary>
    CommitWithoutErrorRows,

    /// <summary>Undo what the commit wrote.</summary>
    Revert,

    /// <summary>Change a row's text (and validate again).</summary>
    EditRow,

    /// <summary>Throw the job away before a commit.</summary>
    Discard,

    /// <summary>Validate again as it stands — the value rules or the application's data changed.</summary>
    Validate,

    /// <summary>Read the input again with other headers or columns.</summary>
    Map,

    /// <summary>Let issues through with a reason, or take that back.</summary>
    Approve,
}

/// <summary>The codes a refused request carries — each one a conflict with the job's state (HTTP 409).</summary>
public static class ImportRefusalCodes
{
    /// <summary>The job is being validated; ask again when it is <see cref="ImportJobState.Validated"/>.</summary>
    public const string Validating = "validating";

    /// <summary>The job waits for its columns to be linked (<see cref="ImportJobState.Mapping"/>).</summary>
    public const string Mapping = "mapping";

    /// <summary>Some rows (or the input) have errors — or, leaving the wrong rows out, every row has.</summary>
    public const string HasErrors = "has_errors";

    /// <summary>The commit is queued or running.</summary>
    public const string Committing = "committing";

    /// <summary>The job is committed; only a revert is possible.</summary>
    public const string Committed = "committed";

    /// <summary>The job was never committed, so there is nothing to revert.</summary>
    public const string NotCommitted = "not_committed";

    /// <summary>The revert is queued or running.</summary>
    public const string Reverting = "reverting";

    /// <summary>The job is reverted or discarded; nothing more happens to it.</summary>
    public const string Finished = "finished";

    /// <summary>Someone else changed the job between the read and the write; read it again.</summary>
    public const string Stale = "stale";

    /// <summary>An issue is not one the target lets a person approve (<see cref="ImportIssue.Approvable"/>).</summary>
    public const string NotApprovable = "not_approvable";
}

/// <summary>A job: one input staged against one template, and what has happened to it.</summary>
/// <param name="Id">The job's id.</param>
/// <param name="TemplateKey">The template the input was staged against.</param>
/// <param name="State">Where the job is.</param>
/// <param name="Version">Bumped by every change; a store writes a change only over the version it was read at.</param>
public sealed record ImportJob(string Id, string TemplateKey, ImportJobState State, long Version)
{
    /// <summary>The version of the template the input was staged against (<see cref="ImportTemplate.Version"/>); the job keeps to it.</summary>
    public string? TemplateVersion { get; init; }

    /// <summary>The <see cref="IImportTarget.Key"/> its rows are written through; null on a job stored before this was kept.</summary>
    public string? Target { get; init; }

    /// <summary>Where the headers and the columns are in the input; null on a job stored before this was kept.</summary>
    public ImportLayout? Layout { get; init; }

    /// <summary>Whether the commit leaves out the rows with an error. Set by the request and cleared when the commit is refused.</summary>
    public bool ExcludeErrorRows { get; init; }

    /// <summary>The rows the commit left out: the ones that still have an error (<see cref="ImportRow.HasErrors"/>).</summary>
    public int ExcludedRowCount => ExcludeErrorRows ? ErrorRowCount : 0;

    /// <summary>Who uploaded the input; null when the host did not say.</summary>
    public string? CreatedBy { get; init; }

    /// <summary>When it was staged.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The name of the input (a file name), for a person to recognise the job by.</summary>
    public string? Source { get; init; }

    /// <summary>The number of data rows.</summary>
    public int RowCount { get; init; }

    /// <summary>The rows with an error that nobody approved.</summary>
    public int ErrorRowCount { get; init; }

    /// <summary>The issues of the input as a whole — its header, and the last commit or revert that failed.</summary>
    public IReadOnlyList<ImportIssue> JobIssues { get; init; } = [];

    /// <summary>Whether a person approved this very issue of the input as a whole (row 0), as <see cref="ImportRow.IsApproved"/> does for a row's.</summary>
    /// <param name="issue">The issue as the target finds it now.</param>
    public bool IsApproved(ImportIssue issue) => JobIssues.Any(i => i.Approval is not null && i.SaysWhat(issue));

    /// <summary>Who committed it, and when.</summary>
    public string? CommittedBy { get; init; }

    /// <inheritdoc cref="CommittedBy"/>
    public DateTimeOffset? CommittedAt { get; init; }

    /// <summary>Who reverted it, and when.</summary>
    public string? RevertedBy { get; init; }

    /// <inheritdoc cref="RevertedBy"/>
    public DateTimeOffset? RevertedAt { get; init; }

    /// <summary>The worker that holds the job while it works on it, and until when. A lease that ran out is taken over.</summary>
    public string? LeaseOwner { get; init; }

    /// <inheritdoc cref="LeaseOwner"/>
    public DateTimeOffset? LeaseUntil { get; init; }

    /// <summary>
    /// Whether the job can be committed as it stands: validated, no row has an error, and the input has none. A failed commit's
    /// issue (<see cref="ImportIssueCodes.Failed"/>) does not count — it reports the last attempt and is cleared by the next one.
    /// </summary>
    public bool CanCommit => ErrorRowCount == 0 && InputCanCommit;

    /// <summary>Whether the rows without an error can be committed and the others left out: <see cref="CanCommit"/>, with at least one row clean.</summary>
    public bool CanCommitWithoutErrorRows => ErrorRowCount < RowCount && InputCanCommit;

    private bool InputCanCommit => State == ImportJobState.Validated
        && !JobIssues.Any(i => i.Blocks && i.Code is not (ImportIssueCodes.Failed or ImportIssueCodes.ChangedSinceCommit));
}

/// <summary>
/// The job's state machine, in one place: what a request does to a job in each state, and why it is refused. The worker's moves
/// (validated, committed, reverted, or back after a failure) are in <see cref="IyuImportService"/>.
/// </summary>
public static class ImportJobTransitions
{
    /// <summary>The state <paramref name="request"/> moves a job to, or the refusal code.</summary>
    /// <param name="job">The job as read.</param>
    /// <param name="request">What is asked.</param>
    public static (ImportJobState? Next, string? Refusal) Apply(ImportJob job, ImportJobRequest request)
    {
        ArgumentNullException.ThrowIfNull(job);
        var busy = Busy(job.State);
        return request switch
        {
            ImportJobRequest.Commit or ImportJobRequest.CommitWithoutErrorRows => job.State switch
            {
                ImportJobState.Validated => (request == ImportJobRequest.Commit ? job.CanCommit : job.CanCommitWithoutErrorRows) ? (ImportJobState.Committing, null) : (null, ImportRefusalCodes.HasErrors),
                ImportJobState.Committed => (null, ImportRefusalCodes.Committed),
                _ => (null, busy),
            },
            ImportJobRequest.Revert => job.State switch
            {
                ImportJobState.Committed => (ImportJobState.Reverting, null),
                ImportJobState.Validated => (null, ImportRefusalCodes.NotCommitted),
                _ => (null, busy),
            },
            ImportJobRequest.EditRow or ImportJobRequest.Validate => job.State switch
            {
                ImportJobState.Validated => (ImportJobState.Validating, null),
                _ => (null, busy),
            },
            ImportJobRequest.Approve => job.State switch
            {
                ImportJobState.Validated => (ImportJobState.Validated, null),
                _ => (null, busy),
            },
            ImportJobRequest.Discard or ImportJobRequest.Map => job.State switch
            {
                ImportJobState.Validated or ImportJobState.Mapping =>
                    (request == ImportJobRequest.Map ? ImportJobState.Validating : ImportJobState.Discarded, null),
                _ => (null, busy),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };
    }

    /// <summary>Whether a worker has something to do with a job in <paramref name="state"/>.</summary>
    /// <param name="state">The state.</param>
    public static bool IsQueued(ImportJobState state) =>
        state is ImportJobState.Validating or ImportJobState.Committing or ImportJobState.Reverting;

    private static string Busy(ImportJobState state) => state switch
    {
        ImportJobState.Mapping => ImportRefusalCodes.Mapping,
        ImportJobState.Validating => ImportRefusalCodes.Validating,
        ImportJobState.Committing => ImportRefusalCodes.Committing,
        ImportJobState.Committed => ImportRefusalCodes.Committed,
        ImportJobState.Reverting => ImportRefusalCodes.Reverting,
        ImportJobState.Validated => ImportRefusalCodes.NotCommitted,
        _ => ImportRefusalCodes.Finished,
    };
}

/// <summary>The answer to a request: the job as it now stands, or why the request was refused.</summary>
/// <param name="Job">The job after the request, or as read when it was refused; null when there is no such job.</param>
/// <param name="Refusal">Null when the request was accepted; otherwise an <see cref="ImportRefusalCodes"/> code.</param>
public sealed record ImportRequestResult(ImportJob? Job, string? Refusal)
{
    /// <summary>Whether the request was accepted.</summary>
    public bool Accepted => Job is not null && Refusal is null;
}

/// <summary>What a commit did to one row of the application's data — enough to undo it.</summary>
/// <param name="Model">The kind of record (the adapter's name for it — an entity type name).</param>
/// <param name="Key">The record's key, as the adapter writes it.</param>
/// <param name="Action">What the commit did.</param>
public sealed record ImportEffect(string Model, string Key, ImportEffectAction Action)
{
    /// <summary>The values before the commit, by property name, as the adapter writes them (null for <see cref="ImportEffectAction.Created"/>).</summary>
    public string? Before { get; init; }

    /// <summary>The values right after the commit, as the adapter writes them (null for <see cref="ImportEffectAction.Deleted"/>).</summary>
    /// <remarks>A revert compares the record with these when it has no concurrency token — what it changed since is what it refuses.</remarks>
    public string? After { get; init; }

    /// <summary>The record's concurrency token right after the commit, when it has one. A revert finding another token refuses that record.</summary>
    public string? TokenAfter { get; init; }

    /// <summary>The order the commit wrote it in; a revert undoes in the reverse order.</summary>
    public int Sequence { get; init; }
}

/// <summary>What the commit did to a record.</summary>
public enum ImportEffectAction
{
    /// <summary>Added it; a revert deletes it.</summary>
    Created,

    /// <summary>Changed it; a revert puts <see cref="ImportEffect.Before"/> back.</summary>
    Updated,

    /// <summary>Deleted it; a revert adds <see cref="ImportEffect.Before"/> back.</summary>
    Deleted,
}
