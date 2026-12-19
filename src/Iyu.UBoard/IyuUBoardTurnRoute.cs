using Iyu.Shared;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Iyu.UBoard;

/// <summary>
/// The assistant's route, <c>POST {prefix}/boards/{id}/turn</c>: asks the application what the caller may do to the board, vets the request,
/// and hands the turn to the registered <see cref="IBoardAssistant"/>. Mapped only when one is registered.
/// </summary>
internal static partial class IyuUBoardTurnRoute
{
    /// <summary>The largest request a turn may carry, in bytes. A larger one is refused with 413.</summary>
    internal const int MaxRequestBytes = 1 << 20;

    /// <summary>The most tools a turn may declare.</summary>
    internal const int MaxTools = 32;

    private static readonly JsonSerializerOptions Wire = IyuUBoardWire.OmittingNulls;

    // A turn names only what it is: a field it does not take (the instructions, a model) is refused, not ignored.
    private static readonly JsonSerializerOptions Strict = StrictCopy();

    private static JsonSerializerOptions StrictCopy()
    {
        var options = new JsonSerializerOptions(IyuUBoardWire.OmittingNulls) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
        options.MakeReadOnly();
        return options;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex Identifier();

    private sealed record Request(List<JsonElement>? History, string? Message, List<Result>? Results, string? Final, List<Declaration>? Tools);

    private sealed record Declaration(string? Name, string? Description, JsonElement Schema, bool? Edits);

    private sealed record Result(string? CallId, string? Output);

    // The boards group already holds a request that has a body to be JSON (415), so a turn is not asked twice. The instructions are null
    // when this build carries no screen (built without Node.js): the turn then answers 503, as the screen's routes do.
    //
    // Two routes take a turn. `turn` is the board as it now stands, which whoever may edit it changes. `published/turn` is the board as its
    // readers see it — the publication in force, or (`?revision=`) an earlier one a page fell back to because it could not draw the newest —
    // and only answers, whoever asks: the page it serves shows a publication, and a question about it is not a way to change the draft. Which
    // revision is the context is the route's to say, never the request body's, and the server reads that revision from the store.
    internal static void Map(RouteGroupBuilder one)
    {
        one.MapPost("turn", (string id, HttpRequest request, ClaimsPrincipal user, IBoardAccess access, IyuBoardService boards, IBoardAssistant assistant, BoardAssistantInstructionsSource source, ILoggerFactory logs) =>
            TakeAsync(id, published: false, revision: null, request, user, access, boards, assistant, source, logs));
        one.MapPost("published/turn", (string id, int? revision, HttpRequest request, ClaimsPrincipal user, IBoardAccess access, IyuBoardService boards, IBoardAssistant assistant, BoardAssistantInstructionsSource source, ILoggerFactory logs) =>
            TakeAsync(id, published: true, revision, request, user, access, boards, assistant, source, logs));
    }

    private static async Task<IResult> TakeAsync(
        string id, bool published, int? revision, HttpRequest request, ClaimsPrincipal user, IBoardAccess access, IyuBoardService boards,
        IBoardAssistant assistant, BoardAssistantInstructionsSource source, ILoggerFactory logs)
    {
            var instructions = source.Instructions;
            var cancellationToken = request.HttpContext.RequestAborted;

            // A person who may not even view the board is told it is not there, before anything they sent is looked at.
            if (!await access.AllowsAsync(user, BoardAction.View, id, cancellationToken)) return IyuUBoardBoardRoutes.NotFound();
            if (instructions is null)
                return RouteRefusal.Of(StatusCodes.Status503ServiceUnavailable, "no_instructions", "This build of Iyu.UBoard carries no assistant instructions (it was built without Node.js 22.12 or later).");

            // A board that is not saved yet is an empty one its first save would make: whoever may make boards may change it.
            var board = await boards.GetAsync(id, cancellationToken);
            bool canEdit;
            if (published)
            {
                // Nothing published (or a revision that never was) is not there: a reader's page has nothing to ask about.
                if (board is null || await PublicationAsync(boards, id, revision, cancellationToken) is not { } shown) return IyuUBoardBoardRoutes.NotFound();
                board = board with { Document = shown.Document, CurrentRevision = shown.Revision };
                canEdit = false;
            }
            else
            {
                // The current revision is the context here, so a person who sees publications only asks at published/turn instead.
                if (board is not null && !await IyuUBoardBoardRoutes.MaySeeDraftAsync(access, user, id, cancellationToken))
                    return RouteRefusal.Of(StatusCodes.Status403Forbidden, RouteRefusal.Forbidden, "You may ask about what this board publishes, not about its draft.");
                canEdit = await access.AllowsAsync(user, board is null ? BoardAction.Create : BoardAction.Edit, id, cancellationToken);
            }

            var (body, refusal) = await ReadBodyAsync(request, cancellationToken);
            if (refusal is not null) return refusal;
            var (turn, bad) = Vet(body!);
            if (bad is not null) return RouteRefusal.Of(StatusCodes.Status400BadRequest, "invalid_turn", bad);

            // What the person may not do, the model is not offered. (The save is what refuses an edit; this keeps the assistant from promising one.)
            var tools = turn!.Tools!.Where(t => canEdit || t.Edits == false)
                .Select(t => new BoardToolDeclaration(t.Name!, t.Description, t.Schema, t.Edits ?? true))
                .ToList();

            var logger = logs.CreateLogger("Iyu.UBoard.Assistant");
            object Answered(BoardAssistantAnswer answer) => new
            {
                answer.Stop,
                answer.Text,
                answer.ToolCalls,
                answer.History,
                answer.Usage,
                AnswerOnly = !canEdit,
            };

            IAsyncEnumerator<BoardAssistantEvent>? events = null;
            try
            {
                events = assistant.TakeTurnAsync(
                    new BoardAssistantTurn(
                        user, id, board, canEdit, instructions.Rules(canEdit), instructions.Context(board), turn.History ?? [], turn.Message,
                        turn.Results?.Select(r => new BoardToolResult(r.CallId!, r.Output!)).ToList(), turn.Final, tools),
                    cancellationToken).GetAsyncEnumerator(cancellationToken);

                if (TakesEvents(request))
                {
                    // The first event is waited for here, so a turn that fails before it says anything is still refused with a status.
                    if (!await events.MoveNextAsync()) throw NoAnswer();
                    var stream = new TurnStream(events, Answered, logger);
                    events = null; // the stream's to end
                    return stream;
                }

                BoardAssistantAnswer? answer = null;
                while (answer is null && await events.MoveNextAsync()) answer = events.Current as BoardAssistantAnswer;
                return Results.Json(Answered(answer ?? throw NoAnswer()), Wire);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
            }
            catch (Exception ex)
            {
                var kind = KindOf(ex, logger);
                return RouteRefusal.Of(
                    kind switch
                    {
                        BoardAssistantException.RateLimit => StatusCodes.Status429TooManyRequests,
                        BoardAssistantException.BadRequest => StatusCodes.Status400BadRequest,
                        _ => StatusCodes.Status502BadGateway,
                    },
                    kind);
            }
            finally
            {
                if (events is not null) await events.DisposeAsync();
            }
    }

    private static InvalidOperationException NoAnswer() => new("the assistant ended a turn without an answer");

    // The caller is told the kind of failure; what the service said (it may name the service) stays in the host's log.
    private static string KindOf(Exception ex, ILogger logger)
    {
        logger.LogWarning(ex, "the assistant could not answer a turn");
        return ex is BoardAssistantException failed ? failed.Kind : BoardAssistantException.Unknown;
    }

    // Events go to a caller that says it reads them; any other gets the answer as one JSON body.
    private static bool TakesEvents(HttpRequest request) =>
        request.GetTypedHeaders().Accept.Any(type => type.MediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase) && type.Quality is not 0);

