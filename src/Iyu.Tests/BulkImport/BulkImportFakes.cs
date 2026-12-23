using Iyu.BulkImport;

namespace Iyu.Tests.BulkImport;

/// <summary>An in-memory job store that keeps the port's one promise: a change is written only over the version it was read at.</summary>
internal sealed class MemoryJobStore : IImportJobStore
{
    private readonly object _gate = new();

    public Dictionary<string, ImportJob> Jobs { get; } = [];
    public Dictionary<string, List<ImportRow>> Rows { get; } = [];
    public Dictionary<string, List<ImportEffect>> Effects { get; } = [];
    public IReadOnlyList<int> LastRowsWritten { get; private set; } = [];
    public Dictionary<string, IReadOnlyList<IReadOnlyList<string?>>> Inputs { get; } = [];

    public Task AddAsync(ImportJob job, IReadOnlyList<ImportRow> rows, IReadOnlyList<IReadOnlyList<string?>> input, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            Jobs.Add(job.Id, job);
            Rows[job.Id] = [.. rows];
            Inputs[job.Id] = input;
            Effects[job.Id] = [];
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<IReadOnlyList<string?>>?> InputAsync(string jobId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(Inputs.GetValueOrDefault(jobId));
    }

    public Task<bool> TryReplaceRowsAsync(ImportJob job, long expectedVersion, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!TryUpdate(job, expectedVersion))
                return Task.FromResult(false);
            Rows[job.Id] = [.. rows];
            return Task.FromResult(true);
        }
    }

    public Task<ImportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(Jobs.GetValueOrDefault(jobId));
    }

    public Task<IReadOnlyList<ImportRow>> RowsAsync(string jobId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<ImportRow>>(Rows.GetValueOrDefault(jobId)?.OrderBy(r => r.Number).ToList() ?? []);
    }

    public Task<IReadOnlyList<ImportEffect>> EffectsAsync(string jobId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<ImportEffect>>(Effects.GetValueOrDefault(jobId)?.ToList() ?? []);
    }

    public async IAsyncEnumerable<ImportIssueEntry> IssuesAsync(
        ImportIssueQuery query, ImportIssuePosition? after = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        var entries = Jobs.Values.Where(j => query.States.Contains(j.State)).OrderBy(j => j.CreatedAt).ThenBy(j => j.Id, StringComparer.Ordinal)
            .SelectMany(j => j.JobIssues.Select((x, i) => new ImportIssueEntry(j, x, null, new(j.CreatedAt, j.Id, 0, i)))
                .Concat(Rows[j.Id].SelectMany(r => r.Issues.Select((x, i) => new ImportIssueEntry(j, x, r.Raw, new(j.CreatedAt, j.Id, r.Number, i))))))
            .ToList();
        foreach (var entry in entries.Skip(after is null ? 0 : entries.FindIndex(e => e.Position == after) + 1))
            yield return entry;
    }

    public Task<bool> TryUpdateAsync(ImportJob job, long expectedVersion, IReadOnlyList<ImportRow>? rows = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(TryUpdate(job, expectedVersion, rows));
    }

    public bool TryUpdate(ImportJob job, long expectedVersion, IReadOnlyList<ImportRow>? rows = null)
    {
        lock (_gate)
        {
            if (!Jobs.TryGetValue(job.Id, out var stored) || stored.Version != expectedVersion)
                return false;
            Jobs[job.Id] = job;
            LastRowsWritten = rows?.Select(r => r.Number).ToList() ?? [];
            foreach (var row in rows ?? [])
            {
                var list = Rows[job.Id];
                list[list.FindIndex(r => r.Number == row.Number)] = row;
            }
            return true;
        }
    }

    public Task<ImportJob?> ClaimNextAsync(string owner, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var job = Jobs.Values
                .Where(j => ImportJobTransitions.IsQueued(j.State) && (j.LeaseUntil is null || j.LeaseUntil <= now))
                .OrderBy(j => j.CreatedAt)
                .FirstOrDefault();
            if (job is null)
                return Task.FromResult<ImportJob?>(null);
            var claimed = job with { LeaseOwner = owner, LeaseUntil = leaseUntil, Version = job.Version + 1 };
            Jobs[job.Id] = claimed;
            return Task.FromResult<ImportJob?>(claimed);
        }
    }
}

/// <summary>
/// The application's data as a dictionary of records — key → (value, token) — and a committer over it that keeps the port's promises:
/// all or nothing, the job's move inside, a revert refused when a record moved on since the commit.
/// </summary>
internal sealed class MemoryData
{
    public Dictionary<string, (string Value, int Token)> Records { get; } = [];
    public List<ImportEffect>? Recording { get; set; }

    public void Put(string key, string value)
    {
        var token = Records.TryGetValue(key, out var old) ? old.Token + 1 : 1;
        Recording?.Add(new("Record", key, old.Value is null ? ImportEffectAction.Created : ImportEffectAction.Updated)
        {
            Before = old.Value,
            TokenAfter = token.ToString(),
            Sequence = Recording.Count,
        });
        Records[key] = (value, token);
    }
}

