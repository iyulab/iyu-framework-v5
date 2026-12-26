# Changelog

All notable changes to this project are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

**Recorded from 0.9.0 onward.** Earlier releases are described by their git tags
(`v0.4.1` … `v0.8.0`) and commit history. They are not reconstructed here, because a
record written after the fact can describe something that did not happen.

## How to read a release here

**Most `Iyu.*` packages share one version number, and their releases are recorded here.** The modules on a line of their own
(listed under «Upgrading» in the README) each have a changelog of their own, shipped inside them; `Iyu.Lowline`'s releases up to 0.47.0 are recorded here.

**On the shared number,** a release publishes all of them at the
new number whether or not each one changed, so the version alone cannot tell you if the
code you depend on moved. Each entry below therefore opens with **Packages affected** —
if your dependency is not listed, that release changed nothing you consume, and upgrading
across it is a version bump and nothing else.

**Upgrading across more than one release?** Read every entry between your current version
and the target, not just the newest. Each release states its own breaking changes only.

**Two kinds of change, marked differently.** A signature or a type's shape stops your build the
moment you upgrade. What a request answers does not — the code still compiles, and the difference
surfaces wherever the response is consumed, if anyone is looking. Entries below mark the second
kind, **🔇 no build-time signal**, because that is the kind an upgrade carries past you.

One test decides the mark: *does the compiler refuse the old code?* Nothing wider. A mark that also
covered "easy to overlook" would end up on every entry and stop meaning anything. Used from 0.27.0
onward; earlier entries state the same consequence in prose where it applies.

## [Unreleased]
**Packages affected:** `Iyu.UBoard.IronHive`.

### Changed

- `Iyu.UBoard.IronHive` needs `IronHive.Agent` 0.103.0 (was 0.100.0). An application that also uses `Iyu.AI.IronHive` raises it to the
  release made with this one: the two share exact dependency versions.

## [0.66.0] - 2026-12-26

**Packages affected:** `Iyu.VaultAI`, `Iyu.Lowline.EntityFrameworkCore`.

### Changed

- **`Iyu.Lowline.EntityFrameworkCore` needs `Iyu.Lowline` 0.58.0**, whose engine asks the store itself which scopes and record ids it
  holds. An application that calls `AddIyuLowline<TContext, TRecord, TTuning>` changes nothing in its registration; take both
  packages together, since the host does not start on a mixed pair. What else changed is in the changelog of `Iyu.Lowline`.
- **`Iyu.VaultAI`: a report with a few Chinese or Japanese characters in it has those lines rewritten, not the whole report.**
  Until now the report was generated again, up to three times; a model often repeated the characters in the same place, and
  figures and sentences that were right changed with them. Now only the lines at fault are sent back, at most twice for each
  attempt, and a rewritten line is taken only when its numbers and its Markdown structure are the original's. When that does
  not settle it, the report is generated again as before. The report's log says which it was.

## [0.65.4] - 2026-12-23

**Packages affected:** `Iyu.Core`, `Iyu.Data`, `Iyu.Lowline.EntityFrameworkCore`, `Iyu.MainServer`, `Iyu.Server.GraphQL`.

### Added

- **`Iyu.MainServer`: a host whose database refusals cannot be told apart says so in its log.** SQL Server's client reports
  no SQLSTATE, so without `AddIyuSqlServerErrors()` (`Iyu.Data.SqlServer`) a duplicate, a missing reference and a value too
  long were all answered `409 Conflict`, and nothing showed that a registration was missing. The first such refusal now
  logs one warning that names the provider's exception and the call to add. The answers themselves are unchanged.

### Changed

- `Iyu.Server.GraphQL` needs HotChocolate 16.8.3.

### Fixed

- **`Iyu.Data`: a host on EF Core 11 that registers the change feed starts.** EF Core 11 changed the type `IIndex.Properties`
  returns, so the start check of `AddIyuChangeFeed` failed there with a `MissingMethodException`. The packages still target
  .NET 10; an application on .NET 11 and EF Core 11 can use them.
- **`Iyu.Lowline.EntityFrameworkCore` works in an application on EF Core 11.** Every read and write of a record failed there with a
  `MissingMethodException`, for the same reason. It needs `Iyu.Lowline` 0.57.0.
- **`Iyu.Core`: `[DecimalDigits]` judges a `double` or `float` by the digits it was written with, on .NET 11 too.** .NET 11 converts
  a floating-point value to `decimal` without rounding, so `49.97` became 28 digits and was refused where .NET 10 accepted it.

### Documentation

- README: the minimum SQL Server host registers `AddIyuSqlServerErrors()`; it was described only further down.

## [0.65.3] - 2026-12-23

**Packages affected:** `Iyu.UBoard.IronHive`.

### Security

- `Iyu.UBoard.IronHive` needs `IronHive.Agent` 0.100.0 (was 0.98.0), which brings YamlDotNet 18.1.2. The version before it, 18.1.1, has a
  known high severity vulnerability (GHSA-r5w3-c3gf-w53h), and a build that treats NuGet audit warnings as errors did not restore. An
  application that also uses `Iyu.AI.IronHive` raises it to the release made with this one: the two share exact dependency versions.

## [0.65.2] - 2026-12-20

**Packages affected:** `Iyu.MainServer` (an endpoint that asks for the session cookie and for a resource's token).

### Fixed

- **An endpoint that carries both the session cookie's policy and a resource's no longer ends the process.** With
  `RequireAuthorization` naming `IyuIdentityServiceCollectionExtensions.CookiePolicyName` and `IyuTokenResource.PolicyFor(…)` on one
  endpoint — a route group's and the endpoint's own, for instance — a request that carried a valid cookie and a valid token for the
  resource overflowed the stack: the two requirements asked each other without end. Such an endpoint now takes a request that carries
  both, of the same person, who must meet its other policies.

## [0.65.1] - 2026-12-20

**Packages affected:** `Iyu.MainServer` (which policies let a service client in beside a bare `RequireAuthorization()`).

### Fixed

- **Only a policy that names a permission code lets a service client into an endpoint that also asks for a signed-in caller** (🔇 no
  build-time signal). In 0.65.0 a named policy of any kind did: with `RequireAuthorization()` on a route group and, on an endpoint in it,
  a policy of the application's own that asks for no code — an assertion, another claim — a service client's token was let in wherever
  that policy was met, whatever codes the client had been given. It is refused there now with `403`. Endpoints that carry a
  bare `RequireAuthorization()` alone, or a policy from the permission catalog, answer as they did.

## [0.65.0] - 2026-12-20

**Packages affected:** `Iyu.MainServer` (what a bare `RequireAuthorization()` accepts) · `Iyu.Server.OData` · `Iyu.Server.GraphQL` · `Iyu.Data.SqlServer` · `Iyu.UBoard.IronHive` (versions of what they need) · `Iyu.VaultAI` (its report viewer).

### Fixed

- **A person's bearer token opens the modules' routes** (🔇 no build-time signal). `AddIyuIdentity` set the fallback policy to
  the session cookie or a bearer token and left the default policy to the platform, which asks the default scheme alone — the cookie. So
  a token that read `/odata` was answered `401` by every route that asks for a signed-in caller with `RequireAuthorization()`: the
  conversations, forms, board and VaultAI widget routes unless a policy was named for them, and the application's own. The default
  policy now takes a person by either. A service client's token is still refused there, now with `403` (it was `401`): it is let in where a
  policy is named. A default policy the application set before calling `AddIyuIdentity`, or sets after it, is kept.
  **Check your own endpoints:** one that relied on a bare `RequireAuthorization()` to keep people's tokens out, or to redirect a browser
  to a sign-in page, names the cookie policy instead,
  `RequireAuthorization(IyuIdentityServiceCollectionExtensions.CookiePolicyName)`.

### Changed

- **`Iyu.Data.SqlServer` needs `Microsoft.Data.SqlClient` 8.0.0** (was 7.1.2). Opening a connection now counts the wait for a pooled
  one against `Connect Timeout`, so under contention it may time out sooner; SqlClient's release notes name the switch that restores the
  old budget. An application that references a SqlClient companion package (`Microsoft.Data.SqlClient.Extensions.Azure`, …) takes its
  8.0.0 too.
- `Iyu.Server.OData` needs `Microsoft.AspNetCore.OData` 9.7.1 (was 9.5.0). Its reader no longer hands over a key sent in an update; a
  `PATCH` that sends only the key is still refused with `400 UnwritableProperty`, as before.
- `Iyu.Server.GraphQL` needs HotChocolate 16.8.2, `Iyu.MainServer` needs `System.IdentityModel.Tokens.Jwt` 8.25.0, and
  `Iyu.UBoard.IronHive` needs `IronHive.Agent` 0.98.0.
- The report viewer inside `Iyu.VaultAI` is built with `@iyulab/components` 4.0.0, `@iyulab/chat-components` 0.31.0 and
  `@iyulab/modern-app` 0.72.0. What it shows is the same; there is less space above the report.

## [0.64.0] - 2026-12-20

**Packages affected:** `Iyu.FileServer` · `Iyu.MainServer` (the service-client endpoints; what a misplaced query option is told) · `Iyu.Server.OData` (the same) · `Iyu.VaultAI` (how a refusal is worded on the
wire) · `Iyu.UBoard.IronHive` (tells a turn as it happens; needs `Iyu.UBoard` 0.4.0) · `Iyu.Lowline.EntityFrameworkCore` · `Iyu.Notifications.EntityFrameworkCore` (compare by exact text).

### Breaking

- **A refusal is Problem Details with a `code`, in every package and on every route no protocol decides** (🔇 no build-time signal).
  OData, the OAuth token endpoint, back-channel logout and GraphQL keep the shapes their protocols define, and every status code is
  the one it was. `docs/errors.md` lists the codes. A client that reads `error` from one of these reads another member now:

  | Package | Was | Now |
  |---|---|---|
  | `Iyu.FileServer` | `{"error":"too_large"}` and its siblings | the same word in `code` |
  | `Iyu.FileServer` | no body on `401` and `404` | `invalid_token`, `not_found` |
  | `Iyu.MainServer` — `/api/service-clients`, `/api/admin/service-clients` | `{"error":"permissions_exceed_owner","exceeding":[…]}` and its siblings | the same word in `code`; `exceeding` beside it |
  | `Iyu.VaultAI` — `…/generate` | `{"error":"<sentence>","code":"…"}` | the sentence in `detail`, the same `code` |
  | `Iyu.VaultAI` — every other report route | `{"error":"<sentence>"}` or no body | the sentence in `detail`, and a `code` |
  | `Iyu.VaultAI` — the chat embed | Problem Details without a code | with one; a cross-site `403` has no title of its own |

### Changed

- **An `$expand` beside an `$apply` that groups or aggregates is `400 InvalidQuery`** (🔇 no build-time signal). It was left out of
  the answer without a word, or answered `403` when the caller may not read the set it names. Take it out, or group by the related
  property: `$apply=groupby((Customer/Name),aggregate($count as n))`.
- A `$filter`, `$orderby` or `$select` that names a property the groups do not have was already refused; the message now says where
  the condition belongs — `$apply=filter(…)/groupby(…)`.
- **`Iyu.UBoard.IronHive` tells a turn as it happens**: the words as the model writes them and the name of a tool before its arguments
  are whole. It implements `IBoardAssistant` as `Iyu.UBoard` 0.4.0 has it, so upgrade the two together.

### Fixed

- **`Iyu.Lowline.EntityFrameworkCore`: records whose ids differ only in case are no longer forgotten together** (🔇 no build-time signal).
  On a database that compares text without regard to case — SQL Server by default — forgetting `a`, by hand, by age or because its source
  was gone, removed `A` as well, and two spaces that differ in case shared their records and tuning. The store now compares forms, spaces
  and ids by their exact text. The tuning table's key over form and space still follows the database: if two of your spaces differ only
  in case, give those columns a case-sensitive collation, or the second one's tuning is refused by the key.
- **`Iyu.Notifications.EntityFrameworkCore`: withdrawing an occurrence no longer withdraws one whose correlation differs only in case**
  (🔇 no build-time signal), on a database that compares text without regard to case. Raising the second one also told nobody, as if the
  first still stood for it.
- **`Iyu.Lowline.EntityFrameworkCore`: a record settled with a time in another offset is kept on PostgreSQL**, as the same instant in UTC.
  It failed with `Cannot write DateTimeOffset with Offset=…`. The routes stamp records in UTC, so this reached only code that calls the
  engine or the store itself.

## [0.63.0] - 2026-12-18

**Packages affected:** `Iyu.UBoard.MainServer` · `Iyu.Notifications.EntityFrameworkCore` (a source file moved; nothing it does changed) · `Iyu.Lowline.EntityFrameworkCore` (the version of `Iyu.Lowline` it needs).

### Added

- `Iyu.UBoard.MainServer`: the source catalog carries what the read type's `[Display]` says — the label and description of an entity
  (on the class) and of a property, and the labels of an enum's values — so the board's assistant finds a field by what people call it.
  What a caller may not read carries none. The OData surface and `$metadata` are unchanged. It needs `Iyu.UBoard` 0.3.0.

### Fixed

- **`Iyu.Lowline.EntityFrameworkCore` needs `Iyu.Lowline` 0.54.0 and now says so.** 0.58.0 to 0.62.0 were built against a newer
  engine than the `Iyu.Lowline` 0.53.1 they declare brings, so a host restored and compiled, and `AddIyuLowline` threw
  `FileNotFoundException` for the `Lowline` assembly. A host that stays on one of those versions references `Iyu.Lowline` 0.54.0
  itself.

## [0.62.0] - 2026-12-17

**Packages affected:** `Iyu.VaultAI` (the report viewer is built from source; generation starts with a POST; cross-site report changes are refused; the chart and diagram blocks a generated report is asked for and checked against) · `Iyu.UBoard.IronHive` (IronHive.Agent 0.95.0: a tool call whose arguments do not convert is refused before it runs) · `Iyu.Server.OData` (the version check for entities OData does not serve; a malformed `If-Match` is a `412`) · `Iyu.MainServer` (a lost race outside a save is `TransientConflict`) · `Iyu.Data` (documentation of an exception only).

### Added

- **`Iyu.Server.OData`: `IfMatchPrecondition` checks entities no OData set serves.** `VersionOf(db, entity)` gives the
  version from the entity's Entity Framework concurrency token, `Evaluate(request, db, entity)` — or
  `Evaluate(db, entity, version)` — checks it, and `SaveAsync` saves as before. No read type and no OData set is needed.
  The string is the one OData writes, so for a served pair it is the row's `@odata.etag`.
- **`IfMatchPrecondition.Touch(db, entity)`** makes the next save write a document whose lines changed and whose own row
  did not, so its version advances.

### Breaking

- **`Iyu.VaultAI`: a generation is started with `POST /api/vault-ai/reports/{folder}/start`, not `GET {BasePath}/{folder}/new`.**
  A `GET` that starts an LLM call could be set off by a link or an image on another page. The old address now answers `410` and
  names the new route, so a monitor still calling it fails visibly. Migration: a monitor or a script sends
  `POST /api/vault-ai/reports/{folder}/start` (same `202`, same "already running" answer); a person uses the viewer's new «지금 생성»
  button.
- **`Iyu.VaultAI`: every request that changes a report refuses one another site started** — `POST …/generate`, `POST …/start`,
  `PATCH` and `DELETE` answer `403` when the browser says another site started them (`Sec-Fetch-Site`, else `Origin` / `Referer`).
  Before, only the old `GET …/new` was checked. The bundled viewer, typed requests and non-browser callers are not affected.
- **`Iyu.VaultAI`: the generation instructions ask for charts as `block-json` (`u-chart-block`) and diagrams as `declart` fences**
  (the declaration itself as the body), the blocks of the current `@iyulab/chat-components`, instead of `view-json` with
  `u-chart-view` / `u-declart-view`. The content check that retries or demotes a broken block checks the new forms. Reports already
  written in the old form are still drawn: the viewer reads them in the new form and leaves the files as they are.

### Fixed

- **A save under an honoured `If-Match` always checks the version** (🔇 no build-time signal). `IfMatchPrecondition.SaveAsync`
  on a save that changed other rows but not the one the tag named — a document's lines only — returned `true` without
  checking anything, because Entity Framework checks a version only on a row it writes. It now writes that row too: a stale
  version fails the save, the version advances, and the row's `UpdatedAt` moves.
- **An `If-Match` that is an entity tag but not one this server wrote is `412`, not `500`** (🔇 no build-time signal) — a tag
  that is not base64, or an empty one — on the OData write endpoints and in `IfMatchPrecondition`.

### Changed

- **A serialization failure or deadlock outside a save is `409 TransientConflict`** (🔇 no build-time signal) — from
  `ExecuteUpdate`, `ExecuteDelete`, raw SQL or the commit, where the provider's own exception used to end as a bare `500`.
  Reads (`GET`, `HEAD`, `OPTIONS`) are not affected. An application whose own `IExceptionHandler`, registered before
  `AddIyuMainServer`, answers these keeps its answer; it can now drop that branch.
- **`Iyu.UBoard.IronHive` depends on IronHive.Agent 0.95.0 (was 0.92.0).** No change to its surface. One change of behaviour comes
  with it: a tool call from the model whose arguments do not convert to the tool's parameter types is refused before anything runs,
  and the model is told which parameter was wrong; before, it failed inside the call. A host that also references `Iyu.AI.IronHive`
  takes `Iyu.AI` 0.3.1, which moves it to IronProw 0.25.1: with `Iyu.AI.IronHive` 0.3.0 restore reports NU1608,
  since its IronProw requires the older IronHive providers.
- **`Iyu.VaultAI`: the report viewer is built from its own sources** (`src/Iyu.VaultAI/web`) by the package's build, on pinned
  `@iyulab/*` packages, instead of shipping a copy of a bundle built elsewhere. The package now carries `THIRD-PARTY-NOTICES.txt`
  (also served at `{BasePath}/THIRD-PARTY-NOTICES.txt`): each shipped package's licence and the notice files it carries — the
  diagram renderer's notices for its embedded font (OFL-1.1) and the Rust crates compiled into it. Building from source needs Node.js 22.12 or later; without it the build
  succeeds, the viewer's pages answer `503` saying so, and `dotnet pack` refuses. The page is addressed through a `<base>` element
  the server writes from `VaultAI:BasePath`, so the viewer and its diagram renderer load wherever the host mounts it. A link to
  a part of the report (`#…`) stays in the report. A diagram's SVG is put in the page without scripts, event handlers or outside
  links, since the declaration it is drawn from is written by a model. 
- **`Iyu.VaultAI`: the viewer has a «지금 생성» button** that starts a generation of the report shown, and a «새로 읽기» link that
  reads its outputs again.

## [0.61.0] - 2026-12-14

**Packages affected:** `Iyu.UBoard.IronHive` (`AddIyuUBoardIronHive`; `IronHiveAssistantOptions` removed; a turn's history is checked).

### Breaking

- **`Iyu.UBoard.IronHive` answers over the host's `Iyu.AI` model connection instead of a model service of its own.**
  `AddIyuUBoardIronHive(o => { o.BaseUrl = …; o.ApiKey = …; o.Model = …; o.MaxOutputTokens = …; })` is now
  `AddIyuUBoardIronHive()`, and the model is connected once for the whole host — every AI feature uses the same address, key,
  model, limits and guard. `IronHiveAssistantOptions` is gone. Migrate:
  ```csharp
  services.AddIyuAI(o => o.MaxOutputTokens = 4096)           // was o.MaxOutputTokens
      .UseIronHive(m => { m.BaseUrl = …; m.ApiKey = …; m.Model = …; m.UserAgent = …; m.Headers[…] = …; });
  services.AddIyuUBoardIronHive();
  ```
  Reference `Iyu.AI.IronHive` 0.1.0 or later. Two differences: the address must be https, or http on this machine (a key
  is no longer sent in clear across a network); and the reasoning effort comes from the connection (`None` by default, as
  before). A host that connected no model does not start, and the message names `AddIyuAI`. An empty answer, one cut off at
  the limit, a time-out and the connection's guard reach the caller as the kinds `empty`, `contextlimit`, `timeout` and
  `guard`.

### Changed

- **`Iyu.UBoard.IronHive` depends on IronHive.Agent 0.92.0 (was 0.85.0) and IronProw 0.25.0 (was 0.21.1).** No change to its
  surface. IronHive.Agent 0.93 and later need IronHive 0.84 or later, which the providers IronProw 0.25.0 brings do not yet
  accept, so a host that references `Iyu.AI.IronHive` beside it resolves one IronHive.

### Fixed

- **🔇 no build-time signal** — **`Iyu.UBoard.IronHive` refuses (`bad_request`) a history that is not a conversation it gave:**
  one that holds instructions (a `system` message), a tool result for a call that was not made, a call left without its result,
  or results that do not answer exactly the calls still open. The model is not asked. The instructions are the route's, written
  by `Iyu.UBoard` (see its changelog); a history is handed back by the page and read as untrusted.
- **🔇 no build-time signal** — **`Iyu.UBoard.IronHive` gives the model the board as a message, not in its instructions.** The
  board is text its editors wrote, so the connection's guard now reads it even when set to skip the instructions. It is written fresh
  for every call and is not in the history the answer returns. It needs `Iyu.UBoard` 0.2.0 or later (it reads
  `BoardAssistantTurn.Context`, which is new there); the package declares that floor.

## [0.60.0] - 2026-12-13

**Packages affected:** `Iyu.VaultAI` (`AddVaultAIEmbed`, `MapVaultAIEmbed`).

### Fixed

- **`Iyu.VaultAI`: a host that embeds the chat widget without the report module or the folder chatbot engine got no routes.**
  `MapVaultAIEmbed` reads the module's settings, which only `AddVaultAIReports` and an enabled `AddVaultAIFolderChatbots`
  registered; without either it read a blank address and mapped nothing, with no message, even where `VaultAI:Url` was set.
  `MapVaultAIEmbed` now fails at start-up in that case, naming the call that is missing. A host that sets no address still maps
  nothing, as before.

### Added

- **`Iyu.VaultAI`: `AddVaultAIEmbed(configuration)`** — registers what the widget's routes need (the `VaultAI` settings and the
  connection to the chat service) and nothing else: no report scheduler, no folder engine. Adding it beside either of those is
  harmless — the settings are bound once.

## [0.59.0] - 2026-12-13

**Packages affected:** `Iyu.Server.OData` (`IfMatchPrecondition`), `Iyu.MainServer` (registers it).

### Added

- **`Iyu.Server.OData`: `IfMatchPrecondition`** — the `If-Match` check the OData write endpoints run, for writes that do
  not go through them: a dedicated endpoint (`EvaluateAsync<TRead, TWrite>(request, db, write)`) or a worker handed the
  version it acts on (`EvaluateAsync<TRead, TWrite>(db, write, etag)`). The version is the row's `@odata.etag`, so a
  client reads through OData and writes elsewhere with the same string. `SaveAsync` replaces `SaveChangesAsync` so a
  change landing between the check and the save loses too; `PreconditionFailed()` is the `412` as a problem details
  body with `code` `PreconditionFailed`, the code the OData endpoints use; `ETagOf(row)` gives the version to return
  after a write. `AddIyuMainServer` registers it from the OData route's model and ETag handler. The OData endpoints
  now run the same implementation (no change in what they answer).

## [0.58.0] - 2026-12-12

**Packages affected:** `Iyu.Data` (`DateTimeOffset` on PostgreSQL · `SqlStateReader`), `Iyu.MainServer` (registers it ·
`TransientConflict`), `Iyu.Server.OData` (`ODataErrorCodes.TransientConflict`).

### Changed

- 🔇 **A serialization failure or deadlock is `409 TransientConflict`, not `409 Conflict`.** A write the store refused
  because another transaction held the same rows at the same moment (SQLSTATE `40001`, `40P01`; SQL Server's deadlock
  victim 1205 through `AddIyuSqlServerErrors()`) said no cause, so a client could not tell that sending it again may
  succeed. The status is unchanged; a client that keyed on `code` `Conflict` for these sees the new code.

### Added

- **`Iyu.Data`: `SqlStateReader`** — the SQLSTATE of a data store failure, as the provider reports it or as a registered
  `ISqlStateTranslator` names it, found anywhere in the exception's chain. Code with no HTTP request (a worker, a queue
  consumer) classifies a failure the way the write error handler does, instead of copying its extraction.
  `AddIyuMainServer` registers it; outside that host, construct it with the providers' translators.

- **`Iyu.Data`: `IyuValueConverters.UtcDateTimeOffsetConverter`** — `DateTimeOffset` ↔ the same instant at UTC.
  `IyuDbContext` applies it on PostgreSQL (below).

### Fixed

- **`Iyu.Data`: on PostgreSQL, a filter whose literal carries an offset runs.** `$filter=UpdatedAt gt 2026-01-01T09:00:00+09:00`
  failed with `500`: Npgsql accepts no offset but zero for `timestamp with time zone`, and the literal reached it as given.
  `IyuDbContext` now declares `DateTimeOffset` properties on PostgreSQL through a converter to UTC, which EF Core applies to
  the values a query compares with as well as to those it saves — the literal is compared as the instant it names. Nothing
  stored changes; values read back are at UTC as before. A property with a converter of its own keeps it.

## [0.57.0] - 2026-12-12

**Packages affected:** `Iyu.Data` (`DateTimeOffset` on SQLite), `Iyu.Server.OData` (a query the database cannot run is `501`).

### Added

- **`Iyu.Server.OData`: `ODataErrorCodes.UnsupportedQuery`** — `501`, for query options that are valid but ask the database
  for something its provider cannot translate. Retrying does not help; a different query does.
- **`Iyu.Data`: `IyuValueConverters.SqliteDateTimeOffsetConverter`** — `DateTimeOffset` ↔ the SQLite provider's own text, at
  UTC. `IyuDbContext` applies it on SQLite (below).

### Fixed

- **`Iyu.Data`: on SQLite, a filter or an order on a `DateTimeOffset` runs.** SQLite has no date type, and EF Core refused to
  compare or order a `DateTimeOffset` there — so `$filter` and `$orderby` on `UpdatedAt` failed with `500` on every SQLite
  application. `IyuDbContext` now declares those properties on SQLite as the provider's own text at UTC, which the database
  compares and orders as it would the instants. Stored values read unchanged and the column stays text. Values written
  through the context have been UTC since 0.19.1; a row stored with another offset (written earlier, or by raw SQL) still
  reads correctly but sorts by its text — `WHERE "UpdatedAt" NOT LIKE '%+00:00'` finds such rows to rewrite at UTC. A
  property with a converter of its own keeps it.
- **`Iyu.Server.OData`: a query the database cannot run is `501 UnsupportedQuery`, not `500`.** The query about to run is
  translated first; when the provider has no translation (a function such as `year()` on SQLite), nothing is sent and the
  answer is OData's «not implemented». The provider's own sentence, which quotes the expression tree, appears only under
  `innererror` where the host turned detailed errors on. Requests the stock query attribute still runs (skip-token paging,
  an attribute with its own page size) keep its behaviour.

## [0.56.0] - 2026-12-12

**Packages affected:** `Iyu.Data` (a change record a reader can resume from), `Iyu.Server.OData` (OData change tracking over it; writes no longer take a value the database computes), `Iyu.MainServer` (attaches and checks it), `Iyu.VaultAI` (its rule for a request another site started is now source it shares with the packages on their own lines; it behaves as before), `Iyu.Notifications.EntityFrameworkCore` (an occurrence told once while it stands; needs the next `Iyu.Notifications`).

