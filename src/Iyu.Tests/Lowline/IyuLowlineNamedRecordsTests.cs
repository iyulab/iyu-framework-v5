using System.Security.Claims;
using Iyu.Lowline;
using Iyu.Lowline.EntityFrameworkCore;
using Lowline;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Iyu.Tests.Lowline;

/// <summary>
/// A suggestion that rests on a settled record names that record by its id. The records of a space are not all open to
/// everyone who writes in it, so an id leaves the server only when the form's hook says this caller may know of the record.
/// </summary>
public sealed class IyuLowlineNamedRecordsTests : IAsyncLifetime
{
    private const string TicketForm =
        """{"form":{"fields":[{"name":"note","kind":"text"},{"name":"team","kind":"choice","choices":["printing","network"]}]}}""";

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"iyu-lowline-{Guid.NewGuid():N}.db");
    private readonly TicketHook _hook = new();
    private ServiceProvider _provider = null!;

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<LowlineTestDb>(o => o.UseSqlite($"Data Source={_file}"));
        services.AddIyuLowline<LowlineTestDb, LowlineTestRecord, LowlineTestTuning>(o => o.Engine.Form("ticket", TicketForm));
        services.AddScoped<ILowlineFormHook>(_ => _hook);
        _provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = _provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<LowlineTestDb>().Database.EnsureCreated();
        var settle = scope.ServiceProvider.GetRequiredService<IyuLowlineSettleService>();
        // No note is settled twice, so no value answers for another and the engine comes to rely on likeness.
        string[] printing = ["printer jams near the tray", "toner cartridge leaks powder", "scanner glass shows stripes"];
        string[] network = ["wifi signal drops overhead", "router lamp keeps blinking", "cable socket feels loose"];
        for (var i = 0; i < 400; i++)
        {
            _hook.Rows[$"t{i}"] = i % 2 == 0
                ? ($"{printing[i / 2 % 3]} ref {i:000}", "printing")
                : ($"{network[i / 2 % 3]} ref {i:000}", "network");
            Assert.True((await settle.SettleAsync("ticket", $"t{i}", draft: null, Alice)).Settled);
        }
        await _provider.GetRequiredService<LowlineForms>().WhenTunedAsync(new LowlineScope("ticket", "plant-a"));
    }

    public Task DisposeAsync()
    {
        _provider.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_file);
        return Task.CompletedTask;
    }

    private static ClaimsPrincipal Alice { get; } = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"));

    private async Task<Proposal> Propose()
    {
        await using var scope = _provider.CreateAsyncScope();
        var outcome = await scope.ServiceProvider.GetRequiredService<IyuLowlineProposeService>().ProposeAsync(
            "ticket", "new", new Dictionary<string, FieldValue> { ["note"] = "printer jams near the tray ref 900" }, Alice);
        return outcome.Proposals!.Single(p => p.Field == "team");
    }

    [Fact]
    public async Task A_record_the_hook_does_not_name_is_left_out_and_the_suggestion_stays()
    {
        var proposal = await Propose();

        Assert.Equal("printing", proposal.Suggestion?.Value);
        Assert.Contains(proposal.Basis, b => b.Kind == "record" && b.Similarity is not null);
        Assert.All(proposal.Basis, b => Assert.Null(b.Id));
        var asked = Assert.Single(_hook.Asked);
        Assert.NotEmpty(asked);
        Assert.Subset(_hook.Rows.Keys.ToHashSet(), asked.ToHashSet());
    }

    [Fact]
    public async Task A_record_the_hook_names_keeps_its_id_and_the_others_lose_theirs()
    {
        await Propose();
        var known = _hook.Asked.Single().First();
        _hook.Viewable = [known];

        var proposal = await Propose();

        Assert.Equal([known], proposal.Basis.Select(b => b.Id).OfType<string>().Distinct());
    }

    /// <summary>
    /// The filter knows the basis by its members. One the engine adds may carry a record id of its own, so a new engine
    /// version stops here until someone has looked.
    /// </summary>
    [Fact]
    public void Every_member_of_a_basis_is_one_the_filter_was_written_for() =>
        Assert.Equal(["Field", "Id", "Kind", "Similarity", "Value"], typeof(Basis).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal));

    private sealed class TicketHook : ILowlineFormHook
    {
        public Dictionary<string, (string Note, string Team)> Rows { get; } = [];

        /// <summary>Null leaves the interface's own answer.</summary>
        public HashSet<string>? Viewable { get; set; }

        public List<IReadOnlySet<string>> Asked { get; } = [];

        public string Form => "ticket";

        public Task<LowlineFormContext?> OpenAsync(string recordId, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            Task.FromResult<LowlineFormContext?>(new("plant-a"));

        public Task<LowlineSavedRecord?> ReadSavedAsync(string recordId, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.TryGetValue(recordId, out var row)
                ? new LowlineSavedRecord("plant-a", new Dictionary<string, FieldValue> { ["note"] = row.Note, ["team"] = row.Team })
                : null);

        public Task<IReadOnlySet<string>> ViewableRecordsAsync(
            IReadOnlySet<string> recordIds, LowlineFormContext context, ClaimsPrincipal user, CancellationToken cancellationToken)
        {
            Asked.Add(recordIds);
            return Viewable is null
                ? new Silent().AskDefault(recordIds, context, user, cancellationToken)
                : Task.FromResult<IReadOnlySet<string>>(Viewable);
        }
    }

    /// <summary>A hook written before the question existed: it answers with the interface's default.</summary>
    private sealed class Silent : ILowlineFormHook
    {
        public string Form => "ticket";

        public Task<LowlineFormContext?> OpenAsync(string recordId, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            Task.FromResult<LowlineFormContext?>(null);

        public Task<LowlineSavedRecord?> ReadSavedAsync(string recordId, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            Task.FromResult<LowlineSavedRecord?>(null);

        public Task<IReadOnlySet<string>> AskDefault(
            IReadOnlySet<string> recordIds, LowlineFormContext context, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            ((ILowlineFormHook)this).ViewableRecordsAsync(recordIds, context, user, cancellationToken);
    }
}
