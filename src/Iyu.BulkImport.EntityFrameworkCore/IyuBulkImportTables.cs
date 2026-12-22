using Iyu.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Iyu.BulkImport.EntityFrameworkCore;

/// <summary>A job in the table the library ships (<c>IyuImportJobs</c>).</summary>
public class IyuImportJobRow
{
    /// <summary>The job's id; the key.</summary>
    public string Id { get; set; } = "";

    /// <summary>The template.</summary>
    public string TemplateKey { get; set; } = "";

    /// <summary>The version of the template.</summary>
    public string? TemplateVersion { get; set; }

    /// <summary>The target its rows are written through.</summary>
    public string? Target { get; set; }

    /// <summary>Where the headers and columns are in the input, as JSON.</summary>
    public string? Layout { get; set; }

    /// <summary>Whether the commit leaves out the rows with an error.</summary>
    public bool ExcludeErrorRows { get; set; }

    /// <summary>The state, by name.</summary>
    public ImportJobState State { get; set; }

    /// <summary>Bumped by every change; every update is guarded by it.</summary>
    public long Version { get; set; }

    /// <summary>Who uploaded it.</summary>
    public string? CreatedBy { get; set; }

    /// <summary>When it was staged.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The input's name.</summary>
    public string? Source { get; set; }

    /// <summary>The number of data rows.</summary>
    public int RowCount { get; set; }

    /// <summary>The rows with an error.</summary>
    public int ErrorRowCount { get; set; }

    /// <summary>The job's own issues, as JSON.</summary>
    public string JobIssues { get; set; } = "[]";

    /// <summary>Who committed it.</summary>
    public string? CommittedBy { get; set; }

    /// <summary>When it was committed.</summary>
    public DateTimeOffset? CommittedAt { get; set; }

    /// <summary>Who reverted it.</summary>
    public string? RevertedBy { get; set; }

    /// <summary>When it was reverted.</summary>
    public DateTimeOffset? RevertedAt { get; set; }

    /// <summary>The worker holding it.</summary>
    public string? LeaseOwner { get; set; }

    /// <summary>Until when the worker holds it.</summary>
    public DateTimeOffset? LeaseUntil { get; set; }
}

/// <summary>A staged row in the table the library ships (<c>IyuImportRows</c>); keyed by job and row number.</summary>
public class IyuImportRowRow
{
    /// <summary>The job.</summary>
    public string JobId { get; set; } = "";

    /// <summary>The row's number in the input.</summary>
    public int Number { get; set; }

    /// <summary>The cell text by column key, as JSON.</summary>
    public string Raw { get; set; } = "{}";

    /// <summary>The converted values by column key, as JSON of <see cref="ImportValueText"/>.</summary>
    public string Values { get; set; } = "{}";

    /// <summary>The row's issues, as JSON.</summary>
    public string Issues { get; set; } = "[]";

    /// <summary>Whether the row has an error — kept as a column so a screen can list the wrong rows without reading the JSON.</summary>
    public bool HasErrors { get; set; }
}

/// <summary>A job's input as it came, in the table the library ships (<c>IyuImportInputs</c>); keyed by job.</summary>
public class IyuImportInputRow
{
    /// <summary>The job.</summary>
    public string JobId { get; set; } = "";

    /// <summary>The cells, row by row, as compressed JSON.</summary>
    public byte[] Cells { get; set; } = [];
}

/// <summary>What a commit changed, in the table the library ships (<c>IyuImportEffects</c>); keyed by job and sequence.</summary>
public class IyuImportEffectRow
{
    /// <summary>The job.</summary>
    public string JobId { get; set; } = "";

    /// <summary>The order it was written in.</summary>
    public int Sequence { get; set; }

    /// <summary>The entity type's name in the model.</summary>
    public string Model { get; set; } = "";

    /// <summary>The record's key values, as JSON.</summary>
    public string Key { get; set; } = "";

    /// <summary>What the commit did.</summary>
    public ImportEffectAction Action { get; set; }

    /// <summary>The values before, as JSON.</summary>
    public string? Before { get; set; }

    /// <summary>The values after, as JSON.</summary>
    public string? After { get; set; }

    /// <summary>The concurrency token after, as JSON.</summary>
    public string? TokenAfter { get; set; }
}

/// <summary>Maps the tables the library ships for imports, and adds them to a context whose source the host does not own.</summary>
public static class IyuBulkImportTablesExtensions
{
    /// <summary>The longest id, key and name the tables hold.</summary>
    public const int MaxKeyLength = 200;