### Added

- **`Iyu.Data`: a dataset's changes, read from where a reader last stood.** `AddIyuChangeFeed<TContext, TRecord>(o =>
  o.Track<TEntity>())` records every add, change and removal of a tracked entity that `SaveChanges` saves, as a row of the
  application's own `IIyuChangeRecord` entity written in the same transaction — the key and the kind, never the content.
  `IIyuChangeFeed.ReadAsync(dataset, token, pageSize)` returns the changes after a token in commit order, the next token,
  and `CaughtUpTo`: every change committed before that time has been read. Rows are ordered by a sequence the database
  writes (SQL Server `rowversion`, PostgreSQL `xid8` defaulting to `pg_current_xact_id()`, mapped as a computed `long`) and
  read only below the lowest sequence an open transaction may still hold, so a transaction that commits late is read late
  and never skipped; while one holds the bound back, `CaughtUpTo` does not move. On SQL Server the reads skip locked rows,
  so a reader does not wait on an open write with `READ_COMMITTED_SNAPSHOT` off. `StartFromNowAsync` gives a token with no
  rows, for a reader about to read the whole dataset. Read outside a transaction; a read inside one is refused. With
  `o.Retention` set, older changes are purged in batches (hourly at most, by `AddIyuMainServer`) below a floor that is
  committed first and never lowered, even by two hosts purging at once; a token that stands before the floor is refused
  with `ChangeFeedTokenExpiredException`, never read past the gap.
- `AddIyuMainServer` attaches the recording interceptor after the write rules, and the host does not start when the
  record entity, a tracked entity or the database cannot keep the record whole: a record without a computed, indexed
  `long` `Seq`, a tracked entity whose key the database generates or that has more than one key column, a global query
  filter not declared safe for its keys (`Track(keysVisibleToEveryReader: true)`), a database other than SQL
  Server or PostgreSQL without a `ChangeFeedDialect` set, or an OData set over the record's table. A change to an owned
  part only is recorded as a change of its owner. Writes that bypass `SaveChanges` — `ExecuteUpdate`,
  `ExecuteDelete`, raw SQL, a database cascade — are not recorded.
- **`Iyu.Notifications.EntityFrameworkCore`: an occurrence is told once while it stands** — the store side of what the next
  `Iyu.Notifications` adds. `AddAsync` reads the standing items of each occurrence and writes only for recipients without one;
  `WithdrawAsync` keeps the recipients it is given. Recipients are compared as the row's contract member gives them back, so a
  `Guid` column matches the same user named in any format. The check is per call: two hosts raising the same occurrence at
  the same moment can both write unless the table has a filtered unique index over (`EventKey`, `Correlation`,
  `RecipientId`) where `WithdrawnAt` is null and `Correlation` is not — with it, the second save fails instead.
- **`Iyu.Server.OData`: OData change tracking over a recorded set.** A collection read sent with
  `Prefer: odata.track-changes` on a set whose entity is tracked answers `Preference-Applied: odata.track-changes`, pages
  by key — a row removed from a page already read does not move a later row past the reader — and ends with an
  `@odata.deltaLink`. The delta link answers the rows added and changed since, read through the set's own action and
  policies and shaped by the `$select` the link carries, and the removed keys as `@odata.removed` (`deleted`, or `changed`
  for a row the caller can no longer read), then a new delta link; `Iyu-Caught-Up-To` gives the time every change before
  it was read. The token is opaque. One that stands before purged changes answers `410 Gone`; `$deltatoken` on a set that
  does not track its changes, an unreadable token, and any option beside `$select` answer `400`. The key is always in a
  tracked read's rows. A set whose controller overrides `Get` offers change tracking only when its dataset is declared
  with `keysVisibleToEveryReader: true`: the record would otherwise name keys the narrowed read hides. OData 4.01's
  unprefixed `track-changes` and `maxpagesize` are read as well; the page size is the attribute's, else the model's. A set whose query
  attribute composes the query itself (overrides `ApplyQuery` or `OnActionExecuted`) offers no change tracking, since its
  hooks may narrow the rows; there and on an untracked set the preference is not applied. `$select` is read as the query
  pipeline parses it, and selects properties of the set only.

### Fixed

- 🔇 **A property the database computes is no longer taken by a write and silently not stored.** A property Entity
  Framework maps as computed on every write — a computed column, or one declared `[DatabaseGenerated(Computed)]`, which
  `$metadata` already marked `Org.OData.Core.V1.Computed` — was accepted by `PATCH` with `204` and never written. An
  update that sets only such properties is now refused with `400` and the reason, as the row's version is; sent beside a
  writable property it is dropped, and a create never copies it from the body.
- 🔇 **An override of `Get` with a query attribute of its own applies the query options once.** The override carried the
  base method's `[IyuEnableQuery]` as well — attribute inheritance drops an inherited attribute only for one of the same
  type — and both ran, so every option was applied twice: `$skip=1` skipped two rows, `$top` cut a cut page. The
  framework's `[IyuEnableQuery]` now steps aside for the override's; one the application declared — on the controller,
  on a base method of its own — keeps running.
- **A page size set on the query attribute (`[IyuEnableQuery(PageSize = n)]`) no longer fails the read with `500`.** It
  reached the stock composition, which cuts the rows in memory, and the query then stopped being one Entity Framework
  can run asynchronously. Such an action now keeps the stock path, which bounds each expanded collection by the page
  size too; a model-bound page size is still paged asynchronously in the database.

## [0.55.1] - 2026-12-11

**Packages affected:** `Iyu.Server.OData` (a GET runs its statements asynchronously).

### Fixed

- **`Iyu.Server.OData`: a GET runs its statements asynchronously and stops when the client leaves.** The page of a list,
  an unpaged list, the `$count` total, `/$count` and a single entity ran synchronously — inside the query filter, or while
  the response was written — so a request the client had abandoned still ran its statement to the end, on a blocked
  thread. Over an Entity Framework Core query each statement now runs asynchronously with the request's abort token. The
  query is composed by the same OData options in the same order, so the rows, `@odata.count` and
  `@odata.nextLink` are unchanged. A response that is not an EF Core query (an in-memory sequence), and a subclass of
  `IyuEnableQueryAttribute` that overrides `ApplyQuery` or `OnActionExecuted`, take the stock attribute's path as before.
  Under the error responses `UseIyuMainServer` installs, a request the client has left before its response starts ends as
  `499` with nothing logged at Warning or above.

## [0.55.0] - 2026-12-11

**Packages affected:** `Iyu.MainServer` (a patched `Microsoft.Bcl.Cryptography`), `Iyu.Notifications.EntityFrameworkCore` (a row's own kind type), `Iyu.Server.OData` (`$search` text as a parameter), and — Microsoft.\* references from 10.0.14 to 10.0.16 only — `Iyu.Data`, `Iyu.Data.SqlServer`, `Iyu.DocConvert`, `Iyu.Lowline.EntityFrameworkCore`, `Iyu.MainServer.OpenIdConnect`, `Iyu.Report`.

### Security

- **`Iyu.MainServer` lifts `Microsoft.Bcl.Cryptography` to 10.0.16** (advisory GHSA-jhxf-6qff-p2jg, a denial of service in
  .NET). `Microsoft.IdentityModel.Tokens` — reached through `Microsoft.AspNetCore.Authentication.JwtBearer` and
  `System.IdentityModel.Tokens.Jwt` — still asks for 10.0.2, which is affected, so a host restoring with NuGet audit as an
  error stopped at `NU1903`. `Iyu.MainServer` now references the patched version directly; a host that pinned it itself can
  drop the pin.

### Fixed

- **`Iyu.Notifications.EntityFrameworkCore`: a row may keep its kind in the application's own type.** An inbox row whose `Kind`
  — or an unreached row whose `Reason` — is an enum the application generated (other names, other numbers) or text, with the
  contract's member implemented over it, stopped the host at start, so a generated entity could not serve as a row at all.
  The stores now compare those columns with what the row's own implementation writes for each contract value, and the start
  check accepts such a member when every contract value is written as a value of its own and read back as itself.

- **`Iyu.Server.OData`: `$search` sends its text as a parameter.** The text was written into the SQL as a literal, so every
  search text was a statement of its own — compiled once, used once, and kept in the database's plan cache. One statement now
  serves every text.

### Changed

- Microsoft.AspNetCore.\*, Microsoft.EntityFrameworkCore.\* and Microsoft.Extensions.\* references move from 10.0.14 to 10.0.16.

## [0.54.0] - 2026-12-08

**Packages affected:** `Iyu.Notifications.EntityFrameworkCore` (needs the next `Iyu.Notifications`).

### Fixed

- **`Iyu.Notifications.EntityFrameworkCore`: an inbox row with `Guid` keys is found.** A row that keeps `Guid` keys and
  implements the contract's string `Id` and `RecipientId` over them — as the README advised — was listed as empty, could not be
  marked read or handled, and raised no error: the stores compared through the string members, so the database was asked to
  compare a `Guid` column with a string. The stores now compare those two members in the type the context maps them as
  (`string`, `Guid`, `int` or `long`), so another spelling of the same `Guid` finds the row too, and the host does not start when
  any other member the stores filter or order by is mapped as a type the contract does not give it.

### Changed — breaking

- **`INotificationUnreachedRow.Payload`.** The record of an event that reached nobody keeps what the raise attached
  (`UnreachedNotification.Payload`), so it says which occurrence reached nobody. Add the column (nullable text); the host does not
  start until the row maps it.

### Documentation

- `docs/design-principles.md`: the rules that hold across every module — what belongs here and what belongs to the generator,
  why this library knows nothing upstream yet documents how the stack's parts meet, opt-in modules, refusing early rather than
  succeeding silently, the read/write pair, and the shared version line.

## [0.53.0] - 2026-12-07

**Packages affected:** `Iyu.Server.OData`, `Iyu.MainServer`, `Iyu.Notifications.EntityFrameworkCore` (needs `Iyu.Notifications` 0.2.0).

### Added

- **`$apply=search(…)` — a total over the rows a list shows for a search.** `$apply` is evaluated before every other query
  option, so `$search` next to `$apply=aggregate(…)` searched the aggregated rows and answered an empty result, and the
  `search(…)` transformation the aggregation convention provides for this was refused with `400`. It is now taken among the
  leading steps of `$apply` (with any `filter(…)` steps there) and narrows the entity's rows by the same rule as `$search` —
  searched properties, searchable references, a reference the caller may not read left out and named in
  `Iyu-Search-Excluded` — before the rest of the apply runs. A `search(…)` after a grouping or an aggregation is refused
  with `400 InvalidQuery`. The host's authorization holds it to what it holds `$search` to: a caller refused a search by a
  property read policy of the searched set is refused it here too.

- **`Iyu.Notifications.EntityFrameworkCore`: withdrawn items and per-event switches** — what `Iyu.Notifications` 0.2.0 adds, over
  your own tables. `INotificationInboxRow` has two more members, `Correlation` and `WithdrawnAt` (**breaking**: add the two
  columns, and an index over `EventKey`, `Correlation`). `AddIyuNotifications<TContext, TInbox, TUnreached, TTarget, TSwitch>` reads
  the administrators' switches from a table of yours (`INotificationEventSwitchRow`, keyed on `EventKey`; an event with no row is
  on); the host does not start when it is not mapped with that key or names an event nothing declares. The four-type form is
  unchanged and has every event on.

### Documentation

- **The README's security paragraphs name the tests that hold them.** Each paragraph that states a runtime boundary — what is
  refused, who may call, what never reaches the response — is followed by a `<!-- pinned-by: … -->` comment naming the tests
  that pin it, and a test fails when a named test is renamed or removed.
- **Two README statements matched what the code does.** An account with no password is refused as a wrong password
  (`CredentialFailure.WrongPassword`), at the same one hash verification as a name that is not an account — the README said it
  was answered as an unknown name. And the GraphQL surface enforces property read policies (since 0.48.0); the README
  still said it did not yet.

## [0.52.0] - 2026-12-03

**Packages affected:** `Iyu.Core`, `Iyu.MainServer`, `Iyu.FileServer`, `Iyu.VaultAI`.

### Added

- **A person's token bound to one named resource: `AddIyuTokenResource(name, lifetime)` and `ResourceTokenService`.** For a
  surface an outside client (an agent, a desktop tool) uses in the person's name, without opening the person's other paths to
  it. The token's audience is the resource's (`{Audience}/{name}`), so the application's bearer scheme refuses it on every path
  it guards — the fallback policy, every permission's policy, the application's own — and only an endpoint that requires
  `IyuTokenResource.PolicyFor(name)` admits it; that policy admits neither the session cookie nor the application's own token,
  even on an endpoint that also requires a permission's policy (whose schemes are asked too), and that permission must be the
  resource token's person's. The token carries the person's own permissions and has no refresh token. It is issued only inside a
  session cookie this framework opened (`ResourceTokenService.IssueAsync(http, name)` — a bearer token does not mint one), for at
  most the lifetime the resource was registered with. Where `AddIyuSessionEnds` is on it ends with that session: signing out, or
  the end of the external provider's session the sign-in was opened from — and a session's end is now kept at least as long as
  the longest-lived resource token. A test sends it to every guarded endpoint of a host and expects a refusal everywhere outside
  the resource's group.

### Changed

- 🔇 **`Iyu.VaultAI`: the embed serves the folder chatbot engine's channel when `VaultAI:ChannelId` is blank.** On a host that
  registers the folder chatbot engine and maps `MapVaultAIEmbed`, `config` and `token` answered "not enabled" / `503` until someone
  copied the engine's channel id out of its record into the settings - and the copy went stale when the engine made the channel
  again. They now serve the channel the engine made (`{Prefix}all`), read from its record on each request; a `ChannelId` you name
  still wins, and before the engine has a channel `config` answers `enabled: false` with the chatbots' status. **What you see on
  upgrade:** such a host, with `ChannelId` blank, turns the widget on for signed-in callers. The engine's channel answers from
  every chatbot folder's documents, so it is never served to an anonymous caller, also where `VaultAI:AllowAnonymous` is on; to
  keep the widget off, do not map the embed.

### Removed

- 🔴 **`RollupAttribute.Indexed`.** Its documentation said the generator had chosen an indexed view for the rollup; no
  generator output ever stored one, and nothing in the framework read the flag. Generated code that still writes
  `[Rollup("…", Indexed = true)]` no longer compiles — regenerate it with mdd-booster's next release, which no longer
  writes the flag (a model's `@indexed` becomes `@persisted`; the rollup is computed on read either way).

### Fixed

- **`Iyu.VaultAI`: a host that adds both `AddVaultAIReports` and `AddVaultAIFolderChatbots` starts.** Each bound the `VaultAI`
  section, and the configuration binder appends to a list, so every entry of `VaultAI:EmbedChannels` was there twice and
  `MapVaultAIEmbed` refused to start ("lists the channel … twice"). The section is now bound once however many of the two are
  added, in either order. And a host that adds only the folder chatbot engine can map the embed: the authorization services and
  the token client it needs were registered by the report module alone.
- **`Iyu.VaultAI` folder chatbots: the first check always says what it did, and a settings rewrite is counted.** The README's way
  to confirm a takeover ("the first check's line says `applied 0`") could not work: the line was written only when a file was
  touched, so a takeover with nothing to upload left no line at all, the same as a check that never ran. The first check now
  always writes it; later checks still write it only when they did something. The line gains `settings updated N` - rewrites of
  the shared agent's or storage's settings in vault-ai, which reached vault-ai without a trace before and are not in `applied`.
- **`Iyu.VaultAI` folder chatbots: the built-in agent instructions are the same text whatever the build's checkout.** A build
  from a checkout that writes carriage returns sent them inside the instructions, and an engine taking over from such a build
  rewrote the agent once for line breaks alone. The text now always breaks lines with line feeds (as the published packages
  already did).
- **A service the host registers before `AddIyuMainServer` or `AddIyuFileGateway` is the one resolved.** Four defaults were added
  with `Add…`, so the framework's — registered last — won over a replacement the host had already made, with nothing to say so:
  `IAuthorizationSurfaceReport`, `IyuSearch` and the write-rule interceptor (`AddIyuMainServer`), and `FileAccessTokenService`
  (`AddIyuFileGateway`). They are now registered only when the host has not registered its own. A host that registers none of
  them sees no change. (`Iyu.Lowline` had the same for four of its services — its own changelog.) A test now checks every public
  `AddIyu…` registration method: for each framework service it adds, a stand-in registered first must be the one the container
  hands out; the methods it does not measure, and the services that are what a call is made to register, are listed with why.

## [0.51.1] - 2026-11-28

**Packages affected:** `Iyu.VaultAI`, and a dependency update in `Iyu.UBoard.IronHive`.

### Changed

- **`Iyu.UBoard.IronHive` depends on `IronHive.Agent` 0.85.0** (a security release of its permission rules and file tools, neither of
  which this adapter uses) **and `IronProw.Core` · `IronProw.IronHive` 0.21.1.**

### Fixed

- **An image passed to `GetStructuredMessageAsync` reaches the model again.** The client sent the image's inline content under
  `data`; the vault-ai server reads it only from `blocks`, so it took the file part for a reference to an upload it did not have and
  the model saw a note that the attachment had expired instead of the image — and a server that refuses unknown fields answers the
  call with 400. The content is now sent in `blocks` (`[{ type: "image", mimeType, data }]`, unchanged inside). Nothing changes for a
  caller: the same call, the same `VaultAIImage`.

## [0.51.0] - 2026-11-25

**Packages affected:** `Iyu.Data` (a table the database lacks), `Iyu.Data.SqlServer` (error 208), `Iyu.Server.OData`, `Iyu.MainServer`, `Iyu.MainServer.GraphQL`, `Iyu.Server.GraphQL` (a request on a database whose schema was never applied; `where` and `order`), `Iyu.VaultAI` (embed channels; the folder chatbots), `Iyu.UBoard.IronHive` and `Iyu.UBoard.MainServer` (first release), and dependency patch releases in `Iyu.Data.SqlServer` and `Iyu.FileServer.Azure`.

### Added

- **A request on a database that lacks a table or view the host maps is answered `DatabaseObjectMissing` instead of a bare
  `InternalServerError`.** A host pointed at a database whose schema was never applied answered every data request with a `500` whose
  only cause — PostgreSQL `42P01`, SQL Server error 208, SQLite `no such table` — was in the server log. The failure is now named, on the
  OData route (reads and writes) and in GraphQL (`errors[].extensions.code`): the status stays `500`, the envelope is unchanged, and
  `error.code` is `DatabaseObjectMissing`. Where details are wanted — the Development environment, or
  `IyuMainServerOptions.IncludeODataErrorDetails` for every surface — the message says so, first the fact and then the remedy: *«The
  database has no table or view named 'x', which this host maps. The schema has not been applied to it. Apply the schema to the database,
  then retry.»* Elsewhere the message stays the generic one and only the code differs. The provider's exception is written to the log at
  Error level, once per request. Nothing else changes: any other exception is answered as before, and a caller a policy refuses is
  refused before the database is asked. SQL Server hosts need `AddIyuSqlServerErrors()` for error 208, as for write failures; SQLite is
  recognised without it. `IyuGraphQLSchemaBuilder.IncludeErrorDetails` sets the GraphQL side on a host that does not use
  `AddIyuMainServer`. 🔇 no build-time signal: a client that matched the `InternalServerError` code of such a request now sees
  `DatabaseObjectMissing`, and a write that met the missing table was answered `409 Conflict` and is now this `500`.
- **The chat widget's embed can offer several channels (`VaultAI:EmbedChannels`, empty by default).** `MapVaultAIEmbed()` served one
  channel, `VaultAI:ChannelId`. Listing channels (`{ Id, Label }`, the label optional) adds two routes under the same path:
  `GET …/channels` returns the list for a channel picker and `POST …/channels/{id}/token` issues a token for a listed channel
  with the same authorization, cross-site refusal and failure answers as `token`. The list is the trust boundary: an id that is
  not on it is `404` before the chat service is asked anything. A blank or padded id, or an id listed twice, fails when the routes
  are mapped. `config` and `token` and `ChannelId` are unchanged, and with the list empty the two new routes answer "not enabled".
  A host that moves from a hand-written channel page to this one maps its picker to `channels` (`id`, `label`) and the token call
  to `channels/{id}/token`; the route prefix is whatever the host passes to `MapVaultAIEmbed`.
- **GraphQL query fields can take a condition and an ordering (`options.GraphQL.WhereAndOrder`, off by default).** A client that had
  to page a whole set to find rows can now ask: `where` (`{ rank: { eq: 2 } }`, with `and` / `or`) and `order` (`[{ rank: DESC }]`)
  on every query field, as OData's `$filter` and `$orderby` do. A sorted request is a stable slice — the key is the last
  criterion — and `totalCount` counts what the condition lets through. The input types name the columns the output type shows
  and no others (nothing `Exclude`d or withheld by default), compared by plain value; a condition or an ordering can also cross a
  single reference to another served model (`where: { customer: { name: … } }`) or a collection through `some` / `all` / `none` / `any`
  (`where: { orders: { some: { total: { gt: 100 } } } }`), though never sort by a collection. Crossing takes the target model's read
  policy (the rows' model, for a collection), then the policy of each column named in it, and the request's reach records the
  model. A column's read
  policy (`AuthorizeProperty`) holds for naming it in a condition or an ordering, by any way of writing the request — inline, in a
  variable, in `and` / `or`, in a fragment — and a caller who fails it is refused before a query runs. A condition is bounded
  (`MaxConditionDepth` 10, `MaxConditionNodes` 200, counted on the value sent). Nothing changes for a host that does not turn it on.

- **The folder chatbots are public: `AddVaultAIFolderChatbots(configuration)`, `VaultAIFolderChatbotOptions` and
  `VaultAIFolderChatbotModelOptions`.** Each first-level folder under `VaultAI:Chatbots:Path` is one chatbot; a background service keeps a
  vault-ai storage, an agent and the chatbots' scopes in line with the folders (once at start, then every `RescanMinutes`). Off unless
  `VaultAI:Chatbots:Enabled` is true — nothing is registered otherwise — and a host that turns it on without what it needs does not start,
  the message naming the setting and never its value. The registration lives in `Iyu.VaultAI` beside `AddVaultAIReports`; the engine's
  seams (the vault-ai admin client, the folder source, the manifest store, the sync service, the status reader) stay internal, and the status
  reaches a page through `MapVaultAIEmbed()`'s `config` answer, which now carries `bots` for a signed-in caller. The names vault-ai holds
  (`Prefix`, tags, the record kept in `App_Data/vault-ai-chatbots.manifest.json`) are the ones an engine that already runs uses, so a host
  can take over without uploading anything again; the README says how, and what the people who can write a folder can ask for.
- **First release of `Iyu.UBoard.IronHive` and `Iyu.UBoard.MainServer`** (on this number; `Iyu.UBoard` and `Iyu.UBoard.EntityFrameworkCore` are
  on a line of their own, `uboard-v`, with `src/Iyu.UBoard/CHANGELOG.md`). `Iyu.UBoard.IronHive` fills the board assistant's port with
  `IronHive.Agent` and IronProw; `Iyu.UBoard.MainServer` describes an `Iyu.MainServer` host's OData model as the catalog a board is built from.
  Both depend on a minimum version of `Iyu.UBoard` 0.1.0.

### Changed

- `Iyu.Server.GraphQL` follows HotChocolate 16.7.5 → 16.7.7 (patch releases; the GraphQL tests pass unchanged).
- `Iyu.Data.SqlServer` follows Microsoft.Data.SqlClient 7.1.1 → 7.1.2 (a patch release).
- `Iyu.FileServer.Azure` follows Azure.Storage.Blobs 12.30.1 → 12.30.2 (a patch release).

## [0.50.0] - 2026-11-22

**Packages affected:** `Iyu.FileServer` (Azure Blob backend moved out), `Iyu.Server.OData` (search through a reference), `Iyu.MainServer` (what a refused query says), `Iyu.Server.GraphQL` (`totalCount`), `Iyu.VaultAI` (a second policy for editing reports, an off switch for the schedule), and the new `Iyu.FileServer.Azure` and `Iyu.Notifications.EntityFrameworkCore`.

### Added

- **Reports can be read by every signed-in user and edited by fewer (`VaultAI:ReportEditPolicy`, empty by default).** The module held
  reading, generating, editing and deleting to one policy, so a host that wanted editors to be administrators had to give
  everyone else no access at all. Naming a second policy makes `PATCH` on a report and `DELETE` of an output also need it, on
  top of `VaultAI:AuthorizationPolicy`; reading and generating are untouched. Nothing changes while it is empty. A name that is
  not registered fails at `UseVaultAIReports()`, and so does naming one while `VaultAI:AllowAnonymous` is on — there is no
  signed-in user to hold to it, and ignoring the setting would look like a protection that is not there.
- **The report schedule can be turned off on a host (`VaultAI:ScheduleReports`, `true` by default).** Several servers over one
  report folder each generated every scheduled report. With `false` the scheduler starts nothing, not even its first pass, and
  logs once that it is off; the viewer, the API and manual generation keep working. Nothing changes while it is `true`.

- **A `403` can name the policy the caller did not satisfy (`IyuMainServerOptions.NamePolicyInForbidden`, off by default).** The
  answer to a signed-in caller who is refused reads `Forbidden. Requires policy 'x' (set 'y').` — for a request that reaches another
  set through a navigation, or a property with its own policy, the policy that actually failed, with the property named — so a person
  or a tool acting for one can tell what to ask for. A caller who is not signed in is answered `401` and told nothing about the
  policy; with the option off nothing changes. The set-level refusal now also hands on the failed policy through
  `IIyuAuthorizationFailureFeature`, as the navigation check already did, for a host that words its own `403`.
- **GraphQL connections carry `totalCount`.** Every query field and every collection field is a cursor connection; it now has a
  selectable `totalCount` — how many rows the caller may read, as OData's `$count` answers — so a client can tell the size of a set
  without walking its pages. The page size bounds the page, never the total. For a collection it counts that one parent's children.
  The count is computed only when the selection asks for it, and it sits behind the same read policy as the rows: a caller refused
  the set is refused the count too. No change for a request that does not select it.
- **`Iyu.Notifications.EntityFrameworkCore` — the Entity Framework Core stores behind `Iyu.Notifications`.** The inbox, the record of
  unreached events and the administrators' target table, over tables of the application's own `DbContext`: the package states
  the columns it needs (`INotificationInboxRow`, `INotificationUnreachedRow`, `INotificationTargetRow`) and the application owns
  the tables and their migrations. `AddIyuNotifications<TContext, TInbox, TUnreached, TTarget>(…)` registers it. Each call saves
  what it changed, so inside a transaction begun on the same context an item is committed or rolled back with the change that
  raised it. It depends on `Iyu.Notifications` (a new package on its own version line, with its own changelog) from 0.1.0, and
  that package has to be on the registry before this one is restored. SQLite cannot order or compare a `DateTimeOffset` column in
  SQL: map those columns as a number in a context that runs on SQLite; SQL Server and PostgreSQL need nothing.

### Changed

- **A query the server refuses before running says what to correct.** An `$expand` it could not interpret used to be answered with
  one fixed sentence about nested options, whatever was wrong; it now carries the query library's own words (the name written and
  the type it was looked up on) and, when the name is the addressed type's, the navigation properties that type has — the same
  names `$metadata` publishes. A property the addressed type does not have in `$filter`, `$orderby`, `$select`, `$compute` or
  `$apply` is met with the closest names the type does have (`Did you mean: Name?`), and nothing when none is close; a text in
  `$filter` that is not a member of an enumeration is met with that enumeration's members when what the caller wrote compares it
  to exactly one enumeration property of the type (`The values of 'Status' are: closed, draft, open.`), and with nothing extra when
  it could be either of several. The status and
  the `InvalidQuery` code are unchanged; a client that matched the old sentence must stop matching it. A host reaches this refusal
  when it declares a read policy or sets `ComputeODataReach`.
- **`$search` through a searchable reference is tested with `EXISTS`, not a left join.** A `[Searchable]` reference used to be reached
  as a left join whose text match was ORed with the row's own. On a wide read model (many columns, roll-ups) that shape was reported to
  make the database evaluate the referenced row — and the view's computed columns — for every candidate before it could filter, order
  and page: a list search measured at about a tenth of a second without the reference took over a second with it. (The statement
  rewrite is the one that report found fast; on synthetic read models of our own the two shapes timed the same, so how much a given
  model gains depends on how its database plans the view.) When the request's `IyuDbContext` maps the reference as a
  foreign key, the reference's text is now tested by a correlated `EXISTS` over the related set; the rows selected are the same
  (a row without a referenced row is still found by its own text only, and a policy-protected reference is still searched only when
  the request allows it). A reference the model does not map that way keeps the left join. `IyuSearch.CreateFilterAsync` takes an
  optional `DbContext` for the same shape in an endpoint outside OData; without it the predicate is the left join as before. Nothing to
  change in a host.
- **Breaking: the Azure Blob backend of the file gateway is its own package, `Iyu.FileServer.Azure`.** `Iyu.FileServer` used to take
  `Azure.Storage.Blobs` as a dependency, so a host that stores on disk restored and shipped the Azure SDK anyway. The gateway
  package now carries the gateway and the filesystem backend only, and `AzureBlobOptions`, `AzureBlobAttachmentStorage` and the
  Azure overload of `AddIyuFileGateway` live in `Iyu.FileServer.Azure` (namespace `Iyu.FileServer.Azure`). There is no
  compatibility alias. **To migrate:** add a reference to `Iyu.FileServer.Azure` and `using Iyu.FileServer.Azure;` to the file that
  registers the gateway; the call itself is unchanged. A host that uses the filesystem backend changes nothing and drops the
  Azure SDK from its output.
- **`Iyu.FileServer.Azure` authenticates without an account key.** `AzureBlobOptions` takes `ServiceUri` together with a `Credential`
  (any `Azure.Core` `TokenCredential` the host supplies — a managed identity, for a storage account that has shared-key access turned
  off) as an alternative to `ConnectionString`. Exactly one way is set; setting both or neither is refused when the gateway is
  registered instead of at the first request. The package adds no `Azure.Identity` reference — the credential is the host's choice.
- **`AddIyuFileGateway(services, configureGateway)` registers the gateway and no storage**, for a host that registers an
  `IAttachmentStorage` of its own and for backend packages.

### Fixed

- **A restricted collection reached through a readable parent no longer answers what a connection says without returning a row.**
  A set's read policy was applied to the rows of a GraphQL collection field (the row type carries it) but not to the field itself, so
  a caller who could read the parent and not the collection's set could still select that collection's `pageInfo` — whether another
  page exists, one bit about the set — and, with the new `totalCount`, its size. The policy of the collection's set is now on the
  collection field, so the request is refused before the field is resolved; and a request that selects only such a field is now
  recorded as reaching the set (`IIyuGraphQLReachFeature`), as one that selects its `nodes` was. A caller who may read the set sees no
  change.

## [0.49.0] - 2026-11-15

**Packages affected:** `Iyu.Core`, `Iyu.Server.OData`, `Iyu.Server.GraphQL`, `Iyu.MainServer`, `Iyu.Lowline.EntityFrameworkCore`, `Iyu.VaultAI`, and — NuGet tags and README only, no code change — `Iyu.Data`, `Iyu.Data.SqlServer`, `Iyu.DocConvert`, `Iyu.FileServer`, `Iyu.MainServer.GraphQL`, `Iyu.MainServer.OpenIdConnect`, `Iyu.Report`, `Iyu.Server.Chat` (and `Iyu.Lowline`, which has its own line — see its changelog).

### Security

- **Breaking — 🔇 no build-time signal: a service client's `SecretHash` is no longer served by default.** An entity that derives
  `IyuServiceClient` (or implements `IServiceClient`) and is registered as an OData set or a GraphQL query field used to
  expose its `SecretHash` to every caller who could read the set, unless the host knew to call `Exclude` on both surfaces.
  The hash is stored so the server can check a presented secret; a caller who can read it can test guesses offline, and
  one who can write it can choose the secret. The framework owns that type, so it now decides: the property is left out of
  the OData model and the GraphQL schema for such a read type, on its own, and a `$select`, `$filter` or `$orderby` naming
  it, a GraphQL field naming it, and a `POST`/`PATCH` carrying it are refused like any excluded property. An `Exclude` you
  already wrote keeps working and is not reported as a duplicate. **If you relied on reading the hash through the API** —
  there is little reason to — put it back where you mean to serve it: `options.ODataModel.Expose<ClientExt>(x => x.SecretHash)`
  and `options.GraphQL.Expose<ClientExt>(x => x.SecretHash)` (new; naming a property nothing withholds is refused at startup,
  and an `AuthorizeProperty` for a withheld property is refused as for any removed one). Only what the framework owns is
  withheld: a password hash on your own user type stays yours to `Exclude`. `HiddenByDefaultProperties.Of(type)` (in
  `Iyu.Core`) lists what is withheld for a type.

### Changed

- `Iyu.Server.GraphQL` follows HotChocolate 16.7.3 → 16.7.5 (a patch release; the GraphQL tests pass unchanged).

- **Every package opens on a README of its own.** The package page on nuget.org used to show the repository's README (more than two thousand lines, headed with the repository's name) for every package. Each package now packs a short front page — what it is, the install command, and a link to the section of the repository README that documents it — kept in `package-readmes/<project>.md`; the repository README is unchanged and is still where the documentation lives. A test keeps a new package from shipping without one and keeps each page's words in step with its project's description.

- **Every package carries tags of its own.** The repository-wide set (`odata`, `graphql`, `framework`, ...) described none of the packages in particular, so a form-suggestion or file-gateway package was listed under words that are about something else. Each package now names what it is for; a test keeps a new project from inheriting the shared set or repeating another's.

- **Breaking — 🔇 no build-time signal — `Iyu.Lowline.EntityFrameworkCore`: a record settled again keeps a row for each time.**
  The Lowline engine 0.12 changed what a store keeps: a record settled more than once — reopened and saved, or audited by a
  second person — keeps its earlier lines. The engine learns a record from its latest line and counts a later check as an
  audit of the decision first settled, which the earlier line is. `EFLowlineStore` used to replace the row of an id, so with
  the new engine an audit would have erased the first settlement and the aggregate (`LowlineForms.AggregateAsync`) would have
  counted that decision as a first check with no answer. It now adds a row for every save; `ReadRecordsAsync` returns all of
  them in settlement order, `ForgetAsync` removes every row of the record, `ForgetBeforeAsync` removes the records whose
  **latest** row is older than the cut-off (all their rows, once each in the ids it answers) and keeps one settled again since,
  and the record index lists each id once.
  **Your records table must change** — it is yours, so the package cannot do it: drop the unique key or unique index over
  (`Form`, `Space`, `RecordId`), give the row a key of its own (a row id; or a key that also holds `SettledAt`), and add an
  ordinary, non-unique index over those three columns for the lookups. The rows already there stay as they are — each is the
  one line its record has so far — so no data moves. A table that is still unique over the record id is refused the first time
  the store is used, with this change in the message, instead of failing every second save of an id on the database's key.
  A hand-written `ILowlineStore` must follow the same contract (`ILowlineStore`'s documentation in the engine); this package's
  `ILowlineRecordRow` documentation and the README sample state the table shape.
- **Dependency:** `Lowline` 0.11.0 → 0.12.1 (through `Iyu.Lowline`). The engine also gains an aggregate of how its answers went
  — `LowlineForms.AggregateAsync(scope)`, with no value, text, settler or record id in it; the README (« Sharing how the answers
  went ») shows reading it from the registered `LowlineForms`. This package adds no route for it: whether and where to send it is
  the host's decision.
- **Breaking — two-letter acronyms are written in capitals: `Iyu.VaultAi` is now `Iyu.VaultAI`, and `EfLowlineStore` is now `EFLowlineStore`.**
  `IO`, `UI`, `ML`, `AI` and `EF` are capitalised in the .NET ecosystem (`System.IO`, `Microsoft.ML`, `EF.Functions`), and these
  two published names now follow that rule. In `Iyu.VaultAI` every public name that carried `VaultAi` carries `VaultAI`: the
  namespaces (`Iyu.VaultAI`, `Iyu.VaultAI.FolderChatbots`), `IVaultAIClient`, `VaultAIClient`, `VaultAISettings`,
  `VaultAITimeoutException`, `VaultAIConflictException`, `VaultAIUnsupportedFileException`, `VaultAIImage`,
  `AddVaultAIReports`, `UseVaultAIReports` and `MapVaultAIEmbed`; in `Iyu.Lowline.EntityFrameworkCore` the store type is
  `EFLowlineStore<TContext, TRecord, TTuning>`. **To move**, replace `VaultAi` with `VaultAI` and `EfLowlineStore` with
  `EFLowlineStore` in your `using` directives and identifiers; the compiler names every place that is left. Nothing else
  changes: NuGet package ids are not case-sensitive, so the `PackageReference` you have keeps resolving to the same package (the
  assembly is now `Iyu.VaultAI.dll`), and the configuration section is read without regard to case, so an existing `VaultAi:`
  section keeps working while the documentation now writes `VaultAI:`. No compatibility aliases are kept.
## [0.48.0] - 2026-11-09

**Packages affected:** `Iyu.Core`, `Iyu.Data`, `Iyu.Data.SqlServer`, `Iyu.DocConvert`, `Iyu.FileServer`, `Iyu.Lowline.EntityFrameworkCore`, `Iyu.MainServer`, `Iyu.MainServer.GraphQL`, `Iyu.MainServer.OpenIdConnect`, `Iyu.Report`, `Iyu.Server.Chat`, `Iyu.Server.GraphQL`, `Iyu.Server.OData`, `Iyu.VaultAi`

### Added

- **`IIyuMainServerSurface.WriteTypes` and `IyuGraphQLSchemaBuilder.EntityPairs`.** A read policy is declared on the read type, but
  the rows are the same rows through the table behind it. A surface now says which write type stands behind each read type it
  serves (the default is none), and the GraphQL surface reports the pairs registered on it, so code that applies a read policy to
  data reached through the table can find the policy declared on the read type. Additive; nothing that compiled stops compiling.
- **Property read policies: `options.AuthorizeProperty<TRead>(x => x.Phone, read: "pii.read")`.** An entity's read policy
  decides whether a caller may read the entity at all, and `Exclude` removes a property from the model for every caller;
  nothing let a host say that one property is readable by some callers and not others. Hosts kept their own lists of
  readable properties in the adapters in front of the API, and a list that misses one place hands the value out. Declared once,
  on the read type, the policy holds on every way the OData surface reads the property: a caller who does not satisfy it can
  not print it (`$select`, `$compute`, a `$apply` group or aggregate, `$expand`), test it (`$filter`), sort by it (`$orderby`)
  or search it (`$search` tests every property of the sets it matches; a searchable reference whose target has a property policy
  the caller does not satisfy is left out of the search, as it is for a target set's own read policy). A request that would print every property of the entity
  — no `$select`, `$select=*`, an `$expand` without a nested `$select` — is refused to that caller as well; they name the
  properties they may read with `$select`. The answer is `401` without an identity and `403` with one, the same split as an
  entity's read policy, and `IIyuAuthorizationFailureFeature.Property` names the property. Nothing is blanked: a blank looks
  like "no value" and `$filter` would still recover the real one. A `POST` that would echo the created row to a caller who fails
  a property's policy answers `201` with the `Location` header and no body. When the host is built, a type no OData set serves,
  a property removed with `Exclude`, a second declaration for one property, and a type served by a surface that does not enforce property policies are refused — a declaration one surface ignores would be a hole.
  The GraphQL surface enforces them too: the policy sits on the field of the object type, so it holds on the root field, on a
  navigation from another type and on a collection page, and a caller who fails it gets `AUTH_NOT_AUTHORIZED` for that field and no value.
  A surface you compose in with `Surface<T>()` states whether it enforces them with `IIyuMainServerSurface.EnforcesPropertyPolicies`
  (default `false`). A declaration for the key, a concurrency token (`[Timestamp]`, `[ConcurrencyCheck]`) or a foreign-key scalar is
  refused when the host is built: those values reach a caller in links, paging tokens, the entity tag and the related row's key
  without the request naming them, so no policy on them could hold — guard the property the key identifies instead.
  `IyuSearch.CreateFilterAsync` throws `UnauthorizedAccessException` for a search with text when the caller fails a property policy of
  the searched set, as the list's `$search` refuses the same caller (a search tests every property it matches).
  `AuthorizationSurfaceEntry` gains an optional `Property`, and the authorization surface report lists each declared property
  policy on a row of its own beside the entity's read row.

- **`Iyu.VaultAi`: `MapVaultAiEmbed()` — the server half of embedding the chat widget in your own pages.** The widget needs
  two things from the host: where to load it from and which channel, and a short-lived token that only the chat service can
  issue to a holder of the host's key. Hosts had to write that pair of routes themselves, including the part that must not go
  wrong — the key stays on the server. `app.MapVaultAiEmbed()` maps `GET /api/vault-ai-embed/config` and
  `POST /api/vault-ai-embed/token`; it is held to the module's existing rule (a signed-in user, `VaultAi:AuthorizationPolicy`
  when named, only `VaultAi:AllowAnonymous` opens it), refuses a token request another site started, and answers every failure
  of the chat service with the same `502` without repeating what it said. New settings, all optional: `ChannelId` (blank keeps
  the routes answering "not enabled"), `EmbedOrigin` (what the browser loads from, when `Url` is a server-side address) and
  `EmbedTokenTimeout` (ten seconds). Opt-in; a host that does not call it is unchanged.
- **`Iyu.VaultAi`: a time limit you can set, and a timeout you can tell apart from a cancellation.** Every call to the
  vault-ai server ran under a fixed ten-minute limit, and when it ran out the caller got a `TaskCanceledException` — the
  same type a caller's own cancellation produces — so code that called the client had to build a linked token and a filter
  of its own to know which one had stopped the call. `VaultAi:RequestTimeout` sets the default (still ten minutes), the
  overloads of `GetMessageAsync` and `GetStructuredMessageAsync` that take a `TimeSpan` set it for one call (shorter or
  longer), and a call that outruns its limit now fails with `VaultAiTimeoutException`, which is not an
  `OperationCanceledException`; the caller's own token still surfaces as one. A limit that is not greater than zero fails at
  host start, naming the key. `IVaultAiClient` gained the two overloads as default interface members, so an existing
  implementation (a test double, say) compiles unchanged and gets the limit applied around its own methods.

### Changed

- **`POST` no longer echoes the created row to a caller who may write the set but not read it.** The echo is a read of the
  entity, re-read through the read type — which can carry columns the caller never sent — and the write policy does not
  stand in for the read policy declared with `Authorize<T>(read: …)`. Such a caller now gets `201` with the `Location` header
  and no body, as a caller who fails a property read policy already did; a caller who satisfies the read policy, and a set
  with no read policy, echo as before. 🔇 A client that creates rows under a write-only policy and reads the response body now
  receives none: read the row from `Location` with a caller that may read it, or grant the read policy.

- **README: «From a model to a database» connects the three tools.** The README now opens with how a model becomes tables
  — `mdd build` writes SQL files, `schemorph diff` / `apply` reads a folder of them — with the smallest working layout, the
  four-line model and the `mdd.json` that produce it, the PostgreSQL variant, and what `diff`'s exit code and plan fingerprint mean. The two tools
  deliberately do not know each other, so neither of their READMEs could say this; the section sits where the stack is
  already described. Followed from an empty folder with the published tools against a SQL Server and a PostgreSQL 18
  server: the SQL Server path ran as written, and the PostgreSQL variant now names the two settings it needs besides
  the dialect (the target schema and the Schemorph engine). Documentation only; no package changes.

- **Breaking — `Iyu.Lowline`: the host layer no longer assumes Entity Framework; the EF store moves to the new `Iyu.Lowline.EntityFrameworkCore`.** (`Iyu.Lowline` is now versioned on its own line, so its own entries are in the changelog shipped with it; this entry stays here because it introduces the new package.)
  Two files in `Iyu.Lowline` used EF Core and `Iyu.Core` — the store and the registration — yet every host that referenced
  the package carried both, and the only way to turn Lowline on named an EF `DbContext`. `Iyu.Lowline` now registers over two
  ports the host provides, the engine's `ILowlineStore` and `ILowlineRecordIndex`: `AddIyuLowline(o => …)` takes no type
  arguments and the package references neither EF Core nor `Iyu.Core`. A host that registered neither port, or only one, does
  not start, and the message names which. The EF store (`EfLowlineStore<TContext, TRecord, TTuning>`) and the
  `AddIyuLowline<TContext, TRecord, TTuning>` overload are in the new package `Iyu.Lowline.EntityFrameworkCore`, namespace
  `Iyu.Lowline.EntityFrameworkCore`; the overload registers both ports and then calls the one above. **To upgrade:** a host that
  keeps its records in its own tables adds a reference to `Iyu.Lowline.EntityFrameworkCore` and `using Iyu.Lowline.EntityFrameworkCore;`
  — the call and its type arguments stay as they are; any other host registers its own two ports. There is no forwarding
  alias — `EfLowlineStore` and the type-argument overload no longer exist in `Iyu.Lowline`. This is the first publication of
  `Iyu.Lowline.EntityFrameworkCore`.

- **`Iyu.Data.SqlServer`: `Microsoft.Data.SqlClient` 6.1.7 → 7.1.1 (a major line).** The package followed the floor
  `Microsoft.EntityFrameworkCore.SqlServer` asks for; it now follows the current stable line, and an application on SQL
  Server receives it through this package. The error classification is unchanged — SQL Server's error numbers (unique
  `2601`/`2627`, arithmetic overflow `8115`/`220`) read the same — and Entity Framework Core 10 reads, writes, rolls back and
  creates a database over it as before (checked against a local SQL Server). **Breaking for Entra ID sign-in:** SqlClient 7
  moved Azure/Entra ID authentication (`ActiveDirectory…` in the connection string) out of the core driver into
  `Microsoft.Data.SqlClient.Extensions.Azure`. **To upgrade:** an application that connects with Entra ID adds a reference to
  that package; one that uses SQL logins or integrated security changes nothing and no longer carries the Azure assemblies.

- **Every package now describes itself on nuget.org.** Each package carried the same one-line description ("OData + GraphQL runtime
  framework"), so a reader choosing between `Iyu.VaultAi`, `Iyu.Report`, `Iyu.DocConvert` or the `Iyu.MainServer` family could not tell them
  apart without opening a README. Each project now sets a one-sentence description of what it does and, where it applies, what it does
  not need; a test fails when a project falls back to a shared one or two projects share one. Package metadata only — no code
  changed in the packages listed for this entry.

## [0.47.0] - 2026-10-31

**Packages affected:** `Iyu.Core`, `Iyu.Data`, `Iyu.Data.SqlServer`, `Iyu.DocConvert`, `Iyu.Lowline`, `Iyu.MainServer`, `Iyu.MainServer.OpenIdConnect`, `Iyu.Report`, `Iyu.Server.GraphQL`

### Added

- **`Iyu.Lowline`: `IyuLowlineProposeService` — proposing for a record without the mapped route.** The hold-back check
  (the draw, its keeping for the settle, the `MaxPendingChecks` limit) was reachable only through the `propose` route, so a
  host that derives the values of a proposal on its server — and so cannot hand the request's `values` to that route — had
  no way to have its answers checked. `ProposeAsync(form, recordId, values, user)` (scoped, the mirror of
  `IyuLowlineSettleService`) asks the hook's `OpenAsync`, has the engine propose from the values it is given, applies the
  check, and answers a status (`Proposed`, `FormUnknown`, `RecordNotFound`, `Refused`, `CheckBacklog` with `RetryAfter`). The
  `propose` route now calls it; its request, its responses and its status codes are unchanged.

### Changed

- **Breaking — `Iyu.Lowline`: the two row interfaces move to `Iyu.Core`.** `ILowlineRecordRow` and `ILowlineTuningRow` are
  nothing but the shape of the two tables an application declares (text, a timestamp), yet they were declared in
  `Iyu.Lowline`, which brings the ASP.NET Core shared framework, the native engine and EF Core — so the assembly that holds an
  application's entities, which has no web in it, had to reference the whole host to implement them. They are now in
  `Iyu.Core`, which has no dependencies and which every entity layer already references, in the namespace
  `Iyu.Core.Lowline`; `Iyu.Lowline` references `Iyu.Core`. **To upgrade:** add `using Iyu.Core.Lowline;` wherever the two
  entities implement them; an assembly that holds only the entities can drop its reference to `Iyu.Lowline`. There is no
  forwarding alias — the old names no longer exist in `Iyu.Lowline`.
- **Dependencies move to the latest patch and minor lines: `Microsoft.*` 10.0.13 → 10.0.14, `HotChocolate.*` 16.6.8 → 16.7.3.**
  The `Microsoft.*` packages (EF Core, the ASP.NET Core authentication handlers, the `Microsoft.Extensions.*` abstractions,
  and the `System.Security.Cryptography.Pkcs` floor `Iyu.Data.SqlServer` carries) are the packages' declared minimum now; an
  application that restores an older patch line gets this one. `Iyu.Server.GraphQL` moves to HotChocolate 16.7.3, whose notes
  add limits on the selections, the selection-set depth and the fragment visits of one operation, and apply authorization to
  batch resolver fields, the `node`/`nodes` fields and union member types. 🔇 A GraphQL operation over the new limits is
  refused where 16.6 answered it, and a field the authorization rules now reach can answer an unauthorized caller with an
  error where it answered before. The package's own paging resolver moved off the include-flags member HotChocolate marks
  obsolete (it cannot represent an operation with more than 64 conditions) with no change in what it returns.

## [0.46.1] - 2026-10-30

**Packages affected:** `Iyu.Lowline`

### Fixed

- **`Iyu.Lowline`: a held-back answer is recorded only when the saved record has exactly the context it rested on.** The
  check compared only the values the proposal carried, so a proposal sent with fewer values than the record ends up with
  recorded an answer for a narrower question than the record answers. Now every value of the record other than the field
  itself must have been sent, unchanged, and none left out; otherwise the field is still a check, but no answer is recorded.
  A value filled in after the last proposal costs the answer, not the check.
- **`Iyu.Lowline`: the draws a settler leaves waiting are bounded.** `IyuLowlineOptions.MaxPendingChecks` (default 256)
  limits the records per settler that wait for their settle with a draw kept; a settled record or a lapsed draw frees its
  place. A proposal past the limit is refused with 429 and `Retry-After` instead of being answered without the check, and
  the refusal is logged as a warning (the form and the limit; never the record or the person). A
  cache that fails on a read or a write fails the request, and a settle whose clean-up fails keeps its draw, so the retry is
  still checked. Within a node a settler's requests take turns, so the limit holds; with several nodes it is a bound, not a
  count. 🔇 A host whose people leave more than 256 proposed records unsettled for six hours now sees 429 on `propose`;
  raise the limit, or shorten `CheckLifetime`.
- **`Iyu.Lowline`: the cache is given a digest of the record, not the record's id.** The id is the caller's and can be as
  long as a request body, while a cache can bound the length of a key. 🔇 A draw kept under the earlier key by `0.46.0` is not
  found after the upgrade (it lapses within six hours): that record is settled with no check, which the engine counts as a
  value settled with nothing in view.

## [0.46.0] - 2026-10-30

**Packages affected:** `Iyu.Data`, `Iyu.Lowline`

### Added

- **`Iyu.Lowline` (new package, first part): the Lowline engine in the host, over the application's own tables.**
  `AddIyuLowline<TContext, TRecord, TTuning>(o => …)` is an explicit opt-in: it registers the engine's `LowlineForms`
  and an `ILowlineStore` that keeps the settled records and the chosen thresholds in two tables the application declares
  (entities implementing `ILowlineRecordRow` and `ILowlineTuningRow`; the package maps and creates nothing). A host that
  calls it without defining a form does not start, and neither does one whose form definition the engine refuses.
  **Not for Alpine images** — the engine package has no `linux-musl` native library.
  `IyuLowlineSettleService` settles a record the application has already saved: the engine learns the values the form's
  `ILowlineFormHook` reads from the stored row, in the space the hook names, and never a value, settler, batch or check
  the request carries. `MapIyuLowline()` maps `POST /lowline/{form}/propose` and `/settle` with the same bodies as the
  engine's own web host; the routes require a signed-in caller (or a policy), JSON, a bounded body and a same-origin
  request, and the package references the ASP.NET Core shared framework. A background pass forgets the records whose
  source is gone (the hook's optional `ListSourceKeysAsync`; `IyuLowlineOptions.RecoveryInterval`, hourly by default),
  guarded against forgetting most of a scope on a short listing. With `IyuLowlineOptions.Settler.Salt` set, each settled
  record carries an opaque settler id (an HMAC of the caller's account id under a key derived from the salt) and a machine
  caller (a service client) is refused with 403. The README carries a whole minimal host for the package — compiled by the
  test suite — and a note for moving a hand-built host over. With a settler salt the server also holds some answers back
  (`IyuLowlineOptions.CheckRate`, one in twenty) so the values people settle can be checked against them: the draw is the
  server's, kept in the `IDistributedCache` until the record is settled — register a shared cache when there is more than
  one node.

- **`Iyu.Data`: a rule on deletes — `EntityDeleteRule<TEntity>`.** The write rules (`EntityWriteRule<TEntity>`) never saw a
  delete, so anything that had to follow one — a derived record, an index entry, a tombstone — was a `SaveChanges`
  interceptor each app wrote itself, and one that missed an entry point (an OData `DELETE`, a GraphQL mutation, a
  background job) was bypassed by it. A rule that derives from `EntityDeleteRule<TEntity>` and overrides `OnDeleting` is
  registered by the same `AddIyuWriteRules` scan and runs in the same pass, before the save: rows it adds or removes
  through `ctx.Db` are saved by the same `SaveChanges` (atomically with the delete on a relational provider), throwing
  refuses the delete, and a rule on a base type covers a derived entity. `WriteRuleContext<TEntity>` gains `IsDeleted`.
  Existing rules are unchanged: a value rule is still not dispatched for a delete, and `IEntityWriteRule` gains a
  default-implemented `ApplyDelete`, so a rule written directly against the interface keeps compiling. It is told about
  entries the context tracks as deleted — not rows the database removes on its own beneath an unloaded row, not
  `ExecuteDelete`, and not an effect on another system (write an outbox row and act after the commit).

## [0.45.0] - 2026-10-27

**Packages affected:** `Iyu.VaultAi`, `Iyu.Server.GraphQL`

### Changed

- **`Iyu.VaultAi`: the server certificate is verified.** 🔇 no build-time signal. The client sends the configured `Token`
  as a bearer credential, but it accepted any server certificate — a self-signed one, an expired one, one issued for a
  different host — so a party able to intercept the connection could read the token. It now validates the certificate
  against the operating system trust store, like any HTTPS client. **A host that talks to a server with a self-signed
  certificate stops working until it does one of two things:** add that certificate's issuing authority to the
  machine's trust store (preferred), or set `VaultAi:AllowUntrustedServerCertificate` to `true`, which restores the old
  behaviour and logs a warning at startup. Report generation that used to succeed fails with an `HttpRequestException`
  (inner `AuthenticationException`) until then.
- **`Iyu.VaultAi`: the module's routes require authorization.** 🔇 no build-time signal. `UseVaultAiReports()` served its
  report API, the viewer, and a directory browser over the report folders (prompts, generated reports, run logs) to
  anyone who could reach the host, anonymous callers included — they could list, read, edit and delete reports, read the
  logs, and start report generation (an LLM call). Every route of the module is now held to an authorization policy:
  any signed-in user by default, or the policy named by `VaultAi:AuthorizationPolicy`; unauthenticated callers get
  `401` (or the scheme's redirect), callers the policy refuses get `403`. **A host that relied on the old behaviour
  stops serving the module to anonymous callers.** Either authenticate (register an authentication scheme and call
  `app.UseAuthentication()` before `app.UseVaultAiReports()`) or, when a network boundary or authenticating reverse proxy
  already decides who reaches the host, set `VaultAi:AllowAnonymous` to `true` to restore it.
  Separately, `GET {BasePath}/{folder}/new` — a link that starts a generation — now answers `403` to a browser request another
  site started (`Sec-Fetch-Site` neither `same-origin` nor `none`; without that header, an `Origin` or `Referer` of another origin); typed URLs, the viewer and
  non-browser callers are unaffected.

### Security

- **`Iyu.Server.GraphQL`: a document too large to read is refused.** 🔇 no build-time signal. The executor validates and
  compiles a document in full before any limit of its own applies, and fragments that each spread the next one more than once
  make that grow exponentially with the document's length: a document of forty such fragments held a request for more than
  five minutes (twenty-four took six seconds) — to any caller who can post a document to the endpoint. A document that
  selects more than `IyuGraphQLSchemaBuilder.MaxDocumentSelections` fields once its fragments are expanded (default 10,000,
  counted without expanding, so the check is linear in the document) or nests deeper than 64 levels is now answered with
  the error code `IYU_DOCUMENT_TOO_LARGE` before it is validated or run. A real client document is far below both; a
  host that generates unusually large documents raises the limit.

### Added

- **`Iyu.Server.GraphQL`: a GraphQL request's reach is handed on to the host (`IIyuGraphQLReachFeature`).** The OData surface
  already puts the entity sets a request reads on `HttpContext.Features` for a host that records what each request read; the
  GraphQL surface left its reads out, so a host serving both silently under-recorded. `AddressedQueries` lists the query fields at
  the root of the operation and `ReachedQueries` the other served entities it selects into through a navigation, by the query
  names the entities are registered under. Computed from the request's document right after it is parsed — before validation or
  any policy — so a refused request carries it too. On whenever any query field has a policy; otherwise opt in with
  `IyuGraphQLSchemaBuilder.ComputeReach`. Nothing changes for a host that does not read the feature and has no policy.
- **`VaultAiSettings.AllowUntrustedServerCertificate`** (default `false`) — the explicit opt-out described above.
- **`VaultAiSettings.AuthorizationPolicy`** and **`VaultAiSettings.AllowAnonymous`** (default `false`) — the policy and the explicit opt-out described above.

## [0.44.0] - 2026-10-26

**Packages affected:** `Iyu.MainServer`, `Iyu.Server.OData`, `Iyu.Server.GraphQL`, `Iyu.Data`, `Iyu.Data.SqlServer`

### Changed

- **`Iyu.Server.GraphQL`: a page of parents reads its collection navigations in one query.** Each parent's collection
  (`shelves { nodes { books { … } } }`) was read by its own query — a page of 50 shelves was 51 queries. The children of
  every parent on the page are now one batched query, grouped by the foreign key and paged in key order inside each
  group, with the same page bounds. 🔇 A collection's cursors are now keyset cursors (they name the last row's key) instead
  of offsets — a cursor saved from an earlier version does not read the next page; start from the first page.
- **`Iyu.MainServer`: a value the data store refuses is `400`, not `409 Conflict`.** 🔇 no build-time signal. A write a
  check constraint refused (SQLSTATE `23514`) was answered `409 Conflict`, "conflicts with existing data" — but a check
  constraint judges the row being written, so the cause is the request's value and sending it again fails the same way,
  like a missing required value or a value too long. It is now `400` with the new code `CheckViolation`. The rest of
  SQLSTATE class `22` ("data exception" — a number past its precision, a date out of range; `22001` stays
  `ValueTooLong`) is `400` with the new code `InvalidValue`. A client that branched on `409` for these sees `400`.
- **`Iyu.MainServer`: the unclassified `409 Conflict` no longer claims a cause.** 🔇 no build-time signal. Its title and
  detail said the write conflicts with existing data, which nothing had established; they now say the data store
  refused the write for a reason this server does not classify. Status and `code` are unchanged.

### Added

- **Lists of enum values (`List<Shade>`) work like a single enum property.** `Iyu.Data`: `IyuDbContext` stores each
  element by its `[EnumMember]` wire name (`["light_red","deep_blue"]`), as it already stored a single enum.
  `Iyu.Server.OData`: `$metadata` describes the property as `Collection(Shade)` with the members named by their wire
  names, so `/$data` accepts and returns those names and `Shades/any(s: s eq 'light_red')` filters by them; a value that
  is no member is `400 InvalidBody`. Before, such a list was stored as the CLR member names and `/$data` refused the wire
  names as "not a member".
- **`Iyu.Server.OData`: `ODataErrorCodes.CheckViolation` and `ODataErrorCodes.InvalidValue`** — the codes above.
- **`Iyu.Data.SqlServer`: SQL Server's arithmetic overflow (`8115`, `220`) is named `22003`**, so an overflow the server
  reports is `400 InvalidValue` there as on PostgreSQL. A check constraint (`547` naming `CHECK`) was
  already named `23514`; it is now classified.

## [0.43.0] - 2026-10-18

**Packages affected:** `Iyu.Core`, `Iyu.MainServer`

### Added

- **`Iyu.Core`: `ElementStringLengthAttribute` and `ElementDecimalDigitsAttribute` — a rule each element of a list keeps.**
  On a list property the data-annotation attributes measure the list, not its elements: `[StringLength]` and `[Length]`
  count the elements. A list of codes declared `string(10)[]` or of rates declared `decimal(5,2)[]` had no rule an
  element could break — SQL Server's JSON text keeps any element, PostgreSQL's `numeric(p,s)[]` rounds the extra places
  away. The two attributes apply the single-value rule (`StringLength`'s maximum, `DecimalDigitsAttribute`'s digits) to
  every element; a `/$data` write with an element beyond it is `400 InvalidBody` (`ValidationFailed`, `target` the list
  property), and the message names the first such element by position. A null list or element is for the declaration
  to judge (`[Required]`, the element type's nullability); a value that is not a list is refused.
- **`Iyu.MainServer`: a host's `IProblemDetailsWriter` sees what a classified write failure was.** The write failure
  handler now passes the exception it classified as `ProblemDetailsContext.Exception` — the `DbUpdateException` with its
  `Entries`, or the `WriteRuleViolationException`. A writer that words the answer itself (another language, a sentence
  that depends on which rows a removal tripped on) reads it there instead of registering a handler that classifies the
  same failure a second time. Responses are unchanged: none of this framework's writers put the exception in a body.
  README: «Write failure responses» now says the messages are English sentences for a person and the `code` is the
  contract.

### Changed

- **`Iyu.Core`: `IUser.PasswordHash` is `string?` — an account with no password stores no hash.** The password check
  already answered a null or empty hash as "no password" (an account that signs in only through an external provider,
  a service account that only owns machine credentials), but the contract's type said every account had one, so a host
  that stores no hash as `NULL` could not implement `IUser` directly: `string?` against `string` is `CS8766`, an error
  under `TreatWarningsAsErrors`, and the way round it was an explicit-interface adapter. `IyuUser.PasswordHash` is
  `string?` too (no `default!`). An implementation returning `string` still satisfies the contract unchanged; code that
  reads `IUser.PasswordHash` and uses it without a null check now gets a nullability warning — check for null or empty
  the way the password check does.

## [0.42.0] - 2026-10-16

**Packages affected:** `Iyu.Server.GraphQL`, `Iyu.Data`, `Iyu.MainServer`, `Iyu.Data.SqlServer` (new)

### Added

- **`Iyu.Data.SqlServer` (new package): a failed write on SQL Server is classified.** SQL Server's client reports the
  server's error numbers and no SQLSTATE, so every refusal there was the neutral `409 Conflict`. `AddIyuSqlServerErrors()`
  names them by SQLSTATE — `2627`/`2601` unique (`409 UniqueViolation`), `547` foreign key (`400 ReferenceMissing` /
  `409 ReferencedByOthers`, as on PostgreSQL), `515` required value, `2628`/`8152` too long. `547` also covers check
  constraints and only the message names which; a server whose messages are not English leaves it the neutral conflict.
  It references `Microsoft.Data.SqlClient` at the floor `Microsoft.EntityFrameworkCore.SqlServer` 10.0.13 requires
  (6.1.7) and raises `System.Security.Cryptography.Pkcs` past two advisories that version brings. README: «Write failure
  responses».
- **`Iyu.Data`: `ISqlStateTranslator`** — names the SQLSTATE of an error whose provider does not report one. The write
  failure classification (`Iyu.MainServer`) asks the registered translators when `DbException.SqlState` is empty; a
  provider with no package here gets its own by registering one.

### Changed

- 🔇 **`Iyu.Server.GraphQL`: a collection navigation on a read type is a connection, bounded like a query field.**
  It was a plain list loaded by the parent's projection — every child row of every parent on the page, in no set
  order, whatever the root field's page size. It is now `books { nodes { … } pageInfo { … } }` with `first`/`after`,
  bounded by the element type's query field (`MaxPageSize`/`DefaultPageSize`, or its `Page(…)`), in key order — the
  bound the OData surface already applies to a collection under `$expand`. A selection that named the collection as a
  list (`books { title }`) is refused until it names `nodes`. Each parent's page is read by its own query.
  README: «GraphQL query fields carry their own bounds».

## [0.41.0] - 2026-10-15

**Packages affected:** `Iyu.MainServer`, `Iyu.Server.OData`

### Added

- **`Iyu.MainServer`: `IIyuODataReachFeature` — the entity sets an OData read reached, for a host that records reads.**
  `HttpContext.Features.Get<IIyuODataReachFeature>()` carries the `EntitySet` the request addressed and the
  `ReachedEntitySets` its navigations (in any option, at any depth) and its search into searchable references read —
  the answer the read authorization already works from, so an access log or audit trail no longer re-parses the query
  string and disagrees with it. Set before the read policies are evaluated (a `401`/`403` carries what was tried);
  absent when the reach was not determined (a query refused `400`). README: «What a request reached is handed on too».
- **`Iyu.MainServer`: `IyuMainServerOptions.ComputeODataReach`** — runs the navigation check on every read of a host
  with no read policy, so the feature is published there too. A host with a read policy runs it already.

### Changed

- 🔇 **`Iyu.MainServer`: a foreign-key refusal says which of its two failures it was.** SQLSTATE `23503` was always
  `409 ForeignKeyViolation` — one code for a write that names a row that does not exist (the request's value: sending it
  again fails the same way) and a delete of a row others still refer to (the data's state: clearing the references
  resolves it). They are told apart by what the failed write did, from EF's own record of it
  (`DbUpdateException.Entries`): a removal among them is **`409 ReferencedByOthers`**, otherwise **`400 ReferenceMissing`**
  (a mixed batch is answered as the removal). 🔴 **Breaking**: `ODataErrorCodes.ForeignKeyViolation` is gone — read the
  two new codes; a client that retried every `409` no longer retries a wrong reference. SQL Server, whose client reports
  no SQLSTATE, is unchanged (`409 Conflict`).

- 🔇 **`Iyu.MainServer`: a `$search` nested where its rows belong to no entity set is refused `400`** on a host whose
  reads are checked — under a `$select`ed property, or in a `$count` over a collection that is not a navigation. What
  such a search might match could not be accounted for; the same rule already refused any construct the check has no
  rule for.

## [0.40.0] - 2026-10-15

**Packages affected:** `Iyu.Data`, `Iyu.DocConvert`, `Iyu.MainServer`, `Iyu.Server.OData`

### Security

- 🔴 **`Iyu.MainServer`: a host's policy on the owner's service-client endpoints is met by the person whose session it
  is.** The endpoints act for the session cookie's person, but a policy the host put on the group
  (`app.MapGroup("").RequireAuthorization("identity.admin").MapIyuIdentity()`) was checked against the request's merged
  principal — so an administrator's bearer token presented beside the session cookie of an account without that
  permission met the policy, and `POST /api/service-clients` issued a credential in that account's name (within its
  permissions, but by someone it never authorized). Every requirement on these endpoints is now checked against the
  session cookie's principal alone, and the request is answered `403`. The administration endpoints
  (`MapIyuServiceClientAdministration`), which already refused this combination, now use the same rule. A host whose
  administrators manage service clients from their own session sees no change.

### Added

- **`Iyu.Data`: `WriteRuleViolationException(code, message)`** — a write rule's refusal written for the caller. The main
  server answers it `422` with that code (`error.code` on the OData route) and message. A rule that throws its own
  exception type keeps mapping it itself.
- **`Iyu.Server.OData`: `ODataErrorCodes.UniqueViolation`, `ForeignKeyViolation`, `RequiredValueMissing`, `ValueTooLong`,
  `ConcurrencyConflict`.**

### Changed

- 🔇 **`Iyu.MainServer`: a refused write says what kind of refusal it was.** Every `DbUpdateException` was the same
  `409 Conflict`. The handler now reads the standard SQLSTATE class the provider reports through
  `DbException.SqlState`: a unique (`23505`) or foreign-key (`23503`) violation stays `409` with its own code, a
  missing required value (`23502`) or a value too long for its column (`22001`) is **`400`** with its own code, and a
  concurrency conflict is `409 ConcurrencyConflict`. Anything else — including every refusal on SQL Server, whose
  client reports no SQLSTATE — is the `409 Conflict` it was. A client that branched on `409` alone sees two refusals
  move to `400`; one that reads `error.code` sees `Conflict` replaced by the specific code. An exception handler
  registered before `AddIyuMainServer` is still asked first.
- **`Iyu.DocConvert`: `AddIyuDocConvert` refuses a `GotenbergOptions` it cannot use, at registration instead of on the
  first conversion.** A `BaseUrl` without a scheme still parses — `localhost:3000` reads as the scheme `localhost` — so
  the mistake surfaced on the first conversion as the `NotSupportedException` the contract reserves for a content type
  the converter does not handle: a configuration error reported as a document one. `BaseUrl` must now be an absolute
  `http` or `https` URL and `Timeout` must be positive (or `Timeout.InfiniteTimeSpan`); anything else throws
  `ArgumentException` naming the option and the value. A host whose configuration was already valid sees no change.

## [0.39.0] - 2026-10-15

**Packages affected:** `Iyu.Core`, `Iyu.Data`, `Iyu.DocConvert`, `Iyu.FileServer`, `Iyu.MainServer`, `Iyu.MainServer.OpenIdConnect` (new), `Iyu.Report`, `Iyu.Server.OData`

### Changed — document conversion

- 🔴 **`Iyu.DocConvert`: `IDocumentConverter` says what a failure is, and the Gotenberg converter no longer lets
  its transport's exceptions out.** The interface documented one failure (`NotSupportedException`); everything
  else surfaced as whatever `HttpClient` raised — `HttpRequestException` for a refused connection and for every
  non-success response alike, and for a backend that accepted the connection and never answered,
  `TaskCanceledException` after the timeout, the same type as a call the caller cancelled. A caller had to know the
  converter speaks HTTP to tell "conversion is unavailable" from "something broke", and the timeout was the case it
  missed. The contract now names the failures: `DocumentConverterUnavailableException` (could not be reached, did
  not answer within the timeout, or answered `502`/`503`/`504`/`408`/`429` — retrying may help) and
  `DocumentConversionFailedException` (the converter received the document and could not convert it — any other
  status, `500` included: Gotenberg answers `500` for a document LibreOffice cannot convert, measured against
  Gotenberg 8; retrying will not help). The transport's exception is the `InnerException`; a caller's own cancellation is
  still `OperationCanceledException`. **If you catch `HttpRequestException` around `ConvertToPdfAsync`**, catch
  `DocumentConverterUnavailableException` instead — the old catch no longer sees anything, since that type is no
  longer thrown — and decide separately what `DocumentConversionFailedException` should answer (before, a damaged
  document and an unreachable converter were the same exception). A special case for the timeout can be removed.

### Added

- **`Iyu.Core`: `[DecimalDigits(precision, scale)]` — a `decimal(p,s)` column's digits as a validation rule.** A value
  with more decimal places than the column keeps was accepted by the data API (`201`) and rounded by the database to a
  number the caller never sent; one with too many integer digits failed the write instead of the validation. The
  attribute refuses both as a model-validation failure (`400 InvalidBody`, a `ValidationFailed` entry naming the
  field). Trailing zeros are not digits; `null` is left to `[Required]`. mdd-booster emits it on `decimal(p,s)` fields.
- **`Iyu.MainServer`: an administrator can list and revoke every owner's service clients —
  `MapIyuServiceClientAdministration(policy)`.** A password reset and a signed-out session do not end the
  credentials an account issued, and until now only their owner could find or revoke them — the one person who
  cannot be asked when the account is the one compromised. `GET /api/admin/service-clients` lists every owner's
  clients (`?owner=` narrows), revoked ones marked and no secret material; `DELETE /api/admin/service-clients/{id}`
  revokes one whoever owns it; `DELETE /api/admin/service-clients/owner/{owner}` revokes every active client of one
  owner and answers how many. Who may is the host's policy (the name passed in), met by the person whose session
  cookie the request carries: a bearer token is answered `403`, alone or presented beside anyone's session cookie. **`IServiceClientStore` gains three members** the store implements —
  `ListServiceClientsAsync(ct)`, `DeactivateAsync(id, ct)`, `DeactivateByOwnerAsync(owner, ct)` — and
  **`ServiceClientSummary` gains `OwnerUserId`** (second positional parameter); a store that constructs summaries
  fills it. The owner's own listing carries it too.
- **`Iyu.MainServer`: an administrator issues, rotates and re-scopes a service account's credentials —
  `IServiceAccounts`.** A credential's ceiling is its owner's permissions, and its owner was whoever created it, so
  an accounts administrator could issue a scheduler's credential only by holding the scheduler's business
  permissions — the separation of administration and business roles was impossible. Register `IServiceAccounts`
  (the host answers which accounts are service accounts) and `MapIyuServiceClientAdministration` also maps
  `POST /api/admin/service-clients` (`{ ownerUserId, displayName, permissions, expiresAt }`),
  `POST /{id}/rotate` and `PATCH /{id}/permissions`: the credential is held under the service account and stays
  within its permissions as they are now, whatever the administrator holds. A person's account is refused with
  `403 owner_not_service_account`; without the registration none of the three is mapped. **`IServiceClientStore.InsertAsync`
  gains `issuedBy`** (after `ownerUserId`) and **`ServiceClientSummary` gains `IssuedBy`** (third positional
  parameter) — the owner for an owner's own credential, the administrator otherwise; the administrator listing
  narrows by it (`?issuer=`), the axis an incident follows when the administrator's account is the compromised one.
  Existing rows: fill `IssuedBy` with `OwnerUserId` — an owner's own credential is the only kind there was. What this
  separates is who may mint a credential, not who may use one: the issue and rotate answers carry the secret, once, to
  the administrator who asked — so refusals are logged as well as acts.
- **`Iyu.MainServer`: the end of a session sticks — `AddIyuSessionEnds()`.** A session cookie is held by the
  browser and an access token by the client, so until now signing out removed the browser's cookie and revoking a
  refresh token stopped the next refresh, and that was all: a copy of the cookie kept elsewhere stayed valid until
  it expired (with sliding expiration, as long as it kept being used), and the access tokens of a revoked sign-in
  until theirs did (OWASP ASVS 5.0, 7.4.1). With `AddIyuSessionEnds()` on, the end is recorded and asked about every
  time a session is presented, **on that request**, whatever `SessionRevalidationInterval` is:
  `UserSessionService.SignOutAsync` ends that session (the person's other sessions are untouched — the security
  stamp is what ends all of them); `SignInAsync` on a request that already carries a session ends that one before
  opening the new one (7.2.4); `UserTokenService.RevokeAsync` ends the sign-in a refresh token belongs to,
  **its access tokens included** — they now name it (`sid`) — and so does every other way a refresh-token family
  ends (a reused token, a changed stamp, a declined account). A session opened through `MapIyuExternalSignIn` also
  remembers the provider's session behind it (the `sid` of the identity token, when the provider sends one, kept
  beside the claims, not among them), and `SessionEndService.EndProviderSessionAsync(provider, sessionId)` ends
  every session opened from it — a person who signed out of another application under the same provider, or at the
  provider, no longer stays signed in here. A refresh-token sign-in opened from a provider's session —
  `UserTokenService.IssueAsync(subject, providerSession, ct)`, new — ends with it too: the first refresh after the
  provider's notice is refused and ends the sign-in, its access tokens included — a retry within
  `RefreshTokenReuseInterval` as well — and a provider's session that has already ended opens no sign-in. The
  provider's end is kept for the longer of the session cookie's lifetime and `RefreshTokenLifetime`. That takes a refresh-token store
  that keeps `RefreshTokenRecord.ProviderSession` (new and optional, two columns — this release also adds
  `SecurityStamp`, below: one migration for both); a store that drops it leaves such sign-ins to their own
  expiry. The record lives in an `ISessionEndStore` the application registers:
  its own, or `DistributedCacheSessionEndStore` over its `IDistributedCache`; it is read on every request that
  presents a session (twice for one opened through a provider) and must be shared by every instance. A host that
  turns this on without a store, or registers a store without turning it on, is refused at startup. A cookie this
  framework did not open, and an access token issued on its own (`UserAccessTokenService`), name no session and
  cannot be ended one at a time. Nothing changes for a host that does not call it.
- **`Iyu.MainServer`: a person's access token can be checked against the account on every request —
  `IdentityTokenOptions.ValidateUserAccessTokens`.** Off by default, and off nothing changes: a person's access
  token is not looked at again until it expires. On, each request that presents one asks the claims source about
  its subject, and the token is refused with `401` when the source declines the subject or answers a security stamp
  other than the one the token carries — so a changed password or a deactivated account ends tokens already
  issued, as it ends session cookies, instead of waiting out their lifetime. One question to the source per such
  request is the cost. The permissions a token carries are not replaced by the check; they change at the next
  refresh, as before. Service-client tokens are unaffected (`ValidateServiceClientTokens`).
- **New package `Iyu.MainServer.OpenIdConnect`: an OpenID Connect provider's logout notice is received —
  `AddIyuBackChannelLogout()` + `MapIyuBackChannelLogout()`.** OpenID Connect Back-Channel Logout 1.0: the
  provider posts a signed logout token to `POST /api/auth/external/{provider}/backchannel-logout` (register it as
  the client's `backchannel_logout_uri`, with `backchannel_logout_session_required: true`), and every session the
  application opened from the session it names ends on its next request (the entry above). The token is checked
  against the OpenID Connect handler it names — the provider's issuer and signing keys, the handler's `ClientId` —
  so the provider is not configured twice; an identity token, a token with a `nonce`, one without the logout event
  and an unsigned one are refused, as is one signed with an algorithm not declared for the provider (the handler's
  `TokenValidationParameters.ValidAlgorithms`, or else the provider's advertised
  `id_token_signing_alg_values_supported`; a provider that advertises none is left to its keys — refusing every
  notice would keep alive the sessions it ended). A token must name its session (`sid`): one naming only a person is answered 400.
  **About expiry:** the specification requires `exp` and providers in use omit it, so a token without one is
  accepted while young (five minutes from `iat` by default, `MaxAgeWithoutExpiration`) unless
  `RequireExpiration` is set; a token that carries one is always held to it. This is a package of its own because
  it is the only part of the identity runtime that needs `Microsoft.AspNetCore.Authentication.OpenIdConnect`:
  `Iyu.MainServer` still does not reference it. The README's «Identity» section has the recipe and what a notice
  does not cover (an access token the application issued on its own; a notice the provider never delivered).
  A token signed with a key the provider's document does not list has the document read again once, as the
  handler does for an identity token (`RefreshOnIssuerKeyNotFound`): a provider that rolled its keys is not refused
  until the document's next scheduled refresh.
- **`Iyu.MainServer`: `UseIyuMainServer()` is made of two public pieces — `UseIyuErrorResponses()` and
  `MapIyuMainServer()`.** A host that put its own middleware at a particular place could not call
  `UseIyuMainServer()`, and had to re-create what it does from the source. The piece it could not know to re-create
  failed nothing when it was missing: without the route's status-code handling, the OData route's `401`, `403`,
  `404` and `405` kept their statuses and lost their error bodies (the bodies 0.38.0 introduced). The two pieces are
  now public, `UseIyuMainServer()` is exactly `UseIyuErrorResponses()`, `UseRouting()`, `MapIyuMainServer()`, and
  the README has «Placing your own middleware». **If your host composes its pipeline by hand**, replace the lines
  that mirror `UseIyuMainServer()` with those two calls. Often no hand composition is needed at all: middleware
  added after `UseIyuMainServer()` already runs after routing and before the endpoints. A host that maps the
  endpoints without the error responses now logs one warning at startup (category `Iyu.MainServer.Pipeline`)
  naming the missing call — the only signal there is, since such a host starts and serves.

### Security

- 🔇 **`Iyu.MainServer`: the service-client management endpoints accepted a bearer token once a host narrowed them
  with a policy that accepts one.** `/api/service-clients` is meant for a person at the application — its policy
  named the cookie scheme alone. A host that narrowed the group to its administrators
  (`app.MapGroup("").RequireAuthorization("identity.admin").MapIyuIdentity()`) added a policy whose schemes include
  the bearer scheme, and ASP.NET Core unions the schemes of an endpoint's policies: a person's bearer token that met
  the permission then created, rotated and revoked service clients. 0.38.0 and earlier are affected in hosts that
  put such a policy on those endpoints. The cookie is now a requirement of the policy, which composition cannot
  widen, and the owner the endpoints act for is read from the cookie. What a caller notices: a bearer token on
  those endpoints answers `403`.
- 🔇 **`Iyu.MainServer`: a set's read policy was applied only to `$expand` — a path in `$apply`, `$filter`,
  `$orderby`, `$compute` or `$select` reached the set without it. 0.38.0 and every earlier release are affected
  wherever a read type carries a navigation to a set with a read policy.** A caller who may read `Orders` and not `Customers` was refused
  `$expand=Customer`, and was answered `$apply=groupby((Customer/Name))` with the customers' names,
  `$apply=aggregate(Customer/TaxId with max as m)` with a value, and
  `Orders/$count?$filter=startswith(Customer/TaxId,'12')` with a count that says whether the guess is right —
  enough to read a protected column out one character at a time; `$orderby=Customer/CreditLimit` ordered the
  answer by it. The check now covers every option that can name a path, the options nested inside an expand or a
  select item, and what a parameter alias stands for: each navigation found, at any depth, is held to the read
  policy of the set it reaches, with the same `401`/`403` an expand gets and the same
  `IIyuAuthorizationFailureFeature`. **If your API has a read policy on any set that another set references,
  upgrade** — nothing in the application needs to change. What a caller notices: requests that used such a path
  without holding the target's read policy now answer `403`; a caller who holds it is answered as before. Two
  refusals are new for everyone, both `400 InvalidQuery`: an option given under both spellings at once
  (`$filter=…&filter=…` — until now an unhandled `500`), and a query using a construct the check has no rule
  for. A malformed query is still a `400`, now worded by this check rather than by the query pipeline.
- 🔇 **`Iyu.Server.OData`: what a request may search is listed per read type, not by navigation name.** The list of
  searchable references a caller may search (`IyuStringSearchBinder.AllowedNavigationsItem`) was a set of bare
  navigation names computed for the addressed type, and the binder applied it to whichever type it was binding. A
  search bound for another type — one nested in an expand — would have followed that type's reference of the same
  name into a set the caller may not read. The item is now a dictionary from read type to names; a type with nothing
  listed has nothing allowed. Found by reading, not by a report, and no generated model is known to reach it (it
  takes a collection navigation with a nested `$search`). **If your host fills that item itself**, write the
  dictionary: a bare set is no longer read, which leaves every protected reference out — the safe direction, and
  silent.
- 🔇 **`Iyu.MainServer`: the bearer scheme accepts only the algorithm the application signs with.** Tokens have
  always been signed with HMAC-SHA256, but validation accepted whatever the key supports — any HMAC under the same
  key. It now lists HMAC-SHA256 alone, from the same declaration signing reads, so the accepted set no longer
  follows from the kind of key (OWASP ASVS 5.0, 9.1.2). Unsigned tokens were and are refused. **Affects you only if
  something besides this framework mints tokens with your `SigningKey`** using another HMAC: those tokens now answer
  `401`.

### Fixed — identity

- 🔇 **`Iyu.MainServer`: a session can end because the account's state changed, not only because the account is
  refused — the security stamp.** Since 0.38.0 the session cookie is re-assembled from the claims source while it
  lives, and the re-assembly replaced the cookie's claims with the source's answer. The answer is always the account
  as it is now, so nothing could tell a session opened before a password change from one opened after it: **an
  application that compared a fingerprint of the credential in `OnValidatePrincipal`, after the framework's handler,
  was comparing the new answer with itself, and changing a password stopped ending the account's other sessions —
  with no build or startup signal.** The source can now answer `IyuIdentityClaims.SecurityStamp(value)`; the session
  keeps the stamp it was opened under, and revalidation compares the two before anything is replaced. A different
  stamp ends the session. Refresh tokens carry it too (`RefreshTokenRecord.SecurityStamp`, new and optional): one
  presented under an older stamp is refused and its family revoked. **If your application ended sessions on a
  password change with a check of its own**, answer the stamp from your claims source and remove the check; until
  you do, on 0.38.0 that check works only when it runs before the framework's handler. **Adopting it ends existing
  sessions once**: a cookie or refresh token opened before the source answered a stamp has none to compare and is
  ended the next time the source is asked. The comparison runs both ways — a source that stops answering a stamp
  ends the sessions opened under it. A refresh-token store must persist the new field — one that drops it
  makes every refresh fail once a stamp is answered, and the rejection log says so. The stamp travels in access
  tokens, which are readable: answer a random value or a keyed digest, not a credential hash.
- 🔇 **`Iyu.MainServer`: a session that has not changed is not re-issued.** Revalidation re-issued the session cookie
  every time the source was asked, whether or not the answer differed. With
  `SessionRevalidationInterval = TimeSpan.Zero` that was a `Set-Cookie` on every response that presented the cookie,
  anonymous endpoints included. The cookie is now written only when the claims changed or, with an interval, to
  record the time of the answer — once per interval. With no interval an unchanged session is left as it arrived.

### Changed

- **Dependencies.** No behaviour change. The minimum versions these packages require move to the current patch
  releases: `Microsoft.EntityFrameworkCore` and `.Relational`, `Microsoft.AspNetCore.Authentication.JwtBearer` and
  `.OpenIdConnect`, `Microsoft.Extensions.Http`, `.DependencyInjection.Abstractions` and `.Logging.Abstractions`
  10.0.13.
- 🔇 **`Iyu.FileServer`, `Iyu.Core`: an upload token writes once; replacing an object takes a token minted for it.**
  A token for `FileTokenOp.Upload` used to write its key every time it was presented until it expired, so a client
  holding one could replace an attachment after the upload had finished — after the application had recorded its
  size or hash, or shown it to someone. The gateway now creates the object with an upload token and refuses a second
  write, or a write to a key that already holds an object, with `409` and `{"error":"already_exists"}`, leaving what
  is stored as it was. `FileTokenOp.Replace` is new and is the grant for a key whose content is meant to change: it
  writes over whatever the key holds and creates the object when there is none. **If your application re-uploads to
  a key it already wrote** — a template, an avatar, anything stored under a fixed key — mint those tokens with
  `FileTokenOp.Replace`; left as `Upload` they are refused once the key holds an object. An upload refused part-way
  stored nothing and can be retried with the same token; a retry of an upload that did succeed is answered `409`.
  A custom `IAttachmentStorage` needs no change — the gateway calls its `TryCreateAsync`, part of the interface since
  0.37.0.

### Fixed

- **`Iyu.Server.OData`: a `groupby` over a path through an optional reference answered `200` and then broke off its
  body when some rows had no reference.** `$apply=groupby((Owner/Id))` puts those rows in a group of their own; the
  group was written as an `Owner` whose key is null, the writer stopped at the key the model declares
  non-nullable, and the caller saw a `200` whose JSON never finished — nothing in the status said it had failed. The
  group is now written with `"Owner": null`, which is what its rows have. A group of present references with a null
  property (`groupby((Owner/Note))` where some notes are empty) is written as before. Seen on 0.38.0 with a relational
  provider; nothing in the application needs to change.

- **README: the file gateway's rejection bodies are keyed `error`, not `Error`.** The README showed
  `{"Error":"too_large"}` and its siblings; what the gateway sends is `{"error":"too_large"}` — the property is
  named by the host's JSON options, camel case unless the host changed them. Nothing on the wire changed in this
  release; a client written from the README that matched the key case-sensitively was not matching.

- **`Iyu.FileServer`: `FileSystemAttachmentStorage.TryCreateAsync` could tell two concurrent creators of one key that
  each had won — off Windows.** The create published its bytes with a move that does not overwrite. On Windows that
  is one step in the file system. Elsewhere the runtime looks for the destination and then renames, and a rename
  replaces what is there: two creators that both looked before either renamed both returned `true`, and the later
  one replaced the earlier one's object — the opposite of "only if nothing is stored". The create now links the
  staged file into place there, which fails when the name exists and never replaces. It affects 0.37.0 and 0.38.0 on
  Linux and macOS, only when creators of the same key overlap; `SaveAsync`, the Azure Blob backend and Windows hosts
  were not affected. **A storage root on a volume that cannot hard-link** (some network and FAT-family mounts) now
  fails `TryCreateAsync` with an `IOException` that says so, instead of a create that can lose a race.

- 🔇 **`Iyu.Server.OData`: a `[Searchable]` declared on a virtual property was lost on an override that did not
  repeat it — and the read type was then searched across every string property.** The declaration was read with
  `PropertyInfo.IsDefined`, which ignores inheritance for properties; a read type whose declared properties were
  all such overrides counted as declaring nothing, and `$search` matched its memos and tokens again. The same
  lookup lost a `[Timestamp]` or `[ConcurrencyCheck]` declared on a virtual property, so `$metadata` advertised an
  overriding row version as writable (no `Core.Computed`). Both now honour the declaration on the overridden
  property. Nothing changes for a type that declares on the property it has.

- **`Iyu.MainServer`: an `ODataRoutePrefix` written as a path (`"/odata"`) served the route but lost its error
  bodies.** The OData routing drops the slashes; the check that decides which failures get an OData error object
  did not, so a path naming no set, an unsupported verb, and a policy's `401`/`403` under that route were answered
  with no body. The prefix is now stored without leading or trailing `/`, and every reader sees the same route.

- **`Iyu.FileServer`: on Windows, an object being downloaded could be neither replaced nor deleted.**
  `FileSystemAttachmentStorage` opened objects for reading without sharing delete, and replaced them with the
  runtime's move, which refuses on Windows while the destination is open: during a download, `SaveAsync` (a
  replacement upload) and `DeleteAsync` failed with `UnauthorizedAccessException` — and the failed replace left the
  `*.partial` file it had staged beside the object. Other systems did both. Now reads share delete, and on Windows
  10 and later a replace renames with POSIX semantics, as other systems do: the next reader gets the new bytes and
  the running download finishes the ones it opened. A volume that cannot rename that way (FAT-family, some network
  shares) falls back to the move, which still fails during a download there. A replace that fails for any reason
  leaves the object as it was and removes what it staged.

## [0.38.0] - 2026-10-11

**Packages affected:** `Iyu.Core`, `Iyu.FileServer`, `Iyu.MainServer`, `Iyu.Server.GraphQL`, `Iyu.Server.OData`

### Added

- **`Iyu.Server.OData`: `IyuSearch` — a list's `$search` rule for endpoints outside OData.** `CreateFilterAsync<TRead>(search,
  user)` returns the predicate the same search text selects on the read type (OData's `$search` grammar, the
  `[Searchable]` properties, one step into each searchable reference) and the references left out because the caller
  may not read their set. An export, a template download or a bulk action can now select «the rows the list shows»
  without a second search implementation. Registered by `AddIyuMainServer`. README «How far a read policy reaches».
- **`Iyu.Server.OData`: a set that is only read — `AddReadOnlySet<TRead>` and `IyuODataReadOnlyController<TRead>`.**
  A model with no table of its own (a view joining or aggregating other sets) is registered by its read type alone:
  no write type stands behind it. The read type implements the new `Iyu.Core.Entities.IKeyed` — a `Guid Id` and
  nothing else — so it does not inherit audit timestamps the view does not have. Reads behave as on any set (query
  options, paging, `$expand`, the entity's read policy); POST, PATCH and DELETE answer `405` `ReadOnlySet`, the set
  carries the Capabilities restrictions and every property but the key is `Computed` in `$metadata`. Until now such
  a model needed a placeholder write type and a pair restricted on every verb. README «A set that is only read».
- **`Iyu.Server.GraphQL`: `AddReadOnlySet<TRead>(queryName)` and `IsReadOnly(queryName)`** — the same model on the
  GraphQL surface (`options.GraphQL`): a query field read like a pair's (key-ordered cursor connection, projection,
  `Page`, the entity's read policy on the field and the type), no mutation prefix. A navigation to a keyed model no
  field serves is now kept out of the schema like one to an unserved entity — before, only `IyuEntity` targets were.
- **`Iyu.Core`: `IKeyed`.** `IyuEntity` implements it; nothing changes for existing entities.
- **`Iyu.MainServer`: sign-in through external providers — `AddIyuExternalSignIn`, `MapIyuExternalSignIn` and
  `IExternalLoginResolver`.** The framework now holds what a provider (OpenID Connect, OAuth) said about a person in a
  cookie scheme of its own (`IyuExternalSignInDefaults.AuthenticationScheme`, five minutes) — the default sign-in scheme,
  so a handler needs no `SignInScheme` — and maps `GET /api/auth/external/{provider}?returnUrl=…` (start) and
  `GET /api/auth/external/complete`. Completion asks the application's `IExternalLoginResolver` which local account the
  external identity is (`ExternalLogin`: provider, the person's identifier there, everything it sent), opens that
  account's session through `UserSessionService`, discards the provider's answer, and returns to `returnUrl` (a path on
  the application only). Linking and provisioning stay the application's, in the resolver. A host that turns this on
  without a resolver is refused at startup. With it on, a `HttpContext.SignInAsync(principal)` that names no scheme
  lands in the external cookie, not the session; a `SignOutAsync()` that names none still ends the session. README
  «External OIDC / AD federation» is rewritten on it; the hand-written completion endpoint the earlier recipe showed
  still works.
- **`Iyu.MainServer`: `UserSessionService.SignOutAsync(http, properties?)` and `POST /api/auth/sign-out?returnUrl=…`
  (mapped by `MapIyuExternalSignIn`).** The session cookie ends; a session opened through a provider whose handler can
  sign out (OpenID Connect's RP-initiated logout) also sends the browser to the provider's end-session endpoint, with
  the identity token the provider issued as `id_token_hint` when the handler keeps its tokens (`SaveTokens`), and from
  there back to `returnUrl` (local only). The session records the provider that opened it, and keeps across re-issue.
- **`Iyu.MainServer`: `UserCredentialService.VerifyAsync(username, password)` — the local password check.** It finds
  the account (`IUserCredentialStore.FindUserByUsernameAsync`), verifies the password against `IUser.PasswordHash` with the
  registered `IPasswordHasher<IUser>`, and refuses an inactive account, returning `CredentialCheck`: the account, why
  it failed (`CredentialFailure`: `UnknownUser`, `WrongPassword`, `Inactive`, `UnreadableHash`), and — when the
  stored hash was made with older settings — the same password hashed with the current ones to store instead. Every
  check costs one hash verification, unknown names included, and the password is verified before the account's state
  is read, so neither which names are accounts nor which accounts are inactive shows in response time.
  `AddIyuUserCredentials()` turns it on (below), and registers ASP.NET Core Identity's `PasswordHasher<IUser>` unless
  the host registered a hasher of its own — a dependency already in the shared framework, no new package. An
  application moving its own password check onto this one keeps signing people in only if its stored hashes are in
  that hasher's format; for any other, register an `IPasswordHasher<IUser>` that reads them.
  `IUserCredentialStore.FindUserByUsernameAsync` states that it returns inactive accounts too. README's sign-in recipes use it in place of the `VerifyPassword` they left to
  the application.
- **`Iyu.MainServer`: a permission code can count as holding others — `AddIyuIdentity(…, permissionImplications:)`.**
  `new PermissionImplication("orders.write", "orders.read")` lets whoever holds `orders.write` satisfy the
  `orders.read` policy without being given `orders.read` as well; implication is transitive. Until now the catalog was
  a flat list, one policy per code met by that code alone, so «the wider permission covers the narrower one» was
  either the same pair assigned to every role forever or a policy re-registered over the framework's. The declaration
  also reaches delegation: an owner may give a service client a code they hold only through implication, and a
  client's token may be narrowed (`scope`) to one. What is issued is not expanded — sessions and tokens carry the codes
  they were given; the policies know what those imply. `PermissionHierarchy` (registered as a singleton) answers the
  same questions for application code: `Expand(held)` for the full set a person may act under, `SatisfiedBy(code)`.
  A code the implications name outside the catalog, a code implying itself, and two codes implying each other are
  refused when `AddIyuIdentity` runs. README «Identity».

### Changed — identity

- 🔴 **`Iyu.MainServer`: each identity surface is turned on by its own call and asks for its own store.**
  `AddIyuIdentity` used to register every identity service at once, so a host that only opens cookie sessions still
  needed a service-client store and an account store — Development's container validation asked for both, and
  outside it the first use failed — while `UserAccessTokenService`, documented as needing nothing but the claims
  source, reached a store through the service-client token service. `AddIyuIdentity` is now the core (schemes,
  policies, the session and access-token services) and needs no store.
  - **`AddIyuServiceClients()`** turns on service clients: the `client_credentials` grant, the management endpoints
    `MapIyuIdentity` maps under `/api/service-clients`, and the check of issued tokens against the store. A host with
    service clients adds this call next to `AddIyuIdentity`.
  - **`AddIyuUserCredentials()`** turns on `UserCredentialService`. A host that checks passwords adds this call.
  - **`IIdentityStore` is gone.** Its service-client members (`FindServiceClientByClientIdAsync`,
    `GetServiceClientPermissionsAsync`, `TouchServiceClientAsync`, `ListServiceClientsByOwnerAsync`) move to
    **`IServiceClientStore`**, which is now the service-client surface's only port; `FindUserByUsernameAsync` moves to
    the new **`IUserCredentialStore`**. A store class that implemented both interfaces drops `IIdentityStore` from its
    list and registers as `IServiceClientStore` alone; the username lookup implements `IUserCredentialStore` (the
    same class can). A host that checks no passwords drops it.
  - **`GetUserPermissionsAsync` is gone too: what a client's owner holds is what `IUserClaimsSource` answers for
    them** — asked by the owner's id as a GUID string, when a client is issued or re-scoped, when it obtains a token,
    and while its tokens are checked. It was a second answer to the question the claims source already answers for
    the owner's own session, and the two could differ. Delete the method; the claims source must answer for any
    account that owns clients. 🔇 An owner the source refuses (`null` — deactivated) now leaves their clients
    nothing: `client_credentials` answers `invalid_client` (the log names the cause), tokens already issued are
    refused at their next check, and a request to issue or re-scope exceeds the owner. Before, a deactivated
    person's clients kept every permission the store still listed for them.
  - **`IdentityTokenService` is renamed `ServiceClientTokenService`** — it issues the `client_credentials` grant and
    nothing else. 🔇 The operator log category for rejected client credentials moves with it, to
    `Iyu.MainServer.Identity.ServiceClientTokenService`; a log filter on the old name stops matching.
  - **Constructors** (only code that constructs these outside DI notices): `ServiceClientService(store, claimsSource,
    options, clock, hierarchy)` and `ServiceClientTokenService(store, claimsSource, options, clock, hierarchy, logger)`
    take the one `IServiceClientStore` and ask the claims source about owners; `UserAccessTokenService(claimsSource, options, clock, logger)`
    no longer takes the service-client token service; `IdentityEndpointHandlers.TokenAsync(request, clients, ct,
    users?)` takes a nullable `ServiceClientTokenService`.
  - 🔇 **Without `AddIyuServiceClients`**, `grant_type=client_credentials` answers `unsupported_grant_type`, the
    management endpoints are not mapped (404), and a bearer token carrying a service-client stamp is refused. A host
    that registers `IServiceClientStore` or `IUserCredentialStore` without turning its surface on is refused at
    startup, with the call to add in the message — so the upgrade cannot leave machine integrations failing quietly.
  - README `## Identity` and the identity guide open with the table of surfaces, calls and stores.

