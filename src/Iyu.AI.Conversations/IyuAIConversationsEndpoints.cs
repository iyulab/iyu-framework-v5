using System.Security.Claims;
using System.Text.Json;
using Iyu.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Iyu.AI.Conversations;

/// <summary>Puts the conversation layer behind routes.</summary>
public static class IyuAIConversationsEndpoints
{
    /// <summary>
    /// Maps the conversation routes under <paramref name="prefix"/>: <c>GET /</c> lists the caller's conversations, <c>GET /{id}</c> opens
    /// one, <c>DELETE /{id}</c> deletes it, <c>POST /{id}/turns</c> asks a question and streams its turn,
    /// <c>POST /{id}/turns/{turnId}/stop</c> stops one, and <c>PUT</c> or <c>DELETE /{id}/turns/{turnId}/rating</c> says what the caller
    /// thinks of an answer or takes that back. With <see cref="ConversationsOptions.OperatorPolicy"/> set,
    /// <c>GET /operator/turns</c> and <c>GET /operator/turns/{turnId}</c> show an operator every owner's turns.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every route requires a signed-in caller (or <see cref="ConversationsOptions.Policy"/>) who carries the claim that says whose a
    /// conversation is; a caller without it is refused with 403. A conversation that is someone else's, or deleted, answers 404 like one
    /// that never was. A browser's request from another site is refused with 403, and answers carry <c>Cache-Control: no-store</c>.
    /// </para>
    /// <para>
    /// A question is <c>{ "id": …, "question": … }</c>. The page makes both ids (UUIDs): asking in a conversation that does not exist makes
    /// it, and sending the same turn again — after a lost connection — follows the turn that runs, or tells the one that ended. The answer
    /// is a stream of server-sent events: <c>stage</c> and <c>delta</c> while the answer is made, then one last event with the whole turn
    /// as it is stored: <c>answer</c> for one that completed or was stopped, <c>error</c> for one that failed. The turn runs to its end
    /// whether or not the stream is still read.
    /// </para>
    /// <para>
    /// A rating is <c>{ "rating": "good" | "bad", "reason": … }</c>, the reason optional; it is the caller's own, on a turn that has
    /// ended, and the turn comes back as it then stands. One rating a turn: a second replaces the first.
    /// </para>
    /// <para>
    /// The operator's routes are not mapped unless the host names the policy that opens them, and require that policy alone — an
    /// operator need not be someone who may ask. The list takes <c>from</c>, <c>to</c> (when asked), <c>owner</c>, <c>engine</c>,
    /// <c>state</c>, <c>outcome</c>, <c>rating</c> (<c>good</c>, <c>bad</c>, <c>any</c>, <c>none</c>), <c>skip</c> and <c>take</c>, and
    /// gives the last asked first; turns of conversations their owners deleted are in it until they are removed. Only the single turn
    /// carries the answer and its diagnostics — what ran to make it — which no other route gives anybody.
    /// </para>
    /// <para>
    /// How many questions a person may ask in a while is the host's to say: <c>RequireRateLimiting</c> on the group this returns.
    /// </para>
    /// </remarks>
    public static RouteGroupBuilder MapIyuAIConversations(this IEndpointRouteBuilder endpoints, string prefix = "/ai/conversations")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var settings = endpoints.ServiceProvider.GetRequiredService<IOptions<ConversationsOptions>>().Value;

        var group = endpoints.MapGroup(prefix);
        if (settings.Policy is { Length: > 0 } policy) group.RequireAuthorization(policy);
        else group.RequireAuthorization();
        group.AddEndpointFilter(SameOriginNotCached);

        group.MapGet("", ListAsync);
        group.MapGet("/{id:guid}", OpenAsync);
        group.MapDelete("/{id:guid}", DeleteAsync);
        // Room for a question of the longest length with every character escaped, and for the id.
        group.MapPost("/{id:guid}/turns", AskAsync).WithMetadata(new RequestSizeLimitAttribute(settings.MaxQuestionLength * 6L + 1024));
        group.MapPost("/{id:guid}/turns/{turnId:guid}/stop", StopAsync);
        group.MapPut("/{id:guid}/turns/{turnId:guid}/rating", RateAsync).WithMetadata(new RequestSizeLimitAttribute(settings.MaxRatingReasonLength * 6L + 1024));
        group.MapDelete("/{id:guid}/turns/{turnId:guid}/rating", UnrateAsync);

