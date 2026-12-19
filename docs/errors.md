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
| `BoardAssistantException` | `Iyu.UBoard` | `Kind` — `rate_limit` · `bad_request` · `unknown`, and from `Iyu.UBoard.IronHive` also `guard` · `timeout` · `context_limit` or the category, in snake_case, of the underlying failure | `IBoardAssistant.TakeTurnAsync` | [Keeping boards](../README.md#keeping-boards-and-their-history-iyuuboard) |
| `VaultAITimeoutException` | `Iyu.VaultAI` | `Timeout` | `IVaultAIClient.GetMessageAsync` and `GetStructuredMessageAsync` when the request outlives its timeout. Your own cancellation stays `OperationCanceledException` | [Scheduled reports](../README.md#scheduled-reports-iyuvaultai) |

Two of these derive from a framework type, so a broad `catch` of the base type catches them too:
`UndeclaredNotificationEventException` is an `InvalidOperationException`, `VaultAITimeoutException` a
`TimeoutException`.

`Iyu.DataQuery`'s SQL guard does not throw: a refused question comes back as a `DataQueryAnswer` with
`Outcome = Refused` and one of `parse_error` · `multi_statement` · `not_select` · `forbidden_clause` ·
`table_not_allowed` · `unknown_view` · `view_not_allowed` · `function_not_allowed` · `type_not_allowed`.

## HTTP error responses

A refusal is Problem Details (RFC 9457, `application/problem+json`) with a **`code`** to branch on; `detail`, when there is one,
is a sentence for people and may change. Three protocols keep the shape they define: OData (`error.code`), OAuth 2.0 and OpenID
Connect (`error`), and GraphQL (`errors[].extensions.code`).

The same refusal has the same code in every package that makes it:

| Status | `code` | When |
|---|---|---|
| `400` | `invalid_body` | the body is not what the route reads |
| `401` | `not_signed_in` | the route needs a signed-in person and there is none |
| `403` | `cross_site` | a browser says another site started the request |
| `403` | `forbidden` | the caller may not do this |
| `404` | `not_found` | it is not there, or the caller may not know that it is |
| `413` | `too_large` | the body is over the route's limit |
| `415` | `not_json` | the body is not JSON |

A `401` or `403` that your own authentication scheme or policy answers is yours: it has the body your host gives it, none by
default. So have the answers to a person's browser rather than to a client — external sign-in, and the pages and files of a
screen — which carry no body, or a plain sentence, so that your host's own status page can stand in.

### Data endpoints (`Iyu.MainServer`, `Iyu.Server.OData`)

On the OData route the body is the OData error object, `{"error":{"code","message","innererror"}}`; elsewhere it
is Problem Details with a `code`. The codes are one closed set, in PascalCase.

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
came in the body. The service-client endpoints answer Problem Details: `400 permissions_exceed_owner` (with an `exceeding` list),
`400 owner_required`, `403 owner_not_service_account`, `404 not_found`.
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

`400 content_type_required`, `400 content_type_not_allowed`, `401 invalid_token` (missing, expired, or minted for something
else), `404 not_found`, `409 already_exists`, `413 too_large`. See [File gateway](../README.md#file-gateway-iyufileserver).

### Lowline (`Iyu.Lowline`)

| Status | `code` | When |
|---|---|---|
| `400` | `invalid_body` | the body does not read |
| `400` | `input_refused` | `propose`: the engine refused the values |
| `400` | `account_id_missing` · `draft_too_large` · `not_learned` | `settle`: the record is refused — `not_learned` leaves it saved |
| `401` / `403` | `not_signed_in` / `machine_caller` | `settle` without a signed-in person / by a machine caller |
| `403` | `cross_site` | a cross-site request |
| `404` | `form_unknown` · `record_not_found` | unknown form or record |
| `413` / `415` | `too_large` / `not_json` | the body is over `MaxRequestBytes` / not JSON |
| `429` | `check_backlog` | the check backlog is full; with `Retry-After` |

The form element shows `detail` to the person, so only the `400`s and the `429` carry one.
`ILowlineRouteRefusals` can replace every refusal except the cross-site `403` and the policy `401`/`403`. See
[Learning from confirmed records](../README.md#learning-from-confirmed-records-iyulowline).

### Boards (`Iyu.UBoard`)

| Status | `code` | When |
|---|---|---|
| `400` | `invalid_value` | the board, its id or a page size is not one the store takes |
| `403` | `forbidden` | a change the caller may not make, or a draft they may not see |
| `403` | `cross_site` | a cross-site request |
| `404` | `not_found` | the board, revision or publication is missing, or the caller may not view the board |
| `409` | `board_exists` | the id of the new board is taken, and the caller may not see that board |
| `413` / `415` | `too_large` / `not_json` | the body is too large / not JSON |

A save that worked from an older revision is `409` with **the board as it stands** instead — what the screen needs to go on — and
so is a new board whose id is taken by one the caller may see. See
[Keeping boards](../README.md#keeping-boards-and-their-history-iyuuboard).

The assistant turn route adds:

| Status | `code` | When |
|---|---|---|
| `400` | `invalid_turn` | the request is not a turn |
| `400` / `429` / `502` | the `BoardAssistantException` kind — `bad_request`, `rate_limit`, anything else | the assistant failed |
| `200` | the same, as the data of the last event, `error`: `{"code":"<kind>"}` | the assistant failed after its first event, for a caller that takes `text/event-stream` |
| `503` | `no_instructions` | the build carries no assistant instructions |
| `499` | none | the client closed the request |

### Conversations (`Iyu.AI.Conversations`)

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

A cross-site request is `403 cross_site`, a question or a rating that is not JSON `415 not_json`.

Once a question is taken the answer is `200`, and a failure is the stream's last event, `error`, and the turn's `outcome`: the
`AIAnswerException` codes, `timed_out` also for a turn over `TurnTimeout`, `interrupted` when the host stopped or was lost, and `error`
for anything else — what happened is in the host's log.

### Reports and chat (`Iyu.VaultAI`)

| Status | `code` | When |
|---|---|---|
| `400` | `invalid_path` · `invalid_body` | the address names no report or output / an edit that is not JSON |
| `403` | `cross_site` | a cross-site write, or a cross-site request for a chat token |
| `404` | `report_not_found` · `output_not_found` · `prompt_missing` · `not_found` | no such report / output / prompt / route |
| `409` | `report_busy` | `POST …/generate`: a report of that folder is already being generated |
| `410` | `route_removed` | the removed `GET …/new` |
| `502` / `500` | `generation_failed` / `unexpected_error` | `POST …/generate` failed |
| `404` / `502` / `503` | `channel_not_found` / `token_not_issued` / `not_configured` | the chat embed |

`POST …/start` answers `200` with a `message` when a generation is already running — it starts nothing and is not an error. See [Scheduled reports](../README.md#scheduled-reports-iyuvaultai).

### Packages without an HTTP surface

`Iyu.AI`, `Iyu.AI.IronHive`, `Iyu.BulkImport`, `Iyu.Core`, `Iyu.DataQuery`, `Iyu.DocConvert`, `Iyu.DocumentQuery`,
`Iyu.Notifications` and `Iyu.Report` (with their provider packages) map no endpoints; their failures reach you
as the exceptions above.