- **`Iyu.MainServer`: `PermissionScope.Effective` and `Exceeding` take the `PermissionHierarchy`**, and so do the
  constructors of `ServiceClientTokenService` and `ServiceClientService` — the owner's set they compare against is the
  owner's codes and everything those imply. Code that resolves the services from DI is unaffected; code that
  constructs them or calls `PermissionScope` passes `PermissionHierarchy.Flat` for the behavior it had.

- 🔴 **`Iyu.MainServer`: a person's session is assembled by the framework, from one claims source.** Until now the
  cookie session was whatever `ClaimsPrincipal` the application's sign-in endpoint built by hand, while an access token
  from `UserTokenService` was assembled from a port — so the two could describe one person differently, and a cookie
  principal missing the permission claims gave every person 403 while service clients worked.
  - **`IUserTokenClaimsSource` is renamed `IUserClaimsSource`** (same method) — it is no longer a refresh-token port.
    Rename the implementation's interface and its registration.
  - **Every host registers it.** `AddIyuIdentity` needs it whether or not refresh tokens are on; a host without one is
    refused at startup, with the registration to add in the message. An application that signs no person in registers
    one that answers `null`.
  - **New `UserSessionService.SignInAsync(http, subject)`** opens the session cookie with what the source answers, and
    returns `false` — signing nobody in — when it answers `null`. Replace a hand-built principal +
    `HttpContext.SignInAsync(...)` with this call; the permission claims the endpoint used to add come from the source.
  - 🔇 **The identifier is written by the framework, from the subject**: `ClaimTypes.NameIdentifier` in the cookie, `sub`
    in the access token `UserTokenService` issues. A token whose source answered no identifier now carries `sub`; a
    source that answers the same identifier is unaffected (it is written once). 🔇 A source that answers an identifier
    naming someone other than the subject asked about now fails the sign-in with an `InvalidOperationException` instead
    of issuing that token.
  - **New `IyuIdentityClaims.FindSubject(principal)`** reads the identifier on either form of session.
  - 🔇 **A cookie session is re-read from the source while it lives** — every
    `IdentityTokenOptions.SessionRevalidationInterval` (new; default five minutes, `TimeSpan.Zero` on every request).
    A person the source now refuses is signed out at their next request after the interval, and a narrowed
    permission set replaces the cookie's. Before, a deactivation or a withdrawn permission reached a person's access
    token at its next refresh and never reached their cookie.
  - 🔇 **A session cookie signed in by hand is re-assembled from the source the first time it is presented**, by the
    identifier it carries (`ClaimTypes.NameIdentifier` or `sub`). Sessions open at the moment of the upgrade continue
    when the source answers for that identifier, with the source's claims in place of the hand-built ones; **a cookie
    whose principal carries neither identifier claim is signed out** — an endpoint that wrote the account under
    another claim type moves to `UserSessionService.SignInAsync`. A host with `AllowExternalIdentityAsSession` leaves
    such cookies as they are.
  - **New `UserAccessTokenService.IssueAsync(subject, lifetime?)`** issues a person's access token without a refresh
    token, assembled from the source like the cookie (`sub` from the subject); `Ok = false` with `invalid_grant` when
    the source refuses the subject. Registered by `AddIyuIdentity` — no refresh-token store needed. The lifetime
    argument defaults to `UserAccessTokenLifetime`, then `Lifetime`. `UserTokenService` issues its access half through
    it, so the two cannot differ (its constructor takes `UserAccessTokenService` in place of the token service
    and `IUserClaimsSource` — only code that constructs it outside DI notices).
  - **`IdentityTokenService.IssueUserToken` is gone.** It signed whatever claims the caller assembled, and a
    bearer token is not re-read while it lives — so a hand-assembled token kept the permissions its caller wrote for
    its whole lifetime. Replace `IssueUserToken(claims, lifetimeOverride)` with
    `UserAccessTokenService.IssueAsync(subject, lifetime)`: the permission claims the call site used to add come from
    the source, and a subject the source refuses gets no token.
  - README `## Identity` — «What the framework does own is the step after», and the cookie, bearer-token and
    refresh-token recipes.