internal sealed class MemoryCommitter(MemoryJobStore store, MemoryData data) : IImportCommitter
{
    public async Task<ImportWorkOutcome> CommitAsync(
        ImportJob claimed, ImportJob committed, IReadOnlyList<ImportRow> rows, IImportTarget target, ImportTargetContext context,
        CancellationToken cancellationToken = default)
    {
        var snapshot = new Dictionary<string, (string, int)>(data.Records);
        data.Recording = [];
        try
        {
            var issues = await target.WriteAsync(context, rows, cancellationToken);
            if (issues.Any(i => i.Severity == ImportIssueSeverity.Error))
            {
                Restore(snapshot);
                return new(ImportWorkResult.Refused, issues);
            }
            if (!store.TryUpdate(committed, claimed.Version))
            {
                Restore(snapshot);
                return ImportWorkOutcome.Lost;
            }
            store.Effects[claimed.Id] = data.Recording;
            return ImportWorkOutcome.Done;
        }
        catch
        {
            Restore(snapshot);
            throw;
        }
        finally
        {
            data.Recording = null;
        }
    }

    public async Task<ImportWorkOutcome> RevertAsync(
        ImportJob claimed, ImportJob reverted, IReadOnlyList<ImportEffect> effects, IImportTarget target, CancellationToken cancellationToken = default)
    {
        var objections = await target.CheckRevertAsync(new(claimed, effects), cancellationToken);
        if (objections.Any(i => i.Severity == ImportIssueSeverity.Error))
            return new(ImportWorkResult.Refused, objections);
        var moved = effects
            .Where(e => !data.Records.TryGetValue(e.Key, out var now) || now.Token.ToString() != e.TokenAfter)
            .Select(e => new ImportIssue(0, null, ImportIssueSeverity.Error, ImportIssueCodes.ChangedSinceCommit, $"{e.Key} changed since the commit."))
            .ToList();
        if (moved.Count > 0)
            return new(ImportWorkResult.Refused, moved);

        var snapshot = new Dictionary<string, (string, int)>(data.Records);
        foreach (var effect in effects.OrderByDescending(e => e.Sequence))
        {
            if (effect.Action == ImportEffectAction.Created)
                data.Records.Remove(effect.Key);
            else
                data.Records[effect.Key] = (effect.Before!, data.Records[effect.Key].Token + 1);
        }
        if (!store.TryUpdate(reverted, claimed.Version))
        {
            Restore(snapshot);
            return ImportWorkOutcome.Lost;
        }
        return ImportWorkOutcome.Done;
    }

    private void Restore(Dictionary<string, (string, int)> snapshot)
    {
        data.Records.Clear();
        foreach (var (k, v) in snapshot)
            data.Records[k] = v;
    }
}

/// <summary>A target that writes «code → name» records and knows one forbidden code.</summary>
internal sealed class ItemTarget(MemoryData data) : IImportTarget
{
    public string Key => "items";
    public string? ForbiddenCode { get; set; }
    public bool ForbiddenIsApprovable { get; set; }
    public string ForbiddenMessage { get; set; } = "This code cannot be imported.";
    public ImportApproval? SelfApproval { get; set; }
    public string? FailOnWriteCode { get; set; }
    public Exception? Throw { get; set; }
    public ImportIssue? Validation { get; set; }
    public Exception? ThrowOnValidate { get; set; }
    public ImportIssue? Writing { get; set; }
    public ImportIssue? Reverting { get; set; }
    public ImportTemplate? WrittenWith { get; private set; }
    public int Writes { get; private set; }

    public Task<IReadOnlyList<ImportIssue>> ValidateAsync(ImportTargetContext context, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default) =>
        ThrowOnValidate is not null ? throw ThrowOnValidate : Task.FromResult<IReadOnlyList<ImportIssue>>(rows
            .Where(r => r.Get<string>("code") == ForbiddenCode)
            .Select(r => new ImportIssue(r.Number, "code", ImportIssueSeverity.Error, "forbidden", ForbiddenMessage) { Approvable = ForbiddenIsApprovable, Approval = SelfApproval })
            .Concat(Validation is null ? [] : [Validation])
            .ToList());

    public Task<IReadOnlyList<ImportIssue>> CheckRevertAsync(ImportRevertContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ImportIssue>>(Reverting is null ? [] : [Reverting]);

    public Task<IReadOnlyList<ImportIssue>> WriteAsync(ImportTargetContext context, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default)
    {
        Writes++;
        WrittenWith = context.Template;
        if (Writing is not null)
            return Task.FromResult<IReadOnlyList<ImportIssue>>([Writing]);
        foreach (var row in rows)
        {
            var forbidden = new ImportIssue(row.Number, "code", ImportIssueSeverity.Error, "forbidden", ForbiddenMessage);
            if (row.Get<string>("code") == ForbiddenCode && !row.IsApproved(forbidden))
                return Task.FromResult<IReadOnlyList<ImportIssue>>([forbidden]);
            data.Put(row.Get<string>("code")!, row.Get<string>("name") ?? "");
            if (Throw is not null)
                throw Throw;
            if (row.Get<string>("code") == FailOnWriteCode)
                return Task.FromResult<IReadOnlyList<ImportIssue>>([new(row.Number, "code", ImportIssueSeverity.Error, "taken", "Taken since validation.")]);
        }
        return Task.FromResult<IReadOnlyList<ImportIssue>>([]);
    }
}