        if (settings.OperatorPolicy is { Length: > 0 } operatorPolicy)
        {
            // A group of its own: the operator's policy is the whole of what these routes ask of a caller.
            var operators = endpoints.MapGroup(prefix + "/operator");
            operators.RequireAuthorization(operatorPolicy);
            operators.AddEndpointFilter(SameOriginNotCached);
            operators.MapGet("/turns", LogAsync);
            operators.MapGet("/turns/{turnId:guid}", LogEntryAsync);
        }
        return group;
    }

    private static ValueTask<object?> SameOriginNotCached(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        if (RequestOrigin.IsFromAnotherSite(invocation.HttpContext.Request))
            return new(Results.StatusCode(StatusCodes.Status403Forbidden));
        invocation.HttpContext.Response.Headers.CacheControl = "no-store";
        return next(invocation);
    }

    private static async Task<IResult> ListAsync(
        HttpContext http, ConversationService service, IOptions<ConversationsOptions> options, string? search = null, int skip = 0, int take = 30)
    {
        if (OwnerOf(http.User, options.Value) is not { } owner) return NoOwner();
        var (items, more) = await service.ListAsync(owner, search, Math.Max(skip, 0), Math.Clamp(take, 1, 100), http.RequestAborted);
        return Json(new { items = items.Select(ConversationWire.Of), more });
    }

    private static async Task<IResult> OpenAsync(HttpContext http, Guid id, ConversationService service, IOptions<ConversationsOptions> options)
    {
        if (OwnerOf(http.User, options.Value) is not { } owner) return NoOwner();
        if (await service.OpenAsync(owner, id, http.RequestAborted) is not { } opened) return NotFound();
        return Json(new
        {
            id = opened.Conversation.Id,
            title = opened.Conversation.Title,
            lastAskedAt = opened.Conversation.LastAskedAt,
            turns = opened.Turns.Select(ConversationWire.Of),
        });
    }

    private static async Task<IResult> DeleteAsync(HttpContext http, Guid id, ConversationService service, IOptions<ConversationsOptions> options)
    {
        if (OwnerOf(http.User, options.Value) is not { } owner) return NoOwner();
        return await service.DeleteAsync(owner, id, http.RequestAborted) ? Results.NoContent() : NotFound();
    }

    private static async Task<IResult> StopAsync(HttpContext http, Guid id, Guid turnId, ConversationService service, IOptions<ConversationsOptions> options)
    {
        if (OwnerOf(http.User, options.Value) is not { } owner) return NoOwner();
        return await service.StopAsync(owner, id, turnId, http.RequestAborted) ? Results.NoContent() : NotFound();
    }

    private static async Task<IResult> AskAsync(HttpContext http, Guid id, ConversationService service, IOptions<ConversationsOptions> options)
    {
        if (OwnerOf(http.User, options.Value) is not { } owner) return NoOwner();
        // A form post, which another site can send without asking, is not JSON.
        if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);

        AskBody? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<AskBody>(http.Request.Body, ConversationWire.Options, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid_body", "The body is not a question: { \"id\": a UUID, \"question\": text }.");
        }
        if (body is null || body.Id == Guid.Empty || string.IsNullOrWhiteSpace(body.Question))
            return Problem(StatusCodes.Status400BadRequest, "invalid_body", "A question needs an id (a UUID) and its text.");
        if (body.Question.Length > options.Value.MaxQuestionLength)
            return Problem(StatusCodes.Status400BadRequest, "question_too_long", $"A question holds at most {options.Value.MaxQuestionLength} characters.");

        var (events, refused) = await service.AskAsync(http.User, owner, id, body.Id, body.Question, http.RequestAborted);
        return refused switch
        {
            null => new TurnStream(events!),
            AskRefusal.TurnIdUsed => Problem(StatusCodes.Status409Conflict, "turn_id_used", "This turn id was used for another question."),
            AskRefusal.TurnRunning => Problem(StatusCodes.Status409Conflict, "turn_running", "The conversation's last question is still being answered."),
            AskRefusal.Full => Problem(StatusCodes.Status409Conflict, "conversation_full", "The conversation holds as many turns as it may. Start a new one."),
            _ => NotFound(),
        };
    }

    private static async Task<IResult> RateAsync(HttpContext http, Guid id, Guid turnId, ConversationService service, IOptions<ConversationsOptions> options)
    {
        if (OwnerOf(http.User, options.Value) is not { } owner) return NoOwner();
        if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);

        RateBody? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<RateBody>(http.Request.Body, ConversationWire.Options, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid_body", "The body is not a rating: { \"rating\": \"good\" or \"bad\", \"reason\": text }.");
        }
        if (body is null || !ConversationRating.IsOne(body.Rating))
            return Problem(StatusCodes.Status400BadRequest, "invalid_body", "A rating is \"good\" or \"bad\".");
        var reason = string.IsNullOrWhiteSpace(body.Reason) ? null : body.Reason.Trim();
        if (reason?.Length > options.Value.MaxRatingReasonLength)
            return Problem(StatusCodes.Status400BadRequest, "reason_too_long", $"A reason holds at most {options.Value.MaxRatingReasonLength} characters.");

        return Rated(await service.RateAsync(owner, id, turnId, body.Rating, reason, http.RequestAborted));
    }

    private static async Task<IResult> UnrateAsync(HttpContext http, Guid id, Guid turnId, ConversationService service, IOptions<ConversationsOptions> options)
    {
        if (OwnerOf(http.User, options.Value) is not { } owner) return NoOwner();
        return Rated(await service.RateAsync(owner, id, turnId, null, null, http.RequestAborted));
    }

    private static IResult Rated((ConversationTurn? Turn, AskRefusal? Refused) rated) => rated.Refused switch
    {
        null => Json(ConversationWire.Of(rated.Turn!)),
        AskRefusal.TurnRunning => Problem(StatusCodes.Status409Conflict, "turn_running", "The question is still being answered."),
        _ => NotFound(),
    };

    private static async Task<IResult> LogAsync(
        HttpContext http, ConversationService service, DateTimeOffset? from = null, DateTimeOffset? to = null, string? owner = null,
        string? engine = null, string? state = null, string? outcome = null, string? rating = null, int skip = 0, int take = 50)
    {
        if (state is not (null or ConversationTurnState.Running or ConversationTurnState.Completed or ConversationTurnState.Stopped or ConversationTurnState.Failed))
            return Problem(StatusCodes.Status400BadRequest, "invalid_filter", "state is running, completed, stopped or failed.");
        if (rating is not (null or ConversationLogFilter.AnyRating or ConversationLogFilter.NoRating) && !ConversationRating.IsOne(rating))
            return Problem(StatusCodes.Status400BadRequest, "invalid_filter", "rating is good, bad, any or none.");

        var filter = new ConversationLogFilter
        {
            // In one offset: a database may refuse to compare with a time written in another.
            From = from?.ToUniversalTime(), To = to?.ToUniversalTime(), OwnerId = Given(owner), Engine = Given(engine), State = state, Outcome = Given(outcome), Rating = rating,
        };
        var (items, more) = await service.LogAsync(filter, Math.Max(skip, 0), Math.Clamp(take, 1, 200), http.RequestAborted);
        return Json(new { items = items.Select(ConversationWire.Line), more });

        static string? Given(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static async Task<IResult> LogEntryAsync(HttpContext http, Guid turnId, ConversationService service) =>
        await service.LogEntryAsync(turnId, http.RequestAborted) is { } entry ? Json(ConversationWire.Whole(entry)) : NotFound();

    /// <summary>Whose conversations the caller's are, or null: a caller who does not say has none, rather than sharing some with all who do not.</summary>
    private static string? OwnerOf(ClaimsPrincipal user, ConversationsOptions options)
    {
        var owner = options.OwnerClaimType is { Length: > 0 } type
            ? user.FindFirst(type)?.Value
            : (user.FindFirst(ClaimTypes.NameIdentifier) ?? user.FindFirst("sub"))?.Value;
        return string.IsNullOrWhiteSpace(owner) ? null : owner;
    }

    private static IResult Json(object body) => Results.Json(body, ConversationWire.Options);

    private static IResult NoOwner() => Problem(StatusCodes.Status403Forbidden, "no_owner", "The caller carries no claim that says whose conversations these are.");

    private static IResult NotFound() => Problem(StatusCodes.Status404NotFound, "not_found", "There is no such conversation, or turn.");

    private static IResult Problem(int status, string code, string detail) =>
        Results.Problem(detail, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });

    private sealed record AskBody(Guid Id, string? Question);

    private sealed record RateBody(string? Rating, string? Reason);

    /// <summary>The turn as server-sent events.</summary>
    private sealed class TurnStream(IAsyncEnumerable<ConversationEvent> events) : IResult
    {
        // A proxy closes a connection it sees nothing on; a model may think for longer than that before its first word.
        private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(15);

        public async Task ExecuteAsync(HttpContext http)
        {
            var response = http.Response;
            response.ContentType = "text/event-stream";
            response.Headers["X-Accel-Buffering"] = "no";
            http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            var gone = http.RequestAborted;
            try
            {
                // The page is told at once that its question was taken; the first event may be a while.
                await response.StartAsync(gone);
                await response.Body.FlushAsync(gone);
                await using var each = events.GetAsyncEnumerator(gone);
                while (true)
                {
                    var next = each.MoveNextAsync().AsTask();
                    while (!await SaidInTime(next, gone))
                    {
                        await response.WriteAsync(":\n\n", gone);
                        await response.Body.FlushAsync(gone);
                    }
                    if (!await next) break;
                    var (name, data) = ConversationWire.Event(each.Current);
                    await response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(data, ConversationWire.Options)}\n\n", gone);
                    await response.Body.FlushAsync(gone);
                }
            }
            catch (OperationCanceledException) when (gone.IsCancellationRequested)
            {
                // The page went away. Its turn goes on, and is there when the conversation is opened again.
            }
        }

        /// <summary>Whether the next event came (or the wait for it failed) before the connection had been quiet for too long.</summary>
        private static async Task<bool> SaidInTime(Task next, CancellationToken gone)
        {
            if (next.IsCompleted) return true;
            using var done = CancellationTokenSource.CreateLinkedTokenSource(gone);
            var first = await Task.WhenAny(next, Task.Delay(Quiet, done.Token));
            done.Cancel();
            return first == next || gone.IsCancellationRequested;
        }
    }
}