### Fixed

- **`Iyu.MainServer`: a host where an external sign-in handler would sign into the session cookie is refused at
  startup, and the README recipe no longer composes one.** `AddIyuIdentity` makes the session cookie the default
  scheme, and a remote handler (`AddOpenIdConnect`, `AddOAuth`, …) with no `SignInScheme` named stores the identity it
  receives there. The provider's identity then is the session: anyone the provider authenticates is signed in with or
  without a local account, and a claim it sends under the permission claim type satisfies the permission policies.
  The README's «External OIDC / AD federation» recipe was written that way. It now gives the handler a scheme of its
  own and opens the session in a completion step that resolved the account. **If you followed the earlier recipe**,
  add `.AddCookie("external")`, set `opts.SignInScheme = "external"`, read the external identity with
  `AuthenticateAsync("external")` in an `AllowAnonymous` completion endpoint, and sign that scheme out after signing
  the session in — until then the host will not start and says which handler. An application that means the
  provider's identity to be its session sets the new `IdentityTokenOptions.AllowExternalIdentityAsSession`. Security
  fix — it matters to any deployment that added an external sign-in handler.

### Changed

- 🔇 **`Iyu.MainServer`: an unhandled exception and an unclassified write conflict under the OData route are answered
  as OData errors.** Every refusal on `/$data` was already `{"error":{"code","message"}}`, but the two failures that
  went through the exception handler — a `500`, and the `409` for a `DbUpdateException` — came back as
  `application/problem+json`, so a client branching on `error.code` found no code on exactly those two. They now read
  `{"error":{"code":"InternalServerError"|"Conflict","message":…,"innererror":{"traceId":…}}}` with the route's
  `Content-Type` and `OData-Version`; the status codes are unchanged and the exception is still not described. The rule
  is the route: any `ProblemDetails` written for a request under it takes this shape, so an exception handler of your
  own keeps classifying and its answer comes out in the route's format — a string `code` extension becomes
  `error.code`. Outside the route nothing changes. **If a client of `/$data` parsed `title`/`status` from these two
  responses**, read `error.code` and `error.message` instead. An `IProblemDetailsWriter` of your own registered before
  `AddIyuMainServer` is still asked first. The failures that had no body on the route at all — a set policy's `401`
  and `403`, a path that names no set (`404`), a verb nothing on the path answers (`405`) — now carry the same error
  object (`UseIyuMainServer` enables status-code pages for the route only; headers such as `WWW-Authenticate` are
  untouched). `ODataErrorCodes` gains `Conflict`, `InternalServerError`, `Unauthorized`, `Forbidden`, `NotFound` and
  `MethodNotAllowed`.
