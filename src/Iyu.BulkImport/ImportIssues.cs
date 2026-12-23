using System.Globalization;

namespace Iyu.BulkImport;

/// <summary>
/// Which issues to list, over every job (<see cref="IyuImportService.IssuesAsync"/>). What is left out does not narrow. By default the
/// issues of the jobs nobody has committed or discarded yet.
/// </summary>
public sealed record ImportIssueQuery
{
    /// <summary>The states of the jobs. By default the ones before a commit: <see cref="ImportJobState.Mapping"/>,
    /// <see cref="ImportJobState.Validating"/> and <see cref="ImportJobState.Validated"/>.</summary>
    public IReadOnlyCollection<ImportJobState> States { get; init; } =
        [ImportJobState.Mapping, ImportJobState.Validating, ImportJobState.Validated];

    /// <summary>The template, by its key as declared.</summary>
    public string? TemplateKey { get; init; }

    /// <summary>Who uploaded the job.</summary>
    public string? CreatedBy { get; init; }

    /// <summary>The issue's code.</summary>
    public string? Code { get; init; }

    /// <summary>How serious it is.</summary>
    public ImportIssueSeverity? Severity { get; init; }

    /// <summary>Whether a person may approve it (<see cref="ImportIssue.Approvable"/>).</summary>
    public bool? Approvable { get; init; }

    /// <summary>Whether a person did (<see cref="ImportIssue.Approval"/>).</summary>
    public bool? Approved { get; init; }

    /// <summary>The key of the column it is about.</summary>
    public string? Column { get; init; }

    /// <summary>The text of the cell it is about (<see cref="ImportIssueEntry.Text"/>), compared as a value rule compares: trimmed, case ignored.</summary>
    public string? Text { get; init; }

    internal bool Matches(ImportIssueEntry entry) =>
        (Code is null || Code == entry.Issue.Code)
        && (Severity is null || Severity == entry.Issue.Severity)
        && (Approvable is null || Approvable == entry.Issue.Approvable)
        && (Approved is null || Approved == entry.Issue.Approval is not null)
        && (Column is null || string.Equals(Column, entry.Issue.Column, StringComparison.OrdinalIgnoreCase))
        && (Text is null || string.Equals(Text.Trim(), entry.Text?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>An issue with the job and the row it was found in.</summary>
/// <param name="Job">The job. Its issues and those of its rows are given to <see cref="IyuImportService.ApproveAsync"/> with its id.</param>
/// <param name="Issue">The issue.</param>
/// <param name="Raw">The text of the row's cells by column key, as it came; null for an issue of the input as a whole.</param>
/// <param name="Position">Where it is in the list.</param>
public sealed record ImportIssueEntry(
    ImportJob Job, ImportIssue Issue, IReadOnlyDictionary<string, string?>? Raw, ImportIssuePosition Position)
{
    /// <summary>The text of the cell the issue is about, as it came; null when it is about no single cell or the cell is empty.</summary>
    public string? Text => Issue.Column is { } column && Raw is not null
        ? Raw.FirstOrDefault(kv => string.Equals(kv.Key, column, StringComparison.OrdinalIgnoreCase)).Value
        : null;
}

/// <summary>A place in the list of issues: the last one a reader has seen.</summary>
/// <param name="CreatedAt">When the job was staged.</param>
/// <param name="JobId">The job.</param>
/// <param name="Row">The row the issue is kept with; 0 for the job itself.</param>
/// <param name="Index">Which issue of that row, from 0.</param>
public sealed record ImportIssuePosition(DateTimeOffset CreatedAt, string JobId, int Row, int Index)
{
    /// <summary>The place as text for a link or a request; <see cref="Parse"/> reads it back.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{CreatedAt.UtcTicks}.{Row}.{Index}.{JobId}");

    /// <summary>Reads what <see cref="ToString"/> wrote.</summary>
    /// <param name="text">The text.</param>
    /// <exception cref="ArgumentException">The text is not a place in the list.</exception>
    public static ImportIssuePosition Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.Split('.', 4);
        return parts.Length == 4 && parts[3].Length > 0
            && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks <= DateTimeOffset.MaxValue.Ticks
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var row)
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? new(new DateTimeOffset(ticks, TimeSpan.Zero), parts[3], row, index)
            : throw new ArgumentException("The text is not a place in the list of issues.", nameof(text));
    }
}

/// <summary>One page of issues.</summary>
/// <param name="Items">The issues.</param>
/// <param name="Next">What to ask the next page with; null when this is the last one.</param>
public sealed record ImportIssuePage(IReadOnlyList<ImportIssueEntry> Items, string? Next);

/// <summary>The issues that say the same of the same text — what one value rule, or one record added to the data, would settle together.</summary>
/// <param name="TemplateKey">The template.</param>
/// <param name="Column">The column; null for issues about no single cell.</param>
/// <param name="Code">The code.</param>
/// <param name="Severity">How serious they are.</param>
/// <param name="Text">The text of the cell as it came first, trimmed; null when there is none.</param>
/// <param name="Count">How many issues.</param>
/// <param name="JobIds">The jobs they are in, oldest first.</param>
public sealed record ImportIssueGroup(
    string TemplateKey, string? Column, string Code, ImportIssueSeverity Severity, string? Text, int Count, IReadOnlyList<string> JobIds);
