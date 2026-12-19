# Errors

What a consumer application can observe when something goes wrong: the **exception types** the packages throw
to your code, and the **HTTP error responses** their endpoints send to a client. Where the
[README](../README.md) already describes a surface in full, this page names it and links there instead of
repeating it.

Every stable code below is meant to be branched on; messages are for people and may change.

## Exceptions

Only the exceptions a package defines are listed. Framework exceptions (`ArgumentException`,
`InvalidOperationException`, `OperationCanceledException` …) are documented on the API that throws them, in its
XML documentation.

| Exception | Package | Carries | Thrown by | More |
|---|---|---|---|---|
| `AIAnswerException` | `Iyu.AI` | `Code` — `empty` · `truncated` · `timed_out` · `blocked` · `not_configured`; `Purpose`; `FinishReason` | The `IChatClient` that `AddIyuAI` registers, on both the plain and the streaming call. `blocked` and `not_configured` come from `Iyu.AI.IronHive` | [Connecting a model](../README.md#connecting-a-model-iyuai) |
| `ImportInputException` | `Iyu.BulkImport` | `Code` — `too_many_rows` · `too_large` · `malformed` · `no_sheet` | `CsvTable.Read`, `IyuImportService.StageAsync` (over the row or column limit); `Iyu.BulkImport.Excel`'s `ExcelTable.Read` and `SheetNames` | [Importing tables](../README.md#importing-tables-people-fill-in-iyubulkimport) |
| `DataQueryExecutionException` | `Iyu.DataQuery` | `Code` — `invalid_query` · `timed_out` · `denied` · `busy` · `unavailable` | `IDataQueryExecutor.RunAsync`. `DataQueryService` catches it and answers `DataQueryOutcome.Failed` with the same code, so a caller of the service does not see it | [Questions about data](../README.md#questions-about-data-iyudataquery) |
| `ChangeFeedTokenExpiredException` | `Iyu.Data` | `Dataset` | `IIyuChangeFeed.ReadAsync`, when the token stands before changes that are no longer kept. Over OData it is a `410` (below) | [Reading what changed](../README.md#reading-what-changed-since-last-time) |
| `WriteRuleViolationException` | `Iyu.Data` | `Code` — chosen by the application | Your own write rules. `Iyu.MainServer` answers it with `422` and that code | [Write failure responses](../README.md#write-failure-responses) |
| `DocumentConverterUnavailableException` | `Iyu.DocConvert` | the transport cause as `InnerException` | `IDocumentConverter.ConvertToPdfAsync` when the converter cannot be reached or times out — retrying may help | [Document conversion](../README.md#document-conversion-iyudocconvert) |
| `DocumentConversionFailedException` | `Iyu.DocConvert` | — | The same method when the converter refuses the document — retrying will not help | [Document conversion](../README.md#document-conversion-iyudocconvert) |
| `UndeclaredNotificationEventException` | `Iyu.Notifications` | `EventKey` | `IyuNotificationService.RaiseAsync` and `WithdrawAsync` for an event key that was never declared | [Telling people what happened](../README.md#telling-people-what-happened-iyunotifications) |
| `BoardAssistantException` | `Iyu.UBoard` | `Kind` — `ratelimit` · `badrequest` · `unknown`, and from `Iyu.UBoard.IronHive` also `guard` · `timeout` · `contextlimit` or the lower-cased category of the underlying failure | `IBoardAssistant.TakeTurnAsync` | [Keeping boards](../README.md#keeping-boards-and-their-history-iyuuboard) |
| `VaultAITimeoutException` | `Iyu.VaultAI` | `Timeout` | `IVaultAIClient.GetMessageAsync` and `GetStructuredMessageAsync` when the request outlives its timeout. Your own cancellation stays `OperationCanceledException` | [Scheduled reports](../README.md#scheduled-reports-iyuvaultai) |

Two of these derive from a framework type, so a broad `catch` of the base type catches them too:
`UndeclaredNotificationEventException` is an `InvalidOperationException`, `VaultAITimeoutException` a
`TimeoutException`.

`Iyu.DataQuery`'s SQL guard does not throw: a refused question comes back as a `DataQueryAnswer` with
`Outcome = Refused` and one of `parse_error` · `multi_statement` · `not_select` · `forbidden_clause` ·
`table_not_allowed` · `unknown_view` · `view_not_allowed` · `function_not_allowed` · `type_not_allowed`.

## HTTP error responses

The body shape depends on the package — each section says which.

### Data endpoints (`Iyu.MainServer`, `Iyu.Server.OData`)

On the OData route the body is the OData error object, `{"error":{"code","message","innererror"}}`; elsewhere it
is a ProblemDetails with a `code` extension. The codes are one closed set.

- Writes — the `409`/`400`/`422`/`500` a failed insert, update or delete answers, by database cause:
  [Write failure responses](../README.md#write-failure-responses).
- Queries — `400 InvalidQuery`, `501 UnsupportedQuery`, `404 KeyNotFound`:
  [Query failure responses](../README.md#query-failure-responses).
- The full code table, including the body-less `401`/`403`/`404`/`405` the OData route fills in:
  [Error responses](../README.md#error-responses).
- `409 TransientConflict` also for a statement or commit outside a save:
  [Write failure responses](../README.md#write-failure-responses).
- `412 PreconditionFailed` for a stale `If-Match`, also outside OData:
  [`IfMatchPrecondition`](../README.md#outside-odata-ifmatchprecondition).
- A `$deltatoken` that stands before changes no longer kept answers **`410`** with code `InvalidQuery` — the
  status, not the code, tells it apart from a malformed token (`400 InvalidQuery`):
  [Reading what changed](../README.md#reading-what-changed-since-last-time).

### Identity (`Iyu.MainServer`)

`POST /api/auth/token` answers in the OAuth 2.0 shape, `{"error":"<code>"}` with `Cache-Control: no-store`:
`400` with `invalid_request` · `unsupported_grant_type` · `invalid_grant` · `invalid_scope`, and
`invalid_client` — `401` with `WWW-Authenticate: Basic` when the credentials came in the header, `400` when they
came in the body. The service-client endpoints add `permissions_exceed_owner` (with an `exceeding` list),
`owner_required` and `owner_not_service_account`; a missing client or caller is a body-less `404` or `401`.
See [Identity](../README.md#identity) and
[Diagnosing a service client](../README.md#diagnosing-a-service-client-that-stopped-working).

External sign-in answers body-less `400` (a `returnUrl` that is not local), `404` (unknown provider), `401` and
`403`. The cookie scheme answers `401`/`403` instead of redirecting.

`Iyu.MainServer.OpenIdConnect`'s back-channel logout endpoint answers `400`
`{"error":"invalid_request","error_description":"…"}` for a post that is not a form, has no `logout_token`, or
carries a token it rejects, and a body-less `404` for a scheme that is unknown or not OpenID Connect.

### GraphQL (`Iyu.Server.GraphQL`)

Errors travel in `errors[].extensions.code`: `IYU_DOCUMENT_TOO_LARGE` (the document is too deep or selects too
much), `IYU_CONDITION_REFUSED` (a `where`/`order` over its depth or node limit), `AUTH_NOT_AUTHORIZED` (a policy
on a crossed model or column) and `DatabaseObjectMissing`. The HTTP status is the GraphQL server's own.

### File gateway (`Iyu.FileServer`)

`{"error":"<code>"}`: `400 content_type_required`, `400 content_type_not_allowed`, `409 already_exists`,
`413 too_large`. A missing or invalid token is a body-less `401`; a missing object on `GET`/`HEAD` a body-less
`404`. See [File gateway](../README.md#file-gateway-iyufileserver).

### Lowline (`Iyu.Lowline`)

| Status | When | Body |
|---|---|---|
| `400` | the body does not read, the input is refused (`propose`), or the record is refused (`settle`) | ProblemDetails |
| `429` | the check backlog is full | ProblemDetails, with `Retry-After` |
| `401` / `403` | `settle` without a signed-in person / by a machine caller; the form's own policy | none |
| `403` | a cross-site request | none |
| `404` | unknown form or record | none |
| `413` | the body is over `MaxRequestBytes` | none |
| `415` | the body is not JSON | none |

`ILowlineRouteRefusals` can replace every refusal except the cross-site `403` and the policy `401`/`403`. See
[Learning from confirmed records](../README.md#learning-from-confirmed-records-iyulowline).

### Boards (`Iyu.UBoard`)

Board routes answer a body-less `404` when the board is missing or the caller may not view it, `403`
ProblemDetails for a change the caller may not make or a draft they may not see, `400` ProblemDetails for an invalid board, `413`
ProblemDetails, and `409` for a board that already exists or a stale save. A cross-site request is a body-less
`403`, a body that is not JSON a body-less `415`. See
[Keeping boards](../README.md#keeping-boards-and-their-history-iyuuboard).

The assistant turn route answers:

| Status | When | Body |
|---|---|---|
| `400` | the turn itself is invalid | `{"error":"<sentence>"}` |
| `400` / `429` / `502` | the assistant failed — `badrequest`, `ratelimit`, anything else | `{"error":"<kind>"}` — the `BoardAssistantException` kind |
| `200` | the assistant failed after its first event, for a caller that takes `text/event-stream` | the last event, `error`: `{"error":"<kind>"}` |
| `413` | the turn is too large | ProblemDetails |
| `503` | the build carries no assistant instructions | ProblemDetails |
| `499` | the client closed the request | none |

### Conversations (`Iyu.AI.Conversations`)

A refusal is ProblemDetails with a `code`:

| Status | `code` | When |
|---|---|---|
| `400` | `invalid_body` | the body is not `{ id, question }` with a UUID and a text — or, for a rating, not `{ rating }` with `good` or `bad` |
| `400` | `question_too_long` | the question is longer than `MaxQuestionLength` |
| `400` | `reason_too_long` | a rating's reason is longer than `MaxRatingReasonLength` |
| `400` | `invalid_filter` | the operator's list was asked for a `state` or a `rating` there is none of |
| `403` | `no_owner` | the caller carries no claim that says whose conversations these are |
| `404` | `not_found` | no such conversation or turn — or it is someone else's, or deleted |
| `409` | `turn_running` | the conversation's last question is still being answered — or the turn to rate is |
| `409` | `turn_id_used` | the turn id was used for another question |
| `409` | `conversation_full` | the conversation holds `MaxTurns` turns |

A cross-site request is a body-less `403`, a question or a rating that is not JSON a body-less `415`.

Once a question is taken the answer is `200`, and a failure is the stream's last event, `error`, and the turn's `outcome`: the
`AIAnswerException` codes, `timed_out` also for a turn over `TurnTimeout`, `interrupted` when the host stopped or was lost, and `error`
for anything else — what happened is in the host's log.

### Reports and chat (`Iyu.VaultAI`)

`POST …/generate` answers a failure as `{"error":"<message>","code":"<code>"}`: `409 report_busy` (a report of
that folder is already being generated), `404 prompt_missing`, `502 generation_failed`, `500 unexpected_error`.
`POST …/start` answers `200` with a `message` when a generation is already running — it starts nothing and is not
an error. A cross-site write is `403` `{"error":"<sentence>"}`; the removed `GET …/new` is `410`. The chat embed
answers ProblemDetails: `403` cross-site, `404` unknown channel, `502` when a chat token cannot be issued, `503`
when it is not configured. See [Scheduled reports](../README.md#scheduled-reports-iyuvaultai).

### Packages without an HTTP surface

`Iyu.AI`, `Iyu.AI.IronHive`, `Iyu.BulkImport`, `Iyu.Core`, `Iyu.DataQuery`, `Iyu.DocConvert`, `Iyu.DocumentQuery`,
`Iyu.Notifications` and `Iyu.Report` (with their provider packages) map no endpoints; their failures reach you
as the exceptions above.
