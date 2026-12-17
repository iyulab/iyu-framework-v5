using Iyu.AI.Conversations;
using Iyu.AI.Conversations.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Iyu.Tests.AI;

/// <summary>A conversation row whose owner is a <c>Guid</c> column, written as the interface's own note says.</summary>
public class GuidOwnerConversationRow : IConversationRow
{
    public Guid Id { get; set; }

    public Guid OwnerId { get; set; }

    string IConversationRow.OwnerId { get => OwnerId.ToString("N"); set => OwnerId = Guid.Parse(value); }

    public string Title { get; set; } = "";

    public DateTimeOffset LastAskedAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>A context that keeps deleted rows out of its queries with a filter of its own, and says nothing of how the two tables relate.</summary>
public class GuidOwnerConversationDb(DbContextOptions<GuidOwnerConversationDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<GuidOwnerConversationRow>().HasQueryFilter(c => c.DeletedAt == null);
        modelBuilder.Entity<ConversationTurnEntity>().Ignore(t => t.Conversation);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
}

/// <summary>A context that maps the conversations only, with their title under another name.</summary>
public class HalfConversationDb(DbContextOptions<HalfConversationDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<ConversationEntity>().Ignore(c => c.Title);
}

/// <summary>What the store promises, where a route cannot show it: a typed owner column, ids held by anybody, one end per turn, a removal.</summary>
public sealed class EFConversationStoreTests : IDisposable
{
    private readonly SharedMemorySqlite _database = new();

    public void Dispose() => _database.Dispose();

    private GuidOwnerConversationDb Open()
    {
        var db = new GuidOwnerConversationDb(new DbContextOptionsBuilder<GuidOwnerConversationDb>().UseSqlite(_database.ConnectionString).Options);
        db.Database.EnsureCreated();
        return db;
    }

    private static EFConversationStore<GuidOwnerConversationDb, GuidOwnerConversationRow, ConversationTurnEntity> Store(GuidOwnerConversationDb db) => new(db);

    private static ConversationTurn Turn(Guid conversation) =>
        new(Guid.NewGuid(), conversation, "q", DateTimeOffset.UtcNow, ConversationTurnState.Running);

    [Fact]
    public async Task An_owner_kept_as_a_guid_is_matched_however_the_claim_writes_it_and_a_claim_that_is_none_matches_nobody()
    {
        await using var db = Open();
        var store = Store(db);
        var (owner, id) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(ConversationBegin.Begun, await store.BeginAsync(new(id, owner.ToString("D"), "t", DateTimeOffset.UtcNow), isNew: true, Turn(id)));

        Assert.NotNull(await store.FindAsync(id, owner.ToString("N")));
        Assert.Single(await store.ListAsync(owner.ToString("D").ToUpperInvariant(), null, 0, 10));
        Assert.Null(await store.FindAsync(id, "ada"));
        Assert.Null(await store.FindAsync(id, Guid.NewGuid().ToString()));
    }

    [Fact]
    public async Task An_id_that_is_held_is_refused_whole_even_by_a_deleted_conversation()
    {
        await using var db = Open();
        var store = Store(db);
        var owner = Guid.NewGuid().ToString();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var turn = Turn(first);
        Assert.Equal(ConversationBegin.Begun, await store.BeginAsync(new(first, owner, "t", DateTimeOffset.UtcNow), isNew: true, turn));

        Assert.Equal(ConversationBegin.IdHeld, await store.BeginAsync(new(second, owner, "t", DateTimeOffset.UtcNow), isNew: true, turn with { ConversationId = second }));
        Assert.Null(await store.FindAsync(second, owner));

        Assert.True(await store.DeleteAsync(first, owner, DateTimeOffset.UtcNow));
        Assert.Equal(ConversationBegin.IdHeld, await store.BeginAsync(new(first, owner, "t", DateTimeOffset.UtcNow), isNew: true, Turn(first)));
        // The context is still good for the next one.
        Assert.Equal(ConversationBegin.Begun, await store.BeginAsync(new(second, owner, "t", DateTimeOffset.UtcNow), isNew: true, Turn(second)));
    }

