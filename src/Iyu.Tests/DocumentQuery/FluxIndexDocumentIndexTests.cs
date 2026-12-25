using Iyu.DocumentQuery;
using Iyu.DocumentQuery.FluxIndex;
using Iyu.Tests.DataQuery;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace Iyu.Tests.DocumentQuery;

/// <summary>
/// A deterministic embedding: character bigrams hashed into a small vector, so texts sharing words are close. No network, same vector for
/// the same text.
/// </summary>
internal sealed class BigramEmbeddingGenerator(string modelId = "bigram-64", int dimensions = BigramEmbeddingGenerator.Dimensions) : IEmbeddingGenerator<string, Embedding<float>>
{
    public const int Dimensions = 64;

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(v => new Embedding<float>(Embed(v)) { ModelId = modelId })));

    private float[] Embed(string text)
    {
        var v = new double[dimensions];
        var s = text.ToLowerInvariant();
        for (var i = 0; i < s.Length - 1; i++)
        {
            if (char.IsWhiteSpace(s[i]) || char.IsWhiteSpace(s[i + 1])) continue;
            var h = unchecked((int)2166136261u);
            h = unchecked((h ^ s[i]) * 16777619);
            h = unchecked((h ^ s[i + 1]) * 16777619);
            v[(int)((uint)h % dimensions)] += 1;
        }
        var norm = Math.Sqrt(v.Sum(x => x * x));
        return [.. v.Select(x => (float)(norm == 0 ? 0 : x / norm))];
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("test", null, modelId, dimensions)
        : serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}

/// <summary>A throwaway database with the pgvector extension, dropped afterwards. Needs a server image that ships pgvector.</summary>
public sealed class VectorDatabase : IAsyncLifetime
{
    public string Database { get; } = "iyu_docq_" + Guid.NewGuid().ToString("N")[..10];

    public string ConnectionString => new NpgsqlConnectionStringBuilder(PostgreSqlDatabase.AdminConnectionString) { Database = Database }.ConnectionString;

    public FluxIndexDocumentIndex Index(string model = "bigram-64", Action<FluxIndexDocumentQueryOptions>? configure = null)
    {
        var options = new FluxIndexDocumentQueryOptions
        {
            ConnectionString = ConnectionString,
            Embedding = b => b.UseEmbeddingGenerator(new BigramEmbeddingGenerator(model)),
        };
        configure?.Invoke(options);
        return new FluxIndexDocumentIndex(options);
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrEmpty(PostgreSqlDatabase.AdminConnectionString))
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
                throw new InvalidOperationException("IYU_TEST_POSTGRES must be set under CI: the document index's tests need a live server.");
            return;
        }
        await using (var admin = new NpgsqlConnection(PostgreSqlDatabase.AdminConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {Database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var extension = new NpgsqlCommand("CREATE EXTENSION IF NOT EXISTS vector", connection);
        await extension.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(PostgreSqlDatabase.AdminConnectionString)) return;
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(PostgreSqlDatabase.AdminConnectionString);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Database} WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }
}

public sealed class FluxIndexDocumentIndexTests(VectorDatabase db) : IClassFixture<VectorDatabase>
{
    private static DocumentQueryService Service(MemoryDocumentSource source, IDocumentIndex index)
    {
        var options = new DocumentQueryOptions();
        return new DocumentQueryService(source, index, new DocumentChunker(options.Chunking), Options.Create(options));
    }

