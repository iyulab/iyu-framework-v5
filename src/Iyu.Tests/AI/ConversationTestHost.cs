using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Iyu.AI.Conversations;
using Iyu.AI.Conversations.EntityFrameworkCore;
using Iyu.Core.Entities;
using Iyu.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.Tests.AI;

/// <summary>The two tables as a generated model holds them: entities with a <c>Guid</c> key and audit columns the context writes.</summary>
public class ConversationEntity : IyuEntity, IConversationRow
{
    public string OwnerId { get; set; } = "";

    public string Title { get; set; } = "";

    public DateTimeOffset LastAskedAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}

public class ConversationTurnEntity : IyuEntity, IConversationTurnRow
{
    public Guid ConversationId { get; set; }

    public ConversationEntity? Conversation { get; set; }

    public string Question { get; set; } = "";

    public DateTimeOffset AskedAt { get; set; }

    public string State { get; set; } = "";

    public string? ReadAs { get; set; }

    public string? Engine { get; set; }

    public string? Text { get; set; }

    public string? Kind { get; set; }

    public string? Data { get; set; }

    public string? Outcome { get; set; }

    public string? Diagnostics { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    public string? Rating { get; set; }

    public string? RatingReason { get; set; }
}

public class ConversationDb(DbContextOptions<ConversationDb> options) : IyuDbContext(options)
{
    public DbSet<ConversationEntity> Conversations => Set<ConversationEntity>();

    public DbSet<ConversationTurnEntity> Turns => Set<ConversationTurnEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<ConversationTurnEntity>().HasOne(t => t.Conversation).WithMany().HasForeignKey(t => t.ConversationId).OnDelete(DeleteBehavior.Restrict);

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
}

/// <summary>An engine the test drives: it answers what <see cref="Answer"/> says to the question it is asked.</summary>
public sealed class ScriptedEngine
{
    public Func<ConversationQuestion, IConversationProgress, CancellationToken, Task<ConversationAnswer>> Answer { get; set; } =
        (question, _, _) => Task.FromResult(new ConversationAnswer("re: " + question.Text));

    public List<ConversationQuestion> Asked { get; } = [];

    /// <summary>A second engine, for a host that has two: it says who it is.</summary>
    internal sealed class Other : IConversationEngine
    {
        public string Name => "other";

        public Task<ConversationAnswer> AnswerAsync(ConversationQuestion question, IConversationProgress progress, CancellationToken cancellationToken) =>
            Task.FromResult(new ConversationAnswer("other: " + question.Text));
    }

    internal sealed class Port(ScriptedEngine script) : IConversationEngine
    {
        public string Name => "scripted";

        public Task<ConversationAnswer> AnswerAsync(ConversationQuestion question, IConversationProgress progress, CancellationToken cancellationToken)
        {
            lock (script.Asked) script.Asked.Add(question);
            return script.Answer(question, progress, cancellationToken);
        }
    }
}

/// <summary>A running application with the conversation routes over a real SQLite database.</summary>
internal sealed class ConversationTestHost : IAsyncDisposable
{
    private readonly SharedMemorySqlite _database;

    public WebApplication App { get; }

    public HttpClient Client { get; }

    public ScriptedEngine Engine { get; }

    private ConversationTestHost(WebApplication app, SharedMemorySqlite database, ScriptedEngine engine)
    {
        (App, _database, Engine) = (app, database, engine);
        Client = app.GetTestServer().CreateClient();
    }

    public static async Task<ConversationTestHost> StartAsync(
        Action<ConversationsOptions>? configure = null, Action<IServiceCollection>? services = null, Action<IyuAIConversationsBuilder>? engine = null,
        SharedMemorySqlite? database = null)
    {
        database ??= new SharedMemorySqlite();
        var script = new ScriptedEngine();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, Caller>("Test", null);
        builder.Services.AddAuthorization(o => 
        {
            o.AddPolicy("ask", p => p.RequireClaim("perm", "ask"));
            o.AddPolicy("operate", p => p.RequireClaim("perm", "operate"));
        });
        builder.Services.AddDbContext<ConversationDb>(o => o.UseSqlite(database.ConnectionString));
        // A host that writes its own API in PascalCase must not rename these routes' members.
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = null);
        builder.Services.AddSingleton(script);
        services?.Invoke(builder.Services);
        var layer = builder.Services.AddIyuAIConversations<ConversationDb, ConversationEntity, ConversationTurnEntity>(configure);
        if (engine is null) layer.AddEngine<ScriptedEngine.Port>();
        else engine(layer);

        var app = builder.Build();
        using (var scope = app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ConversationDb>().Database.EnsureCreatedAsync();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapIyuAIConversations();
        await app.StartAsync();
        return new(app, database, script);
    }

    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, object? body = null, string? user = "ada", string contentType = "application/json", CancellationToken ct = default,
        string? perm = null)
    {
        var request = new HttpRequestMessage(method, "/ai/conversations" + path);
        if (body is not null)
        {
            request.Content = new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }
        if (user is not null) request.Headers.Add("X-Test-Sub", user);
        if (perm is not null) request.Headers.Add("X-Test-Perm", perm);
        return await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    public Task<HttpResponseMessage> AskAsync(Guid conversation, Guid turn, string question, string? user = "ada", CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"/{conversation}/turns", new { id = turn, question }, user, ct: ct);

    public async Task<JsonNode> GetAsync(string path, string user = "ada")
    {
        using var response = await SendAsync(HttpMethod.Get, path, user: user);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    /// <summary>The events of a stream, to its end.</summary>
    public static async Task<List<(string Name, JsonNode Data)>> EventsAsync(HttpResponseMessage response)
    {
        var events = new List<(string, JsonNode)>();
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        while (await NextAsync(reader) is { } one) events.Add(one);
        return events;
    }

    public static async Task<(string Name, JsonNode Data)?> NextAsync(StreamReader reader)
    {
        string? name = null;
        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal)) name = line[7..];
            else if (line.StartsWith("data: ", StringComparison.Ordinal)) return (name!, JsonNode.Parse(line[6..])!);
        }
        return null;
    }

    /// <summary>Runs <paramref name="work"/> in a scope of the host's services.</summary>
    public async Task ScopeAsync(Func<IServiceProvider, Task> work)
    {
        await using var scope = App.Services.CreateAsyncScope();
        await work(scope.ServiceProvider);
    }

    public async Task<T> DbAsync<T>(Func<ConversationDb, Task<T>> read)
    {
        using var scope = App.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<ConversationDb>());
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.DisposeAsync();
        _database.Dispose();
    }

    /// <summary>A caller whose subject is in <c>X-Test-Sub</c> and whose <c>perm</c> claim is in <c>X-Test-Perm</c>; neither, no caller.</summary>
    private sealed class Caller(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var claims = new List<Claim>();
            if (Request.Headers.TryGetValue("X-Test-Sub", out var sub)) claims.Add(new("sub", sub.ToString()));
            if (Request.Headers.TryGetValue("X-Test-Perm", out var perm)) claims.Add(new("perm", perm.ToString()));
            return Task.FromResult(claims.Count == 0
                ? AuthenticateResult.NoResult()
                : AuthenticateResult.Success(new(new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")), "Test")));
        }
    }
}