    /// <summary>The turn as server-sent events: <c>delta</c> and <c>tool</c> as they come, then <c>answer</c> or <c>error</c>, once and last.</summary>
    /// <param name="events">The turn, standing at its first event.</param>
    /// <param name="answered">The body of an answer, the same one a caller that takes no events gets.</param>
    /// <param name="logger">Where a failure's details go.</param>
    private sealed class TurnStream(IAsyncEnumerator<BoardAssistantEvent> events, Func<BoardAssistantAnswer, object> answered, ILogger logger) : IResult
    {
        public async Task ExecuteAsync(HttpContext http)
        {
            var gone = http.RequestAborted;
            var response = http.Response;
            response.ContentType = "text/event-stream";
            response.Headers.CacheControl = "no-store";
            response.Headers["X-Accel-Buffering"] = "no";
            http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            async Task Say(string name, object data)
            {
                await response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(data, Wire)}\n\n", gone);
                await response.Body.FlushAsync(gone);
            }

            try
            {
                await using (events)
                {
                    do
                    {
                        switch (events.Current)
                        {
                            case BoardAssistantText text: await Say("delta", new { text.Text }); break;
                            case BoardAssistantToolChosen tool: await Say("tool", new { tool.Name }); break;
                            case BoardAssistantAnswer answer: await Say("answer", answered(answer)); return;
                        }
                    }
                    while (await events.MoveNextAsync());
                }

                throw NoAnswer();
            }
            catch (OperationCanceledException) when (gone.IsCancellationRequested)
            {
                // The person pressed stop, or left.
            }
            catch (Exception ex)
            {
                var kind = KindOf(ex, logger);
                if (!gone.IsCancellationRequested) await Say("error", new { code = kind });
            }
        }
    }

    // The publication in force, or — when the page names one — an earlier publication; null when there is none of either.
    private static async Task<BoardRevisionRecord?> PublicationAsync(IyuBoardService boards, string id, int? revision, CancellationToken cancellationToken)
    {
        var inForce = await boards.GetPublishedAsync(id, cancellationToken);
        if (revision is null || inForce?.Revision == revision) return inForce;
        return inForce is null ? null : (await boards.ListEarlierPublicationsAsync(id, cancellationToken)).FirstOrDefault(found => found.Revision == revision);
    }

    // The request is counted as it is read: a size the server reports for itself is not the same on every host.
    private static async Task<(byte[]? Body, IResult? Refusal)> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var tooLarge = RouteRefusal.Of(StatusCodes.Status413PayloadTooLarge, RouteRefusal.TooLarge, "The request is too large.");
        if (request.ContentLength > MaxRequestBytes) return (null, tooLarge);

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxRequestBytes) return (null, tooLarge);
        }

        return (buffer.ToArray(), null);
    }

    // A turn is a message, or the results of the tools the last answer asked for (which may close the turn with words of the screen's own).
    private static (Request? Turn, string? Refusal) Vet(byte[] body)
    {
        const string NotATurn = "the request is not a turn";
        Request? turn;
        try
        {
            turn = JsonSerializer.Deserialize<Request>(body, Strict);
        }
        catch (JsonException)
        {
            return (null, NotATurn);
        }

        if (turn is null) return (null, NotATurn);
        if ((turn.Message is null) == (turn.Results is null) || (turn.Final is not null && turn.Results is null)
            || turn.Tools is not { Count: <= MaxTools } || turn.Tools.Any(t => t.Name is null || !Identifier().IsMatch(t.Name) || t.Schema.ValueKind != JsonValueKind.Object)
            || turn.Results?.Any(r => r.CallId is null || r.Output is null) == true)
            return (null, "a turn is a message or the results of the tools the last answer asked for, with at most 32 tools named in plain words, each with a schema");

        return (turn, null);
    }
}