- 🔇 **`Iyu.Server.OData`: `$metadata` marks every property an update cannot store as `Org.OData.Core.V1.Computed`.**
  Until now only a property named to `ExcludeFromWrite` carried the term. A property the read type has and the write
  type does not — what a view derives: a lookup, a rollup, a computed column — was refused by `PATCH`
  (`UnwritableProperty`) and yet read as an ordinary writable property in the metadata; so did `CreatedAt`, `UpdatedAt`
  and a row version. The metadata and the update path now ask one rule, so a client that reads `$metadata` to decide
  what to offer for editing sees exactly what an update would refuse. The key is not marked (a create may supply it).
  Nothing about what a write stores or refuses changes — only the metadata document: every entity type gains the term
  on `CreatedAt` and `UpdatedAt`, plus one per derived property and row version. A client that hid or disabled
  `Computed` properties will now do so for these as well, which is the point; one that compared the document byte for
  byte will see the difference.
- **`Iyu.MainServer`: the `$search` reference allowance is decided by `IyuSearch`.** The `$expand` authorization filter
  asks `IyuSearch.AllowedNavigationsAsync` which searchable references the caller may search, so a list and an
  endpoint outside OData cannot disagree. No behaviour change.

### Dependencies

No behaviour change. The minimum versions these packages require move to the current releases:
`Azure.Storage.Blobs` 12.30.1 (`Iyu.FileServer`) · `HotChocolate.AspNetCore`, `.Authorization` and
`.Data.EntityFramework` 16.6.8 (`Iyu.Server.GraphQL`).

## [0.37.0] - 2026-10-09

**Packages affected:** `Iyu.Core`, `Iyu.FileServer`, `Iyu.MainServer`, `Iyu.MainServer.GraphQL` (new), `Iyu.Server.GraphQL`, `Iyu.Server.OData`

### Fixed

- 🔇 **`Iyu.MainServer`: `expand=` without the dollar sign bypassed the `$expand` read-policy check.** The check that
  applies each reached set's read policy read only the literal `$expand` parameter, while the query pipeline also
  applies the option spelled `expand` (and in any letter case). `?expand=Secret` therefore returned a protected set's
  rows inline to a caller the same request with `$expand` refused. The check now reads the option under every spelling
  the pipeline accepts. Security fix — upgrade if any set carries a read policy.
