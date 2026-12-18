using Iyu.AI.Conversations;
using Iyu.AI.Conversations.EntityFrameworkCore;
using Iyu.Tests.DataQuery;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Iyu.Tests.AI;

/// <summary>The two tables as PostgreSQL holds them by default: times as <c>timestamp with time zone</c>, the owner as a <c>uuid</c>.</summary>
public class PostgreSqlConversationDb(DbContextOptions<PostgreSqlConversationDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<GuidOwnerConversationRow>().ToTable("conversation").HasQueryFilter(c => c.DeletedAt == null);
        modelBuilder.Entity<ConversationTurnEntity>().ToTable("conversation_turn").Ignore(t => t.Conversation);
    }
}

/// <summary>
/// What the store asks of PostgreSQL that SQLite does not tell: a time compared with a time written in another offset, an owner compared
/// as a <c>uuid</c>, and the join an operator's list reads through. Runs only against a live PostgreSQL (<c>IYU_TEST_POSTGRES</c>).
/// </summary>
public sealed class PostgreSqlConversationStoreTests(PostgreSqlDatabase database) : IClassFixture<PostgreSqlDatabase>
{
    private async Task<PostgreSqlConversationDb> OpenAsync()
    {
        var db = new PostgreSqlConversationDb(new DbContextOptionsBuilder<PostgreSqlConversationDb>().UseNpgsql(database.ConnectionString).Options);
        await db.Database.EnsureCreatedAsync();
        // The database is shared with the other tests of the fixture, which made it: only the two tables are this test's.
        if (!await db.Database.SqlQuery<bool>($"SELECT to_regclass('conversation_turn') IS NOT NULL AS \"Value\"").SingleAsync())
            await db.Database.ExecuteSqlRawAsync(db.Database.GenerateCreateScript());
        return db;
    }

    [PostgreSqlFact]
    public async Task An_operators_list_and_a_rating_run_on_postgresql_with_times_written_in_any_offset()
    {
        await using var db = await OpenAsync();
        var store = new EFConversationStore<PostgreSqlConversationDb, GuidOwnerConversationRow, ConversationTurnEntity>(db);
        var (ada, eve) = (Guid.NewGuid(), Guid.NewGuid());
        var (hers, his) = (Guid.NewGuid(), Guid.NewGuid());
        var now = DateTimeOffset.UtcNow;
        var first = new ConversationTurn(Guid.NewGuid(), hers, "one", now.AddMinutes(-2), ConversationTurnState.Running);
        var second = new ConversationTurn(Guid.NewGuid(), his, "two", now.AddMinutes(-1), ConversationTurnState.Running);
        Assert.Equal(ConversationBegin.Begun, await store.BeginAsync(new(hers, ada.ToString(), "one", first.AskedAt), isNew: true, first));
        Assert.Equal(ConversationBegin.Begun, await store.BeginAsync(new(his, eve.ToString(), "two", second.AskedAt), isNew: true, second));
        Assert.True(await store.EndAsync(first with { State = ConversationTurnState.Completed, Text = "a", Engine = "e", Outcome = "answered", EndedAt = now }));
        Assert.True(await store.RateAsync(hers, first.Id, ConversationRating.Bad, "why"));
        Assert.False(await store.RateAsync(his, second.Id, ConversationRating.Good, null));
        Assert.True(await store.DeleteAsync(his, eve.ToString(), now));

        var seoul = TimeSpan.FromHours(9);
        var window = new ConversationLogFilter { From = now.AddHours(-1).ToOffset(seoul), To = now.AddHours(1).ToOffset(seoul) };
        var all = await store.LogAsync(window, 0, 10);
        Assert.Equal([second.Id, first.Id], all.Select(e => e.Turn.Id));
        Assert.Equal((eve.ToString("N"), true, ada.ToString("N"), false), (all[0].OwnerId, all[0].Deleted, all[1].OwnerId, all[1].Deleted));
        Assert.Equal((ConversationRating.Bad, "why"), (all[1].Turn.Rating, all[1].Turn.RatingReason));

        Assert.Equal([first.Id], (await store.LogAsync(window with { OwnerId = ada.ToString("D").ToUpperInvariant() }, 0, 10)).Select(e => e.Turn.Id));
        Assert.Empty(await store.LogAsync(window with { OwnerId = "nobody" }, 0, 10));
        Assert.Equal([first.Id], (await store.LogAsync(new() { Rating = ConversationLogFilter.AnyRating, Engine = "e", Outcome = "answered", State = ConversationTurnState.Completed }, 0, 10)).Select(e => e.Turn.Id));
        Assert.Equal([second.Id], (await store.LogAsync(new() { State = ConversationTurnState.Running, Rating = ConversationLogFilter.NoRating }, 0, 10)).Select(e => e.Turn.Id));
        Assert.Empty(await store.LogAsync(new() { To = now.AddHours(-1).ToOffset(seoul) }, 0, 10));
        Assert.True((await store.FindLogEntryAsync(second.Id))!.Deleted);
    }
}