    [PostgreSqlFact]
    public async Task A_document_is_indexed_found_within_its_scope_replaced_and_deleted()
    {
        await using var index = db.Index();
        var source = new MemoryDocumentSource();
        source.Put(new SourceDocument("travel", "Travel rules", "hr", "# Hotel\nA hotel night is paid up to 100.\n# Meals\nLunch is paid up to 10."));
        source.Put(new SourceDocument("board", "Board minutes", "board", "# Hotel\nThe board discussed the hotel contract."));
        var service = Service(source, index);
        Assert.Equal(IndexState.Ready, await index.CheckAsync(default));
        Assert.True(await service.SyncAsync("travel"));
        Assert.True(await service.SyncAsync("board"));
        Assert.False(await service.SyncAsync("travel"));
        Assert.Equal(2, (await index.GetPassageIdsAsync("travel", default)).Count);

        var hr = await service.SearchAsync("hotel night paid", ["hr"], top: 5);
        Assert.NotEmpty(hr);
        Assert.All(hr, c => Assert.Equal("travel", c.DocumentId));
        Assert.Equal("Hotel", hr[0].Heading);
        Assert.Equal("A hotel night is paid up to 100.", hr[0].Content);

        // The store applies the scope filter: the raw hits hold only the asked scope.
        var raw = await index.SearchAsync("hotel", ["board"], 10, null, default);
        Assert.NotEmpty(raw);
        Assert.All(raw, h => Assert.Equal("board", h.Scope));

        source.Put(new SourceDocument("travel", "Travel rules", "hr", "# Hotel\nA hotel night is paid up to 120."));
        Assert.True(await service.SyncAsync("travel"));
        var ids = await index.GetPassageIdsAsync("travel", default);
        Assert.Equal(service.PassagesOf(source.Documents["travel"]).Select(p => p.Id).ToHashSet(), ids);
        Assert.Equal("A hotel night is paid up to 120.", (await service.SearchAsync("hotel night paid", ["hr"]))[0].Content);

        await service.DeleteAsync("travel");
        Assert.Empty(await index.GetPassageIdsAsync("travel", default));
    }

    [PostgreSqlFact]
    public async Task An_index_that_makes_its_tables_uses_the_first_schema_of_the_search_path_alone()
    {
        var own = new VectorDatabase();
        await own.InitializeAsync();
        try
        {
            static Action<FluxIndexDocumentQueryOptions> Path(string path, bool migrate = true) => o =>
            {
                o.ConnectionString = new NpgsqlConnectionStringBuilder(o.ConnectionString) { SearchPath = path }.ConnectionString;
                o.AutoMigrate = migrate;
            };
            await using (var connection = new NpgsqlConnection(own.ConnectionString))
            {
                await connection.OpenAsync();
                await using var schema = new NpgsqlCommand("CREATE SCHEMA app", connection);
                await schema.ExecuteNonQueryAsync();
            }
            var source = new MemoryDocumentSource();
            source.Put(new SourceDocument("travel", "Travel rules", "hr", "# Hotel\nA hotel night is paid up to 100."));
            await using (var inPublic = own.Index(configure: Path("public")))
                Assert.True(await Service(source, inPublic).SyncAsync("travel"));

            // Another schema in front: the index starts empty there, whatever a later schema holds.
            await using (var inApp = own.Index(configure: Path("app,public")))
                Assert.Empty(await inApp.GetPassageIdsAsync("travel", default));
            // The schema named first again: the passages are where they were.
            await using (var back = own.Index(configure: Path("public")))
                Assert.Single(await back.GetPassageIdsAsync("travel", default));

            // An index that makes nothing finds its tables anywhere on the path.
            await using (var connection = new NpgsqlConnection(own.ConnectionString))
            {
                await connection.OpenAsync();
                await using var schema = new NpgsqlCommand("CREATE SCHEMA empty_first", connection);
                await schema.ExecuteNonQueryAsync();
            }
            await using (var reader = own.Index(configure: Path("empty_first,public", migrate: false)))
                Assert.Single(await reader.GetPassageIdsAsync("travel", default));
        }
        finally
        {
            await own.DisposeAsync();
        }
    }

    [PostgreSqlFact]
    public async Task A_changed_embedding_model_closes_search_until_reconcile_moves_the_index_to_it()
    {
        // A database of its own: the recorded model is the store's, and the other tests use the shared one's.
        var own = new VectorDatabase();
        await own.InitializeAsync();
        try
        {
            var source = new MemoryDocumentSource();
            source.Put(new SourceDocument("rules", "Rules", "hr", "Overtime is paid at 150 percent."));
            source.Put(new SourceDocument("leave", "Leave", "hr", "# Annual\nAnnual leave is 15 days.\n# Sick\nSick leave needs a note."));
            await using (var first = own.Index("model-a"))
                Assert.Equal(new DocumentReconcileResult(2, 2, 0), await Service(source, first).ReconcileAsync());

            await using var second = own.Index("model-b");
            var state = await second.CheckAsync(default);
            Assert.False(state.Open);
            Assert.True(state.ModelChanged);
            Assert.Contains("model-a", state.Reason);
            Assert.Empty(await Service(source, second).SearchAsync("overtime", ["hr"]));
            source.Put(new SourceDocument("rules", "Rules", "hr", "Overtime is paid at 200 percent."));
            await Assert.ThrowsAnyAsync<Exception>(() => Service(source, second).SyncAsync("rules"));   // no model-b vectors among model-a's

            var moved = await Service(source, second).ReconcileAsync();
            Assert.Equal(new DocumentReconcileResult(2, 1, 0, Reembedded: 3), moved);   // three passages moved, then the save it refused
            Assert.True((await second.CheckAsync(default)).Open);
            Assert.Contains(await Service(source, second).SearchAsync("overtime percent", ["hr"]), c => c.DocumentId == "rules");
            Assert.Equal(0L, await ScalarAsync(own, "SELECT count(*) FROM vectors"));   // model-a's space (the first one) is emptied
            Assert.Equal(1L, await ScalarAsync(own, "SELECT count(*) FROM fluxindex_vector_identity WHERE store_key <> 'vectors:active'"));

            await using var third = own.Index("model-b");      // a restart on the same model finds it current
            Assert.True((await third.CheckAsync(default)).Open);
        }
        finally
        {
            await own.DisposeAsync();
        }
    }

