using Iyu.BulkImport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Iyu.Tests.BulkImport;

public class IyuImportServiceTests
{
    private static readonly ImportTemplate Template = new("items-upload", "items",
    [
        new("code", "Code", Required: true),
        new("name", "Name"),
    ]);

    private readonly MemoryJobStore _store = new();
    private readonly MemoryData _data = new();
    private readonly ItemTarget _target;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero));

    public IyuImportServiceTests() => _target = new ItemTarget(_data);

    private readonly TemplateSource _source = new();

    /// <summary>A service whose templates come from the source alone.</summary>
    private IyuImportService SourceService() => new(_store, new MemoryCommitter(_store, _data), [_target], Options.Create(new IyuBulkImportOptions()), _time,
        NullLogger<IyuImportService>.Instance, templates: _source);

    private IyuImportService Service(string worker = "w1", TimeSpan? lease = null)
    {
        var options = new IyuBulkImportOptions { WorkerName = worker, LeaseDuration = lease ?? TimeSpan.FromMinutes(10) }.AddTemplate(Template);
        return new IyuImportService(_store, new MemoryCommitter(_store, _data), [_target], Options.Create(options), _time, NullLogger<IyuImportService>.Instance);
    }

    private async Task<ImportJob> StagedAndValidated(IyuImportService service, params string[][] rows)
    {
        var job = await service.StageAsync("items-upload", [["Code", "Name"], .. rows], "upload.csv", "kim");
        Assert.True(await service.ProcessNextAsync());
        return (await service.FindAsync(job.Id))!;
    }

    private async Task Drain(IyuImportService service)
    {
        while (await service.ProcessNextAsync()) { }
    }

    [Fact]
    public async Task A_csv_request_body_is_staged_without_a_synchronous_read()
    {
        var service = Service();

        var job = await service.StageCsvAsync("items-upload", new StreamReader(new RequestBody("Code,Name\nA,Apple\n", 5)));

        Assert.Equal("Apple", Assert.Single(await service.RowsAsync(job.Id)).Raw["name"]);
    }

    [Fact]
    public async Task Staging_answers_at_once_with_the_job_queued_for_validation()
    {
        var service = Service();

        var job = await service.StageAsync("items-upload", [["Code", "Name"], ["A", "Apple"], ["", "Nameless"]], "upload.csv", "kim");

        Assert.Equal(ImportJobState.Validating, job.State);
        Assert.Equal((2, 1, "kim", "upload.csv"), (job.RowCount, job.ErrorRowCount, job.CreatedBy, job.Source));
        Assert.Equal(0, _target.Writes);
    }

    [Fact]
    public async Task Validation_adds_the_targets_issues_and_a_clean_job_commits_and_reverts()
    {
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"], ["B", "Banana"]);
        Assert.Equal(ImportJobState.Validated, job.State);
        Assert.True(job.CanCommit);

        var commit = await service.CommitAsync(job.Id, "lee");
        Assert.True(commit.Accepted);
        Assert.Equal(ImportJobState.Committing, commit.Job!.State);
        Assert.Empty(_data.Records); // the request queues; it does not write

        await Drain(service);
        job = (await service.FindAsync(job.Id))!;
        Assert.Equal((ImportJobState.Committed, "lee"), (job.State, job.CommittedBy));
        Assert.Equal(["A", "B"], _data.Records.Keys.Order());

        Assert.True((await service.RevertAsync(job.Id, "park")).Accepted);
        await Drain(service);
        job = (await service.FindAsync(job.Id))!;
        Assert.Equal((ImportJobState.Reverted, "park"), (job.State, job.RevertedBy));
        Assert.Empty(_data.Records);
    }

    [Fact]
    public async Task Revert_puts_back_what_the_commit_changed()
    {
        _data.Records["A"] = ("Old apple", 1);
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"], ["B", "Banana"]);
        await service.CommitAsync(job.Id);
        await Drain(service);
        Assert.Equal("Apple", _data.Records["A"].Value);

        await service.RevertAsync(job.Id);
        await Drain(service);

        Assert.Equal(["A"], _data.Records.Keys);
        Assert.Equal("Old apple", _data.Records["A"].Value);
    }

    [Fact]
    public async Task A_job_with_errors_cannot_be_committed_until_the_row_is_fixed()
    {
        _target.ForbiddenCode = "X";
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"], ["X", "Forbidden"]);

        Assert.Equal(1, job.ErrorRowCount);
        var rows = await service.RowsAsync(job.Id);
        Assert.Contains(rows.Single(r => r.Number == 3).Issues, i => i.Code == "forbidden");
        Assert.Equal(ImportRefusalCodes.HasErrors, (await service.CommitAsync(job.Id)).Refusal);

        var edit = await service.EditRowAsync(job.Id, 3, new Dictionary<string, string?> { ["code"] = "C" });
        Assert.True(edit.Accepted);
        Assert.Equal(ImportJobState.Validating, edit.Job!.State);
        await Drain(service);

        job = (await service.FindAsync(job.Id))!;
        Assert.Equal((ImportJobState.Validated, 0), (job.State, job.ErrorRowCount));
        var fixedRow = (await service.RowsAsync(job.Id)).Single(r => r.Number == 3);
        Assert.Equal(("C", "Forbidden"), (fixedRow.Get<string>("code"), fixedRow.Get<string>("name")));
        Assert.Empty(fixedRow.Issues);
    }

    [Fact]
    public async Task Revert_while_the_commit_runs_is_refused_and_so_is_commit_while_reverting()
    {
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"]);
        await service.CommitAsync(job.Id);

        Assert.Equal(ImportRefusalCodes.Committing, (await service.RevertAsync(job.Id)).Refusal);
        Assert.Equal(ImportRefusalCodes.Committing, (await service.CommitAsync(job.Id)).Refusal);
        Assert.Equal(ImportRefusalCodes.Committing, (await service.EditRowAsync(job.Id, 2, new Dictionary<string, string?>())).Refusal);

        await Drain(service);
        await service.RevertAsync(job.Id);
        Assert.Equal(ImportRefusalCodes.Reverting, (await service.CommitAsync(job.Id)).Refusal);
        Assert.Equal(ImportRefusalCodes.Reverting, (await service.RevertAsync(job.Id)).Refusal);

        await Drain(service);
        Assert.Equal(ImportRefusalCodes.Finished, (await service.RevertAsync(job.Id)).Refusal);
        Assert.Equal(ImportRefusalCodes.Finished, (await service.CommitAsync(job.Id)).Refusal);
    }

    [Fact]
    public async Task A_commit_the_target_refuses_writes_nothing_and_puts_the_issue_on_its_row()
    {
        _target.FailOnWriteCode = "B";
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"], ["B", "Banana"]);

        await service.CommitAsync(job.Id, "lee");
        await Drain(service);

        job = (await service.FindAsync(job.Id))!;
        Assert.Equal((ImportJobState.Validated, 1, null), (job.State, job.ErrorRowCount, job.CommittedBy));
        Assert.Empty(_data.Records);
        Assert.Contains((await service.RowsAsync(job.Id)).Single(r => r.Number == 3).Issues, i => i.Code == "taken");
    }

    [Fact]
    public async Task A_commit_that_throws_writes_nothing_and_says_so_on_the_job_without_the_exception_text()
    {
        _target.Throw = new InvalidOperationException("secret connection detail");
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"]);

        await service.CommitAsync(job.Id);
        await Drain(service);

        job = (await service.FindAsync(job.Id))!;
        Assert.Equal(ImportJobState.Validated, job.State);
        Assert.Empty(_data.Records);
        var issue = Assert.Single(job.JobIssues);
        Assert.Equal(ImportIssueCodes.Failed, issue.Code);
        Assert.DoesNotContain("secret", issue.Message);

        // A retry is allowed, and the failure it reported is cleared by it.
        _target.Throw = null;
        var retry = await service.CommitAsync(job.Id);
        Assert.True(retry.Accepted);
        Assert.Empty(retry.Job!.JobIssues);
        await Drain(service);
        Assert.Equal(ImportJobState.Committed, (await service.FindAsync(job.Id))!.State);
    }

    [Fact]
    public async Task A_record_changed_since_the_commit_refuses_the_whole_revert()
    {
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"], ["B", "Banana"]);
        await service.CommitAsync(job.Id);
        await Drain(service);
        _data.Put("B", "Changed by someone else");

        await service.RevertAsync(job.Id);
        await Drain(service);

        job = (await service.FindAsync(job.Id))!;
        Assert.Equal((ImportJobState.Committed, null), (job.State, job.RevertedBy));
        Assert.Contains(job.JobIssues, i => i.Code == ImportIssueCodes.ChangedSinceCommit);
        Assert.Equal("Apple", _data.Records["A"].Value); // never partial
    }

    [Fact]
    public async Task Two_workers_never_hold_the_same_job_and_a_lapsed_lease_is_taken_over()
    {
        var one = Service("w1", TimeSpan.FromMinutes(1));
        var two = Service("w2", TimeSpan.FromMinutes(1));
        var job = await one.StageAsync("items-upload", [["Code"], ["A"]]);

        var first = await _store.ClaimNextAsync("w1", _time.GetUtcNow(), _time.GetUtcNow().AddMinutes(1));
        Assert.NotNull(first);
        Assert.False(await two.ProcessNextAsync()); // held

        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.True(await two.ProcessNextAsync()); // the lease lapsed: w2 takes over and validates

        // w1 wakes up and tries to finish with what it read: its version is gone, so nothing it does is stored.
        Assert.False(_store.TryUpdate(first! with { State = ImportJobState.Validated, Version = first.Version + 1 }, first.Version));
        Assert.Equal(ImportJobState.Validated, (await one.FindAsync(job.Id))!.State);
    }

    [Fact]
    public async Task A_commit_whose_lease_was_taken_over_writes_nothing()
    {
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"]);
        await service.CommitAsync(job.Id);
        var claimed = (await _store.ClaimNextAsync("w1", _time.GetUtcNow(), _time.GetUtcNow().AddMinutes(1)))!;
        _store.Jobs[job.Id] = claimed with { Version = claimed.Version + 1, LeaseOwner = "w2" }; // another worker took it

        var outcome = await new MemoryCommitter(_store, _data).CommitAsync(
            claimed, claimed with { State = ImportJobState.Committed, Version = claimed.Version + 1 },
            await service.RowsAsync(job.Id), _target, new(claimed, Template));

        Assert.Equal(ImportWorkResult.Lost, outcome.Result);
        Assert.Empty(_data.Records);
    }

    [Fact]
    public async Task Discard_ends_a_validated_job_and_is_refused_once_committed()
    {
        var service = Service();
        var a = await StagedAndValidated(service, ["A", "Apple"]);
        Assert.Equal(ImportJobState.Discarded, (await service.DiscardAsync(a.Id)).Job!.State);

        var b = await StagedAndValidated(service, ["B", "Banana"]);
        await service.CommitAsync(b.Id);
        await Drain(service);
        Assert.Equal(ImportRefusalCodes.Committed, (await service.DiscardAsync(b.Id)).Refusal);
    }

    [Fact]
    public async Task An_unknown_job_is_not_found_and_an_unknown_template_or_too_many_rows_is_refused()
    {
        var service = Service();

        var missing = await service.CommitAsync("nope");
        Assert.Equal((null, null), (missing.Job, missing.Refusal));
        Assert.False(missing.Accepted);
        await Assert.ThrowsAsync<ArgumentException>(() => service.StageAsync("nope", [["Code"], ["A"]]));

        var small = new IyuImportService(_store, new MemoryCommitter(_store, _data), [_target],
            Options.Create(new IyuBulkImportOptions { MaxRows = 1 }.AddTemplate(Template)), _time, NullLogger<IyuImportService>.Instance);
        var ex = await Assert.ThrowsAsync<ImportInputException>(() => small.StageCsvAsync("items-upload", new StringReader("Code\nA\nB\n")));
        Assert.Equal(ImportInputException.TooManyRows, ex.Code);
    }

    [Fact]
    public async Task Value_rules_come_from_the_rule_source_and_apply_again_at_validation()
    {
        var rules = new RuleSource();
        var service = new IyuImportService(_store, new MemoryCommitter(_store, _data), [_target],
            Options.Create(new IyuBulkImportOptions().AddTemplate(new ImportTemplate("coded", "items",
                [new("code", "Code", ImportValueKind.Code, Required: true) { Codes = ["DAY", "NIGHT"] }]))),
            _time, NullLogger<IyuImportService>.Instance, rules);

        var job = await service.StageAsync("coded", [["Code"], ["주간"]]);
        Assert.Equal(1, job.ErrorRowCount);

        rules.Rules = [new("code", "주간", "DAY")]; // a person adds the rule; the job's next validation picks it up
        await Drain(service);

        Assert.Equal(0, (await service.FindAsync(job.Id))!.ErrorRowCount);
    }

    [Fact]
    public void Host_does_not_start_without_its_ports_or_with_a_template_whose_target_is_missing()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddIyuBulkImport(o => o.AddTemplate(Template).AddTemplate(new ImportTemplate("other", "missing", [new("a", "A")])));
        using var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetServices<IHostedService>().ToList());

        Assert.Contains("IImportJobStore", ex.Message);
        Assert.Contains("IImportCommitter", ex.Message);
        Assert.Contains("'items'", ex.Message);
        Assert.Contains("'missing'", ex.Message);
    }

    [Fact]
    public void Options_refuse_a_template_declared_twice()
    {
        var validator = new IyuBulkImportOptionsValidator();

        Assert.Contains("declared twice", validator.Validate(null, new IyuBulkImportOptions().AddTemplate(Template).AddTemplate(Template)).FailureMessage);
    }

    [Fact]
    public void A_host_without_a_template_starts_only_with_a_template_source()
    {
        ServiceCollection Host()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IImportJobStore>(_store);
            services.AddSingleton<IImportCommitter>(new MemoryCommitter(_store, _data));
            services.AddIyuBulkImport(_ => { });
            return services;
        }

        using var none = Host().BuildServiceProvider();
        Assert.Contains("IImportTemplateSource", Assert.Throws<InvalidOperationException>(() => none.GetServices<IHostedService>().ToList()).Message);

        using var some = Host().AddSingleton<IImportTemplateSource>(_source).BuildServiceProvider();
        Assert.NotEmpty(some.GetServices<IHostedService>().ToList());
    }

    [Fact]
    public async Task A_job_keeps_to_the_template_version_it_was_staged_against()
    {
        _source.Add("1", new ImportColumn("code", "Code", Required: true));
        var service = SourceService();
        var job = await service.StageAsync("lists", [["Code"], ["A"]]);
        _source.Add("2", new ImportColumn("code", "Code", Required: true), new ImportColumn("name", "Name", Required: true));

        await Drain(service);
        job = (await service.FindAsync(job.Id))!;
        Assert.Equal(("1", "items", true), (job.TemplateVersion, job.Target, job.CanCommit));
        await service.CommitAsync(job.Id);
        await Drain(service);
        Assert.Equal("1", _target.WrittenWith!.Version);

        Assert.Equal(ImportJobState.Mapping, (await service.StageAsync("lists", [["Code"], ["B"]])).State);   // version 2 wants the name too
    }

    [Fact]
    public async Task A_template_that_is_gone_stops_the_job_with_an_issue_and_leaves_a_committed_one_revertible()
    {
        _source.Add("1", new ImportColumn("code", "Code", Required: true));
        var service = SourceService();
        var committed = await service.StageAsync("lists", [["Code"], ["A"]]);
        await Drain(service);
        await service.CommitAsync(committed.Id);
        await Drain(service);
        var waiting = await service.StageAsync("lists", [["Code"], ["B"]]);
        var versions = _source.Versions.ToList();
        _source.Versions.Clear();

        await Drain(service);
        var job = (await service.FindAsync(waiting.Id))!;
        Assert.Equal((ImportJobState.Validated, ImportIssueCodes.TemplateMissing), (job.State, Assert.Single(job.JobIssues).Code));
        Assert.Equal(ImportRefusalCodes.HasErrors, (await service.CommitAsync(job.Id, excludeErrorRows: true)).Refusal);

        await service.RevertAsync(committed.Id);
        await Drain(service);
        Assert.Equal(ImportJobState.Reverted, (await service.FindAsync(committed.Id))!.State);

        _source.Versions.AddRange(versions);
        await service.RevalidateAsync(job.Id);
        await Drain(service);
        Assert.True((await service.FindAsync(job.Id))!.CanCommit);
    }

    [Fact]
    public async Task A_template_source_has_to_name_the_version()
    {
        _source.Add(null, new ImportColumn("code", "Code"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => SourceService().StageAsync("lists", [["Code"], ["A"]]));
        await Assert.ThrowsAsync<ArgumentException>(() => SourceService().StageAsync("nothing", [["Code"], ["A"]]));
        Assert.Empty(_store.Jobs);
    }

    [Fact]
    public async Task A_job_waiting_for_its_columns_refuses_everything_but_the_link_and_the_discard()
    {
        var service = Service();
        var job = await service.StageAsync("items-upload", [["Product", "Name"], ["A", "Apple"]]);

        Assert.Equal((ImportJobState.Mapping, 0), (job.State, job.RowCount));
        Assert.Equal((1, 2), (job.Layout!.HeaderRow, Assert.Single(job.Layout.Columns).Value));   // the guess: «name» is column 2
        Assert.Contains(job.JobIssues, i => i is { Code: ImportIssueCodes.MissingColumn, Column: "code" });
        Assert.False(await service.ProcessNextAsync());
        Assert.Equal(ImportRefusalCodes.Mapping, (await service.CommitAsync(job.Id)).Refusal);
        Assert.Equal(ImportRefusalCodes.Mapping, (await service.RevertAsync(job.Id)).Refusal);
        Assert.Equal(ImportRefusalCodes.Mapping, (await service.RevalidateAsync(job.Id)).Refusal);
        Assert.Equal(ImportRefusalCodes.Mapping, (await service.EditRowAsync(job.Id, 2, new Dictionary<string, string?>())).Refusal);

        var still = await service.MapAsync(job.Id, new(1, new Dictionary<string, int> { ["name"] = 2 }));
        Assert.Equal((true, ImportJobState.Mapping), (still.Accepted, still.Job!.State));
        await Assert.ThrowsAsync<ArgumentException>(() => service.MapAsync(job.Id, new(1, new Dictionary<string, int> { ["code"] = 3 })));
        await Assert.ThrowsAsync<ArgumentException>(() => service.MapAsync(job.Id, new(9, new Dictionary<string, int> { ["code"] = 1 })));
        await Assert.ThrowsAsync<ArgumentException>(() => service.MapAsync(job.Id, new(1, new Dictionary<string, int> { ["colour"] = 1 })));

        Assert.True((await service.MapAsync(job.Id, new(1, new Dictionary<string, int> { ["code"] = 1, ["name"] = 2 }))).Accepted);
        await Drain(service);
        Assert.True((await service.FindAsync(job.Id))!.CanCommit);
        Assert.Equal("Apple", Assert.Single(await service.RowsAsync(job.Id)).Get<string>("name"));
    }

    [Fact]
    public async Task A_waiting_job_can_be_thrown_away_and_a_committed_one_cannot_be_linked_again()
    {
        var service = Service();
        var waiting = await service.StageAsync("items-upload", [["Product"], ["A"]]);
        Assert.Equal(ImportJobState.Discarded, (await service.DiscardAsync(waiting.Id)).Job!.State);

        var job = await StagedAndValidated(service, ["A", "Apple"]);
        await service.CommitAsync(job.Id);
        await Drain(service);
        Assert.Equal(ImportRefusalCodes.Committed, (await service.MapAsync(job.Id, job.Layout!)).Refusal);
        Assert.Equal(ImportRefusalCodes.Committed, (await service.RevalidateAsync(job.Id)).Refusal);
    }

    [Fact]
    public async Task Leaving_the_wrong_rows_out_needs_a_right_one()
    {
        _target.ForbiddenCode = "X";
        var service = Service();
        var job = await StagedAndValidated(service, ["X", "Forbidden"]);

        Assert.False(job.CanCommitWithoutErrorRows);
        Assert.Equal(ImportRefusalCodes.HasErrors, (await service.CommitAsync(job.Id, excludeErrorRows: true)).Refusal);
    }

    [Fact]
    public async Task A_refused_commit_forgets_that_rows_were_to_be_left_out()
    {
        _target.ForbiddenCode = "X";
        _target.FailOnWriteCode = "A";
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"], ["X", "Forbidden"], ["C", "Cherry"]);
        await service.CommitAsync(job.Id, excludeErrorRows: true);
        await Drain(service);

        job = (await service.FindAsync(job.Id))!;
        Assert.Equal((ImportJobState.Validated, false, 2, 0), (job.State, job.ExcludeErrorRows, job.ErrorRowCount, job.ExcludedRowCount));

        await service.CommitAsync(job.Id, excludeErrorRows: true);   // without the row the write refused as well
        await Drain(service);
        Assert.Equal(["C"], _data.Records.Keys);
        Assert.Equal(2, (await service.FindAsync(job.Id))!.ExcludedRowCount);
    }

    [Fact]
    public async Task An_issue_of_the_whole_input_from_the_target_blocks_the_commit_until_the_next_validation()
    {
        var closed = new ImportIssue(0, null, ImportIssueSeverity.Error, "closed", "The period is closed.");
        _target.Validation = closed;
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"]);
        Assert.Equal("closed", Assert.Single(job.JobIssues).Code);
        Assert.False(job.CanCommit);

        _target.Validation = null;
        await service.RevalidateAsync(job.Id);
        await Drain(service);
        Assert.True((await service.FindAsync(job.Id))!.CanCommit);

        _target.Writing = closed;   // closed between the validation and the write
        await service.CommitAsync(job.Id);
        await Drain(service);
        Assert.Equal("closed", Assert.Single((await service.FindAsync(job.Id))!.JobIssues).Code);

        _target.Writing = null;
        await service.RevalidateAsync(job.Id);
        await Drain(service);
        Assert.True((await service.FindAsync(job.Id))!.CanCommit);
    }

    [Fact]
    public async Task A_validation_writes_only_the_rows_it_changed()
    {
        _target.ForbiddenCode = "X";
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"], ["X", "Forbidden"], ["C", "Cherry"]);
        Assert.Equal([3], _store.LastRowsWritten);

        _target.ForbiddenCode = "C";
        await service.RevalidateAsync(job.Id);
        await Drain(service);
        Assert.Equal([3, 4], _store.LastRowsWritten);   // the issue went from one row to the other
        Assert.Equal([4], (await service.RowsAsync(job.Id)).Where(r => r.HasErrors).Select(r => r.Number));
    }

    [Fact]
    public async Task The_target_can_refuse_a_revert()
    {
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"]);
        await service.CommitAsync(job.Id);
        await Drain(service);
        _target.Reverting = new(0, null, ImportIssueSeverity.Error, "issued", "The stock was issued.");

        await service.RevertAsync(job.Id);
        await Drain(service);

        job = (await service.FindAsync(job.Id))!;
        Assert.Equal((ImportJobState.Committed, "issued"), (job.State, Assert.Single(job.JobIssues).Code));
        Assert.Equal(["A"], _data.Records.Keys);
    }

    private sealed class TemplateSource : IImportTemplateSource
    {
        public List<ImportTemplate> Versions { get; } = [];

        public void Add(string? version, params ImportColumn[] columns) => Versions.Add(new("lists", "items", columns) { Version = version });

        public Task<ImportTemplate?> FindAsync(string templateKey, string? version, CancellationToken cancellationToken = default) =>
            Task.FromResult(Versions.LastOrDefault(t => t.Key == templateKey && (version is null || t.Version == version)));
    }

    [Fact]
    public async Task A_validation_that_fails_stops_the_job_where_it_can_be_validated_again_or_discarded()
    {
        var service = Service();
        _target.ThrowOnValidate = new InvalidOperationException("secret detail");

        var job = await StagedAndValidated(service, ["A", "Apple"]);

        Assert.Equal((ImportJobState.Validated, false, false), (job.State, job.CanCommit, job.CanCommitWithoutErrorRows));
        var issue = Assert.Single(job.JobIssues);
        Assert.Equal(ImportIssueCodes.ValidationFailed, issue.Code);
        Assert.DoesNotContain("secret", issue.Message);
        Assert.False(await service.ProcessNextAsync());

        _target.ThrowOnValidate = null;
        Assert.Null((await service.RevalidateAsync(job.Id)).Refusal);
        await Drain(service);
        job = (await service.FindAsync(job.Id))!;
        Assert.True(job.CanCommit);
        Assert.Empty(job.JobIssues);
    }

    [Fact]
    public async Task A_timeout_of_the_targets_own_is_a_failed_commit_and_not_a_stopped_worker()
    {
        var service = Service();
        var job = await StagedAndValidated(service, ["A", "Apple"]);
        _target.Throw = new TaskCanceledException("timeout");
        await service.CommitAsync(job.Id);

        Assert.True(await service.ProcessNextAsync());

        job = (await service.FindAsync(job.Id))!;
        Assert.Equal(ImportJobState.Validated, job.State);
        Assert.Equal(ImportIssueCodes.Failed, Assert.Single(job.JobIssues).Code);
    }

    [Fact]
    public async Task A_job_staged_before_its_template_lost_a_column_is_validated_and_edited_without_it()
    {
        var service = SourceService();
        _source.Add("1", new("code", "Code", Required: true), new("name", "Name"));
        var job = await service.StageAsync("lists", [["Code", "Name"], ["A", "Apple"]]);
        await Drain(service);
        _source.Versions.Clear();
        _source.Add("1", new ImportColumn("code", "Code", Required: true));

        await service.RevalidateAsync(job.Id);
        await Drain(service);

        Assert.True((await service.FindAsync(job.Id))!.CanCommit);
        Assert.Null((await service.EditRowAsync(job.Id, 2, new Dictionary<string, string?> { ["code"] = "B" })).Refusal);
        Assert.Equal("B", Assert.Single(await service.RowsAsync(job.Id)).Get<string>("code"));
    }

    [Fact]
    public async Task Hosted_worker_works_the_queue()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IImportJobStore>(_store);
        services.AddSingleton<IImportCommitter>(new MemoryCommitter(_store, _data));
        services.AddSingleton<IImportTarget>(_target);
        services.AddIyuBulkImport(o => { o.AddTemplate(Template); o.PollInterval = TimeSpan.FromMilliseconds(20); });
        await using var provider = services.BuildServiceProvider();
        var hosted = provider.GetServices<IHostedService>().ToList();
        foreach (var h in hosted) await h.StartAsync(default);

        try
        {
            await using var scope = provider.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<IyuImportService>();
            var job = await service.StageAsync("items-upload", [["Code"], ["A"]]);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while ((await service.FindAsync(job.Id))!.State != ImportJobState.Validated && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Assert.Equal(ImportJobState.Validated, (await service.FindAsync(job.Id))!.State);
        }
        finally
        {
            foreach (var h in hosted) await h.StopAsync(default);
        }
    }

    private sealed class RuleSource : IImportRuleSource
    {
        public IReadOnlyList<ImportValueRule> Rules { get; set; } = [];

        public Task<IReadOnlyList<ImportValueRule>> RulesAsync(string templateKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(Rules);
    }
}