- **`Iyu.MainServer`: a host whose cookie sessions would end with its container is refused at startup.**
  `AddIyuIdentity` turns on cookie sessions, sealed by Data Protection keys; with no key repository configured,
  a container keeps them inside itself and every redeploy signs every web user out — and the host started anyway,
  with two warning lines. Outside Development, in a container (`DOTNET_RUNNING_IN_CONTAINER`), with no repository,
  startup now fails with an `OptionsValidationException` naming the fix (`PersistKeysToDbContext`,
  `PersistKeysToFileSystem` on a volume). **Upgrading a containerized host without a persisted key ring stops
  it from starting** — persist the ring, or set `IdentityTokenOptions.AllowContainerLocalKeyRing` to keep the old
  behaviour knowingly. README «Identity».

- 🔇 **`Iyu.FileServer`: a failed overwrite deleted the stored object.** The filesystem backend wrote into the
  object's own file and, when the write failed part-way (too large, cancelled, the connection dropped), deleted
  that file — so a cut-off upload over an existing key destroyed what was stored there, and a reader during a
  write saw a half-written file. It now writes beside the object and moves the result into place; a failed
  write leaves the object as it was. README «File gateway».

### Changed

- 🔴 **An entity's authorization is declared once, and every surface enforces it — the per-surface declarations
  are gone.** `options.Authorize<TRead>(read:, write:, delete:)` (`Iyu.MainServer`) replaces
  `options.ODataModel.RestrictPolicy(setName, …)`, `options.GraphQL.Restrict(queryName, …)` and
  `AddEntityPair(…, authorizePolicy:)` on GraphQL: the OData set enforces read/write/delete, the GraphQL query field
  enforces read. Declared per surface, a second surface was a second place to forget a policy, and the forgotten one
  stayed open under the fallback policy. Migration — one line per entity, keyed by its read type:

  ```csharp
  // before
  options.ODataModel.RestrictPolicy("Orders", readPolicy: "orders.read", writePolicy: "orders.write");
  options.GraphQL.Restrict("orders", "orders.read");
  // after
  options.Authorize<OrderExt>(read: "orders.read", write: "orders.write");
  ```

  A declaration for a type no surface serves, or a second one for the same type, stops the host at startup.
  `options.Authorize(Type readType, …)` takes the read type at run time — for a loop over a generated map of read
  types to policies.
  `IAuthorizationSurfaceReport` is unchanged and reports what the declarations attached. Optional surfaces receive
  the declarations through `IIyuMainServerSurface.ConfigureServices(services, options)` and say which types they
  serve through `Serves(Type)`. README «Per-entity authorization».
- **`Iyu.MainServer` no longer brings GraphQL; `Iyu.MainServer.GraphQL` does.** The composite host referenced the
  GraphQL surface unconditionally, so a host that serves only OData shipped HotChocolate and the IDE package it
  depends on (`ChilliCream.Nitro.App`, ChilliCream License 1.0 — not OSI, with a notice obligation). A host that
  serves GraphQL now adds `PackageReference Include="Iyu.MainServer.GraphQL"`; `options.GraphQL` is an extension
  property in the `Iyu.MainServer` namespace, so registration code — hand-written or generated — compiles
  unchanged. Without the package it fails to compile with `CS1061` on `GraphQL`. The property is a C# 14 extension
  member — the default language version on .NET 10; a project that pins an older `LangVersion` raises it. A host that serves only OData
  changes nothing and loses the dependency. Optional surfaces join through `IIyuMainServerSurface` /
  `IyuMainServerOptions.Surface<T>()`. README «Minimum consumer».
- **`Iyu.Core`: `IAttachmentStorage` gains `TryCreateAsync`.** A backend you implement yourself must add it
  (write only if nothing is stored at the key; return `false`, writing nothing, otherwise — atomically). The two
  built-in backends implement it.

### Added

- 🔇 **`Iyu.Server.OData`: `$search` follows a `[Searchable]` reference one step.** A reference navigation on a read
  type marked `[Searchable]` makes a search match the referenced type's searched text as well, so a list shown with its
  reference's name is found by that name. A reference to a type no set serves is not searched; one whose set the
  caller may not read is left out of that request's search, and the response names it in `Iyu-Search-Excluded`
  (`Iyu.MainServer`). The search binder's constructor now takes the pair registry and the request accessor — a host
  built with `AddIyuMainServer` wires both. README «How far a read policy reaches».
- **`Iyu.Core`: `IAttachmentStorage.TryCreateAsync` — write an object once.** Of concurrent writers for one key,
  exactly one gets `true`; the rest write nothing. Filesystem: a no-replace move; Azure Blob: `If-None-Match: *`.
- **`Iyu.Core`: `IAttachmentStorage.OpenLocalFileAsync` — an object as a file path** for tools that open paths.
  A default implementation copies to a temporary file deleted on dispose, so every backend has it; the filesystem
  backend hands out the stored file itself. `LocalAttachmentFile` is the disposable handle. README «File gateway».