    /// <summary>A schema tool owns the tables and the application's role may only read and write rows.</summary>
    [PostgreSqlFact]
    public async Task A_role_that_cannot_make_tables_changes_the_model_by_filling_the_index_again()
    {
        var own = new VectorDatabase();
        await own.InitializeAsync();
        var role = own.Database + "_app";
        const string password = "app-only-for-this-test";
        try
        {
            var source = new MemoryDocumentSource();
            source.Put(new SourceDocument("rules", "Rules", "hr", "Overtime is paid at 150 percent."));
            source.Put(new SourceDocument("leave", "Leave", "hr", "# Annual\nAnnual leave is 15 days.\n# Sick\nSick leave needs a note."));
            await using (var owner = own.Index("model-a"))
                Assert.Equal(new DocumentReconcileResult(2, 2, 0), await Service(source, owner).ReconcileAsync());
            await ExecuteAsync(own, $"CREATE ROLE {role} LOGIN PASSWORD '{password}'; GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {role}; "
                + $"GRANT USAGE ON ALL SEQUENCES IN SCHEMA public TO {role}");

            Action<FluxIndexDocumentQueryOptions> AsApplication(bool refill) => o =>
            {
                o.ConnectionString = new NpgsqlConnectionStringBuilder(o.ConnectionString) { Username = role, Password = password }.ConnectionString;
                o.AutoMigrate = false;
                o.RefillOnModelChange = refill;
            };

            // Without the setting the move needs a table this role may not make: skipped, and the old vectors are still there.
            await using (var beside = own.Index("model-b", AsApplication(refill: false)))
            {
                Assert.True((await Service(source, beside).ReconcileAsync()).Skipped);
                Assert.False((await beside.CheckAsync(default)).Open);
                Assert.Equal(3L, await ScalarAsync(own, "SELECT count(*) FROM vectors"));
            }

            await using var index = own.Index("model-b", AsApplication(refill: true));
            Assert.True((await index.CheckAsync(default)).ModelChanged);
            Assert.Empty(await Service(source, index).SearchAsync("overtime", ["hr"]));
            Assert.Equal(new DocumentReconcileResult(2, 2, 0), await Service(source, index).ReconcileAsync());

            Assert.True((await index.CheckAsync(default)).Open);
            Assert.Contains(await Service(source, index).SearchAsync("overtime percent", ["hr"]), c => c.DocumentId == "rules");
            Assert.Equal(3L, await ScalarAsync(own, "SELECT count(*) FROM vectors"));
            Assert.Equal(new DocumentReconcileResult(2, 0, 0), await Service(source, index).ReconcileAsync());   // nothing left to do

            // An instance still on the old model is refused rather than mixing its vectors in.
            await using var late = own.Index("model-a", AsApplication(refill: true));
            source.Put(new SourceDocument("rules", "Rules", "hr", "Overtime is paid at 200 percent."));
            await Assert.ThrowsAnyAsync<Exception>(() => Service(source, late).SyncAsync("rules"));
        }
        finally
        {
            await own.DisposeAsync();
            if (!string.IsNullOrEmpty(PostgreSqlDatabase.AdminConnectionString)) await DropRoleAsync(role);
        }
    }

