using Iyu.DocumentQuery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Iyu.Tests.DocumentQuery;

/// <summary>An application's documents, in memory.</summary>
internal sealed class MemoryDocumentSource : IDocumentSource
{
    public Dictionary<string, SourceDocument> Documents { get; } = new(StringComparer.Ordinal);
    /// <summary>The application's store cannot be read.</summary>
    public bool Down { get; set; }

    public void Put(SourceDocument document) => Documents[document.Id] = document;

    public Task<IReadOnlyList<string>> ListActiveIdsAsync(string? after, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([.. Documents.Values.Where(d => d.Active).Select(d => d.Id)
            .Where(id => after is null || string.CompareOrdinal(id, after) > 0).Order(StringComparer.Ordinal).Take(limit)]);

    public Task<IReadOnlyList<SourceDocument>> GetAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken) =>
        Down ? Task.FromException<IReadOnlyList<SourceDocument>>(new InvalidOperationException("the store is down")) :
        Task.FromResult<IReadOnlyList<SourceDocument>>([.. ids.Where(Documents.ContainsKey).Select(id => Documents[id])]);
}

/// <summary>
/// An index in memory. Search scores a passage by how many of the query's words its embedded text contains, and honours the scope filter
/// — so the tests see exactly what the service does with what an index returns.
/// </summary>
internal sealed class MemoryDocumentIndex : IDocumentIndex
{
    public Dictionary<string, IndexPassage> Passages { get; } = new(StringComparer.Ordinal);
    public IndexState State { get; set; } = IndexState.Ready;
    public int Searches { get; private set; }
    public int Replaces { get; private set; }
    public bool LockHeld { get; set; }
    /// <summary>An index whose scope filter does not hold — the service must not trust it.</summary>
    public bool IgnoreScopeFilter { get; set; }
    public HashSet<string> FailFor { get; } = new(StringComparer.Ordinal);