- 🔇 **`Iyu.Server.OData`: every `details[]` entry of a refusal carries a `code`.** One `InvalidBody` covers two
  causes — a value that could not be read as its type (the framework's sentence) and a value a model rule
  refuses (the model's message) — and the entries could only be told apart by their text. Entries now carry
  `Unconvertible` or `ValidationFailed`; a refusal with one cause carries that cause on each entry
  (`UnknownProperty`, `UnwritableProperty`, `SharedKeyRequired`). The closed set is `ODataErrorDetailCodes`.
  Additive — the refusal's own `code`, `message`, and each entry's `target` and `message` are unchanged.
  README «Error responses».

## [0.36.0] - 2026-10-04

**Packages affected:** `Iyu.Server.OData`, `Iyu.Server.GraphQL`, `Iyu.MainServer`

### Fixed

- 🔇 **`Iyu.Server.OData`: a read type's navigation to a type no entity set serves exposed that type's rows
  through `$expand`.** The model builder follows navigation properties on its own, so a registered read type
  pointing at a model the application never registered (kept off the API) pulled that model into the EDM:
  `$metadata` described it, and `$expand` returned its rows with no read policy applied — there was no set
  to declare one on. Such navigations, and the types only they reached, are now left out of the model;
  `$expand` naming one is `400` like any unknown property. Navigations to registered types are unchanged
  (bound to their set, its read policy applied by the `$expand` check). The CLR property stays —
  application code still traverses it. README «OData — every set an `$expand` reaches is checked».
- 🔇 **`Iyu.Server.GraphQL`: the same navigations were fields of the schema**, and the target an object type
  introspection described. Fields whose type is an entity no query field exposes are now left out, and with
  them the type. Navigations to exposed types stay.
- **`Iyu.MainServer`: the `$expand` check now refuses an expand that reaches no registered set** (`400`)
  instead of passing it as if the set were open. With the model fix above it is not reachable; it keeps
  "no set" from ever meaning "no policy".

### Added

- **`Iyu.MainServer`: `IdentityTokenOptions.RefreshTokenReuseInterval` — a retried refresh whose response was
  lost no longer has to sign the person out.** Within the interval after a refresh token is exchanged, the
  same token presented again gets a new pair, and the pair the lost response carried is retired (one live
  refresh token per sign-in). Outside it, or once that pair has been used, a second presentation revokes the
  sign-in as before. Default `TimeSpan.Zero`: strict rotation, unchanged. Negative values are refused where
  they are set. README «Refresh tokens».

### Changed

- 🔇 **`Iyu.Server.GraphQL`: a navigation in a selection now resolves.** Query fields used to hand
  HotChocolate the set as it was, with nothing that loads related rows, so every navigation field answered
  `null` — for an authorized caller too. Each query field now projects its selection onto the query
  (`UseProjection`): requested columns only, and a navigation is loaded by the same query (`null` when the
  reference is empty). The read policy on the navigation's type (see «GraphQL — the policy is on the object
  type») refuses a caller without it at that field's path. Registers `AddProjections()` on the schema when
  any query field exists. README «GraphQL navigations resolve».
- **`Iyu.MainServer`: refresh-token stores record lineage.** `RefreshTokenRecord` gains `ParentId` (the token a
  token was issued in exchange for; `null` for a sign-in's first), and `IRefreshTokenStore` gains
  `FindLatestChildAsync(Guid parentId, CancellationToken)` — the newest token with that parent. **Migration:**
  add a nullable `ParentId` column (indexed), persist the record's value on insert and return it on read,
  and implement the method. A store that implements the method but does not persist `ParentId` behaves as before
  with the interval at zero, and turns every retry into a reuse once it is set — persist it before turning
  the interval on.

## [0.35.1] - 2026-10-04

**Packages affected:** `Iyu.Server.OData`

### Fixed

- 🔇 **`Iyu.Server.OData`: `If-Match` on a set whose row version is a `uint` failed with `500`.** EF maps
  PostgreSQL's `xmin` row version to `[Timestamp] uint`; OData publishes it as a 64-bit integer, and the
  comparison behind `If-Match` then put a `uint` property against a `long` value — an expression .NET
  refuses to build. A `PATCH` or `DELETE` naming the current version is now applied and one naming an
  older version is refused with `412`, as for a `byte[]` row version. Sets without `If-Match`, and
  `byte[]` or `[ConcurrencyCheck]` tokens, behave as before. An `If-Match` whose value the version's type
  cannot hold (negative, or past `uint.MaxValue`) is a precondition that fails — `412`, not `500`. README «Optimistic concurrency» also states
  that ETags are an OData-surface feature — the GraphQL endpoint carries none.

## [0.35.0] - 2026-10-01

**Packages affected:** `Iyu.MainServer`, `Iyu.Server.OData`

### Fixed

- 🔇 **`Iyu.Server.OData`: a `PATCH` or `DELETE` that sends `If-Match` is refused with `412`
  (`PreconditionFailed`) when the row has changed since that version.** A set whose read type has a
  concurrency property already answered every entity with `@odata.etag`, but the generic write actions
  ignored `If-Match`: a client writing from a stale copy overwrote the newer row and got `204`. Requests
  without `If-Match`, `If-Match: *`, and sets without a concurrency property behave as before. A read by
  key now also sends the `ETag` header. New code in `ODataErrorCodes`; README «Optimistic concurrency».
  A concurrency token in a `POST` or `PATCH` body is never stored: alongside other changes it is
  dropped, alone it is `400` `UnwritableProperty` — the version goes in `If-Match`. Before, the body's
  value was copied to the write entity, letting a client choose the version its next conditional write
  would be checked against (and failing with a database error on a SQL Server `rowversion` column).

- **`Iyu.MainServer`: an app that does not use refresh tokens failed to start under 0.34.0 wherever
  service-provider validation is on (Development by default).** `AddIyuIdentity` registered
  `UserTokenService` unconditionally, and its constructor needs `IRefreshTokenStore` — so validation
  refused the container for apps that registered neither port, contrary to 0.34.0's own note that nothing
  changes without them. Refresh tokens are now turned on explicitly, and `AddIyuIdentity` alone requires
  neither port.

### Changed

- 🔴 🔇 **`Iyu.MainServer`: refresh tokens are turned on by `services.AddIyuRefreshTokens()`, not by
  registering the two ports.** The app still registers `IRefreshTokenStore` and `IUserTokenClaimsSource`,
  with the lifetimes its storage needs. An app on 0.34.0 that registered them must add the call: without
  it, `grant_type=refresh_token` answers `unsupported_grant_type` and `UserTokenService` is not in the
  container. With the call and a port missing, validation names the port at startup (otherwise the first
  resolution does) — the 0.34.0 message thrown by the token endpoint is gone.

## [0.34.0] - 2026-09-28

**Packages affected:** `Iyu.MainServer`, `Iyu.Server.OData`, `Iyu.VaultAi`

### Added

- **`Iyu.MainServer`: refresh tokens for people — short access tokens with rotating refresh tokens.**
  `IssueUserToken` could only sign one access token, so a native or desktop client that must not ask its
  user to sign in every hour got a long-lived token instead: nothing could take it back, and a narrowed
  permission set reached it only when it expired. `UserTokenService` issues an access token with a refresh
  token (`IssueAsync(subject)`) and exchanges a refresh token for the next pair (`RefreshAsync`, and
  `grant_type=refresh_token` on `POST /api/auth/token`, RFC 6749 §6).
  - Each refresh token is accepted once; presenting it again revokes every token of that sign-in (RFC 9700
    §4.14.2). `RevokeAsync(refreshToken)` ends one sign-in, `RevokeAllAsync(subject)` all of a person's.
  - Every refresh asks the app again for the person's claims (`IUserTokenClaimsSource` — `null` refuses),
    so deactivation and narrowed permissions reach the next access token.
  - Turned on by registering `IRefreshTokenStore` and `IUserTokenClaimsSource`, both implemented by the app;
    the store keeps only a hash of each token. Lifetimes: `IdentityTokenOptions.RefreshTokenLifetime`
    (30 days, renewed at each refresh) and `UserAccessTokenLifetime` (a person's access token, apart from
    service-client tokens; unset, `Lifetime`). Without the two ports, the endpoint answers the new grant with
    `unsupported_grant_type` and nothing else changes; with only one, a refresh request throws, naming the
    missing one.

### Fixed

- **`Iyu.VaultAi`: a report generation started by hand that fails leaves a marker, as a scheduled one does.**
  🔇 no build-time signal. `GET …/{folder}/new` answers 202 and generates in the background; a failure there
  went only to the run log, so the report list showed nothing and the caller had to notice that no report
  arrived. It now writes the same failure marker a failed scheduled run writes — counted in the same run of
  consecutive failures and skipped as «previous report» context — under `{yyyyMMdd-HHmmss}-manual-failed.md`,
  a name the scheduler never takes for a slot, so the marker cannot make it skip that minute's report.
- **`Iyu.Server.OData`: `$apply` results write an enum property's declared wire value.** 🔇 no build-time
  signal. An entity read writes an enum member by its `[EnumMember(Value = ...)]` name (`print_order`); a
  `groupby` over the same property wrote the CLR member name (`PrintOrder`), so a label table keyed on one did
  not match the other, and a grouped value sent back in `$filter` was rejected as an unknown enumeration
  constant. `groupby` and `aggregate` results — including a `groupby` over a navigation path — now write the
  same value an entity read does. The cause is in `Microsoft.AspNetCore.OData` (dynamic-type results bypass
  the enum member map, unchanged through 9.5.0); `IyuODataResourceSerializer` absorbs it until that changes.
  - Behaviour change for a client that already normalized grouped enum values from the CLR name — that step
    now receives the declared value.

## [0.33.0] - 2026-09-28

**Packages affected:** `Iyu.Core`, `Iyu.Data`, `Iyu.DocConvert`, `Iyu.MainServer`, `Iyu.Report`, `Iyu.Server.GraphQL`, `Iyu.Server.OData`, `Iyu.VaultAi`

### Added

- **`Iyu.Core`: `[Searchable]`, and `$search` follows it.** 🔇 no build-time signal. The model language's
  `@searchable` declares which fields free-text search is meant for, but nothing carried it to the runtime:
  `$search` matched every string property of the read type — notes, share tokens and identification numbers
  included, so a search for a customer name returned rows whose note mentioned it. A type that marks
  properties `[Searchable]` (in `Iyu.Core.Attributes`) is now searched across those only; **a type that marks
  none is searched across every string property, as before.** Declarations on base types count. A declaration
  on a non-string property narrows the search but is not itself searched.
  - Behaviour change for any read type that already carries `[Searchable]` — once a generator emits it from
    `@searchable`, check that every field you expect search to reach is declared.
- **`Iyu.MainServer`: `IIyuAuthorizationFailureFeature` names the policy a refused `$expand` failed.** The
  `$expand` authorization check refuses a request because of a set the request *reaches*, while the endpoint's
  own authorization metadata names the *addressed* set's policy — one the caller may already hold. A host that
  words its 401/403 from that metadata told the caller to acquire a permission it had. The check now sets
  `HttpContext.Features.Get<IIyuAuthorizationFailureFeature>()` (`Policy`, `EntitySet`) before refusing; the
  refusal itself is unchanged (`ForbidResult` / `ChallengeResult`, through the authentication scheme).
- **`Iyu.MainServer`: `POST /api/auth/token` accepts the request shapes of RFC 6749 §4.4 (client
  credentials).** Standard OAuth2 clients — token managers, HTTP connectors with a "client credentials"
  setting — send an `application/x-www-form-urlencoded` body (`grant_type`, `client_id`, `client_secret`,
  `scope`) or authenticate with HTTP Basic, and the endpoint used to bind a JSON body only, so none of them
  could obtain a token. Both shapes are now read; the JSON body is still accepted but is not a standard shape.
  - `scope` (optional, space-delimited): a subset of the client's permissions narrows the token to it; a code
    outside them is `invalid_scope`. `IdentityTokenService.IssueClientCredentialsAsync` gains an overload taking it.
  - Every token response carries `Cache-Control: no-store` (§5.1).

### Changed

- **`Iyu.Server.OData`: a write body value that cannot be converted to its property's type is refused with
  the property.** 🔇 no build-time signal. The `InvalidBody` answer said only *"The value could not be
  converted to its expected type."*, with no `target` — a caller had to drop fields one at a time to find the
  one at fault. Each such value is now a `details[]` entry whose `target` is the property path (`Seq`,
  `Address.Zip`, the same form `UnknownProperty` uses) and whose message names the declared type — *"The
  value could not be converted to Int32."*, *"The value is not a member of OrderStatus."* The value that was
  sent and the reader's own message are still not echoed.
  - The body is compared against the entity set's type after the bind has failed, and only values whose JSON
    form cannot be the declared type are reported. When none is found, the answer is the generic one as before.
  - The reader's exception is now logged at `Warning` with the method and entity set, so the cause stays
    recoverable on the server.

- **`Iyu.MainServer`: token endpoint errors follow RFC 6749 §5.2.** 🔇 no build-time signal. A credential that
  does not authenticate was a bare `401`; it is now `{ "error": "invalid_client" }` — `401` with
  `WWW-Authenticate: Basic` when the credentials came in a Basic header, `400` when they came in the body
  (form or JSON). A missing `grant_type` is `invalid_request` (was `unsupported_grant_type`). Credentials in
  both the header and the body are `invalid_request`.

### Fixed

- **`Iyu.MainServer`: revoking, rotating or re-scoping a service client now ends the access tokens already
  issued to it.** 🔇 no build-time signal. Those three operations used to act only on the next issuance —
  a token obtained before a revocation stayed valid for the rest of its lifetime (one hour by default),
  which is exactly the window a leaked credential is revoked to close. Service-client tokens now carry a
  keyed fingerprint of the client's secret and effective permissions (claim `sc_stamp`), and the bearer
  handler checks it against the store: a revoked, expired, rotated or re-scoped client's earlier tokens
  answer **401**. A successful check is reused for `IdentityTokenOptions.ServiceClientValidationWindow`
  (default 30 seconds — the longest a change takes to reach a token in use); `TimeSpan.Zero` checks every
  request. `IdentityTokenOptions.ValidateServiceClientTokens = false` restores the previous behaviour.
  - Clients re-authenticate after a rotation or permission change; standard client-credentials token
    managers do this on a 401.
  - Tokens issued by an earlier version carry no fingerprint and are not checked; they expire on their own.
  - The check is registered as the JWT bearer `OnTokenValidated` event. A host that replaces
    `JwtBearerOptions.Events` wholesale removes it — add to the existing events instead.
  - Tokens a consuming app signs for a person through `IssueUserToken` carry no fingerprint and are
    unaffected.

- **`Iyu.VaultAi`: a failed report generation no longer answers with an exception's own message.** 🔇 no
  build-time signal. The generate endpoint returned the message of any `FileNotFoundException` (404) or
  `InvalidOperationException` (502) it caught, whatever raised it — text that can name a server path or
  carry an upstream service's response body. It now answers `{ "error", "code" }`: its own failures keep
  their text with a stable code — `prompt_missing` (404), `generation_failed` (502), `report_busy` (409) —
  and anything else is `unexpected_error` (500, previously 502 or 404) with a fixed message, the details
  going to the log. The scheduler's failure marker, which the reports UI serves, follows the same rule.

### Dependencies

No behaviour change. The minimum versions these packages require move to the current patch releases:
`Microsoft.EntityFrameworkCore` and `.Relational`, `Microsoft.AspNetCore.Authentication.JwtBearer`,
`Microsoft.Extensions.Http`, `.DependencyInjection.Abstractions` and `.Logging.Abstractions` 10.0.12 ·
`HotChocolate.AspNetCore`, `.Authorization` and `.Data.EntityFramework` 16.6.7 ·
`System.IdentityModel.Tokens.Jwt` 8.23.0.

## [0.32.0] - 2026-09-25

**Packages affected:** `Iyu.Server.OData`, `Iyu.MainServer`

🔴 **Two breaking changes**, both 🔇 no build-time signal — the body of every refusal the generic OData
controller makes, and the namespace the OData model is published under.

### Every refusal of the generic OData controller carries a named code

A caller handling `/$data` errors had to parse several shapes: an OData error with an empty
`error.code` for most refusals, the same with `"409"` as the code for a shared-key conflict, an
OData primitive value (`{"@odata.context":"…#Edm.String","value":"…"}`) for a verb the set does not
accept, a bare string for an `$expand` it could not interpret, and no body at all for a key that
names no row or a request without a body.

- **Breaking — 🔇 no build-time signal:** each of these now answers
  `{"error":{"code":"<code>","message":"…"}}`, and `code` is one of `ODataErrorCodes`:

  | Status | `error.code` | When |
  |---|---|---|
  | `400` | `InvalidBody` | the body could not be read, or a value fails the model's rules (`details[]` name each property in `target`) |
  | `400` | `UnknownProperty` | the body names a property the set's type does not declare — `details[]` name each one in `target` (was `InvalidBody`-shaped with a generic message and no name) |
  | `400` | `UnwritableProperty` | every property a `PATCH` sent is one the write side does not accept |
  | `400` | `InvalidBody` | the request has no body (was `400` with no body) |
  | `400` | `InvalidQuery` | a query option cannot be applied — an unknown property, a malformed literal, a limit exceeded (code was empty), or an `$expand` this server cannot interpret (was a string) |
  | `400` | `SharedKeyRequired` | a set that shares its key was posted to without a key |
  | `404` | `KeyNotFound` | `GET`, `PATCH` or `DELETE` by a key that names no row (was `404` with no body) |
  | `405` | `ReadOnlySet` | the set is registered read-only for this verb (was a primitive value) |
  | `409` | `SharedKeyPrincipalMissing` | a shared-key row names a principal that does not exist (code was `"409"`) |
  | `409` | `SharedKeyRowExists` | the principal already has its one shared-key row (code was `"409"`) |

- The two query-layer answers come from `IyuEnableQueryAttribute`, which the generic `Get` actions now
  carry in place of `[EnableQuery]` — every option of the stock attribute applies unchanged. A
  controller that overrides `Get` with `[EnableQuery]` of its own keeps the stock answers; put
  `[IyuEnableQuery]` on the override to keep these.
- A subclass test that expected `BadRequestObjectResult` with a `SerializableError` from `Post`/`Patch`,
  or `NotFoundResult` from `Patch`/`Delete`, now receives an `ObjectResult` whose value is an `ODataError`.
- **An undeclared property is named.** A body carrying a name the set's type does not declare was
  refused with *"The value could not be converted to its expected type."* and nothing else, so a caller
  found the offending name by removing fields one at a time. It is now `UnknownProperty` with one
  `details[]` entry per undeclared name — every one in the body, including inside a nested value
  (`Survey.Grde`), not only the first the reader stopped at. Names are matched without regard to case,
  as the reader binds them; the EDM type's name is still not disclosed.
- **A body that did not bind is one error, not two.** The failed bind leaves the body parameter null,
  and MVC's implicit `[Required]` for it added *"The body field is required."* (`delta` for `PATCH`)
  beside the real error — for a request that did carry a body. It is no longer reported when another
  error explains the failure. A check that matched either message loses its anchor; branch on `code`.

### An `$expand` in another case is authorized, not refused

On a model where some set carries a read policy, the guard that applies that policy to `$expand`
parsed the expression with its own defaults, which match navigation names case-sensitively — the
route does not. `$expand=secret` for a navigation declared `Secret` was answered `400` even for a
caller holding the target's policy, and `400` rather than `401` for one without it. The guard now
parses with the route's own resolver and settings, so it reads every expression the way the query
does. Nothing that was refused for lack of a policy is let through: the policy check is unchanged.

### The OData model no longer publishes your CLR namespace

Every type in `$metadata` was named under its CLR namespace — `<App>.Entities.OrderExt` — because the
model builder uses that unless told otherwise. So the service published how the application
organises its code to every caller, and a query error that named a property quoted the same full
name.

- **Breaking — 🔇 no build-time signal:** the model is now published under the namespace `Default`
  (the name the model builder already gives the entity container). A payload's `@odata.type` becomes
  `#Default.OrderExt`, a type-cast segment `…/Default.OrderExt`, and `$metadata` declares
  `Namespace="Default"`. A client generated from the old `$metadata`, or one matching `@odata.type`
  strings, sees different names. Entity set names, property names and URLs without a cast are
  unchanged.
- `options.ODataModel.Namespace` sets another name; `null` restores the CLR namespaces.
- Two exposed types with the same name in different CLR namespaces cannot share one namespace — the
  model now refuses to build and names them, instead of letting one shadow the other.

## [0.31.0] - 2026-09-24

**Packages affected:** `Iyu.Server.GraphQL`, `Iyu.MainServer`

🔴 **One breaking change** — the schema shape of every query field. A client that queries a field
as a list stops validating against the new schema, so it fails loudly rather than silently.

### A GraphQL query field returns one page, not the whole table

A query field returned every row of its set in one response, and a client had no argument to ask
for fewer — the GraphQL counterpart of the OData read that `0.30.0` bounded. Each field is now a
cursor connection:

- **Breaking:** `{ orders { id name } }` becomes `{ orders { nodes { id name } } }` (or `edges { node
  { … } cursor }`), with `pageInfo { hasNextPage endCursor }` and the `first`/`after`/`last`/`before`
  arguments. The connection type is named after the field (`OrdersConnection`).
- A request that names no page size gets `IyuGraphQLSchemaBuilder.DefaultPageSize` rows (100); one
  asking for more than `MaxPageSize` (1000, the same bound as OData's `$top`) is refused. Both are
  settable on `options.GraphQL`; a default larger than the maximum is rejected when the schema is
  built.
- A field can have its own bounds: `options.GraphQL.Page(queryName, maxPageSize, defaultPageSize)`,
  the counterpart of `options.ODataModel.Page(setName, …)`. The two are separate settings — a set's
  OData page does not carry over to its GraphQL field.
- Pages are slices of the key order, so walking them with `after` returns every row exactly once.
  A keyless read type is paged in the order the database returns it.
- HotChocolate's cost analysis still applies on top: a large page of a wide selection can exceed the
  executor's maximum type cost (1000 by default) and be refused — raise it with
  `ModifyCostOptions` if you raise `MaxPageSize` for such queries.

### A read type with a required navigation can be created again

POST binds the body as the read type, and ASP.NET Core treats a non-nullable reference property as
an implicitly required input. A read type that declares a required relationship the way EF Core
recommends — `Parent Parent { get; set; } = null!;` — therefore refused every create with `400`
naming the navigation, although the write path copies only scalars and never reads it.

- Navigation properties of a registered read type (an `IyuEntity`, or a collection of one) are no
  longer validated as input. A body that sends one is not rejected for it; the value is ignored, as
  it always was.
- Every other property is validated exactly as before. Types not registered as the read half of an
  entity pair — your own MVC models — are unaffected.
- If you added a validation-metadata provider or `[ValidateNever]` to get past this, it can go.

## [0.30.0] - 2026-09-23

**Packages affected:** `Iyu.MainServer`, `Iyu.Server.OData`

🔴 **Three breaking changes** — the first three sections below. Two are 🔇 no build-time signal; the
third changes a virtual method's signature, so a subclass that overrides it stops compiling. The rest
is additive.

### An entity addressed by key now answers `$expand`

`GET /$data/Orders(<key>)?$expand=Lines` answered `200` with `Lines` empty, and a reference
navigation came back absent — whatever rows existed. The by-key action materialized the entity
before the query layer saw it, so the expand ran against an object with nothing loaded. The
collection route was unaffected, which is why the same expand behind a `$filter` on the key returned
the rows.

- The by-key action now returns the query rather than the entity, so `$expand` and `$select` are
  composed into it exactly as on the collection route. A missing key is still `404`.
- **Breaking — the compiler reports it:** `IyuODataController<TRead,TWrite>.Get(Guid key,
  CancellationToken ct)` returning `Task<IActionResult>` is now `Get(Guid key)` returning
  `SingleResult<TRead>`. A controller that overrides it must follow the new signature; one that
  does not override it needs no change.
- A set's read policy still decides what an expand may carry, on this route as on the collection
  route — now that the key route loads the navigation, that is pinned for it as well.

### A read returns at most one page, and `$top` has a ceiling

A read of an entity set with no `$top` used to return every row in one response, and no `$top` was
too large — the query layer was configured with no ceiling, and there was no setting to add one.
For a table that grows without bound, one request occupied the database, the server's memory and
the response.

- 🔇 **A read now returns at most 1000 rows per response.** A larger result is cut there and the
  response carries `@odata.nextLink` to the next page; `$count=true` still reports the full total.
- 🔇 **A `$top` above 1000 is refused with `400`**, naming the limit.
- **`IyuEdmModelBuilder.DefaultMaxTop` / `DefaultPageSize`** (both `int?`, default `1000`; `null`
  removes the limit) set the defaults, and **`Page(setName, maxTop, pageSize)`** gives one set its
  own. The values are written as OData model-bound query settings on the set's read type, so a
  set's page size also applies where that type is returned as a collection inside an `$expand`.

Who notices: a client that reads a set of more than 1000 rows without following
`@odata.nextLink` now receives the first 1000 and nothing tells it more exist unless it looks for
the link; a client that asks for `$top` above 1000 is refused. Follow the link, or lift the limit
for the sets that need it with `Page` — `DefaultMaxTop = null` and `DefaultPageSize = null` restore
the previous behaviour everywhere.

### A query error no longer carries a stack trace outside Development

An invalid query option on `/$data` — an unknown property in `$select` or `$filter`, a malformed
literal, a limit exceeded — is refused by the OData query layer with `400`, and that layer builds
the body from the exception itself: an `innererror` holding the exception type and the full stack
trace, in every environment. The `message` above it is what a caller needs to correct the query;
the `innererror` only describes the server.

- 🔇 **`innererror` is now written only when the host environment is Development.** Everywhere else
  the error keeps `code`, `message` and `details` and loses `innererror`. The change is in the
  route's error serializer, so it covers every OData error on the route, not only query options.
- **`IyuMainServerOptions.IncludeODataErrorDetails`** (`bool?`, default `null`) overrides the
  environment either way: `true` writes the details everywhere, `false` nowhere.

Who notices: a client or log pipeline that read `innererror` from a deployed server. Nothing there
was meant for a caller, so the usual response is to stop reading it; set the option to `true` to
keep the old output.

### An entity set can declare that its key is not its own

Some types carry optional extra facts about another type rather than a collection of them, and the
natural key for such a row is the other row's key. Until now the runtime could not tell such a set
apart from an ordinary one, and the difference matters on exactly one axis: who chooses the key.
For an ordinary set the server may invent one, which is why the generic `POST` does. For this
shape an invented key produces a row that refers to nothing and can never be reached through the
navigation it was meant to fill.

- **`IyuEdmModelBuilder.DeclareSharedKey(setName, principalSetName)`** (and
  `IyuEntityPairRegistry.DeclareSharedKey`) says that every row of `setName` is keyed by a row of
  `principalSetName`. It follows `Restrict`'s shape — both sets need only be registered by the time
  the call runs — so a consumer whose registration is code-generated can state it from a file it
  owns.

- **The generic `POST` then refuses three bodies it would otherwise write**, each with the status
  that describes it: no key at all is `400` (the server must not choose it), a key naming no
  principal row is `409`, and a key whose row already exists is `409` (such a set holds at most one
  row per principal). This is a check, not a constraint — a relational provider's foreign key
  enforces the same relationship at save time regardless; what the check adds is a stated status
  and reason in place of whatever a constraint violation would otherwise surface as.

- **A declaration that cannot be true is refused where it is written**: a set cannot share its key
  with itself, either set must already be registered, and a principal that already shares *its* key
  with a third set is rejected — a chain has no unambiguous owner of the key.

The README's *A set whose key is not its own* section documents the write contract and, next to it,
the question that decides which shape a pair should have — whose key it is. That choice is a schema
migration to undo, so it is written where it is made rather than left to be inferred from the
refusals.

**Nothing changes for a set that does not declare this.** Its key is still invented when the body
omits one, and any key the caller supplies is still accepted. Nothing in this section is a breaking
change: the method is additive and the refusals reach only sets that opt in.

## [0.29.0] - 2026-09-23

**Packages affected:** `Iyu.Data`, `Iyu.FileServer`, `Iyu.MainServer`, `Iyu.Server.GraphQL`

🔴 **Five breaking changes, every one of them 🔇 no build-time signal.** Nothing here alters a
signature or a type's shape, so no consumer's source stops compiling. All five change what the
server does at run time or at startup. Three of them close a way past `RestrictPolicy` and
`authorizePolicy`; read those first if you rely on either.

### A read policy now follows the data, not one route to it

A read policy used to be enforced by a filter on the addressed set's own action. A request that
reached a protected set some *other* way never entered that action, so the policy never ran — which
made the declaration a restriction on one route to the data rather than on the data. Measured: an
anonymous caller that is refused `401` on a protected set received the same rows inline by expanding
into that set from an open one.

- **OData: an `$expand` is authorized against every set it reaches**, at any depth, before the
  action runs — so a refusal costs no query. A caller that does not satisfy a reached set's
  `ReadPolicy` gets `401` without an identity and `403` with one: the same split that set produces
  on its own route. An `$expand` expression this check cannot interpret is refused with `400`
  rather than passed along, because an expression the check rejects and the query pipeline later
  accepts would be the way around it. Expand *depth* is untouched by this release — nothing here
  sets `MaxExpansionDepth`, so `EnableQueryAttribute`'s ceiling still applies (measured: **2**), and
  the check does not rest on it: it walks an expand to the bottom, so a set is authorized however
  deep it is reached.

- **GraphQL: a query field's `authorizePolicy` is attached to its object type as well**, not only
  to the root field. A field on some other type that returns the protected type reaches the data
  without the root field's resolver being involved. With the policy on the type, such a selection is
  refused at that field's own path instead of answering `null`, and a caller that holds the policy
  is unaffected on either path.

- **GraphQL: `AddEntityPair` refuses a read type that is already exposed as a query field.** Two
  fields over one read type are two doors to the same data and each door carries its own
  `authorizePolicy`, so the one without a policy decides what the one with a policy protects. The
  second registration used to overwrite the first silently. A host that registers such a pair now
  fails at startup, and the exception names the field that *already* holds the type, because
  restricting that field is the fix and the rejected name alone does not lead anyone to it. The
  OData registry has always refused a duplicate read type; the two surfaces disagreed and this was
  the lenient one.

> **Whether any of this was reachable against you.** Both gaps open the moment a read type carries a
> navigation property to another read type — written by hand or produced by a generator. If your
> read types have no such property, nothing above could have been used against you, and nothing
> above changes what your server answers.

### The framework's own defaults no longer displace what the host supplied

- **`IyuDbContext` adds its interceptors as defaults rather than unconditionally.** EF Core keeps
  every registered interceptor and runs application interceptors in the order they were added, so
  appending in `OnConfiguring` — which runs *after* the options the consumer built — let this
  library's system-clock `IyuTimestampInterceptor` write last and beat an instance the consumer had
  supplied on the same options. That closed the seam `IyuTimestampInterceptor`'s own documentation
  points at (replace the clock by passing a `TimeProvider`) for everyone deriving from
  `IyuDbContext`, leaving a context that re-registers after `base.OnConfiguring` as the only way
  through. Supplying an instance of either interceptor type now leaves that instance the only one;
  supplying neither behaves as before. The default stays in `OnConfiguring` rather than moving to
  service registration, because `OnConfiguring` runs however the context was built — `AddDbContext`,
  a passed `DbContextOptions`, or `new` in a test — and a default that arrives through only one of
  those paths is not a default.

- **`AddIyuFileGateway` and `AddIyuIdentity` register `TimeProvider` with `TryAddSingleton`.** They
  used `AddSingleton`, and the last registration of a service wins, so a host that had registered
  its own clock first had it silently replaced — the clock that access-token expiry, JWT expiry and
  secret-rotation timestamps are read from. A host that registers no clock is unaffected.

## [0.28.0] - 2026-09-18

**Packages affected:** `Iyu.Data`

🔴 **One breaking change, 🔇 no build-time signal.** `AddIyuWriteRules` refuses an assembly it
cannot fully load, where it used to register whichever types did load and drop the rest. A host
that passes such an assembly now fails at startup instead of starting with some rules missing;
the exception names the assembly, lists what the loader could not resolve, and gives the two ways
to resolve it (pass an assembly whose dependencies the host resolves, or deploy the missing
dependencies alongside it). Nothing in a consumer's source changes, so the compiler has nothing to
object to — the difference appears the first time the application starts.

Scanning for rules exists so that a rule cannot be missed by omission: an omitted rule is
indistinguishable at runtime from one whose condition never fired, so an invariant is simply not
enforced and nothing says so. Tolerating a partial load reopened that hole from the other side, and
a write rule is an invariant guard. No narrower rule was available —
`ReflectionTypeLoadException.LoaderExceptions` names the dependency that could not be resolved, not
the types that needed it, so "tolerate only the dropped types that were not rules" cannot be decided
at that point.

## [0.27.1] - 2026-09-17

**Packages affected:** `Iyu.MainServer`, `Iyu.Server.OData`

`$filter` collection constants (`in (...)`) over an enum carrying `[EnumMember(Value = ...)]` now
resolve the same wire values `eq` already accepted. Previously a value that worked in
`Kind eq 'wire_value'` threw and returned 500 in `Kind in ('wire_value', ...)`, because the query
binder resolved a single constant through the model's EDM-to-CLR member map but parsed each item
of a collection constant against the CLR member name instead. An undeclared value was, and still
is, rejected with 400 at URI parsing — that part was already correct.

## [0.27.0] - 2026-09-09

**Packages affected:** `Iyu.MainServer`, `Iyu.Server.OData`

🔴 **Three breaking changes, all of them small. Two stop your build; the third does not.** Take
them together before upgrading:

1. **`IServiceClientStore.UpdateSecretAsync` receives `DateTimeOffset rotatedAt` before `ct`.**
   Implementations must persist it. The interface changed, so an implementation that has not
   caught up does not compile.
2. **`ServiceClientSummary` gains `SecretRotatedAt`, positionally after `LastUsedAt`.** Whatever
   builds the summary must fill it. It is a positional record, so every construction site names
   the new parameter or does not compile.
3. **🔇 no build-time signal** — **a `PATCH` whose properties are *all* unwritable now answers
   `400` where it answered `204`.** A round trip that carries derived properties alongside a
   writable one is unaffected. Nothing here refuses to compile: a caller that treated `204` as
   "stored" keeps building, keeps running, and stops storing.

<sub>⚠ **The first sentence was amended after publication.** It read "all of them silent if
missed", which is true of the third and not of the first two — the mark above exists so that
claim cannot be made loosely again.</sub>

### Fixed

- **A partial update that could not have stored anything reported success.** A `PATCH` names
  properties on the read type, and not all of them have somewhere to go: a derived column the view
  computes has no counterpart on the write type, `ExcludeFromWrite` marks one deliberately, and
  `Id`/`CreatedAt`/`UpdatedAt` belong to the server. All of those were skipped in silence and the
  request was answered `204` — including when they were the *whole* request. A caller reads that
  as "accepted, and the field is protected", which is a different fact, and a non-interactive
  client has no way to notice the difference.

  The refusal is scoped to "every property is unwritable", and the boundary matters. The
  counter-case is the ordinary round trip — an object read and sent back whole, derived fields
  included, still applies the field that changed — and that is the reason the silent drop exists
  at all. Refusing on *any* unwritable property would kill it.

  The `400` is keyed by property and separates derived from excluded from server-managed, so error
  handling stays uniform with validation. An empty body is still `204`: nothing was sent, so
  nothing was refused.

  ⚠ **A property the model never declares was already refused**, by deserialization, with a `400`
  — that path did not change here, and is now pinned by a test rather than assumed. If you built a
  characterization test on the belief that an unrecognized property name returns `204` and leaves
  the value untouched, it was measuring something else.

- **`ExcludeFromWrite`'s `PATCH` flips with it**, because its `204` was never an independent
  decision — the test asserting it said so, "same precedent as a computed-only patch". `POST` keeps
  dropping the marked value silently, and that asymmetry is deliberate: a create stores the rest of
  the body, so it had an effect.

### Added

- **`ServiceClientSummary.SecretRotatedAt` — when the credential's secret was last replaced.** An
  owner reading a listing could not tell a credential whose holder is presenting the *previous*
  secret from one that never worked at all. Both stop authenticating, both look active, and the
  token endpoint answers every rejection with one `invalid_client`. Telling them apart meant
  reading the credential rows directly, which only whoever implements the store can do.

  Read it against `LastUsedAt`: a rotation newer than the last successful use is a stale secret in
  a holder's hands, and a null `LastUsedAt` on an active client is one that was mis-delivered at
  issuance.

  It names one event rather than being a general last-modified. Folding rotation, permission
  changes and revocation into one column puts the owner back to inferring which of them happened,
  from rows they cannot see.

  `IServiceClientStore.UpdateSecretAsync` receives the rotation timestamp rather than leaving the
  store to stamp it, the same way `TouchServiceClientAsync` already takes its own. The field's
  whole purpose is to be compared against `LastUsedAt`, and two clocks make that comparison
  meaningless.

- **Rejected `client_credentials` requests are logged with the cause** — no such client, revoked,
  expired, secret mismatch. **The response is unchanged**: one undifferentiated `invalid_client`
  with equalized timing, which is what stops the endpoint confirming which client ids exist. That
  defence is aimed at the caller, and had been hitting the operator too — who has the database and
  was still left with no more information than an attacker. The secret is never logged in any form.

## [0.26.0] - 2026-09-08

**Packages affected:** `Iyu.Core`, `Iyu.Data`, `Iyu.MainServer`, `Iyu.Server.OData`

### Added

- **`RestrictPolicy(..., deletePolicy:)` — "may edit" and "may delete" as separate permissions.**

  ```csharp
  options.ODataModel.RestrictPolicy("orders",
      readPolicy: "orders.read", writePolicy: "orders.write", deletePolicy: "orders.delete");
  ```

  The parameter is optional and defaults to `null`, which leaves DELETE governed by `writePolicy`
  exactly as before — an app that does not separate the two never sees it.

  `Restrict` could already withdraw `ODataVerb.Delete` on its own, so per-verb discrimination
  existed on the *availability* axis while the authorization axis collapsed edit and delete into a
  single policy. An app that needed them apart had to leave `RestrictPolicy` and attach policies
  through a controller convention instead — at which point `IAuthorizationSurfaceReport` saw
  nothing attached and reported the whole surface as unprotected. Two features of this library
  excluded each other; neither asymmetry had a reason recorded for it.

### Changed

- **`AuthorizationSurfaceOperation` gains `Delete`, and the report emits a delete row per set.**
  The row carries the policy that actually runs: a set with no `deletePolicy` shows its
  `writePolicy` there, not `null`. That keeps `Assert.Empty(report.Unprotected)` passing for every
  app that never asked for the separation, while letting the report answer "what protects deletes on
  this set" rather than leaving it to be inferred. A set that withdraws `Delete` alone keeps its
  write row and emits no delete row — the same rule that already omits the write half of a set whose
  `readOnlyVerbs` refuse every write verb.

  `Write` now means POST/PATCH and GraphQL mutations only. Code that enumerates `Entries` or
  switches over the enum sees one more row per registered set and one more member.

### Fixed

- **The write-rule ordering guarantee was stated more broadly than it holds.** `0.25.0` documented
  that rules "run in one pass and do not see entries created by other rules, so ordering never
  becomes a hidden contract." The first half is true; the conclusion drawn from it is not. The
  dispatcher fixes the *entry* list up front, but `IsModified` reads the live entry — so a field
  that one rule **assigns** is visible as modified to a rule dispatched after it. Assembly scanning
  promises no order, so a pair where one rule writes a field another keys off is order-dependent and
  can flip on a recompile, with nothing thrown and nothing logged.

  The guarantee is restated at its true scope, the hazard is documented with its reliable fix (keep
  such a pair in one rule, or pin it with a test that runs both registration orders), and both
  directions are now pinned by tests here so a change to this behavior is a deliberate one.
  **No behavior changed** — the dispatcher does what it did; the documentation shipped inside
  `0.25.0` claimed more than it delivered, and an app may have moved rules on the strength of it.

### Documentation

- **What belongs on the generic write path, and what does not.** `EntityWriteRule<T>` invites
  "move every `SaveChanges` interceptor here", and most do move. Two should not: modifying *another*
  entity's fields (an aggregate concern that reads entries a rule cannot see, and would make the
  one-pass guarantee a lie) and anything after the save (`Apply` runs before the write; post-save
  work and a second save round belong on `SavedChanges`/`SavedChangesAsync`). Those are a different
  axis rather than gaps to be filled later — a plain `ISaveChangesInterceptor` stays their right
  home, and moving every rule was never the goal.

## [0.25.0] - 2026-09-08

**Packages affected:** `Iyu.Core`, `Iyu.Data`, `Iyu.MainServer`, `Iyu.Server.OData`, `Iyu.Server.GraphQL`

### Added

- **`IAuthorizationSurfaceReport` — check that nothing registered was left unprotected.** An entity
  set with no policy and one whose policy the caller happens to satisfy both answer `200`; the
  difference only shows when someone stands up a caller who *should* be refused. And because a pair
  registers on OData and GraphQL independently, protecting one surface and forgetting the other
  fails silently. Resolve the report and pin it as a contract test:

  ```csharp
  var report = app.Services.GetRequiredService<IAuthorizationSurfaceReport>();
  Assert.Empty(report.Unprotected);
  ```

  `Entries` is every (surface, entity, read/write) triple with the policy attached to it. Surfaces
  register themselves as `IAuthorizationSurfaceProvider`, so a surface added later joins the report
  — and the assertion above — without the test changing. Registered by `AddIyuMainServer`.

  🔴 **`null` means "not attached through this framework", not "reachable by anyone."** The report
  sees what `RestrictPolicy` (OData) and `AddEntityPair`/`Restrict` (GraphQL) attached; a policy
  applied by an `[Authorize]` attribute, an MVC convention over controller models, endpoint
  metadata, or a gateway is invisible to it. An app that authorizes through a controller convention
  will therefore see *every* entry come back `null` — that is not a finding. To make the report
  mean something, attach policies where the framework can see them.

  Two entries are deliberately not emitted, because a row that can never be given a policy would
  sit in `Unprotected` forever and make the empty-list assertion unusable: a set whose
  `readOnlyVerbs` refuse every write verb has no write half, and GraphQL emits reads only — it
  records a `mutationPrefix` but generates no mutations yet.

- **`IyuGraphQLSchemaBuilder.GetAuthorizePolicy(queryName)`.** The builder could be asked what it
  exposes (`QueryNames`) and how mutations are named (`GetMutationPrefix`) but not what protected
  any of it. Returns `null` for a field registered without a policy and for an unregistered name —
  use `QueryNames` to tell those apart.

- **`EntityWriteRule<T>` — a place to put rules on the generic write path.** `AddEntityPair` opens
  generic writes (OData `PATCH`, GraphQL) over an entity, and guarding a field at one entry point
  does not guard the others or the next one added. Rules run at save time, after every entry point
  converges:

  ```csharp
  public sealed class OrderVatTypeLock : EntityWriteRule<Order>
  {
      protected override void Apply(WriteRuleContext<Order> ctx)
      {
          if (!ctx.IsUpdated || !ctx.IsModified(nameof(Order.VatType))) return;
          if (ctx.Entity.BilledDate is not null) throw new DomainRuleException("…");
      }
  }

  services.AddIyuWriteRules(typeof(Program).Assembly);
  ```

  The context carries `Entity`, `IsAdded`/`IsUpdated`, `IsModified(name)`, `Original<T>`/`Current<T>`,
  and `Db` for rules that write a row of their own. An exception thrown from a rule propagates out
  of `SaveChanges` unchanged, so an application keeps its own domain exception type and whatever
  maps it to a response.

  Registration is by assembly scan rather than a line per rule on purpose: a hand-written list fails
  by omission, and an omitted rule is indistinguishable at runtime from one whose condition never
  fired — nothing throws, nothing logs, the invariant is simply not enforced.

  Notes that bite in practice: **`IsModified` is always `true` on an insert** (every property of a
  new row is being written), so a lock guarding an edit must test `IsUpdated` first; deletes are not
  dispatched; rules run in one pass and do not see entries created by other rules, so ordering never
  becomes a hidden contract; a rule on a base type covers derived entities.

### Changed

- `AddIyuMainServer` now registers the `DbContext` through `AddDbContext`'s `(sp, options)` overload
  so the write-rule interceptor can be resolved from the application container. A consumer's
  `configureDb` callback is unaffected.

## [0.24.0] - 2026-09-05

**Packages affected:** `Iyu.MainServer`, `Iyu.Server.OData`

### Added

- **Structured error responses for OData write failures.** `AddIyuMainServer` now always wires
  ASP.NET Core's `IExceptionHandler`/`AddProblemDetails()` pipeline: a `DbUpdateException` (or
  `DbUpdateConcurrencyException`) thrown from a generic write action now returns a 409
  `application/problem+json` response instead of leaking the underlying provider exception, and
  every other unhandled exception falls through to `AddProblemDetails()`'s generic 500. No
  per-provider error classification (unique/foreign-key/concurrency) is attempted — the framework
  has no direct dependency on Npgsql/SqlClient to classify against, so the response stays
  provider-agnostic by design.

  ⚠ **Added after the fact, because this entry did not say it and the consequence is silent.**
  Two facts belong with the paragraph above:

  1. **The wiring displaces an exception-catching middleware placed before `UseIyuMainServer`.**
     That call installs `app.UseExceptionHandler()` as its first step, so a `try`/`catch` middleware
     registered ahead of it sits outside the handler and a write-path `DbUpdateException` no longer
     reaches it. An application that classified those failures itself keeps answering `409` and only
     the response body changes — nothing fails at build time, and nothing appears in a log.
  2. **To keep that classification, register your own `IExceptionHandler` before
     `AddIyuMainServer`.** Handlers are called in registration order and the first to return `true`
     wins, so yours answers what it recognises and returns `false` for the rest, leaving the
     provider-neutral `409` as the fallback behind it. Registered *after* `AddIyuMainServer`, the
     neutral handler answers first instead. See "Write failure responses" in the README.

### Fixed

- **A model-binding failure on POST/PATCH could leak internal EDM type names in the 400
  response.** `IyuODataController` checked for a null body before consulting `ModelState`, so a
  binder-level failure (a malformed payload the OData deserializer itself rejected) fell through
  to the wrong branch and exposed the raw error. The check order is now reversed, and the
  model-state error is classified by whether `ModelError.Exception` is null — a binder/
  deserialization failure now gets a fixed placeholder message, while a `DataAnnotations`
  validation error keeps surfacing its own message.

## [0.23.0] - 2026-09-03

**Packages affected:** `Iyu.MainServer`, `Iyu.Server.OData`

### Added

- **`IyuEdmModelBuilder.RestrictPolicy(setName, readPolicy?, writePolicy?)`.** Requires an
  ASP.NET Core authorization policy to touch a registered OData entity set — GET requires
  `readPolicy`, POST/PATCH/DELETE require `writePolicy`. This is the OData counterpart of
  `IyuGraphQLSchemaBuilder.Restrict(queryName, authorizePolicy)`: the two surfaces expose the
  same registry-backed capability, and only GraphQL previously had a way to require a policy
  without hand-rolling an `IApplicationModelConvention`. The first registered set that uses
  either parameter wires the enforcement automatically — no separate registration step.

## [0.22.0] - 2026-09-03

**Packages affected:** `Iyu.MainServer`

### Added

- **`IdentityTokenService.IssueUserToken(claims, lifetimeOverride?)`.** Issues a signed JWT for an
  already-authenticated human principal — the counterpart to `IssueClientCredentialsAsync` for
  clients that cannot use the cookie scheme, such as a native mobile or desktop app completing its
  own sign-in flow. Reuses the existing signing pipeline and `IdentityTokenOptions`; no new
  configuration surface. Synchronous, since this path performs no store lookup.

## [0.21.0] - 2026-09-01

**Packages affected:** `Iyu.Server.GraphQL`

### Added

- **`IyuGraphQLSchemaBuilder.Restrict(queryName, authorizePolicy)`.** Applies or replaces the
  authorization policy for an already-registered query field, from a location that does not
  own the original `AddEntityPair` call site — e.g. a code-generated registration file. This is
  the GraphQL counterpart of `IyuEdmModelBuilder.Restrict` on the OData surface, added for the
  same reason: code that emits `AddEntityPair(queryName, mutationPrefix)` without a per-call-site
  `authorizePolicy` argument still needs a way to layer authorization on afterward, from the
  consumer's own composition root. Unlike the OData version, `Restrict` must be called before
  `ApplyTo` — `ApplyTo` decides synchronously whether to wire the authorization handler into DI,
  so a call afterward throws rather than silently registering a policy nothing will enforce.

## [0.20.0] - 2026-08-31

**Packages affected:** `Iyu.Server.GraphQL`

### Added

- **`AddEntityPair` takes an optional `authorizePolicy` parameter.** GraphQL query fields
  registered this way previously had no authorization hook: the OData surface's
  `IyuODataController` gets per-entity authorization for free from ASP.NET Core MVC's
  convention pipeline, but GraphQL's fluent schema-building API closes each field at
  registration time with no equivalent extension point, so an entity restricted on OData was
  still fully readable via GraphQL with only base authentication enforced. The first
  `AddEntityPair` call that passes a policy auto-registers a bridge handler evaluating it
  against ASP.NET Core's `IAuthorizationService` (HotChocolate ships the `@authorize`
  directive but no default handler for it), so there is no separate registration step to
  forget. A policy name that does not resolve fails closed via HotChocolate's own
  `PolicyNotFound`, instead of throwing an unhandled exception.

## [0.19.1] - 2026-08-28

**Packages affected:** `Iyu.Data`

### Fixed