    [PostgreSqlFact]
    public async Task A_model_of_another_dimension_discards_nothing_and_search_stays_closed()
    {
        var own = new VectorDatabase();
        await own.InitializeAsync();
        try
        {
            var source = new MemoryDocumentSource();
            source.Put(new SourceDocument("rules", "Rules", "hr", "Overtime is paid at 150 percent."));
            await using (var first = own.Index("model-a"))
                Assert.Equal(new DocumentReconcileResult(1, 1, 0), await Service(source, first).ReconcileAsync());

            await using var wider = own.Index("model-w", o =>
            {
                o.AutoMigrate = false;
                o.RefillOnModelChange = true;
                o.Embedding = b => b.UseEmbeddingGenerator(new BigramEmbeddingGenerator("model-w", 96));
            });
            Assert.True((await Service(source, wider).ReconcileAsync()).Skipped);
            Assert.False((await wider.CheckAsync(default)).Open);
            Assert.Equal(1L, await ScalarAsync(own, "SELECT count(*) FROM vectors"));

            await using var back = own.Index("model-a");       // the old model still finds its index as it was
            Assert.True((await back.CheckAsync(default)).Open);
        }
        finally
        {
            await own.DisposeAsync();
        }
    }

    private static async Task DropRoleAsync(string role)
    {
        await using var admin = new NpgsqlConnection(PostgreSqlDatabase.AdminConnectionString);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP ROLE IF EXISTS {role}", admin);
        await drop.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteAsync(VectorDatabase own, string sql)
    {
        await using var connection = new NpgsqlConnection(own.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarAsync(VectorDatabase own, string sql)
    {
        await using var connection = new NpgsqlConnection(own.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [PostgreSqlFact]
    public Task Overlapping_first_calls_on_a_new_database_do_not_exhaust_the_default_pool() => FirstCallsOverlap(2);

    [PostgreSqlFact]
    public Task Overlapping_first_calls_on_a_new_database_do_not_exhaust_a_pool_of_one() => FirstCallsOverlap(1);

    private static async Task FirstCallsOverlap(int pool)
    {
        var own = new VectorDatabase();
        await own.InitializeAsync();
        try
        {
            await using var index = own.Index(configure: o => o.MaxPoolSize = pool);
            var checks = Enumerable.Range(0, 4).Select(_ => Task.Run(() => index.CheckAsync(default))).ToList();
            var reads = Enumerable.Range(0, 4).Select(i => Task.Run(() => index.GetPassageIdsAsync($"x{i}", default))).ToList();
            foreach (var state in await Task.WhenAll(checks)) Assert.True(state.Open, state.Reason);
            Assert.All(await Task.WhenAll(reads), Assert.Empty);
        }
        finally
        {
            await own.DisposeAsync();
        }
    }

    [PostgreSqlFact]
    public async Task Reconcile_removes_documents_deleted_past_the_application_within_the_default_pool()
    {
        var own = new VectorDatabase();
        await own.InitializeAsync();
        try
        {
            await using var index = own.Index();     // the reconcile lock holds one of its two connections
            var source = new MemoryDocumentSource();
            for (var i = 0; i < 9; i++) source.Put(new SourceDocument($"d{i}", $"Doc {i}", "hr", $"# One\nText {i}.\n# Two\nMore {i}."));
            var options = new DocumentQueryOptions { ReconcileBatchSize = 2 };
            var service = new DocumentQueryService(source, index, new DocumentChunker(options.Chunking), Options.Create(options));
            Assert.Equal(new DocumentReconcileResult(9, 9, 0), await service.ReconcileAsync());
            foreach (var gone in new[] { "d0", "d1", "d4", "d8" }) source.Documents.Remove(gone);

            Assert.Equal(new DocumentReconcileResult(5, 0, 0, Removed: 4), await service.ReconcileAsync());
            var left = new List<string>();
            await foreach (var id in index.GetDocumentIdsAsync(default)) left.Add(id);
            Assert.Equal(["d2", "d3", "d5", "d6", "d7"], left.Order());
        }
        finally
        {
            await own.DisposeAsync();
        }
    }

    [PostgreSqlFact]
    public async Task A_host_indexes_its_documents_in_the_background_and_searches_several_scopes()
    {
        var own = new VectorDatabase();
        await own.InitializeAsync();
        try
        {
            var source = new MemoryDocumentSource();
            source.Put(new SourceDocument("travel", "Travel rules", "hr", "# Hotel\nA hotel night is paid up to 100."));
            source.Put(new SourceDocument("pay", "Pay rules", "finance", "# Hotel\nA hotel night is booked by finance."));
            source.Put(new SourceDocument("board", "Board minutes", "board", "# Hotel\nThe board discussed the hotel night."));
            for (var i = 0; i < 6; i++) source.Put(new SourceDocument($"note{i}", $"Note {i}", "hr", $"Parking spot {i} is reserved."));

            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSingleton(source);
            builder.Services.AddScoped<IDocumentSource>(sp => sp.GetRequiredService<MemoryDocumentSource>());
            builder.Services.AddIyuDocumentQueryFluxIndex(o =>
            {
                o.ConnectionString = own.ConnectionString;   // the default pool cap (2): the reconcile lock holds one of them
                o.Embedding = b => b.UseEmbeddingGenerator(new BigramEmbeddingGenerator());
            });
            builder.Services.AddIyuDocumentQuery<MemoryDocumentSource>(o => { o.ReconcileInterval = TimeSpan.Zero; o.ReconcileBatchSize = 4; });
            using var host = builder.Build();
            await host.StartAsync();
            var index = host.Services.GetRequiredService<IDocumentIndex>();
            var deadline = DateTime.UtcNow.AddSeconds(60);
            foreach (var id in source.Documents.Keys)   // every document, not the last one put: passes run in id order, in batches
                while ((await index.GetPassageIdsAsync(id, default)).Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(100);

            await using var scope = host.Services.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<DocumentQueryService>();
            var both = await service.SearchAsync("hotel night", ["hr", "finance"], top: 10);
            Assert.Contains(both, c => c.DocumentId == "travel");                       // hr
            Assert.Contains(both, c => c.DocumentId == "pay");                          // finance
            Assert.All(both, c => Assert.Contains(c.Scope, new[] { "hr", "finance" }));  // never board
            Assert.All(both, c => Assert.InRange(c.Score, -1, 1));

            var raw = await index.SearchAsync("hotel night", ["hr", "finance"], 10, null, default);
            Assert.Equal(["finance", "hr"], raw.Select(h => h.Scope).Distinct().Order());   // the store matches any of the scopes
            Assert.Empty(await index.SearchAsync("hotel night", ["hr", "finance"], 10, 0.999, default));

            var pass = await service.ReconcileAsync();
            Assert.Equal(new DocumentReconcileResult(9, 0, 0), pass);     // the background pass already wrote all nine
            await host.StopAsync();
        }
        finally
        {
            await own.DisposeAsync();
        }
    }

    [PostgreSqlFact]
    public async Task One_process_reconciles_at_a_time()
    {
        await using var a = db.Index();
        await using var b = db.Index();
        await using (var held = await a.TryLockReconcileAsync(default))
        {
            Assert.NotNull(held);
            Assert.Null(await b.TryLockReconcileAsync(default));
        }
        await using var again = await b.TryLockReconcileAsync(default);
        Assert.NotNull(again);
    }

    [PostgreSqlFact]
    public async Task The_index_pool_is_separate_named_and_capped()
    {
        var options = new FluxIndexDocumentQueryOptions { ConnectionString = db.ConnectionString, Embedding = _ => { } };
        var pooled = new NpgsqlConnectionStringBuilder(FluxIndexDocumentIndex.PoolConnectionString(options));
        Assert.Equal(("iyu-document-query", 2, false), (pooled.ApplicationName, pooled.MaxPoolSize, pooled.Enlist));
        await using var index = db.Index();
        Assert.True(await index.PgvectorVersionAsync(default) >= FluxIndexDocumentIndex.MinimumPgvector);
    }

    [Fact]
    public void Missing_settings_are_refused_at_registration()
    {
        Assert.Throws<InvalidOperationException>(() => FluxIndexDocumentIndex.Validate(new FluxIndexDocumentQueryOptions { Embedding = _ => { } }));
        Assert.Throws<InvalidOperationException>(() => FluxIndexDocumentIndex.Validate(new FluxIndexDocumentQueryOptions { ConnectionString = "Host=x" }));
        Assert.Throws<InvalidOperationException>(() => FluxIndexDocumentIndex.Validate(
            new FluxIndexDocumentQueryOptions { ConnectionString = "Host=x", Embedding = _ => { }, MaxPoolSize = 0 }));
    }
}