    public Task<IReadOnlySet<string>> GetPassageIdsAsync(string documentId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(Passages.Values.Where(p => p.DocumentId == documentId).Select(p => p.Id).ToHashSet(StringComparer.Ordinal));

    public Task ReplaceAsync(string documentId, IReadOnlyList<IndexPassage> passages, CancellationToken cancellationToken)
    {
        if (FailFor.Contains(documentId)) throw new IOException("index unavailable");
        Replaces++;
        foreach (var p in passages) Passages[p.Id] = p;
        foreach (var id in Passages.Values.Where(p => p.DocumentId == documentId && !passages.Any(n => n.Id == p.Id)).Select(p => p.Id).ToList())
            Passages.Remove(id);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<string> GetDocumentIdsAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var id in Passages.Values.Select(p => p.DocumentId).Distinct().ToList())
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return id;
        }
    }

    public Task DeleteAsync(string documentId, CancellationToken cancellationToken)
    {
        if (FailFor.Contains(documentId)) throw new IOException("index unavailable");
        foreach (var id in Passages.Values.Where(p => p.DocumentId == documentId).Select(p => p.Id).ToList()) Passages.Remove(id);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<IndexHit>> SearchAsync(string query, IReadOnlyCollection<string> scopes, int top, double? minScore, CancellationToken cancellationToken)
    {
        Searches++;
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Task.FromResult<IReadOnlyList<IndexHit>>([.. Passages.Values.Where(p => IgnoreScopeFilter || scopes.Contains(p.Scope))
            .Select(p => (p, score: words.Count(w => p.EmbedText.Contains(w, StringComparison.OrdinalIgnoreCase)) / (double)words.Length))
            .Where(x => x.score > 0).OrderByDescending(x => x.score).Take(top)
            .Select(x => new IndexHit(x.p.Id, x.p.DocumentId, x.p.Seq, x.p.Heading, x.p.Content, x.p.Scope, x.p.Stamp, x.score))]);
    }

    public Task<IndexState> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(State);

    public int Switches { get; private set; }
    /// <summary>When set, a model switch throws it and leaves the state as it was.</summary>
    public Exception? SwitchFails { get; set; }

    public Task<int> SwitchModelAsync(CancellationToken cancellationToken)
    {
        Switches++;
        if (SwitchFails is { } e) throw e;
        State = IndexState.Ready;
        return Task.FromResult(Passages.Count);
    }

    public Task<IAsyncDisposable?> TryLockReconcileAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IAsyncDisposable?>(LockHeld ? null : new Released());

    private sealed class Released : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class DocumentQueryServiceTests
{
    private readonly MemoryDocumentSource _source = new();
    private readonly MemoryDocumentIndex _index = new();

    private DocumentQueryService Service(Action<DocumentQueryOptions>? configure = null)
    {
        var options = new DocumentQueryOptions();
        configure?.Invoke(options);
        return new DocumentQueryService(_source, _index, new DocumentChunker(options.Chunking), Options.Create(options));
    }

    private static SourceDocument Travel(string content = "# Travel\nA hotel night is paid up to 100.\n# Meals\nLunch is paid up to 10.") =>
        new("travel", "Travel rules", "hr", content);

    [Fact]
    public void The_chunker_starts_a_passage_at_each_heading_and_at_an_extra_pattern()
    {
        var options = new DocumentChunkingOptions();
        options.HeadingPatterns.Add(@"^(Article \d+.*)$");
        var passages = new DocumentChunker(options).Split("intro line\n# One\nfirst\nArticle 2 Fees\nsecond");
        Assert.Equal([(null, "intro line"), ("One", "first"), ("Article 2 Fees", "second")],
            passages.Select(p => (p.Heading, p.Content)).ToArray());
    }

    [Fact]
    public void The_chunker_cuts_a_long_passage_at_sentence_ends()
    {
        var sentence = new string('a', 40) + ".";
        var passages = new DocumentChunker(new DocumentChunkingOptions { MaxLength = 100 }).Split(string.Join(' ', Enumerable.Repeat(sentence, 5)));
        Assert.True(passages.Count >= 3);
        Assert.All(passages, p => Assert.True(p.Content.Length <= 100, p.Content));
        Assert.Equal(5, passages.Sum(p => p.Content.Split('.', StringSplitOptions.RemoveEmptyEntries).Count(s => s.Trim().Length > 0)));
    }

    [Fact]
    public void The_stamp_changes_with_title_scope_content_and_chunker_version()
    {
        var d = Travel();
        var stamp = DocumentStamp.Of(d, "v1");
        Assert.Equal(stamp, DocumentStamp.Of(d with { }, "v1"));
        Assert.NotEqual(stamp, DocumentStamp.Of(d with { Title = "x" }, "v1"));
        Assert.NotEqual(stamp, DocumentStamp.Of(d with { Scope = "x" }, "v1"));
        Assert.NotEqual(stamp, DocumentStamp.Of(d with { Content = "x" }, "v1"));
        Assert.NotEqual(stamp, DocumentStamp.Of(d, "v2"));
    }

    [Fact]
    public async Task Sync_writes_a_changed_document_once_and_replaces_its_passages_when_it_changes()
    {
        _source.Put(Travel());
        var service = Service();
        Assert.True(await service.SyncAsync("travel"));
        Assert.False(await service.SyncAsync("travel"));
        Assert.Equal(1, _index.Replaces);
        var before = _index.Passages.Keys.ToHashSet();

        _source.Put(Travel("# Travel\nA hotel night is paid up to 120."));
        Assert.True(await service.SyncAsync("travel"));
        Assert.Single(_index.Passages);
        Assert.Empty(before.Intersect(_index.Passages.Keys));
    }

    [Fact]
    public async Task Sync_removes_a_document_that_is_gone_or_not_in_use()
    {
        _source.Put(Travel());
        var service = Service();
        await service.SyncAsync("travel");
        _source.Put(Travel() with { Active = false });
        await service.SyncAsync("travel");
        Assert.Empty(_index.Passages);

        _source.Put(Travel());
        await service.SyncAsync("travel");
        _source.Documents.Remove("travel");
        await service.SyncAsync("travel");
        Assert.Empty(_index.Passages);
    }

    [Fact]
    public async Task A_document_id_with_a_colon_is_refused()
    {
        _source.Put(Travel() with { Id = "a:b" });
        await Assert.ThrowsAsync<ArgumentException>(() => Service().SyncAsync("a:b"));
    }

    [Fact]
    public async Task An_empty_scope_list_searches_nothing()
    {
        _source.Put(Travel());
        var service = Service();
        await service.SyncAsync("travel");
        Assert.Empty(await service.SearchAsync("hotel", []));
        Assert.Empty(await service.SearchAsync("hotel", [""]));
        Assert.Equal(0, _index.Searches);
    }

    [Fact]
    public async Task A_citation_is_read_from_the_document_and_carries_its_heading_and_position()
    {
        _source.Put(Travel());
        var service = Service();
        await service.SyncAsync("travel");
        var citation = Assert.Single(await service.SearchAsync("hotel night", ["hr"], top: 1));
        Assert.Equal(("travel", "Travel rules", "hr", "Travel", 1, "A hotel night is paid up to 100."),
            (citation.DocumentId, citation.Title, citation.Scope, citation.Heading, citation.Seq, citation.Content));
    }

    [Fact]
    public async Task A_passage_out_of_the_callers_scopes_is_not_returned()
    {
        _source.Put(Travel());
        _source.Put(new SourceDocument("pay", "Pay rules", "finance", "A hotel night is booked by finance."));
        var service = Service();
        await service.SyncAsync("travel");
        await service.SyncAsync("pay");
        Assert.All(await service.SearchAsync("hotel", ["hr"]), c => Assert.Equal("hr", c.Scope));
        Assert.Equal(["pay"], (await service.SearchAsync("hotel", ["finance"])).Select(c => c.DocumentId).Distinct());
    }

    [Fact]
    public async Task A_hit_the_index_returned_from_another_scope_is_not_cited()
    {
        _source.Put(Travel());
        _source.Put(new SourceDocument("pay", "Pay rules", "finance", "A hotel night is booked by finance."));
        var service = Service();
        await service.SyncAsync("travel");
        await service.SyncAsync("pay");
        _index.IgnoreScopeFilter = true;
        var citations = await service.SearchAsync("hotel night", ["hr"], top: 10);
        Assert.NotEmpty(citations);
        Assert.All(citations, c => Assert.Equal("hr", c.Scope));
    }

    [Fact]
    public async Task An_index_behind_the_documents_gives_no_stale_evidence()
    {
        _source.Put(Travel());
        var service = Service();
        await service.SyncAsync("travel");

        // Changed after it was indexed, and the index has not seen it yet.
        _source.Put(Travel("# Travel\nHotels are no longer paid."));
        Assert.Empty(await service.SearchAsync("hotel night", ["hr"]));

        // Moved to a scope the caller cannot see, without the index knowing.
        _source.Put(Travel() with { Scope = "board" });
        Assert.Empty(await service.SearchAsync("hotel night", ["hr"]));

        // Taken out of use, or deleted, while the delete never reached the index.
        _source.Put(Travel() with { Active = false });
        Assert.Empty(await service.SearchAsync("hotel night", ["hr"]));
        _source.Documents.Remove("travel");
        Assert.Empty(await service.SearchAsync("hotel night", ["hr"]));
        Assert.NotEmpty(_index.Passages);
    }

    [Fact]
    public async Task A_closed_index_returns_no_evidence()
    {
        _source.Put(Travel());
        var service = Service();
        await service.SyncAsync("travel");
        _index.State = IndexState.Closed("model changed");
        Assert.Empty(await service.SearchAsync("hotel", ["hr"]));
        Assert.Equal(0, _index.Searches);
    }

    [Fact]
    public async Task The_floor_and_the_query_wrapper_apply()
    {
        _source.Put(Travel());
        string? seen = null;
        var service = Service(o => { o.MinScore = 0.9; o.QueryText = q => { seen = q; return q; }; });
        await service.SyncAsync("travel");
        Assert.Empty(await service.SearchAsync("hotel unknownword", ["hr"]));   // scores 0.5 in the memory index
        Assert.Equal("hotel unknownword", seen);
        Assert.NotEmpty(await Service(o => o.MinScore = 0.4).SearchAsync("hotel unknownword", ["hr"]));
    }

    [Fact]
    public async Task Reconcile_writes_only_what_differs_and_a_failing_document_does_not_stop_the_others()
    {
        for (var i = 0; i < 5; i++) _source.Put(new SourceDocument($"d{i}", $"Doc {i}", "hr", $"text {i}"));
        _source.Put(new SourceDocument("off", "Off", "hr", "unused", Active: false));
        var service = Service(o => o.ReconcileBatchSize = 2);
        await service.SyncAsync("d0");
        _index.FailFor.Add("d3");

        var result = await service.ReconcileAsync();
        Assert.Equal(new DocumentReconcileResult(5, 3, 1), result);
        Assert.DoesNotContain(_index.Passages.Values, p => p.DocumentId is "off" or "d3");

        _index.FailFor.Clear();
        Assert.Equal(new DocumentReconcileResult(5, 1, 0), await service.ReconcileAsync());
        Assert.Equal(new DocumentReconcileResult(5, 0, 0), await service.ReconcileAsync());
    }

    [Fact]
    public async Task Reconcile_removes_what_is_left_of_documents_that_are_gone_or_not_in_use()
    {
        for (var i = 0; i < 7; i++) _source.Put(new SourceDocument($"d{i}", $"Doc {i}", "hr", $"text {i}"));
        var service = Service(o => o.ReconcileBatchSize = 2);
        Assert.Equal(new DocumentReconcileResult(7, 7, 0), await service.ReconcileAsync());
        foreach (var gone in new[] { "d0", "d3", "d4" }) _source.Documents.Remove(gone);   // deleted, and the index was never told
        _source.Put(_source.Documents["d6"] with { Active = false });
        _index.FailFor.Add("d3");
        _index.Passages["77"] = new IndexPassage("77", "theirs", 1, null, "another use of the store", "", "", "");

        Assert.Equal(new DocumentReconcileResult(3, 0, 1, Removed: 3), await service.ReconcileAsync());
        Assert.Equal(["d1", "d2", "d3", "d5", "theirs"], _index.Passages.Values.Select(p => p.DocumentId).Order());

        _index.FailFor.Clear();
        Assert.Equal(new DocumentReconcileResult(3, 0, 0, Removed: 1), await service.ReconcileAsync());
        Assert.Equal(new DocumentReconcileResult(3, 0, 0), await service.ReconcileAsync());
    }

    [Fact]
    public async Task Reconcile_is_skipped_while_another_process_holds_the_lock_or_the_index_is_closed()
    {
        _source.Put(Travel());
        _index.LockHeld = true;
        Assert.True((await Service().ReconcileAsync()).Skipped);
        _index.LockHeld = false;
        _index.State = IndexState.Closed("pgvector too old");
        Assert.Equal("pgvector too old", (await Service().ReconcileAsync()).Reason);
        Assert.Empty(_index.Passages);
        Assert.Equal(0, _index.Switches);                     // a closed index that is not a model change is not moved
    }

    [Fact]
    public async Task A_source_that_cannot_be_read_is_not_taken_for_one_whose_documents_are_gone()
    {
        for (var i = 0; i < 3; i++) _source.Put(new SourceDocument($"d{i}", $"Doc {i}", "hr", $"text {i}"));
        var service = Service();
        await service.ReconcileAsync();
        _source.Down = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReconcileAsync());

        Assert.Equal(["d0", "d1", "d2"], _index.Passages.Values.Select(p => p.DocumentId).Distinct().Order());
    }

    [Fact]
    public async Task Reconcile_moves_an_index_built_with_another_model_first_and_search_stays_closed_until_then()
    {
        _source.Put(Travel());
        var service = Service();
        await service.SyncAsync("travel");
        _index.State = IndexState.OtherModel("model-a, now model-b");
        Assert.Empty(await service.SearchAsync("hotel", ["hr"]));
        Assert.Equal(0, _index.Switches);                     // search never starts the move

        _index.LockHeld = true;
        Assert.True((await service.ReconcileAsync()).Skipped);
        Assert.Equal(0, _index.Switches);                     // nor does a pass that lost the lock
        _index.LockHeld = false;

        var result = await service.ReconcileAsync();
        Assert.Equal(new DocumentReconcileResult(1, 0, 0, Reembedded: _index.Passages.Count), result);
        Assert.Equal(1, _index.Switches);
        Assert.NotEmpty(await service.SearchAsync("hotel", ["hr"]));
    }

    [Fact]
    public async Task An_unfinished_model_move_skips_the_pass_and_the_next_pass_continues_it()
    {
        _source.Put(Travel());
        var service = Service();
        await service.SyncAsync("travel");
        _index.State = IndexState.OtherModel("model-a, now model-b");
        _index.SwitchFails = new IOException("store unavailable");

        var failed = await service.ReconcileAsync();
        Assert.True(failed.Skipped);
        Assert.Contains("IOException", failed.Reason);
        Assert.False((await _index.CheckAsync(default)).Open);

        _index.SwitchFails = null;
        Assert.False((await service.ReconcileAsync()).Skipped);
        Assert.Equal(2, _index.Switches);
    }

    [Fact]
    public async Task A_host_without_an_index_adapter_does_not_start_and_says_what_is_missing()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddIyuDocumentQuery<MemoryDocumentSource>();
        using var host = builder.Build();
        var e = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());
        Assert.Contains("AddIyuDocumentQueryFluxIndex", e.ToString());
    }

    [Fact]
    public async Task The_background_reconcile_runs_after_start_with_the_registered_adapter()
    {
        var builder = Host.CreateApplicationBuilder();
        var index = new MemoryDocumentIndex();
        builder.Services.AddSingleton<IDocumentIndex>(index);
        builder.Services.AddSingleton(_source);
        builder.Services.AddIyuDocumentQuery<MemoryDocumentSource>(o => o.ReconcileInterval = TimeSpan.Zero);
        builder.Services.AddScoped<IDocumentSource>(sp => sp.GetRequiredService<MemoryDocumentSource>());
        _source.Put(Travel());
        using var host = builder.Build();
        await host.StartAsync();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (index.Passages.Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(20);
        await host.StopAsync();
        Assert.NotEmpty(index.Passages);
    }

    [Fact]
    public void Invalid_options_stop_start_up()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDocumentIndex>(new MemoryDocumentIndex());
        services.AddIyuDocumentQuery<MemoryDocumentSource>();
        using (var valid = services.BuildServiceProvider())
            Assert.Equal(3, valid.GetRequiredService<IOptions<DocumentQueryOptions>>().Value.Top);

        services.Configure<DocumentQueryOptions>(o => o.Top = 0);
        using var provider = services.BuildServiceProvider();
        var e = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<DocumentQueryOptions>>().Value);
        Assert.Contains("Top", e.Message);
        Assert.DoesNotContain(nameof(IDocumentIndex), e.Message);
    }
}
