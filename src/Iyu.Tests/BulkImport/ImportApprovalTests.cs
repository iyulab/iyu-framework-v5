using Iyu.BulkImport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Iyu.Tests.BulkImport;

/// <summary>An error the target lets a person approve: who may be let through, how long the approval lasts, and what it does not cover.</summary>
public class ImportApprovalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    private readonly MemoryJobStore _store = new();
    private readonly MemoryData _data = new();
    private readonly ItemTarget _target;
    private readonly RuleSource _rules = new();
    private readonly IyuImportService _service;

    public ImportApprovalTests()
    {
        _target = new ItemTarget(_data) { ForbiddenCode = "X", ForbiddenIsApprovable = true };
        var options = new IyuBulkImportOptions().AddTemplate(new("items-upload", "items", [new("code", "Code", Required: true), new("name", "Name")]));
        _service = new(_store, new MemoryCommitter(_store, _data), [_target], Options.Create(options), new FakeTimeProvider(Now),
            NullLogger<IyuImportService>.Instance, _rules);
    }

    private async Task Drain()
    {
        while (await _service.ProcessNextAsync()) { }
    }

    private async Task<string> Validated(params string[][] rows)
    {
        var job = await _service.StageAsync("items-upload", [["Code", "Name"], .. rows]);
        await Drain();
        return job.Id;
    }

    private async Task<ImportJob> Job(string id) => (await _service.FindAsync(id))!;

    private async Task<IReadOnlyList<ImportIssue>> Issues(string id) => [.. (await _service.RowsAsync(id)).SelectMany(r => r.Issues)];

    [Fact]
    public async Task An_approved_row_is_committed_with_the_others_and_keeps_who_when_and_why()
    {
        var id = await Validated(["A", "Apple"], ["X", "Forbidden"]);
        Assert.Equal(ImportRefusalCodes.HasErrors, (await _service.CommitAsync(id)).Refusal);

        var approved = await _service.ApproveAsync(id, await Issues(id), "Agreed with the buyer", "lee");

        Assert.True(approved.Accepted);
        Assert.Equal((ImportJobState.Validated, 0, true), (approved.Job!.State, approved.Job.ErrorRowCount, approved.Job.CanCommit));
        Assert.Equal(new ImportApproval("lee", Now, "Agreed with the buyer"), Assert.Single(await Issues(id)).Approval);
        Assert.Equal([3], _store.LastRowsWritten);

        await _service.CommitAsync(id);
        await Drain();
        Assert.Equal(["A", "X"], _data.Records.Keys.Order());
        Assert.NotNull(Assert.Single(await Issues(id)).Approval);
    }

    [Fact]
    public async Task An_approval_lasts_through_a_validation_that_says_the_same_and_an_edit_of_another_row()
    {
        var id = await Validated(["A", "Apple"], ["X", "Forbidden"]);
        await _service.ApproveAsync(id, await Issues(id), "Agreed");

        await _service.RevalidateAsync(id);
        await Drain();
        Assert.True((await Job(id)).CanCommit);

        await _service.EditRowAsync(id, 2, new Dictionary<string, string?> { ["name"] = "Pear" });
        await Drain();
        Assert.True((await Job(id)).CanCommit);
    }

    [Fact]
    public async Task An_edit_of_the_row_drops_its_approval()
    {
        var id = await Validated(["X", "Forbidden"]);
        await _service.ApproveAsync(id, await Issues(id), "Agreed");

        await _service.EditRowAsync(id, 2, new Dictionary<string, string?> { ["name"] = "Something else" });
        await Drain();

        Assert.Null(Assert.Single(await Issues(id)).Approval);
        Assert.Equal(1, (await Job(id)).ErrorRowCount);
    }

    [Fact]
    public async Task A_value_rule_that_changes_the_row_drops_its_approval()
    {
        var id = await Validated(["X", "ten"]);
        await _service.ApproveAsync(id, await Issues(id), "Agreed");

        _rules.Rules = [new("name", "ten", "ten thousand")];
        await _service.RevalidateAsync(id);
        await Drain();

        Assert.Null(Assert.Single(await Issues(id)).Approval);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_issue_that_reads_differently_or_may_not_be_approved_any_more_needs_a_person_again(bool message)
    {
        var id = await Validated(["X", "Forbidden"]);
        await _service.ApproveAsync(id, await Issues(id), "Agreed");

        if (message) _target.ForbiddenMessage = "Recalled by the maker.";
        else _target.ForbiddenIsApprovable = false;
        await _service.RevalidateAsync(id);
        await Drain();

        Assert.False((await Job(id)).CanCommit);
    }

    [Fact]
    public async Task Only_what_the_target_offers_can_be_approved_and_nothing_is_when_one_is_not()
    {
        var id = await Validated(["", "Nameless"], ["X", "Forbidden"]);
        var issues = await Issues(id);
        Assert.Equal(2, issues.Count);

        Assert.Equal(ImportRefusalCodes.NotApprovable, (await _service.ApproveAsync(id, issues, "All of them")).Refusal);
        // What the caller says about the issue does not count; the job's own does.
        Assert.Equal(ImportRefusalCodes.NotApprovable, (await _service.ApproveAsync(
            id, [issues.Single(i => i.Code == ImportIssueCodes.Required) with { Approvable = true }], "Trust me")).Refusal);

        Assert.All(await Issues(id), i => Assert.Null(i.Approval));
        Assert.Equal(2, (await Job(id)).ErrorRowCount);
    }

    [Fact]
    public async Task A_warning_somebody_has_to_have_looked_at_is_approved_like_an_error_and_never_stood_in_the_way()
    {
        _target.Validation = new(2, "name", ImportIssueSeverity.Warning, "unusual", "Ten times the usual.") { Approvable = true };
        var id = await Validated(["A", "Apple"]);
        Assert.True((await Job(id)).CanCommit);
        Assert.Single((await _service.IssuesAsync(new() { Severity = ImportIssueSeverity.Warning, Approved = false })).Items);

        Assert.True((await _service.ApproveAsync(id, await Issues(id), "Seen, a large order", "lee")).Accepted);

        Assert.Equal(new ImportApproval("lee", Now, "Seen, a large order"), Assert.Single(await Issues(id)).Approval);
        Assert.Empty((await _service.IssuesAsync(new() { Severity = ImportIssueSeverity.Warning, Approved = false })).Items);
        Assert.True((await Job(id)).CanCommit);
        await _service.RevalidateAsync(id);
        await Drain();
        Assert.NotNull(Assert.Single(await Issues(id)).Approval);

        Assert.True((await _service.WithdrawApprovalAsync(id, await Issues(id))).Accepted);
        Assert.True((await _service.CommitAsync(id)).Accepted);
    }

    [Fact]
    public async Task A_warning_the_target_does_not_offer_cannot_be_approved()
    {
        _target.Validation = new(2, "name", ImportIssueSeverity.Warning, "unusual", "Ten times the usual.");
        var id = await Validated(["A", "Apple"]);

        Assert.Equal(ImportRefusalCodes.NotApprovable, (await _service.ApproveAsync(id, await Issues(id), "Seen")).Refusal);
    }

    [Fact]
    public async Task An_approval_the_target_sets_itself_is_dropped()
    {
        _target.SelfApproval = new("target", Now, "Says so itself");

        var id = await Validated(["X", "Forbidden"]);

        Assert.False((await Job(id)).CanCommit);
    }

    [Fact]
    public async Task An_issue_that_changed_since_it_was_read_is_stale_and_a_reason_is_needed()
    {
        var id = await Validated(["X", "Forbidden"]);
        var read = await Issues(id);
        _target.ForbiddenMessage = "Recalled by the maker.";
        await _service.RevalidateAsync(id);
        await Drain();

        Assert.Equal(ImportRefusalCodes.Stale, (await _service.ApproveAsync(id, read, "Agreed")).Refusal);
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ApproveAsync(id, read, " "));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ApproveAsync(id, [], "Agreed"));
        Assert.Null((await _service.ApproveAsync("nope", read, "Agreed")).Job);
    }

    [Fact]
    public async Task A_second_approval_keeps_the_first_and_a_withdrawn_one_blocks_again()
    {
        var id = await Validated(["X", "Forbidden"]);
        await _service.ApproveAsync(id, await Issues(id), "Agreed", "lee");
        await _service.ApproveAsync(id, await Issues(id), "Also fine", "park");
        Assert.Equal("lee", Assert.Single(await Issues(id)).Approval!.By);

        Assert.True((await _service.WithdrawApprovalAsync(id, await Issues(id))).Accepted);

        Assert.Equal(ImportRefusalCodes.HasErrors, (await _service.CommitAsync(id)).Refusal);
    }

    [Fact]
    public async Task Nothing_is_approved_or_withdrawn_once_the_commit_is_asked_for()
    {
        var id = await Validated(["X", "Forbidden"]);
        await _service.ApproveAsync(id, await Issues(id), "Agreed");
        await _service.CommitAsync(id);

        Assert.Equal(ImportRefusalCodes.Committing, (await _service.WithdrawApprovalAsync(id, await Issues(id))).Refusal);
        await Drain();
        Assert.Equal(ImportRefusalCodes.Committed, (await _service.ApproveAsync(id, await Issues(id), "Late")).Refusal);
        Assert.Single(_data.Records);
    }

    [Fact]
    public async Task An_error_the_write_returns_refuses_the_commit_although_another_was_approved()
    {
        _target.FailOnWriteCode = "X";
        var id = await Validated(["X", "Forbidden"]);
        await _service.ApproveAsync(id, await Issues(id), "Agreed");
        await _service.CommitAsync(id);
        await Drain();

        Assert.Equal((ImportJobState.Validated, 1), ((await Job(id)).State, (await Job(id)).ErrorRowCount));
        Assert.Empty(_data.Records);
    }

    [Fact]
    public async Task A_write_that_finds_something_else_than_what_was_approved_refuses()
    {
        var id = await Validated(["X", "Forbidden"]);
        await _service.ApproveAsync(id, await Issues(id), "Agreed");
        _target.ForbiddenMessage = "Recalled by the maker.";   // between the validation and the commit

        await _service.CommitAsync(id);
        await Drain();

        Assert.False((await Job(id)).CanCommit);
        Assert.Empty(_data.Records);
    }

    [Fact]
    public async Task What_was_approved_about_the_input_stays_on_the_job_through_commit_refused_revert_and_revert()
    {
        _target.Validation = new(0, null, ImportIssueSeverity.Error, "total", "The total is over the budget.") { Approvable = true };
        var id = await Validated(["A", "Apple"]);
        await _service.ApproveAsync(id, (await Job(id)).JobIssues, "Agreed", "lee");
        Assert.True((await Job(id)).IsApproved(_target.Validation));

        await _service.CommitAsync(id);
        await Drain();
        Assert.Equal((ImportJobState.Committed, "lee"), ((await Job(id)).State, Assert.Single((await Job(id)).JobIssues).Approval!.By));

        _target.Reverting = new(0, null, ImportIssueSeverity.Error, "used", "Used since.");
        foreach (var _ in (int[])[1, 2])   // the refusal of the last attempt alone is kept beside it
        {
            await _service.RevertAsync(id);
            await Drain();
            Assert.Equal(["total", "used"], (await Job(id)).JobIssues.Select(i => i.Code));
        }

        _target.Reverting = null;
        await _service.RevertAsync(id);
        await Drain();
        Assert.Equal((ImportJobState.Reverted, "lee"), ((await Job(id)).State, Assert.Single((await Job(id)).JobIssues).Approval!.By));
    }

    [Fact]
    public async Task An_issue_of_the_whole_input_is_approved_until_any_row_changes()
    {
        _target.Validation = new(0, null, ImportIssueSeverity.Error, "total", "The total is over the budget.") { Approvable = true };
        var id = await Validated(["A", "Apple"], ["B", "Banana"]);
        Assert.False((await Job(id)).CanCommit);

        Assert.True((await _service.ApproveAsync(id, (await Job(id)).JobIssues, "Agreed")).Job!.CanCommit);
        await _service.RevalidateAsync(id);
        await Drain();
        Assert.True((await Job(id)).CanCommit);

        await _service.EditRowAsync(id, 2, new Dictionary<string, string?> { ["name"] = "Ten apples" });
        await Drain();
        Assert.False((await Job(id)).CanCommit);
    }

    private sealed class RuleSource : IImportRuleSource
    {
        public IReadOnlyList<ImportValueRule> Rules { get; set; } = [];

        public Task<IReadOnlyList<ImportValueRule>> RulesAsync(string templateKey, CancellationToken cancellationToken = default) => Task.FromResult(Rules);
    }
}
