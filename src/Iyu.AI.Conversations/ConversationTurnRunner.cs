using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Iyu.AI.Conversations;

internal static class ConversationClock
{
    /// <summary>
    /// Now, to the millisecond. Databases keep different fractions of a second; a time no finer than any of them keeps reads the same in
    /// the stream, before it is stored, as in the conversation opened later.
    /// </summary>
    internal static DateTimeOffset Now(this TimeProvider time) =>
        DateTimeOffset.FromUnixTimeMilliseconds(time.GetUtcNow().ToUnixTimeMilliseconds());
}

/// <summary>What a turn says while it runs; the last one is <see cref="Ended"/>.</summary>
internal abstract record ConversationEvent
{
    internal sealed record Stage(string Name, string? Detail) : ConversationEvent;

    internal sealed record Delta(string Text) : ConversationEvent;

    /// <summary>The turn as it is stored.</summary>
    internal sealed record Ended(ConversationTurn Turn) : ConversationEvent;
}

/// <summary>
/// Runs turns apart from the requests that ask them: a page that goes away loses nothing, and a page that comes back follows the same
/// turn from its beginning. Each turn has a scope of its own, and ends — answered, stopped or failed — whatever the engine does.
/// </summary>
internal sealed class ConversationTurnRunner(
    IServiceScopeFactory scopes,
    IOptions<ConversationsOptions> options,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<ConversationTurnRunner> logger) : BackgroundService
{
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromHours(1);

    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(1);

    private readonly ConcurrentDictionary<Guid, LiveTurn> _live = new();

    /// <summary>The turn if it runs in this process.</summary>
    internal LiveTurn? Find(Guid turnId) => _live.GetValueOrDefault(turnId);

    internal LiveTurn Start(ConversationTurn turn, ClaimsPrincipal caller, IReadOnlyList<ConversationTurn> earlier)
    {
        var live = new LiveTurn();
        _live[turn.Id] = live;
        var (culture, uiCulture) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        // The turn outlives the request, and what flows from a request (its HttpContext above all) is emptied when it ends: carried along,
        // it would be there for the first half of an answer and gone for the second. The turn starts with none of it.
        using (ExecutionContext.SuppressFlow())
        {
            live.Work = Task.Run(async () =>
            {
                (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, uiCulture);
                using var answered = new CancellationTokenSource();
                var watching = WatchAsync(live, turn, answered.Token);
                try
                {
                    var ended = await RunAsync(live, turn, caller, earlier);
                    answered.Cancel();
                    await watching;
                    live.End(await StoreAsync(ended));
                }
                finally
                {
                    _live.TryRemove(turn.Id, out _);
                }
            });
        }
        return live;
    }

    /// <summary>Stops the turn when another process of the host was told to, or its conversation was removed.</summary>
    private async Task WatchAsync(LiveTurn live, ConversationTurn turn, CancellationToken answered)
    {
        using var timer = new PeriodicTimer(WatchInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(answered))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var stored = await scope.ServiceProvider.GetRequiredService<IConversationStore>().FindTurnAsync(turn.ConversationId, turn.Id, answered);
                    if (stored is { State: ConversationTurnState.Running }) continue;
                    live.Stop();
                    return;
                }
                catch (Exception ex) when (!answered.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Conversation turn {Turn} could not be looked at; tried again.", turn.Id);
                }
            }
        }
        catch (Exception) when (answered.IsCancellationRequested)
        {
            // The engine is done; there is nothing left to stop.
        }
    }

    private async Task<ConversationTurn> RunAsync(LiveTurn live, ConversationTurn turn, ClaimsPrincipal caller, IReadOnlyList<ConversationTurn> earlier)
    {
        using var limit = new CancellationTokenSource(options.Value.TurnTimeout, time);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, live.Stopped, lifetime.ApplicationStopping);
        string? engineName = null;
        string? readAs = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var engines = scope.ServiceProvider.GetServices<IConversationEngine>().ToList();
            if (engines.Count == 1) engineName = engines[0].Name;
            if (scope.ServiceProvider.GetService<FollowUpReader>() is { } reader
                && await reader.ReadAsync(turn.Question, earlier, cancel.Token) is { } read)
            {
                readAs = read;
                ((IConversationProgress)live).Stage("question", read);
            }
            var question = new ConversationQuestion(turn.ConversationId, turn.Id, turn.Question, caller, earlier) { ReadAs = readAs };
            var engine = engines.Count == 1 ? engines[0] : await ChooseAsync(scope.ServiceProvider, engines, question, cancel.Token);
            engineName = engine.Name;
            // Waited for with the token, so an engine that does not heed it cannot keep the turn from ending.
            var answer = await engine.AnswerAsync(question, live, cancel.Token).WaitAsync(cancel.Token);
            return End(ConversationTurnState.Completed) with
            {
                Text = answer.Text,
                Kind = answer.Kind,
                Data = answer.Data?.GetRawText(),
                Outcome = answer.Outcome,
                Diagnostics = answer.Diagnostics?.GetRawText(),
            };
        }
        catch (Exception) when (live.Stopped.IsCancellationRequested)
        {
            return End(ConversationTurnState.Stopped) with { Text = live.Said };
        }
        catch (Exception) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            return Failed(ConversationFailure.Interrupted);
        }
        catch (Exception) when (limit.IsCancellationRequested)
        {
            logger.LogWarning("Conversation turn {Turn} took longer than {Limit} and was given up.", turn.Id, options.Value.TurnTimeout);
            return Failed(ConversationFailure.TimedOut);
        }
        catch (AIAnswerException ex)
        {
            logger.LogWarning(ex, "Conversation turn {Turn} got no usable answer ({Code}).", turn.Id, ex.Code);
            return Failed(ex.Code);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Conversation turn {Turn} failed.", turn.Id);
            return Failed(ConversationFailure.Error);
        }

        ConversationTurn End(string state) => turn with { State = state, ReadAs = readAs, Engine = engineName, EndedAt = time.Now() };
        ConversationTurn Failed(string why) => End(ConversationTurnState.Failed) with { Outcome = why };
    }

    /// <summary>The engine the host's selector names for the question.</summary>
    private static async Task<IConversationEngine> ChooseAsync(
        IServiceProvider services, List<IConversationEngine> engines, ConversationQuestion question, CancellationToken cancellationToken)
    {
        string[] names = [.. engines.Select(e => e.Name)];
        var chosen = await services.GetRequiredService<IConversationEngineSelector>().SelectAsync(question, names, cancellationToken).AsTask().WaitAsync(cancellationToken);
        return engines.FirstOrDefault(e => e.Name == chosen)
            ?? throw new InvalidOperationException($"The engine selector chose \"{chosen}\", which is none of the host's engines: {string.Join(", ", names)}.");
    }

    /// <summary>Two engines under one name cannot be chosen between, nor engines a selector was not told of: the host does not start.</summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            var twice = scope.ServiceProvider.GetServices<IConversationEngine>().GroupBy(e => e.Name).Where(same => same.Count() > 1).Select(same => same.Key).ToList();
            if (twice.Count > 0)
                throw new InvalidOperationException($"AddIyuAIConversations needs each engine under a name of its own; more than one is named {string.Join(", ", twice.Select(n => $"\"{n}\""))}.");
            string[] names = [.. scope.ServiceProvider.GetServices<IConversationEngine>().Select(e => e.Name)];
            // Only the selector in use is asked: one that was registered and then replaced has nothing to say of the host.
            if (names.Length > 1 && scope.ServiceProvider.GetService<IConversationEngineSelector>() is ModelEngineSelector)
                foreach (var check in scope.ServiceProvider.GetServices<IEngineNamesCheck>())
                    if (check.Check(names) is { } wrong) throw new InvalidOperationException(wrong);
        }
        await base.StartAsync(cancellationToken);
    }

    /// <summary>Stores the end and answers what is stored: this end, or the one another process wrote first.</summary>
    private async Task<ConversationTurn> StoreAsync(ConversationTurn ended)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IConversationStore>();
            if (await store.EndAsync(ended)) return ended;
            if (await store.FindTurnAsync(ended.ConversationId, ended.Id) is { } stored && !ConversationTurnState.IsUnderWay(stored.State)) return stored;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The end of conversation turn {Turn} could not be stored.", ended.Id);
        }
        // Nothing was stored, so the turn will read as interrupted when the conversation is opened again: the page is told the same.
        return Interrupted(ended, ended.EndedAt);
    }

    /// <summary>How a turn reads that was left running by a host that is gone.</summary>
    internal static ConversationTurn Interrupted(ConversationTurn turn, DateTimeOffset? at) =>
        new(turn.Id, turn.ConversationId, turn.Question, turn.AskedAt, ConversationTurnState.Failed) { Outcome = ConversationFailure.Interrupted, EndedAt = at };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PurgeInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IConversationStore>().PurgeAsync(time.GetUtcNow() - options.Value.KeepDeleted, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Deleted conversations could not be removed; tried again in {Interval}.", PurgeInterval);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The host stops.
        }
    }

    /// <summary>The turns were told to end when the host began to stop; their ends are waited for, so they are stored.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await Task.WhenAll(_live.Values.Select(l => l.Work)).WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}

