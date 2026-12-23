using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Iyu.BulkImport.EntityFrameworkCore;

/// <summary>
/// Keeps jobs, rows and effects in the tables of <see cref="IyuBulkImportTablesExtensions.ApplyIyuBulkImportTables"/>, in the
/// application's own context. Every job change is one guarded update — <c>WHERE Id = … AND Version = …</c> — so the database, not
/// this process, decides which of two writers wins.
/// </summary>
/// <typeparam name="TContext">The application's context.</typeparam>
public sealed class EFImportJobStore<TContext>(TContext db, ImportTemplateCatalog templates) : IImportJobStore
    where TContext : DbContext
{
    private static readonly ImportJobState[] Queued = [ImportJobState.Validating, ImportJobState.Committing, ImportJobState.Reverting];

    /// <summary>How many rows with an issue are read at a time.</summary>
    internal const int IssueRowsPerRead = 500;

    /// <inheritdoc />
    public async Task AddAsync(
        ImportJob job, IReadOnlyList<ImportRow> rows, IReadOnlyList<IReadOnlyList<string?>> input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(input);
        var inputRow = new IyuImportInputRow { JobId = job.Id, Cells = ImportRows.Pack(input) };
        var jobRow = ImportRows.ToRow(job);
        var rowRows = rows.Select(r => ImportRows.ToRow(job.Id, r)).ToList();
        db.Set<IyuImportJobRow>().Add(jobRow);
        db.Set<IyuImportInputRow>().Add(inputRow);
        db.Set<IyuImportRowRow>().AddRange(rowRows);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            // The context is the application's: leave nothing of ours tracked in it.
            db.Entry(jobRow).State = EntityState.Detached;
            db.Entry(inputRow).State = EntityState.Detached;
            foreach (var row in rowRows)
                db.Entry(row).State = EntityState.Detached;
        }
    }

    /// <inheritdoc />
    public async Task<ImportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default)
    {
        var row = await db.Set<IyuImportJobRow>().AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
        return row is null ? null : ImportRows.ToJob(row);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ImportRow>> RowsAsync(string jobId, CancellationToken cancellationToken = default)
    {
        var job = await db.Set<IyuImportJobRow>().AsNoTracking().Where(j => j.Id == jobId).Select(j => new { j.TemplateKey, j.TemplateVersion }).FirstOrDefaultAsync(cancellationToken);
        if (job is null)
            return [];
        var template = await templates.FindAsync(job.TemplateKey, job.TemplateVersion, cancellationToken);
        var rows = await db.Set<IyuImportRowRow>().AsNoTracking().Where(r => r.JobId == jobId).OrderBy(r => r.Number).ToListAsync(cancellationToken);
        return rows.Select(r => ImportRows.ToImportRow(r, template)).ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Rows without an issue stay in the database, and so do those whose issues cannot be the ones asked for: the issues are text this
    /// store wrote, in which a code or a severity is spelled one way only. Text stored by an older version may lack a member that was
    /// added since, so only what has to be there is asked for.
    /// </remarks>
    public async IAsyncEnumerable<ImportIssueEntry> IssuesAsync(
        ImportIssueQuery query, ImportIssuePosition? after = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var states = query.States.ToArray();
        var wanted = db.Set<IyuImportJobRow>().AsNoTracking().Where(j => states.Contains(j.State));
        if (query.TemplateKey is { } template)
            wanted = wanted.Where(j => j.TemplateKey == template);
        if (query.CreatedBy is { } user)
            wanted = wanted.Where(j => j.CreatedBy == user);
        if (after is not null)
            wanted = wanted.Where(j => j.CreatedAt > after.CreatedAt || (j.CreatedAt == after.CreatedAt && string.Compare(j.Id, after.JobId) >= 0));

        var rows = db.Set<IyuImportRowRow>().AsNoTracking().Where(r => r.Issues != "[]");
        foreach (var part in ImportRows.PartsOf(query))
            rows = rows.Where(r => r.Issues.Contains(part));

        var jobs = await wanted.OrderBy(j => j.CreatedAt).ThenBy(j => j.Id)
            .Select(j => new { Job = j, HasRows = rows.Any(r => r.JobId == j.Id) })
            .ToListAsync(cancellationToken);
        foreach (var found in jobs)
        {
            var job = ImportRows.ToJob(found.Job);
            foreach (var entry in Entries(job, 0, job.JobIssues, null))
                yield return entry;

            // In parts rather than in one read: a driver reads a result to its end also when the reader is closed early.
            var from = after is not null && after.JobId == job.Id ? after.Row : 0;
            for (var more = found.HasRows; more;)
            {
                var part = await rows.Where(r => r.JobId == job.Id && r.Number >= from).OrderBy(r => r.Number).Take(IssueRowsPerRead)
                    .Select(r => new { r.Number, r.Raw, r.Issues })
                    .ToListAsync(cancellationToken);
                foreach (var row in part)
                {
                    var raw = new Dictionary<string, string?>(
                        JsonSerializer.Deserialize<Dictionary<string, string?>>(row.Raw, ImportRows.Json) ?? [], StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in Entries(job, row.Number, JsonSerializer.Deserialize<List<ImportIssue>>(row.Issues, ImportRows.Json) ?? [], raw))
                        yield return entry;
                }
                more = part.Count == IssueRowsPerRead;
                if (more)
                    from = part[^1].Number + 1;
            }
        }

        IEnumerable<ImportIssueEntry> Entries(ImportJob job, int row, IReadOnlyList<ImportIssue> issues, IReadOnlyDictionary<string, string?>? raw) =>
            issues.Select((issue, i) => new ImportIssueEntry(job, issue, raw, new(job.CreatedAt, job.Id, row, i)))
                .Where(e => after is null || job.Id != after.JobId || row > after.Row || (row == after.Row && e.Position.Index > after.Index));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ImportEffect>> EffectsAsync(string jobId, CancellationToken cancellationToken = default)
    {
        var rows = await db.Set<IyuImportEffectRow>().AsNoTracking().Where(e => e.JobId == jobId).OrderBy(e => e.Sequence).ToListAsync(cancellationToken);
        return rows.Select(e => new ImportEffect(e.Model, e.Key, e.Action)
        {
            Before = e.Before,
            After = e.After,
            TokenAfter = e.TokenAfter,
            Sequence = e.Sequence,
        }).ToList();
    }

    /// <inheritdoc />
    public async Task<bool> TryUpdateAsync(
        ImportJob job, long expectedVersion, IReadOnlyList<ImportRow>? rows = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (rows is not { Count: > 0 })
            return await ImportRows.TryWriteJobAsync(db, job, expectedVersion, cancellationToken);
        return await InTransactionAsync(async ct =>
        {
            if (!await ImportRows.TryWriteJobAsync(db, job, expectedVersion, ct))
                return false;

            foreach (var row in rows)
            {
                var r = ImportRows.ToRow(job.Id, row);
                await db.Set<IyuImportRowRow>()
                    .Where(x => x.JobId == job.Id && x.Number == row.Number)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.Raw, r.Raw)
                        .SetProperty(x => x.Values, r.Values)
                        .SetProperty(x => x.Issues, r.Issues)
                        .SetProperty(x => x.HasErrors, r.HasErrors), ct);
            }
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Runs the work inside the caller's transaction when there is one, and otherwise in one of its own, kept when the work says so.
    /// Through the context's execution strategy, without which a context that retries does not take a transaction.
    /// </summary>
    private async Task<bool> InTransactionAsync(Func<CancellationToken, Task<bool>> work, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null)
            return await work(cancellationToken);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await work(ct))
                return false;
            await transaction.CommitAsync(ct);
            return true;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IReadOnlyList<string?>>?> InputAsync(string jobId, CancellationToken cancellationToken = default)
    {
        var cells = await db.Set<IyuImportInputRow>().AsNoTracking().Where(i => i.JobId == jobId).Select(i => i.Cells).FirstOrDefaultAsync(cancellationToken);
        return cells is null ? null : ImportRows.Unpack(cells);
    }

    /// <inheritdoc />
    public async Task<bool> TryReplaceRowsAsync(
        ImportJob job, long expectedVersion, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(rows);
        var rowRows = rows.Select(r => ImportRows.ToRow(job.Id, r)).ToList();
        return await InTransactionAsync(async ct =>
        {
            try
            {
                if (!await ImportRows.TryWriteJobAsync(db, job, expectedVersion, ct))
                    return false;
                await db.Set<IyuImportRowRow>().Where(r => r.JobId == job.Id).ExecuteDeleteAsync(ct);
                db.Set<IyuImportRowRow>().AddRange(rowRows);
                await db.SaveChangesAsync(ct);
                return true;
            }
            finally
            {
                foreach (var row in rowRows)
                    db.Entry(row).State = EntityState.Detached;
            }
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ImportJob?> ClaimNextAsync(string owner, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken cancellationToken = default)
    {
        // A handful of candidates, so a worker that loses the race for the first takes the next rather than going idle.
        var candidates = await db.Set<IyuImportJobRow>().AsNoTracking()
            .Where(j => Queued.Contains(j.State) && (j.LeaseUntil == null || j.LeaseUntil <= now))
            .OrderBy(j => j.CreatedAt)
            .Select(j => new { j.Id, j.Version })
            .Take(5)
            .ToListAsync(cancellationToken);

        foreach (var candidate in candidates)
        {
            var taken = await db.Set<IyuImportJobRow>()
                .Where(j => j.Id == candidate.Id && j.Version == candidate.Version)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(j => j.LeaseOwner, owner)
                    .SetProperty(j => j.LeaseUntil, leaseUntil)
                    .SetProperty(j => j.Version, candidate.Version + 1), cancellationToken);
            if (taken == 1)
                return await FindAsync(candidate.Id, cancellationToken);
        }
        return null;
    }
}

/// <summary>Moving jobs and rows between their record form and their table form.</summary>
internal static class ImportRows
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>What the stored issues of a row have to contain for one of them to be asked for.</summary>
    public static IEnumerable<string> PartsOf(ImportIssueQuery query)
    {
        if (query.Code is { } code)
            yield return $"\"code\":{JsonSerializer.Serialize(code, Json)}";
        if (query.Severity is { } severity)
            yield return $"\"severity\":{(int)severity}";
        if (query.Approvable is true)
            yield return "\"approvable\":true";
        if (query.Approved is true)
            yield return "\"approval\":{";
    }

    /// <summary>The input's cells as compressed JSON: they are kept whole, read whole and never queried.</summary>
    public static byte[] Pack(IReadOnlyList<IReadOnlyList<string?>> input)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest))
            JsonSerializer.Serialize(gzip, input, Json);
        return packed.ToArray();
    }

    public static IReadOnlyList<IReadOnlyList<string?>> Unpack(byte[] cells)
    {
        using var gzip = new GZipStream(new MemoryStream(cells), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<List<List<string?>>>(gzip, Json) ?? [];
    }

    public static IyuImportJobRow ToRow(ImportJob job) => new()
    {
        Id = job.Id,
        TemplateKey = job.TemplateKey,
        TemplateVersion = job.TemplateVersion,
        Target = job.Target,
        Layout = job.Layout is null ? null : JsonSerializer.Serialize(job.Layout, Json),
        ExcludeErrorRows = job.ExcludeErrorRows,
        State = job.State,
        Version = job.Version,
        CreatedBy = job.CreatedBy,
        CreatedAt = job.CreatedAt,
        Source = job.Source,
        RowCount = job.RowCount,
        ErrorRowCount = job.ErrorRowCount,
        JobIssues = JsonSerializer.Serialize(job.JobIssues, Json),
        CommittedBy = job.CommittedBy,
        CommittedAt = job.CommittedAt,
        RevertedBy = job.RevertedBy,
        RevertedAt = job.RevertedAt,
        LeaseOwner = job.LeaseOwner,
        LeaseUntil = job.LeaseUntil,
    };

    public static ImportJob ToJob(IyuImportJobRow row) => new(row.Id, row.TemplateKey, row.State, row.Version)
    {
        TemplateVersion = row.TemplateVersion,
        Target = row.Target,
        Layout = row.Layout is null ? null : JsonSerializer.Deserialize<ImportLayout>(row.Layout, Json),
        ExcludeErrorRows = row.ExcludeErrorRows,
        CreatedBy = row.CreatedBy,
        CreatedAt = row.CreatedAt,
        Source = row.Source,
        RowCount = row.RowCount,
        ErrorRowCount = row.ErrorRowCount,
        JobIssues = JsonSerializer.Deserialize<List<ImportIssue>>(row.JobIssues, Json) ?? [],
        CommittedBy = row.CommittedBy,
        CommittedAt = row.CommittedAt,
        RevertedBy = row.RevertedBy,
        RevertedAt = row.RevertedAt,
        LeaseOwner = row.LeaseOwner,
        LeaseUntil = row.LeaseUntil,
    };

    public static IyuImportRowRow ToRow(string jobId, ImportRow row) => new()
    {
        JobId = jobId,
        Number = row.Number,
        Raw = JsonSerializer.Serialize(row.Raw, Json),
        Values = JsonSerializer.Serialize(row.Values.ToDictionary(kv => kv.Key, kv => ImportValueText.Format(kv.Value)), Json),
        Issues = JsonSerializer.Serialize(row.Issues, Json),
        HasErrors = row.HasErrors,
    };

    public static ImportRow ToImportRow(IyuImportRowRow row, ImportTemplate? template)
    {
        var raw = JsonSerializer.Deserialize<Dictionary<string, string?>>(row.Raw, Json) ?? [];
        var texts = JsonSerializer.Deserialize<Dictionary<string, string?>>(row.Values, Json) ?? [];
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, text) in texts)
        {
            // A template that is no longer declared (or a column it dropped) leaves the value as its text.
            var column = template?.Columns.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));
            values[key] = column is null ? text : ImportValueText.Parse(column.Kind, text);
        }
        return new(row.Number, new Dictionary<string, string?>(raw, StringComparer.OrdinalIgnoreCase), values,
            JsonSerializer.Deserialize<List<ImportIssue>>(row.Issues, Json) ?? []);
    }

    /// <summary>The one guarded write of a job: everything, over the version it was read at. True when it was written.</summary>
    public static async Task<bool> TryWriteJobAsync(DbContext db, ImportJob job, long expectedVersion, CancellationToken cancellationToken)
    {
        var r = ToRow(job);
        var written = await db.Set<IyuImportJobRow>()
            .Where(j => j.Id == job.Id && j.Version == expectedVersion)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.State, r.State)
                .SetProperty(j => j.Version, r.Version)
                .SetProperty(j => j.Layout, r.Layout)
                .SetProperty(j => j.ExcludeErrorRows, r.ExcludeErrorRows)
                .SetProperty(j => j.RowCount, r.RowCount)
                .SetProperty(j => j.ErrorRowCount, r.ErrorRowCount)
                .SetProperty(j => j.JobIssues, r.JobIssues)
                .SetProperty(j => j.CommittedBy, r.CommittedBy)
                .SetProperty(j => j.CommittedAt, r.CommittedAt)
                .SetProperty(j => j.RevertedBy, r.RevertedBy)
                .SetProperty(j => j.RevertedAt, r.RevertedAt)
                .SetProperty(j => j.LeaseOwner, r.LeaseOwner)
                .SetProperty(j => j.LeaseUntil, r.LeaseUntil), cancellationToken);
        return written == 1;
    }
}
