# HTTP API

Every route the packages serve: how it gets mapped, its path, who may call it, and the shape of what goes in and
comes out. Error bodies and their codes are in [errors.md](errors.md); the settings that move a path or a policy
are in [configuration.md](configuration.md). A package not named here serves no HTTP: `Iyu.AI`,
`Iyu.AI.IronHive`, `Iyu.BulkImport*`, `Iyu.Notifications*`, `Iyu.DataQuery*`, `Iyu.DocumentQuery*`, `Iyu.Report`, `Iyu.DocConvert`,
`Iyu.Core`, `Iyu.Data*`, `Iyu.UBoard.MainServer`, `Iyu.UBoard.IronHive`.

JSON property names are camelCase throughout.

## Data — OData (`Iyu.MainServer`)

Mapped by `UseIyuMainServer()` (or `MapIyuMainServer()`). The prefix is `IyuMainServerOptions.ODataRoutePrefix`,
default `$data` (surrounding `/` trimmed). Who may read, write and delete each set is the policy given to
`Authorize<T>(read, write, delete)`; a set with none falls to the host's fallback policy.

| Method | Path | Body in | Success |
|---|---|---|---|
| `GET` | `/{prefix}/$metadata` | — | `200` CSDL |
| `GET` | `/{prefix}/{Set}` | — (query options) | `200` OData collection |
| `GET` | `/{prefix}/{Set}({key})` | — | `200` entity with `@odata.etag` |
| `POST` | `/{prefix}/{Set}` | JSON in the set's read shape | `201` with `Location` and the row — no body when the caller may not read it back |
| `PATCH` | `/{prefix}/{Set}({key})` | the changed properties; `If-Match` | `204` |
| `DELETE` | `/{prefix}/{Set}({key})` | `If-Match` | `204` |