/// <summary>A turn running in this process: what it has said so far, for any number of pages to follow.</summary>
internal sealed class LiveTurn : IConversationProgress
{
    private readonly Lock _gate = new();
    private readonly List<ConversationEvent> _events = [];
    private readonly StringBuilder _said = new();
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource _more = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _ended;

    internal Task Work { get; set; } = Task.CompletedTask;

    /// <summary>Cancelled when the person stops the turn.</summary>
    internal CancellationToken Stopped => _stop.Token;

    internal string Said
    {
        get { lock (_gate) return _said.ToString(); }
    }

    internal void Stop() => _stop.Cancel();

    void IConversationProgress.Stage(string name, string? detail) => Add(new ConversationEvent.Stage(name, detail));

    void IConversationProgress.Delta(string text)
    {
        if (!string.IsNullOrEmpty(text)) Add(new ConversationEvent.Delta(text));
    }

    internal void End(ConversationTurn turn) => Add(new ConversationEvent.Ended(turn));

    private void Add(ConversationEvent said)
    {
        TaskCompletionSource more;
        lock (_gate)
        {
            // An engine that goes on after its turn was given up is not heard any more.
            if (_ended) return;
            _events.Add(said);
            if (said is ConversationEvent.Delta delta) _said.Append(delta.Text);
            _ended = said is ConversationEvent.Ended;
            (more, _more) = (_more, new(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        more.TrySetResult();
    }

    /// <summary>Everything the turn has said, from its beginning, and then what it goes on to say until it ends.</summary>
    internal async IAsyncEnumerable<ConversationEvent> FollowAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var next = 0;
        while (true)
        {
            ConversationEvent[] news;
            Task more;
            lock (_gate)
            {
                news = [.. _events.Skip(next)];
                more = _more.Task;
            }
            next += news.Length;
            foreach (var one in news)
            {
                yield return one;
                if (one is ConversationEvent.Ended) yield break;
            }
            if (news.Length == 0) await more.WaitAsync(cancellationToken);
        }
    }
}