- **A `DateTimeOffset` bound without an explicit UTC offset (OData model binding,
  `DateTimeOffset.Parse`) no longer fails the save with an unhandled 500.** It commonly carries
  the server process's local offset instead of zero, and the PostgreSQL provider rejects any
  non-zero offset for `timestamp with time zone`. `IyuDateTimeOffsetNormalizationInterceptor`
  now re-expresses every non-UTC `DateTimeOffset` on `Added`/`Modified` entries at offset zero
  via `ToUniversalTime()` at `SavingChanges` — same instant, value's meaning unchanged.
  Registered in `IyuDbContext.OnConfiguring` alongside the existing `IyuTimestampInterceptor`,
  so every save path (OData, direct EF usage, seeding) behaves the same regardless of provider.

## [0.19.0] - 2026-08-28

**Packages affected:** `Iyu.Data`, `Iyu.FileServer`, `Iyu.MainServer`, `Iyu.Report`, `Iyu.Server.OData`

### Added

- **`PATCH /api/service-clients/{id}/permissions`** — replaces a service client's permission
  grant without rotating its secret. `rotate` and the other three operations key on `id`, but
  none of them let an owner adjust *what* a client can do without also reissuing *how* it
  authenticates — forcing a secret rotation just to narrow or widen scope means the far end
  has to redeploy a credential it did not need to change, and the client is unreachable for
  however long that takes. Subject to the same `subset ⊆ owner` rule `POST` already enforces:
  a request exceeding the owner's own permissions is rejected with
  `400 { error: "permissions_exceed_owner", exceeding: [...] }`; otherwise the client's
  permission set is replaced (not merged) with the intersection of the request and the
  owner's permissions.

### Changed

- **Dependency versions bumped, patch/minor only, no new public API.**
  `Microsoft.EntityFrameworkCore`/`.Relational` `10.0.5` → `10.0.11` · `Azure.Storage.Blobs`
  `12.24.0` → `12.29.2` · `Microsoft.AspNetCore.Authentication.JwtBearer` `10.0.0` → `10.0.11` ·
  `System.IdentityModel.Tokens.Jwt` `8.19.1` → `8.22.0` · `Microsoft.AspNetCore.OData` `9.4.1`
  → `9.5.0` · `DocuChef` `0.4.0` → `0.5.0`.

### Changed — breaking

- **`IServiceClientStore` gains a required member**, `UpdatePermissionsAsync`. Every
  implementation must add it; the framework provides no default deliberately, for the same
  reason `ListServiceClientsByOwnerAsync` on `IIdentityStore` (0.12.0) has none — a default
  that silently no-ops would let an un-updated store compile and then accept permission
  updates that never actually take effect.

  **To migrate**, replace the client's permission rows within the same transaction as the
  ownership check:

  ```csharp
  public async Task<bool> UpdatePermissionsAsync(Guid id, Guid ownerUserId,
      IReadOnlyList<string> permissions, CancellationToken ct)
  {
      var client = await _db.ServiceClients
          .FirstOrDefaultAsync(c => c.Id == id && c.OwnerUserId == ownerUserId, ct);
      if (client is null) return false;

      _db.ServiceClientPermissions.RemoveRange(
          _db.ServiceClientPermissions.Where(p => p.ServiceClientId == id));
      _db.ServiceClientPermissions.AddRange(
          permissions.Select(code => new ServiceClientPermission { ServiceClientId = id, Code = code }));
      await _db.SaveChangesAsync(ct);
      return true;
  }
  ```

  Scope strictly by `(id, ownerUserId)` — the same pair `DeactivateAsync`/`UpdateSecretAsync`
  already key on — so a caller who does not own the client gets the same "not found" outcome
  the other three operations already give, not a different error shape.

## [0.18.1] - 2026-08-28

**Packages affected:** `Iyu.Server.GraphQL`, `Iyu.MainServer`

### Changed

- **HotChocolate upgraded `14.3.1` → `16.6.1`.** No new public API — this is an internal
  dependency bump plus one bug fix uncovered by it.

### Fixed

- **A host with no GraphQL entity pairs registered (OData-only consumers) failed to start.**
  HotChocolate 16 rejects a `Query` type with zero fields at warmup instead of at first
  request. `MainServerExtensions` now only wires `AddGraphQLServer()`/`MapGraphQL()` when at
  least one GraphQL entity pair is registered, regardless of HotChocolate version — there is
  no reason to stand up an empty `/graphql` endpoint for a consumer that never uses it.

## [0.18.0] - 2026-08-27

**Packages affected:** `Iyu.Server.OData`

### Added

- **`IyuEdmModelBuilder.ExcludeFromWrite<T>()`** — marks one or more properties of a
  registered read type as not writable through the generic OData POST/PATCH surface,
  while leaving them fully readable (`$select`/`$filter`/`$orderby` unaffected). For a
  domain field that must only change through a dedicated action endpoint (a state
  transition, say) and never through a client handing the generic write path a plain new
  value — `Exclude<T>()` is the wrong tool for this, since it removes the property from
  reads too. Advertises the property as the standard `Org.OData.Core.V1.Computed` term on
  `$metadata`, and `IyuODataController<TRead,TWrite>` silently drops it from what it
  copies onto the write entity — the same two-layer enforcement `AddEntityPair`'s
  `readOnlyVerbs` parameter already uses for whole-set restrictions. Order-independent,
  like `Exclude<T>()`: callable before or after `AddEntityPair`.

## [0.17.0] - 2026-08-25

**Packages affected:** `Iyu.DocConvert`

### Added

- **New optional module: `Iyu.DocConvert` — document-to-PDF conversion.**
  `AddIyuDocConvert()` registers `IDocumentConverter.ConvertToPdfAsync(Stream, string
  contentType, CancellationToken)` against a self-hosted [Gotenberg](https://gotenberg.dev)
  instance (a MIT-licensed HTTP wrapper around LibreOffice — no local process management, no
  commercial licensing). The default `GotenbergDocumentConverter` reads the caller's stream
  without disposing it, buffering to bytes before building the multipart request so the
  caller's stream lifetime is unaffected. Completely independent of the rest of this
  framework: no `Iyu.Core` reference, and unrelated to (but composable with) `Iyu.Report` —
  the two can be chained (render a template, then convert the result) but neither depends on
  the other. See the README's "Document conversion" section for setup and MIME-type coverage.

## [0.16.0] - 2026-08-25

**Packages affected:** `Iyu.Report`

### Added

- **New optional module: `Iyu.Report` — office-document template rendering.** A thin DI
  wrapper around [DocuChef](https://github.com/iyulab/DocuChef)'s `Chef`/`IRecipe`/`IDish`
  API: `AddIyuReport()` registers `Chef` as a scoped service, wired to the host's
  `ILoggerFactory`. The module holds no template storage and maps no endpoints — a
  consumer loads a template, binds data, and saves the rendered document; template syntax
  and binding rules are DocuChef's surface, not re-documented here (see the package README
  for the minimal usage shape).
  Completely independent of the rest of this framework: no `Iyu.Core` reference, no
  `Microsoft.AspNetCore.App` framework reference, and unrelated to `Iyu.VaultAi`'s
  scheduled-report generation despite the similar name — `Iyu.VaultAi` schedules and
  generates its own report content, `Iyu.Report` fills a template with data the caller
  supplies, on demand.

## [0.15.0] - 2026-08-24

**Packages affected:** `Iyu.Server.OData`

### Added

- **A set's read-only verb restriction can now be set or changed after `AddEntityPair` already
  registered it.** `IyuEdmModelBuilder.Restrict(setName, params ODataVerb[] readOnlyVerbs)` (backed
  by a new `IyuEntityPairRegistry.Restrict`) updates an already-registered set in place instead of
  requiring the restriction at the original `AddEntityPair` call site. For a consumer whose entity
  registration is code-generated — one generated file calling `AddEntityPair(setName)` per set, with
  no per-call-site control — the `readOnlyVerbs` parameter added in `0.13.0` was unreachable: it can
  only be supplied by whoever writes the call, and a generated file is not hand-edited. `Restrict`
  reaches the set from a location the consumer does own, after the generated registration runs.
  Because `GetEdmModel()` reads the registry lazily (the same property `Exclude()` already relies on),
  the restriction still reaches `$metadata` and the generic controller's per-request enforcement even
  though it is applied after registration. `IyuEntityPairRegistry.Register` is unaffected — it still
  throws on a genuine duplicate registration; `Restrict` only updates the verb set of a set already
  known to be registered, and throws if the set was never registered at all.

## [0.14.0] - 2026-08-23

**Packages affected:** `Iyu.Core`, `Iyu.FileServer`, `Iyu.MainServer`, `Iyu.Server.GraphQL`, `Iyu.Server.OData`

### Added

- **The file gateway answers `HEAD` — existence without transfer.** `FileGatewayHandlers.ExistsAsync`
  (routed automatically by `MapIyuFileGateway()`) validates a `Download`-scoped token and reports
  200/404 by opening and immediately discarding the read stream, never writing a body. Until now a
  consumer that needed to confirm a blob actually landed before trusting its own "uploaded" flag had
  no way to ask without a full `GET` — every caller either streamed bytes it would throw away or went
  without the check entirely. Reuses the existing `Download` token operation rather than minting a
  new one: the ability to know a key exists is not a stronger claim than the ability to read it.

- **A read type property's `[Display(Description = "...")]` now surfaces on both API surfaces
  automatically.** `IyuEdmModelBuilder` exposes it as the standard `Org.OData.Core.V1.Description`
  term on `$metadata` (via the built-in `CoreVocabularyModel.DescriptionTerm`), and
  `IyuGraphQLSchemaBuilder` exposes it as the field's `description` in schema introspection (via a
  type extension, the same mechanism `Exclude()` already uses to customize a registered type). No
  new call is needed — both builders read the attribute at `AddEntityPair` / model-build time. A
  property without the attribute keeps no description on either surface, same as before.

### Changed

- **BREAKING:** `IdentityServiceCollectionExtensions` (the `AddIyuIdentity` extension host in
  `Iyu.MainServer.Identity`) is renamed to `IyuIdentityServiceCollectionExtensions`. The old name
  collides with ASP.NET Core Identity's own extensions class of the same simple name — a consumer
  that has both `Iyu.MainServer.Identity` and an ASP.NET Core Identity namespace in scope (exactly
  the position anyone wiring cookie auth alongside this package is in) hit `CS0433` on the ambiguous
  reference. `AddIyuIdentity(...)` itself is unaffected — it is an extension method and consumers
  call it the same way regardless of the host class's name; only code that references the class by
  name (e.g. `IdentityServiceCollectionExtensions.CookiePolicyName`) needs updating to the new name.

## [0.13.0] - 2026-08-18

**Packages affected:** `Iyu.Data`, `Iyu.MainServer`, `Iyu.Server.GraphQL`, `Iyu.Server.OData`

### Added

- **`AddEntityPair` accepts `readOnlyVerbs` so a set can refuse specific write verbs.**
  `IyuEdmModelBuilder.AddEntityPair<TRead, TWrite>(setName, params ODataVerb[] readOnlyVerbs)`
  (`ODataVerb`: `Post` / `Patch` / `Delete`) records the restriction on the entity pair
  registry and enforces it in two places that agree by construction: `$metadata`
  advertises it via the real OData Capabilities vocabulary
  (`Org.OData.Capabilities.V1.InsertRestrictions` / `UpdateRestrictions` /
  `DeleteRestrictions` — not an `Iyu.*` vendor term, since the pinned
  `Microsoft.OData.Edm` only ships `ChangeTracking` as a built-in Capabilities type but
  the vocabulary's namespace and record shape are hand-declared to match the published
  standard exactly), and `IyuODataController<TRead,TWrite>` rejects the matching verb
  with `405 Method Not Allowed` before touching the request body — so a client that reads
  `$metadata` first and one that does not are both refused, not just the one that asked.
  `IyuEntityPairRegistry` is now also registered in DI (`AddSingleton`) and resolved by
  the generic controller's write actions via `[FromServices]`, not constructor injection
  — changing the constructor would have broken every generated controller subclass,
  which calls only `base(context)`. Omit the parameter for the pre-existing behavior
  (every verb allowed). GraphQL needs no change yet: `IyuGraphQLSchemaBuilder` does not
  wire mutations in this runtime scaffold, so there is nothing there to restrict —
  `ReadOnlyVerbs` must be consulted once a future mutation generator adds one.
  (`Iyu.Server.GraphQL` picked up only that forward-reference comment — no behavior
  changed there.)

### Fixed

- **`/api` (MVC) now serializes `[EnumMember(Value = ...)]`-annotated enums by their wire
  name, matching `/$data` (OData) instead of disagreeing with it.** `AddJsonOptions`
  registered a plain `JsonStringEnumConverter`, which always writes the CLR member name.
  Once `IyuEdmModelBuilder` was fixed (`0.12.1`) to honor `EnumMemberAttribute` for
  `/$data`, the two surfaces of the same server started spelling the same stored enum
  value two different ways — a value read from `/$data` no longer matched the same
  value read from a hand-rolled `/api` controller. A new `EnumMemberJsonConverterFactory`
  (`Iyu.Data`) — sharing the same reflection-built wire-name lookup
  `EnumMemberConverter<TEnum>` (the EF value converter) already used, now factored into
  `EnumWireNames<TEnum>` so the two cannot drift apart again — is registered ahead of the
  plain converter and claims only enum types carrying at least one `EnumMemberAttribute`;
  an enum with none falls through to the plain converter unchanged. Deserialization still
  accepts the old CLR-cased spelling (case-insensitively) alongside the wire name, and a
  raw numeric value still deserializes too (matching the plain converter's default
  `AllowIntegerValues` behavior) — so existing request bodies keep working and only the
  **output** changes. Consumer code that string-compares an `/api` response against the
  old CLR-cased value (e.g. `status === "Verdict"`) needs updating to the wire form
  (`"verdict"`) once this ships.

## [0.12.1] - 2026-08-18

**Packages affected:** `Iyu.Server.OData`

### Fixed

- **The EDM now names enum members after `[EnumMember(Value = ...)]`, not the CLR
  member name.** `IyuEdmModelBuilder` wraps `ODataConventionModelBuilder`, which
  discovers enum types and names each EDM member after the CLR enum member —
  `EnumMemberAttribute` was never consulted. A generated model's enums declare their
  wire form there, the same attribute the rest of the wire (`System.Text.Json`
  included) already honors, so `$metadata` and deserialization disagreed: a client
  built from `$metadata` sends the declared wire spelling and gets an unexplained 400,
  because only the CLR spelling deserialized. Every enum reachable from a registered
  entity pair's read type is now pre-registered and its members renamed before the
  model is built, so `$metadata` and deserialization agree. No consumer action needed
  — this only changes what the EDM was already supposed to say for any enum property
  that carries `EnumMemberAttribute`; an enum with no such attributes on any member is
  unaffected.

## [0.12.0] - 2026-08-04

**Packages affected:** `Iyu.Server.OData`, `Iyu.Server.GraphQL`, `Iyu.MainServer`, `Iyu.VaultAi`

> **Two changes here can stop an app that upgrades without reading.** Both are under
> **Changed — breaking** below, each with the code to migrate: an `IIdentityStore`
> implementation stops compiling, and an `Exclude<T>` call that names the wrong type stops
> the app at startup. Everything else is additive.

### Added

- `GET /api/service-clients` — the owner's own service clients, revoked ones included and marked
  `isActive: false`. `rotate` and `revoke` both key on an `id` that was returned exactly once, at
  issuance, and nothing enumerated clients: an owner who lost the issuing response could not retire
  a credential **even after its secret leaked**. The three existing operations were only
  conditionally usable until this one existed.

  Returns `ServiceClientSummary` — a record with no secret-bearing member at all — rather than the
  stored client, which carries `SecretHash`. That makes "no secret material leaves here" a property
  of the type instead of a rule every caller has to remember. It carries `lastUsedAt`, already
  maintained on token issuance, because that is how a dead key is told from a live one.

### Changed — breaking

- **`IIdentityStore` gains a required member**, `ListServiceClientsByOwnerAsync`. Every
  implementation must add it; the framework provides no default deliberately, because a default
  returning an empty list would let an un-updated store compile and then tell every owner they had
  issued nothing — reproducing, more quietly, the failure this endpoint fixes.

  **To migrate**, project your client rows to `ServiceClientSummary`:

  ```csharp
  public Task<IReadOnlyList<ServiceClientSummary>> ListServiceClientsByOwnerAsync(
      Guid ownerUserId, CancellationToken ct) =>
      _db.ServiceClients
          .Where(c => c.OwnerUserId == ownerUserId)     // scope strictly to the owner
          .OrderByDescending(c => c.CreatedAt)
          .Select(c => new ServiceClientSummary(
              c.Id, c.ClientId, c.DisplayName,
              c.Permissions.Select(p => p.Code).ToList(),   // resolve in the same query, not per row
              c.CreatedAt, c.ExpiresAt, c.LastUsedAt, c.IsActive))
          .ToListAsync(ct);
  ```

  Include revoked clients rather than filtering them out — a listing that hides them answers "is
  that credential still out there?" the same way as "it never existed". `CreatedAt` is not nullable;
  the store supplies it.

- `Exclude<T>(...)` on either builder now **fails at startup when it names a type the
  surface does not expose**, instead of quietly excluding nothing. Both builders had a
  hole, with different symptoms, and both left the caller believing a stored value was
  hidden when it was not:

  - `IyuEdmModelBuilder` *declared* the named type on the underlying model builder. An
    attempt to hide one property of a type the model did not expose therefore **added that
    type to `$metadata`** — publishing the rest of its shape while hiding nothing.
  - `IyuGraphQLSchemaBuilder` registered a type extension for it. HotChocolate discards an
    extension whose target type no field returns, so the call was a **silent no-op**.

  The error names the type to pass instead, because passing the wrong one is the whole
  failure mode.

  End-to-end coverage came with it, on a pair whose read and write types are **distinct classes** —
  including `POST`/`PATCH` rejection and the stored value surviving a rejected patch. The previous
  tests registered a pair as `<T, T>`, so they could not distinguish which of the two types carries
  the exclusion, which is precisely what the corrected guidance below got wrong.

- **Corrected guidance that made the above reachable.** 0.11.0 told callers to apply the
  exclusion "to the write type as well … when the value must not be settable through the
  generic write path". That is wrong in both directions: the generic controller binds
  request bodies to the **read** type, so excluding the read type already rejects a `POST`
  or `PATCH` naming the property — and excluding the write type does not protect the write
  path, it only triggers the `$metadata` growth above. A caller who followed the sentence
  as "the write type guards writes" and excluded only that type was left with the read
  surface and the write path both fully open.

  **If you added a write-type exclusion on 0.11.0, remove it** — the read-type exclusion is
  what protects both surfaces, and the write-type call now throws at startup.

### Changed

- Exclusions are applied when the model is finalized rather than when `Exclude` is called, so it may
  now be called **before or after** `AddEntityPair` on either builder. Malformed property
  expressions still throw at the call site.

- The report scheduler's failure handling is now covered by tests. Its whole purpose is that a
  report which fails to generate leaves a **visible marker** instead of a silent hole, and that a
  run of failures escalates to `Critical` — behaviour an operator relies on and nothing verified.
  No behaviour changed; one scheduler pass became reachable to the test assembly so the assertions
  do not depend on how far the background loop runs before the host's start call returns.

### Fixed

- `$metadata` and the service document now answer **under a test host**, not only in a deployed app.
  Both are served by OData's own `MetadataController`, which is never the entry assembly, so MVC
  reached it through the entry assembly's dependency graph — the deployed app's graph contains it,
  a test runner's does not. `AddRouteComponents` published the route either way, so an integration
  test asking for `$metadata` got a **404 that reads as a modelling mistake** rather than a hosting
  artifact. `AddIyuMainServer` now registers that assembly alongside the consumer assemblies it
  already registered for the same reason; the existing dedup guard makes it a no-op where discovery
  had already found it, so nothing changes for a deployed app.

- The README's Status section announced the **wrong version** at two releases running. It is now
  checked against the version the shipped assembly carries, so it cannot be skipped silently — the
  known-gaps list under it is only as trustworthy as the version above it. The hand-kept test total
  that sat beside it is gone rather than guarded: it went stale on every commit that added a test,
  and no reader acted on the number.

## [0.11.0] - 2026-08-04

**Packages affected:** `Iyu.Server.OData`, `Iyu.Server.GraphQL`, `Iyu.Core`, `Iyu.MainServer`
(the OData/GraphQL model builders and a shared expression helper). No behaviour changes for
consumers that do not call the new API.

### Added

- `IyuEdmModelBuilder.Exclude<T>(...)` and `IyuGraphQLSchemaBuilder.Exclude<T>(...)` — remove a
  property from the model a consumer exposes. Until now there was **no way to keep a stored value
  off the API surface**: both builders wrapped their underlying model builder privately, exposing
  only `AddEntityPair`, so every public property of a read type was reachable through
  `$data` and GraphQL. For an entity holding a password hash or a client secret, that meant the
  value was served to any caller holding the entity set's permission — and could be probed one
  character at a time with `$filter=startswith(...)` even without reading it.

  The property is **removed from the model**, not blanked: `$select`, `$filter` and `$orderby`
  naming it are rejected, and the GraphQL schema has no such field. Blanking would be
  indistinguishable from "this row has no value" and would leave the probing route open.

  Both are callable **after** `AddEntityPair`, because neither builder finalises until
  `GetEdmModel()` / `ApplyTo()`. That ordering is the point: consumers whose entity registration
  is code-generated cannot edit the registration, but they can subtract from it afterwards.

  Properties are named by expression (`x => x.SecretHash`) rather than by string. An exclusion
  whose failure mode is "silently exposed the field you meant to hide" must not be able to fail
  by typo; a nested or non-property expression throws where it is written.

  Apply it to the write type as well when the value must not be **settable** through the generic
  write path — a hash that can be written is a password that can be chosen.

- `ExposedProperty.Resolve<T>(...)` in `Iyu.Core` — shared property-selector resolution behind both.


## [0.10.2] - 2026-08-04

**Packages affected**: none functionally — no API or behaviour change. The guidance that
moved ships as XML documentation in `Iyu.FileServer` and `Iyu.MainServer`, so it reaches
you through IntelliSense rather than through this file alone.

### Added

- **The README's "Namespaces a consumer needs" list is now verified, not just written.**
  A test compiles consumer-shaped code — an entity, an attribute, a context, a controller,
  an options type, each named simply — against the `global using` lines that section
  publishes, reading them from the README rather than from a copy. Until now the packages
  were tested here and the guidance was published here, but the two only ever met in a
  consuming project's build, where a gap appears as `CS0246` after release. A missing or
  stale namespace now fails our suite instead of someone else's build.

### Documentation

- **A service client's `id` is returned once, and that is now said out loud.** Rotate and
  revoke both take an `id`, and no endpoint enumerates service clients, so the creation
  response is the only place one appears. The secret being shown once was documented; the
  `id` being shown once was not — and losing that response leaves a credential impossible
  to revoke even after its secret leaks. Stated where a caller meets it: the identity
  integration guide, and the remarks on the creation handler. **Persist the `id`.**
- **`FileGatewayOptions.MaxBytes` now points at the wall a lower limit hides.** The remarks
  listed every ceiling that can cap an upload below this value but said nothing about rate.
  Those are different walls, and only the first is visible while the limit is low: raise it
  and a large transfer over a slow link becomes subject to the host's slow-POST defences,
  where a single non-resumable request is lost rather than continued. Size the limit against
  the slowest link that must succeed, not only against the largest file.
- **The README's Status line was stale in both of its numbers** (version and test count).
  That sentence is what dates the known-gaps list printed beneath it, so a reader deciding
  whether a gap still applies was reading it against the wrong release.

## [0.10.1] - 2026-08-01

**Packages affected**: none functionally — all eight are a documentation and packaging
release. No API or behaviour change.

### Added

- **This file, and it now travels with the code.** `CHANGELOG.md` is packed into every
  `Iyu.*` package next to the README, and `PackageReleaseNotes` points at it, so a
  consumer deciding whether a release affects them does not have to leave the package or
  compare git tags. Upgrade guidance previously lived in a README section, where it was
  present but not findable under that name.

## [0.10.0] - 2026-08-01

**Packages affected**: `Iyu.Server.OData`. The other seven are a version bump only.

### Changed — breaking

- **`IyuODataController<TRead,TWrite>.Patch` now evaluates the read type's validation
  annotations** against the properties a request actually carries, and answers `400` when
  one is violated. Previously only create checked them, so the same value could be refused
  on one verb and stored through the other — and `NOT NULL` does not stop an empty string,
  so no layer refused it.

  **Partial-update semantics are unchanged.** A property the request does not mention is
  not validated, so an entity with required fields is still patchable one field at a time.
  What changed is that a value the request *does* send is now judged. A caller sending, say,
  an empty string into a required field starts receiving `400`; the response names the field
  and reads exactly as the equivalent create failure does, because the same validator
  produces both.

  **Type-level rules are deliberately excluded** — a class-level `ValidationAttribute` or
  `IValidatableObject` reports against the object rather than a property, and enforcing it
  here would make any entity with a cross-field rule impossible to patch, since the rule
  would be judged against fields the request never carried.

  A missing key is still answered `404` before the payload is examined.

### Added

- **README documents the namespaces a consuming project declares.** The types a generated
  application uses are spread across several packages, so the same `using` lines repeat in
  most files; declaring them once with `global using` is usually less friction. Take the
  lines for the packages you actually reference.

## [0.9.0] - 2026-07-31

**Packages affected**: `Iyu.FileServer`. The other seven are a version bump only —
in particular, `Iyu.MainServer` does not depend on the file gateway, so an application that
does not use `Iyu.FileServer` directly is unaffected by this release.

### Changed — breaking

- **`IAttachmentStorage.OpenReadAsync` returns `Task<Stream?>`**, where `null` means
  "nothing is stored at this key". Custom implementations must normalise their backend's
  not-found signal into `null` instead of letting it throw. Callers get a compiler error
  until they handle the `null`, which is the point: the previous behaviour surfaced a
  missing object as an unhandled exception and a `500`, misclassifying a normal storage
  state (deletion while a valid token is in flight, orphan collection, a delete race) as a
  server fault.
- **`AllowedContentTypes` fails closed.** If an allowlist is configured, a token that does
  not declare a content type is now rejected (`content_type_required`) instead of bypassing
  the check entirely. Set `FileAccessToken.ContentType` when minting.
- **An oversized upload answers `413`** instead of `400`. The body is unchanged
  (`{"Error":"too_large"}`), so a client that reads the payload needs no change; one that
  branches on the status code does. The other two rejections stay `400`.

### Added

- **Range requests on download**, so a large transfer resumes instead of restarting.
- **Rejection logging** under the category `Iyu.FileServer.FileGateway`
  (`FileGatewayExtensions.LogCategory`), filterable on its own: deployment misconfiguration
  logs at `Warning`, caller-side conditions at `Information`. Tokens are never logged, and
  successful transfers are not logged either — that is the host's request log.

### Fixed

- **The configured upload ceiling is now reachable.** Host defaults (Kestrel, HTTP.sys, and
  IIS in-process all cap at 30,000,000 bytes) sat below the gateway's 50 MB default, so
  `MaxBytes` could never trip and uploads in that band fell out as a bare `413` that a
  caller could not tell apart from an infrastructure refusal. Both ceilings now trip at the
  same byte, and the host's `413` carries the gateway's structured body.
- **Allowlist matching ignores media-type parameters.** Identity of a media type is its
  `type/subtype`; a parameter qualifies it. Comparing the whole string rejected
  `image/jpeg; charset=…` against an `image/jpeg` entry. `type/subtype` must still match
  exactly, and wildcards are not expanded — this only ever accepts more than before.