/// <summary>
/// The JSON of the routes. What a page is given is listed here member by member, so a member added to the model — a diagnostic, above
/// all — reaches nobody until it is put here. The names are the layer's and do not follow the host's own JSON options.
/// </summary>
internal static class ConversationWire
{
    internal static readonly JsonSerializerOptions Options = Frozen();

    internal static object Of(Conversation c) => new { id = c.Id, title = c.Title, lastAskedAt = c.LastAskedAt };

    internal static object Of(ConversationTurn t) => new
    {
        id = t.Id,
        question = t.Question,
        readAs = t.ReadAs,
        askedAt = t.AskedAt,
        state = ConversationTurnState.IsUnderWay(t.State) ? ConversationTurnState.Running : t.State,
        text = t.Text,
        kind = t.Kind,
        data = t.Data is null ? (JsonElement?)null : JsonElement.Parse(t.Data),
        outcome = t.Outcome,
        endedAt = t.EndedAt,
        rating = t.Rating,
        ratingReason = t.RatingReason,
    };

    /// <summary>A turn in the operator's list: what was asked and how it went, without the answer.</summary>
    internal static object Line(ConversationLogEntry e) => new
    {
        id = e.Turn.Id,
        conversationId = e.Turn.ConversationId,
        ownerId = e.OwnerId,
        deleted = e.Deleted,
        question = e.Turn.Question,
        readAs = e.Turn.ReadAs,
        askedAt = e.Turn.AskedAt,
        state = StateOf(e.Turn),
        engine = e.Turn.Engine,
        outcome = e.Turn.Outcome,
        durationMs = DurationOf(e.Turn),
        rating = e.Turn.Rating,
        ratingReason = e.Turn.RatingReason,
    };