    /// <summary>
    /// Maps <see cref="IyuImportJobRow"/>, <see cref="IyuImportInputRow"/>, <see cref="IyuImportRowRow"/> and
    /// <see cref="IyuImportEffectRow"/> to the tables <c>IyuImportJobs</c>, <c>IyuImportInputs</c>, <c>IyuImportRows</c> and
    /// <c>IyuImportEffects</c>, with the keys the store relies on (<c>Id</c>; <c>JobId</c>; <c>JobId</c> and <c>Number</c>;
    /// <c>JobId</c> and <c>Sequence</c>) and an index the worker's queue read uses. Call it from
    /// <c>OnModelCreating</c> of a context you write; for a generated context that cannot be edited, use
    /// <see cref="UseIyuBulkImportTables"/>. The migrations are yours, like every other table of the context.
    /// </summary>
    /// <param name="modelBuilder">The model builder.</param>
    /// <returns>The same builder.</returns>
    public static ModelBuilder ApplyIyuBulkImportTables(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<IyuImportJobRow>(job =>
        {
            job.ToTable("IyuImportJobs");
            job.HasKey(j => j.Id);
            job.Property(j => j.Id).HasMaxLength(64);
            job.Property(j => j.TemplateKey).HasMaxLength(MaxKeyLength);
            job.Property(j => j.TemplateVersion).HasMaxLength(MaxKeyLength);
            job.Property(j => j.Target).HasMaxLength(MaxKeyLength);
            job.Property(j => j.State).HasConversion<string>().HasMaxLength(32);
            job.Property(j => j.CreatedBy).HasMaxLength(MaxKeyLength);
            job.Property(j => j.Source).HasMaxLength(MaxKeyLength);
            job.Property(j => j.CommittedBy).HasMaxLength(MaxKeyLength);
            job.Property(j => j.RevertedBy).HasMaxLength(MaxKeyLength);
            job.Property(j => j.LeaseOwner).HasMaxLength(MaxKeyLength);
            job.HasIndex(j => new { j.State, j.CreatedAt });
        });
        modelBuilder.Entity<IyuImportInputRow>(input =>
        {
            input.ToTable("IyuImportInputs");
            input.HasKey(i => i.JobId);
            input.Property(i => i.JobId).HasMaxLength(64);
        });
        modelBuilder.Entity<IyuImportRowRow>(row =>
        {
            row.ToTable("IyuImportRows");
            row.HasKey(r => new { r.JobId, r.Number });
            row.Property(r => r.JobId).HasMaxLength(64);
        });
        modelBuilder.Entity<IyuImportEffectRow>(effect =>
        {
            effect.ToTable("IyuImportEffects");
            effect.HasKey(e => new { e.JobId, e.Sequence });
            effect.Property(e => e.JobId).HasMaxLength(64);
            effect.Property(e => e.Model).HasMaxLength(MaxKeyLength);
            effect.Property(e => e.Action).HasConversion<string>().HasMaxLength(16);
        });
        return modelBuilder;
    }

    /// <summary>
    /// Adds the tables of <see cref="ApplyIyuBulkImportTables"/> to a context's model without touching the context's source: for a
    /// host whose context is generated and not edited by hand. The context's own model is built as usual and the tables are added.
    /// </summary>
    /// <param name="options">The options of the context.</param>
    /// <returns>The same builder.</returns>
    /// <remarks>
    /// It adds up with the tables other packages add this way. A host that replaces <c>IModelCustomizer</c> itself calls
    /// <see cref="ApplyIyuBulkImportTables"/> from its customizer instead; with both, the context does not start.
    /// </remarks>
    public static DbContextOptionsBuilder UseIyuBulkImportTables(this DbContextOptionsBuilder options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ModelTablesExtension<IyuImportJobRow>.AddTo(
            options, nameof(UseIyuBulkImportTables), static model => model.ApplyIyuBulkImportTables(), nameof(ApplyIyuBulkImportTables));
    }

    /// <summary>The typed form of <see cref="UseIyuBulkImportTables(DbContextOptionsBuilder)"/>.</summary>
    /// <typeparam name="TContext">The context.</typeparam>
    /// <param name="options">The options of the context.</param>
    /// <returns>The same builder.</returns>
    public static DbContextOptionsBuilder<TContext> UseIyuBulkImportTables<TContext>(this DbContextOptionsBuilder<TContext> options)
        where TContext : DbContext
    {
        ((DbContextOptionsBuilder)options).UseIyuBulkImportTables();
        return options;
    }
}