    [Fact]
    public async Task A_question_is_not_recorded_beside_one_under_way_nor_in_a_deleted_conversation()
    {
        await using var db = Open();
        var store = Store(db);
        var conversation = new Conversation(Guid.NewGuid(), Guid.NewGuid().ToString(), "t", DateTimeOffset.UtcNow);
        var first = Turn(conversation.Id);
        await store.BeginAsync(conversation, isNew: true, first);

        Assert.Equal(ConversationBegin.TurnRunning, await store.BeginAsync(conversation, isNew: false, Turn(conversation.Id)));
        await store.RequestStopAsync(conversation.Id, first.Id);
        Assert.Equal(ConversationBegin.TurnRunning, await store.BeginAsync(conversation, isNew: false, Turn(conversation.Id)));
        Assert.True(await store.EndAsync(first with { State = ConversationTurnState.Stopped }));
        var second = Turn(conversation.Id);
        Assert.Equal(ConversationBegin.Begun, await store.BeginAsync(conversation, isNew: false, second));

        await store.EndAsync(second with { State = ConversationTurnState.Completed });
        await store.RequestStopAsync(conversation.Id, second.Id);
        Assert.Equal(ConversationTurnState.Completed, (await store.FindTurnAsync(conversation.Id, second.Id))?.State);
        await store.DeleteAsync(conversation.Id, conversation.OwnerId, DateTimeOffset.UtcNow);
        Assert.Equal(ConversationBegin.IdHeld, await store.BeginAsync(conversation, isNew: false, Turn(conversation.Id)));
        Assert.Equal(2, (await store.TurnsAsync(conversation.Id)).Count);
    }

    [Fact]
    public async Task An_owner_id_the_column_cannot_hold_is_said_to_be_the_claims_fault_without_repeating_it()
    {
        await using var db = Open();
        var id = Guid.NewGuid();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Store(db).BeginAsync(new(id, "ada@example.test", "t", DateTimeOffset.UtcNow), isNew: true, Turn(id)));

        Assert.Contains(nameof(ConversationsOptions.OwnerClaimType), ex.Message);
        Assert.DoesNotContain("ada@example.test", ex.Message);
    }

    [Fact]
    public async Task A_turn_ends_once()
    {
        await using var db = Open();
        var store = Store(db);
        var id = Guid.NewGuid();
        var turn = Turn(id);
        await store.BeginAsync(new(id, Guid.NewGuid().ToString(), "t", DateTimeOffset.UtcNow), isNew: true, turn);

        Assert.True(await store.EndAsync(turn with { State = ConversationTurnState.Stopped, Text = "half" }));
        Assert.False(await store.EndAsync(turn with { State = ConversationTurnState.Completed, Text = "whole" }));
        Assert.Equal("half", (await store.FindTurnAsync(id, turn.Id))?.Text);
    }

    [Fact]
    public async Task A_removal_takes_the_deleted_whose_time_passed_with_their_turns_and_no_other()
    {
        await using var db = Open();
        var store = Store(db);
        var owner = Guid.NewGuid().ToString();
        var now = DateTimeOffset.UtcNow;
        var (old, recent, standing) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        foreach (var id in new[] { old, recent, standing }) await store.BeginAsync(new(id, owner, "t", now), isNew: true, Turn(id));
        await store.DeleteAsync(old, owner, now.AddDays(-2));
        await store.DeleteAsync(recent, owner, now);

        Assert.Equal(1, await store.PurgeAsync(now.AddDays(-1)));

        Assert.Equal(2, await db.Set<GuidOwnerConversationRow>().IgnoreQueryFilters().CountAsync());
        Assert.Empty(await store.TurnsAsync(old));
        Assert.Single(await store.TurnsAsync(recent));
        Assert.NotNull(await store.FindAsync(standing, owner));
    }

    [Fact]
    public async Task The_host_does_not_start_on_a_context_that_does_not_map_the_tables()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<HalfConversationDb>(o => o.UseSqlite(_database.ConnectionString));
        builder.Services.AddIyuAIConversations<HalfConversationDb, ConversationEntity, ConversationTurnEntity>().AddEngine<ScriptedEngine.Port>();
        builder.Services.AddSingleton<ScriptedEngine>();
        using var host = builder.Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        Assert.Contains("map ConversationEntity.Title (the conversations)", ex.Message);
        Assert.Contains("map ConversationTurnEntity in HalfConversationDb (their turns)", ex.Message);
    }
}