A read-only set answers every write with `405` `ReadOnlySet`. Query options, paging, change tracking and the
failure bodies are in the README from [Read/Write pair model](../README.md#readwrite-pair-model) on.

## Data — GraphQL (`Iyu.MainServer.GraphQL`)

`POST /graphql` — mapped by `MapIyuMainServer()` when at least one query field is declared. Reads only. The
endpoint carries no policy of its own; each field is checked against its set's read policy.

## Identity (`Iyu.MainServer`)

Paths are fixed. "Cookie" means the signed-in user's cookie session.

| Mapped by | Method | Path | Who | Body in | Success |
|---|---|---|---|---|---|
| `MapIyuIdentity()` | `POST` | `/api/auth/token` | anyone | form: `grant_type`, `client_id`, `client_secret`, `scope`, `refresh_token` (or Basic credentials) | `200` `{ access_token, token_type, expires_in, scope }`, plus `refresh_token` on that grant |
| `MapIyuIdentity()` with `AddIyuServiceClients` | `POST` | `/api/service-clients` | cookie | `{ displayName, permissions, expiresAt }` | `201` `{ id, clientId, secret }` |
| 〃 | `GET` | `/api/service-clients` | cookie | — | `200` list of client summaries |
| 〃 | `DELETE` | `/api/service-clients/{id}` | cookie | — | `204` |
| 〃 | `POST` | `/api/service-clients/{id}/rotate` | cookie | — | `200` `{ secret }` |
| 〃 | `PATCH` | `/api/service-clients/{id}/permissions` | cookie | `{ permissions }` | `204` |
| `MapIyuServiceClientAdministration(policy)` | `GET` | `/api/admin/service-clients?owner=&issuer=` | cookie + policy | — | `200` list of client summaries |
| 〃 | `DELETE` | `/api/admin/service-clients/{id}` | cookie + policy | — | `204` |
| 〃 | `DELETE` | `/api/admin/service-clients/owner/{ownerId}` | cookie + policy | — | `200` `{ revoked }` |
| 〃 with `IServiceAccounts` | `POST` | `/api/admin/service-clients` | cookie + policy | `{ ownerUserId, displayName, permissions, expiresAt }` | `201` `{ id, clientId, secret }` |
| 〃 | `POST` | `/api/admin/service-clients/{id}/rotate` | cookie + policy | — | `200` `{ secret }` |
| 〃 | `PATCH` | `/api/admin/service-clients/{id}/permissions` | cookie + policy | `{ permissions }` | `204` |
| `MapIyuExternalSignIn()` | `GET` | `/api/auth/external/{provider}?returnUrl=` | anyone | — | redirect to the provider |
| 〃 | `GET` | `/api/auth/external/complete?returnUrl=` | anyone | — | local redirect |
| 〃 | `POST` | `/api/auth/sign-out?returnUrl=` | anyone | — | redirect |
| `MapIyuBackChannelLogout()` (`Iyu.MainServer.OpenIdConnect`) | `POST` | `/api/auth/external/{provider}/backchannel-logout` | the provider | form: `logout_token` | `200`, no body |

A client summary is `{ id, ownerUserId, issuedBy, clientId, displayName, permissions, createdAt, expiresAt,
lastUsedAt, secretRotatedAt, isActive }`. A permission request beyond what the owner holds is `400`
`permissions_exceed_owner` with the `exceeding` list. See [Identity](../README.md#identity).

## Files (`Iyu.FileServer`)

Mapped by `MapIyuFileGateway()` at `FileGatewayOptions.RoutePrefix`, default `/files`. The credential is the signed
token in `?token=`; `PUT` and `DELETE` also take it as a Bearer header.

| Method | Body in | Success |
|---|---|---|
| `PUT` | the file's bytes, with its `Content-Type` | `200` |
| `GET` | — | `200` the file, `Range` honoured |
| `HEAD` | — | `200` when it exists |
| `DELETE` | — | `200` |

See [File gateway](../README.md#file-gateway-iyufileserver).

## Lowline (`Iyu.Lowline`)

Mapped by `MapIyuLowline(prefix)`, default `/lowline`. Policy `IyuLowlineOptions.Policy`, or any signed-in user; a
form may add its own. Same-origin JSON only; a body over `MaxRequestBytes` (256 KiB) is `413`.

| Method | Path | Body in | Success |
|---|---|---|---|
| `POST` | `{prefix}/{form}/propose` | `{ id, values }` | `200` array of proposals |
| `POST` | `{prefix}/{form}/settle` | `{ id, draft }` | `200` `{ id, settledAt }` |

See [Learning from confirmed records](../README.md#learning-from-confirmed-records-iyulowline).

## Boards (`Iyu.UBoard`)

Mapped by `MapIyuUBoard(prefix)`, default `/uboard`. Policy `IyuUBoardOptions.Policy`, or any signed-in user; every
route is same-origin only and `Cache-Control: no-store`. Per board, a caller who may not view it gets `404`, one who
may view but not act gets `403`.

A board is `{ id, name, revision, publishedRevision, document, can: { edit, publish, delete, viewDraft } }`.
A caller who may view it but not its draft (`viewDraft` false) gets `revision` and `document` as null, `403` from
`revisions` and `turn`, and is redirected from `ui/boards/{id}` to `ui/view/{id}`; what is published stays theirs to read.

| When | Method | Path | Success |
|---|---|---|---|
| always | `GET` | `access` | `200` `{ create, assistant, catalog, dataRoot }` |
| `Boards()` | `GET` | `boards?skip=&take=` | `200` list, next page in `X-UBoard-Next-Skip` |
| 〃 | `POST` | `boards/{id}?name=` — body: the document (≤ 4 MiB) | `201` board |
| 〃 | `GET` | `boards/{id}` | `200` board |
| 〃 | `PUT` | `boards/{id}?expected=` — body: the document | `200` board; `409` with the current board |
| 〃 | `PUT` | `boards/{id}/name?name=` | `200` board |
| 〃 | `DELETE` | `boards/{id}` | `204` |
| 〃 | `GET` | `boards/{id}/revisions` | `200` `[{ revision, createdAt, createdBy }]` |
| 〃 | `GET` | `boards/{id}/revisions/{revision}` | `200` the same plus `document` |
| 〃 | `POST` | `boards/{id}/publish?revision=`, `boards/{id}/withdraw` | `200` `{ boardId, sequence, revision, publishedAt, publishedBy }` |
| 〃 | `GET` | `boards/{id}/publications` | `200` list of those |
| 〃 | `GET` | `boards/{id}/published` | `200` `{ revision, document }`; `204` when none |
| 〃 | `GET` | `boards/{id}/fallback` | `200` `[{ revision, document }]` |
| an `IBoardAssistant` | `POST` | `boards/{id}/turn` — `{ history, message` or `results, final, tools }` (≤ 1 MiB, ≤ 32 tools) | `200` `{ stop, text, toolCalls, history, usage, answerOnly }`; with `Accept: text/event-stream`, events: `delta` `{ text }`, `tool` `{ name }`, last `answer` (that body) or `error` `{ error }` |
| 〃 | `POST` | `boards/{id}/published/turn?revision=` — the same body; about the publication in force, or the earlier one `revision` names | `200` as above, always `answerOnly`; `404` when nothing is published |
| `Catalog()` | `GET` | `catalog` | `200` `{ entities }` |
| `Screen()` | `GET` | `ui`, `ui/boards/{id}`, `ui/view/{id}`, `ui/assets/{path}`, `ui/third-party-notices.txt` | `200`; `503` in a build without the screen |

See [Keeping boards](../README.md#keeping-boards-and-their-history-iyuuboard).

## Conversations (`Iyu.AI.Conversations`)

Mapped by `MapIyuAIConversations(prefix = "/ai/conversations")`. Every route needs a signed-in caller (or
`ConversationsOptions.Policy`) who carries the owner claim, is same-origin only and `Cache-Control: no-store`. A conversation that is
someone else's, or deleted, is `404` like one that never was. `{id}` and `{turnId}` are UUIDs the page makes.

| Method | Path | Body in | Success |
|---|---|---|---|
| `GET` | `/?search=&skip=&take=` | — | `200` `{ items: [{ id, title, lastAskedAt }], more }`, the last asked first; `take` is 30 unless given, at most 100 |
| `GET` | `/{id}` | — | `200` `{ id, title, lastAskedAt, turns: [turn] }`, the turns as they were asked |
| `DELETE` | `/{id}` | — | `204`; a turn that runs is stopped |
| `POST` | `/{id}/turns` | `{ id, question }` — `id` is the turn's | `200` `text/event-stream`; makes the conversation when there is none |
| `POST` | `/{id}/turns/{turnId}/stop` | — | `204`, also for a turn that has ended |
| `PUT` | `/{id}/turns/{turnId}/rating` | `{ rating, reason? }` — `rating` is `good` or `bad` | `200` the turn; replaces a rating given before |
| `DELETE` | `/{id}/turns/{turnId}/rating` | — | `200` the turn, with no rating |

A turn is `{ id, question, readAs, askedAt, state, text, kind, data, outcome, endedAt, rating, ratingReason }`. `state` is `running`, `completed`, `stopped` or
`failed`; `rating` is what the person who asked thought of the answer (`good`, `bad` or `null`), given once the turn has ended, however it ended; `readAs` is the question as it was understood, when it leaned on the ones before it and was rewritten, otherwise `null`; `data` is the engine's structured part, whose shape `kind` names; `outcome` is the engine's word for how it went, or why the
turn failed ([errors.md](errors.md#conversations-iyuaiconversations)).

The stream's events, each with one line of JSON as its data:

| Event | Data | When |
|---|---|---|
| `stage` | `{ name, detail }` | the engine came to a step |
| `delta` | `{ text }` | a piece of the answer's text |
| `answer` | the turn | last: the turn completed, or was stopped |
| `error` | the turn | last: the turn failed |

A stream that ends without `answer` or `error` was cut off, and its turn goes on: send the same request again to follow it. It is told from its beginning, so start its text over. A line that
starts with `:` is sent while there is nothing to say, so that a proxy keeps the connection. See
[Conversations with an AI](../README.md#conversations-with-an-ai-iyuaiconversations).

**For an operator**, mapped only when `ConversationsOptions.OperatorPolicy` names a policy, which is all these two ask of a caller —
no owner claim, and not `Policy`. Same-origin only and `Cache-Control: no-store`.

| Method | Path | Success |
|---|---|---|
| `GET` | `/operator/turns?from=&to=&owner=&engine=&state=&outcome=&rating=&skip=&take=` | `200` `{ items: [line], more }`, every owner's turns, the last asked first; `take` is 50 unless given, at most 200 |
| `GET` | `/operator/turns/{turnId}` | `200` the line and `endedAt`, `text`, `kind`, `data`, `diagnostics` |

A line is `{ id, conversationId, ownerId, deleted, question, readAs, askedAt, state, engine, outcome, durationMs, rating, ratingReason }`.
`from` and `to` bound when the question was asked (`to` exclusive); `rating` is `good`, `bad`, `any` (rated at all) or `none`; the others
match exactly. `deleted` says the owner deleted the conversation since — its turns are listed until it is removed. `diagnostics` is what
the engine kept for an operator (the statement that ran), and no other route gives it.

### An answer from data (`data-query`)

What `Iyu.AI.Conversations.DataQuery` answers. `kind` is `data-query` and `data` is

| Member | What |
|---|---|
| `outcome` | `answered`, `empty` (no rows), `unverified` (the text was withheld: show the rows), `cannot_answer`, `refused`, `failed`, `no_views`, `branched` (see `parts`) or `ask_separately` (offer `followUps`); also the turn's `outcome` |
| `columns`, `rows` | the column names in order, and the rows as objects by column name; empty when no statement ran |
| `truncated` | there were more rows than `rows` holds |
| `period` | `{ from, to }` as `yyyy-MM-dd`, both days included, when the answer is limited to the period the question named; otherwise `null` |
| `periodIsNow` | the question named a period that includes today, and the answer is the state now |
| `periodIgnored` | the question named a period the answer is **not** limited to; say so |
| `followUps` | questions, or names of data, to offer next |
| `parts` | for a question that asked several things, each part: `question`, `text` and the members above except `parts` |

All of them end the turn as `completed`. Its stages are `question` (`detail`: the question as it was understood), and `split`, `branch`, `shortcut`, `sql`, `guard`,
`period`, `rewrite`, `run` (`detail`: the number of rows), `answer` and `check`; a stage that is not listed may be added, so a page shows
the ones it has words for. `answer` and `check` come a second time when the answer stated a number the result does not hold and is written
once more.

### An answer from documents (`document-query`)

What `Iyu.AI.Conversations.DocumentQuery` answers. `kind` is `document-query` and `data` is

| Member | What |
|---|---|
| `outcome` | `answered`, `no_passages` (nothing the person may read is close; `citations` is empty), `not_answered` (the passages found do not answer the question) or `unverified` (the text was withheld: show the passages) |
| `citations` | the passages found, in the order the answer numbers them: `{ n, documentId, title, heading, content }`, `heading` `null` where the passage has none |
| `cited` | the numbers the answer's text cites as `[n]`; empty unless `outcome` is `answered` or the answer was withheld for a number |

All of them end the turn as `completed`. The answer's `text` marks each statement with `[n]`, the `n` of a citation. Its stages are
`search`, `answer` (`detail`: the number of passages) and `check`.

## Reports and chat (`Iyu.VaultAI`)

Off while `VaultAI:Url` is empty. Guarded by `AuthorizationPolicy`, or any signed-in user, unless
`AllowAnonymous`; a change started from another site is `403`.

`UseVaultAIReports()` serves:

| Method | Path | Success |
|---|---|---|
| `GET` | `/api/vault-ai/reports` | `200` `[{ name, folder, icon, outputs }]` |
| `GET` | `/api/vault-ai/reports/{folder}/outputs/{file}` | `200` text |
| `POST` | `/api/vault-ai/reports/{folder}/generate` | `200` `{ file, folder, warnings }` |
| `POST` | `/api/vault-ai/reports/{folder}/start` | `202` `{ message }`; `200` when a run is already going |
| `PATCH` | `/api/vault-ai/reports/{folder}` — also `ReportEditPolicy` | `200` the report's info |
| `DELETE` | `/api/vault-ai/reports/{folder}/outputs/{file}` — also `ReportEditPolicy` | `204` |
| `GET` | `{BasePath}/…` (default `/vault-ai-reports`) | the viewer; `503` in a build without it |
| `GET` | `{BasePath}-files/…` | the report files |

`MapVaultAIEmbed(pattern)`, default `/api/vault-ai-embed`, serves:

| Method | Path | Success |
|---|---|---|
| `GET` | `config` | `200` `{ enabled, origin, channelId }`, plus `bots` for a signed-in caller while folder chatbots run |
| `POST` | `token` | `200` `{ token, expiresAt }` |
| `GET` | `channels` | `200` `{ enabled, origin, channels: [{ id, label }] }` |
| `POST` | `channels/{id}/token` | `200` `{ token, expiresAt }`; `404` for an id not listed |

See [Scheduled reports](../README.md#scheduled-reports-iyuvaultai).

## Chat (`Iyu.Server.Chat`)

`UseIyuChat()` adds the chat server's own routes when `Chat:Enabled` is `true`; they are that package's. See
[Chat](../README.md#chat-iyuserverchat).