    /// <summary>A turn as the operator opens it: the line, the answer, and what only an operator is shown.</summary>
    internal static object Whole(ConversationLogEntry e) => new
    {
        id = e.Turn.Id,
        conversationId = e.Turn.ConversationId,
        ownerId = e.OwnerId,
        deleted = e.Deleted,
        question = e.Turn.Question,
        readAs = e.Turn.ReadAs,
        askedAt = e.Turn.AskedAt,
        state = StateOf(e.Turn),
        engine = e.Turn.Engine,
        outcome = e.Turn.Outcome,
        durationMs = DurationOf(e.Turn),
        rating = e.Turn.Rating,
        ratingReason = e.Turn.RatingReason,
        endedAt = e.Turn.EndedAt,
        text = e.Turn.Text,
        kind = e.Turn.Kind,
        data = Parsed(e.Turn.Data),
        diagnostics = Parsed(e.Turn.Diagnostics),
    };

    private static string StateOf(ConversationTurn t) => ConversationTurnState.IsUnderWay(t.State) ? ConversationTurnState.Running : t.State;

    private static long? DurationOf(ConversationTurn t) => t.EndedAt is { } ended ? (long)(ended - t.AskedAt).TotalMilliseconds : null;

    private static JsonElement? Parsed(string? json) => json is null ? null : JsonElement.Parse(json);

    internal static (string Name, object Data) Event(ConversationEvent said) => said switch
    {
        ConversationEvent.Stage s => ("stage", new { name = s.Name, detail = s.Detail }),
        ConversationEvent.Delta d => ("delta", new { text = d.Text }),
        ConversationEvent.Ended e => (e.Turn.State == ConversationTurnState.Failed ? "error" : "answer", Of(e.Turn)),
        _ => throw new InvalidOperationException($"{said.GetType().Name} has no event."),
    };

    private static JsonSerializerOptions Frozen()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { TypeInfoResolver = JsonSerializerOptions.Default.TypeInfoResolver };
        options.MakeReadOnly();
        return options;
    }
}
