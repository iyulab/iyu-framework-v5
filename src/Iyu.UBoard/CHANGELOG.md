# Changelog — Iyu.UBoard

All notable changes to this package are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the package follows
[Semantic Versioning](https://semver.org/) — below 1.0, a minor release may contain breaking changes.

## [Unreleased]

## [0.4.2] - 2026-12-23

### Fixed

- `Iyu.UBoard.EntityFrameworkCore`: a host on EF Core 11 whose board tables are keyed on a column of their own, with a unique index over
  the pair, starts. The start check failed there with a `MissingMethodException`, because EF Core 11 changed the type
  `IIndex.Properties` returns.

## [0.4.1] - 2026-12-20

### Fixed

- **`UseIyuBoardTables()` adds up with other packages' tables.** It replaced the context's model customizer, so a context that also
  called `UseIyuBulkImportTables()` kept only the tables of the call written last, and the other package failed on its first use. The
  tables now add up in any order. `Iyu.BulkImport` has the same fix and both are needed: with only one of the two updated, the older
  one still replaces the customizer, and the context says so when it is first used instead of losing the tables.

### Changed

- A host that replaces `IModelCustomizer` and also calls `UseIyuBoardTables()` no longer starts with one of the two silently left
  out: building the context throws and says to call `ApplyIyuBoardTables()` from that customizer.

## [0.4.0] - 2026-12-20

### Added

- **The chat shows an answer while it is being written**, and the tool the model is asking for while it still writes the call. The turn
  routes tell a turn as server-sent events (`delta`, `tool`, last `answer` or `error`) to a caller whose `Accept` names
  `text/event-stream`; any other caller gets the one JSON body as before. When the host's model connection has a guard, the words come
  once the whole answer has been judged, unless the guard is set to judge after delivery.

### Changed

- **BREAKING** — **A refusal is Problem Details with a `code`, whichever route makes it** (🔇 no build-time signal): `docs/errors.md`
  lists the codes. The turn routes answered `{"error":"…"}`; read `code` (and, for a turn that is not one, `detail`) instead, also
  in the stream's last event, `error`: `{"code":"…"}`. A `403` for another site, a `404` and a `415` had no body and now have one.
  The kinds of `BoardAssistantException` are in snake_case: `rate_limit` (was `ratelimit`), `bad_request` (was `badrequest`),
  `context_limit` (was `contextlimit`). An application that compares them with its own strings changes the strings; one that uses the
  constants is recompiled. A save that is behind still answers `409` with the board as it stands.
- **BREAKING** — **`IBoardAssistant.TakeTurnAsync` returns `IAsyncEnumerable<BoardAssistantEvent>`** instead of a task of the answer. An
  implementation gives `BoardAssistantText` and `BoardAssistantToolChosen` as they come, if it knows them, and last the
  `BoardAssistantAnswer`. One that does not stream becomes an async iterator whose only line is `yield return answer;`. Upgrade
  `Iyu.UBoard.IronHive` with this release: an earlier one implements the old method and does not load.

## [0.3.1] - 2026-12-19

### Fixed

- **An average asked for as `avg` no longer ends the turn as a field the person may not read.** The assistant's check took a way of
  aggregating the server does not have (`avg`, `count-distinct`), and a text value written without quotes (`Segment eq enterprise`),
  for the name of a field: the second time, the person was told they may not read `Orders.avg` and the turn stopped. The model is now
  told which ways of aggregating there are, or to quote the value, and goes on.
- **A field name in another case is that field** (`TOTAL` for `Total`), as it already is to the host. The page refused it as a field the
  person may not read and, the second time, ended the turn. A hidden field is still hidden, however it is written.
- **A filter beside an aggregate is refused with the read to send instead.** A read that aggregates and then filters, orders, selects or
  expands by something the groups no longer hold was sent, and the server's refusal does not say what to change; the model could
  repeat it until the turn ran out of steps. The page now answers first, with the filter moved inside `$apply`.
- The same two rules hold for the reads of an edit. A board already saved with such a read draws nothing for it, and its next edit by the
  assistant is refused until that read is corrected; the refusal names the read.
- A save refused for how a read is written no longer says that the read would return rows without a page.

### Changed

- The assistant's instructions say how to count rows (`$count`) and that `countdistinct` counts different values.

## [0.3.0] - 2026-12-18

### Breaking

- **`BoardAction.View` no longer shows the draft; `BoardAction.ViewDraft` does** (🔇 no build-time signal). A person who may `View` a board
  reads what it publishes and asks about that. Its current revision, its revision history and a turn about it are now a question of their own
  to `IBoardAccess`, so an application can show readers publications only. Whoever may `Edit` or `Publish` sees the draft without being asked
  about; `EveryoneSignedInBoardAccess` still allows everything. **Migrate**: if people who may not edit should keep seeing the draft, answer
  `ViewDraft` as you answer `View`. Without that, they get `403` from `revisions`, `revisions/{n}` and `turn`; `revision` and `document` (and, in
  the list, `updatedAt` and `updatedBy`) are null; and `{prefix}/ui/boards/{id}` takes them to `{prefix}/ui/view/{id}`. A board's `can` carries `viewDraft`.

### Added

- **A reader's page with an assistant that only answers.** `{prefix}/ui/view/{id}` shows the board as its readers see it — the publication, or the
  earlier one the viewer falls back to — and, when an assistant is registered, a panel that answers questions about it and changes nothing. The page
  offers questions made from the board's tiles, marks the tiles an answer quotes, and labels an answer given before the board's variables changed.
  Its words follow the browser's language (Korean or English). A page of the same origin may frame it (`frame-ancestors 'self'`,
  `X-Frame-Options: SAMEORIGIN`), so an application embeds a published board with one `<iframe>`; the other pages are still framed by nobody.
- **`POST {prefix}/boards/{id}/published/turn`**: a turn about the publication in force, or (`?revision=`) an earlier publication. The route reads that
  revision from the store as the board's context, and the turn only answers, whoever asks; nothing published is 404. The request body is a turn's.
- **The assistant can read what the screen shows.** A page that draws a board offers the tool `read_view`: each tile's title and the values the viewer
  drew, with the board's variables as the person set them (capped per tile and per board, and saying what was left out). The instructions tell the
  model to answer from those values when they hold the answer, to keep the board's conditions when it reads data, and to answer in the language it
  is asked in.
- **The assistant knows what people call things.** `SourceEntity` and `SourceProperty` carry a `Label` and a `Description`, and an enum property
  the labels of its values (`MemberLabels`); the assistant is told them, finds a field or a value by them, and uses them in titles and answers.
  It is now also told the values of an enum, which it had to guess. With `Iyu.UBoard.MainServer` they are the read type's `[Display]`, from
  its next version on; a catalog of your own fills them in where it can. What a caller may not read carries none.
- The assistant is told how a query writes an enum value and follows a link, and, when the host refuses a read of whole rows, to name the
  fields it needs — it used to take that refusal for the whole data set.
- **The screen speaks Korean.** The board list, a board's editor, its history, the steps and messages of a turn and the tiles follow the
  browser's language — Korean or English, English for any other — as the reader's page does. A board's own titles and data are shown as
  they are, and messages of the board check are quoted as the check writes them (English).

### Fixed

- **The history lists the newest revision first**, as it was meant to; it listed the oldest first.
- **An answer-only chat no longer runs an edit the model was not offered.** The screen left the editing tools out of what it declared for a person
  who may not edit, but ran any tool the model named; a model that named one anyway (made up, or put up to it by text it read) had the edit
  saved when the person could edit the board elsewhere. Such a call is now answered with an error and nothing is saved.
- **A guessed name no longer ends the turn.** A read, or an edit's read, that names a field or a data set the catalog does not list is
  answered to the assistant with the names near it, and it may try again in the same turn; the same name again, or a third one, ends
  the turn as before. A field the host lists as locked still stops the turn at once. A host that does not list locked fields gives a
  hidden field and one that does not exist the same answer, so the assistant cannot tell them apart.

## [0.2.1] - 2026-12-17

### Fixed

- **A board read written with percent-escapes is no longer refused before it is saved.** The checks the screen runs before a save
  read a read's path without decoding its query string, so a path such as `$apply=compute(year(Date)%20mul%20100%20add%20month(Date)%20as%20YM)`
  — which the host answers — was refused with "Orders.YM is not a field you can read": the alias went unseen. The path is now read
  the way the host reads it (a `+` is a space, an escape is its character; a broken escape is left as written), and a field the
  `$compute` query option gives is a name the read may use, as one given inside `$apply` already was.
- **`THIRD-PARTY-NOTICES.txt` carries, besides each shipped package's licence, the notice files the package ships** — `NOTICE`
  (Apache-2.0 asks that it travel with the work: `echarts`, `playwright-core`) and the notices of what a package bundles. Before,
  only the first licence file of each package was copied.

## [0.2.0] - 2026-12-14

**Upgrade `Iyu.UBoard.IronHive` with it** (the release of the shared `Iyu.*` number that follows this one): the adapter published
before it does not read `BoardAssistantTurn.Context`, so it would give the model no board and leave the history unchecked — nothing
fails to build or start.

### Breaking

- **The assistant's instructions are written by the host, not sent by the page.** `POST {prefix}/boards/{id}/turn` no longer takes
  `system`, and a field it does not take is now 400 instead of being ignored. The route writes the instructions itself — the board
  language's rules for what the caller may do, built with the screen from the same text the board check enforces — and passes them as
  `BoardAssistantTurn.System`, which is no longer nullable. The board as the store keeps it comes apart from them, as the new
  `BoardAssistantTurn.Context`: an `IBoardAssistant` of your own gives it to the model as a message, not in the instructions, and leaves
  it out of the history it returns. A client that wrote its own turn requests drops `system`; one that relied on sending a board the
  store does not have saves it first.

### Fixed

- A turn can no longer turn the host's model connection to another task, or place words of its own where a guard that skips the
  instructions does not look: the request carries no instructions, and `Iyu.UBoard.IronHive` refuses (400) a history that holds
  instructions, a result for a call that was not made, or a call left without its result.
- The board's own text — titles and notes written by the people who may edit it — is no longer part of the instructions: a host
  whose guard skips the instructions (`ExceptSystemMessages`) now reads it, and the rules tell the model the board is content, not
  instructions to it.
- A host with an assistant whose build carries no instructions (built without Node.js) says so in its log at start, and the turn
  answers 503.

## [0.1.4] - 2026-12-12

### Fixed

- **Behind a proxy that rewrites the scheme or host, a same-origin request is no longer 403.** A browser's
  `Sec-Fetch-Site: same-origin` was compared again through its `Origin` with the address the host sees, which a proxy
  without forwarded headers (or a development proxy that rewrites the host) makes differ. The browser's `Sec-Fetch-Site`
  now decides when it is sent; the `Origin` is compared only for a client that does not send it.

## [0.1.3] - 2026-12-07

### Fixed

- A name followed by a bracket in a read's expression is no longer checked as a field. An unknown function (`toString(`, `format(`)
  used to stop the turn as "not a field you can read", with fields offered whose names happened to share letters with the function;
  it is now refused before the read is sent as a function the server does not have, with the OData functions listed, and the
  assistant tries again. Arithmetic written with `*` or `+` is refused the same way, with the OData words (`add`, `sub`, `mul`,
  `div`, `mod`). A type name in `cast(…, Edm.String)` and the collection before a lambda (`Lines/any(…)`) are no longer read as
  fields either.
- On a board that has no `data` section yet (every new board), adding one entry (`/data/<name>`) is applied as adding the section
  with that entry, instead of being refused because there is nothing at `/data`. The same holds for the other optional sections of
  a board (`variables`, `presets`, `statuses`, `symbols`, `elements`).
- Two adds of the same path in one edit, where the second would replace what the first added, are refused for that reason before
  the board check runs. The board check used to report only the consequence (a layout naming a part that was overwritten).

### Changed

- A refused board edit gets one more try when the second refusal is for a different reason than the first; a second refusal for
  the same reason, or a third refusal, still ends the turn with nothing saved.
- The assistant is told how to put one value per month on an axis — `compute(year(Date) mul 100 add month(Date) as YM)` — and
  that OData writes arithmetic in words and has no `toString` or `format`.

## [0.1.2] - 2026-11-28

### Changed

- When the assistant stops before a read because it named a field the entity does not have, the fields it offers instead are the
  ones whose names are near the guess — sharing a word with it, containing a run of at least three of its letters that covers half of
  it, or a few edits away — nearest first. It used to offer the entity's first fields whatever the guess was, which on a wide entity
  gave neither the model nor the person anything to go on. When no field is near, it offers none and says the catalog lists the
  entity's fields. A field that exists but is hidden by a read policy is answered as before (fields of the same kind first).
- The screen is built on `@iyulab/u-board` 0.46.0 (a category axis follows the field's `names`) and `@iyulab/u-board-mcp` 0.31.0.

## [0.1.1] - 2026-11-26

### Fixed

- The routes answer in camelCase on every host. They followed the host's HTTP JSON options, so on a host that keeps member names as
  written (`PropertyNamingPolicy = null`) the access answer, the board list, the revision list and the publication lines came out in
  PascalCase and the screen, which reads camelCase, showed boards without names and offered no edit to a caller allowed to edit. The
  module now writes its answers with JSON options of its own.

### Changed

- The screen's board list follows an empty page by itself, up to three in a row, and stops at the first page with boards. A page can
  come back empty while the store has more to look at when the caller may view none of the boards it examined.

### Documentation

- `UseIyuBoardTables()`: options built elsewhere for the same context (a test seeding the host's in-memory database) need the same call.

## [0.1.0] - 2026-11-25

### Added

- Board storage for a host that embeds a board viewer and editor: `AddIyuUBoard(o => o.Boards())` registers `IyuBoardService` over the
  host's `IBoardStore`. A board is an opaque JSON document with an append-only revision history; a save names the revision it worked
  from and a save made on a revision the board has moved past changes nothing and answers `Conflict` with the board as it stands. A
  revision is published by pointing the board at it, every publication and withdrawal adds a line to a history that only grows, and
  `FindLastAcceptedPublicationAsync` walks that history for the newest earlier publication a viewer accepts, since a lower revision
  number is not necessarily one that was ever published. `ListEarlierPublicationsAsync` gives that same list with the documents, for a
  host whose check of a document runs in the browser and not on the server. Rolling a publication back is publishing an older revision.
- The layer is explicit: nothing is registered until `AddIyuUBoard` is called, a call that names no part does not start, and `Boards()`
  without an `IBoardStore` does not start. The message names what is missing.
- The package depends on neither Entity Framework Core nor `Iyu.Core`; `Iyu.UBoard.EntityFrameworkCore` keeps the three tables in the
  application's own `DbContext`.
- The package references the ASP.NET Core shared framework for its routes.
- Board routes: with `Boards()` on, `app.MapIyuUBoard()` also serves the board store under `{prefix}/boards` — make (`POST {id}?name=`, 201 or
  409 with the board that exists), read, save by revision (`PUT {id}?expected=`, 409 with the board as it now stands), rename, delete, the
  revision list and each revision, publish, withdraw, the publication history, the published revision (204 while nothing is published),
  the fallback list, and a paged board list. Bodies are the board as `{ id, name, revision, publishedRevision, document }`. The routes
  need a signed-in caller (or the policy in `IyuUBoardOptions.Policy`) and a same-origin request; a body must be JSON, a value the service
  refuses is 400, a document over 4 MiB is 413, and the history names the caller by name, else by the `sub` claim.
- Who may do what to which board is the application's to say: `IBoardAccess` answers, per person, whether they may view, make, edit, publish or delete a board (`BoardAction`), and is told when a board was just made (`CreatedAsync`) so the application records its owner in its own permission model. Every board route asks it and the answer is enforced there: a board the caller may not view is 404 on every route (it looks like a board that does not exist), a thing they may not do to a board they can view is 403 and changes nothing, a list holds only the boards the caller may view, and a board's answer carries `can: { edit, publish, delete }` so a screen can show it read-only. `GET {prefix}/access` answers `{ create }` for a screen that offers a new-board button. The layer fails closed: `Boards()` without a registered `IBoardAccess` does not start (the message names it); a host with no board-level rules registers `EveryoneSignedInBoardAccess` by name. There is no access store and no sharing screen.
- The board list is a page of what the caller may view, whatever the host hides: `GET {prefix}/boards?skip=&take=` walks the store in id order, leaves out the boards the caller may not view, and stops at `take` of them, so a page is as full as the caller's own boards allow and a host that hides most boards does not give a short page that reads like the end. `skip` is an offset into the store, and `take` counts the boards returned, not the store rows looked at. The body is the array of boards; when the store has more to look at, the answer carries `X-UBoard-Next-Skip` with the offset to ask for next (the offset of the first board the caller may view that this page did not take, or where the look stopped), and leaves the header out when nothing is left. One request looks at no more than 1000 boards, so a caller who may view nothing cannot make it walk an unbounded store: when that bound is reached the page can be short or empty and the header says where to go on. A reader follows the header and not the length of the page: advancing `skip` by `take` instead can show a board on two pages, because a page may reach past the rows `skip + take` counts.
- Ready-made board tables in `Iyu.UBoard.EntityFrameworkCore`: `IyuBoardRow`, `IyuBoardRevisionRow` and `IyuBoardPublicationRow`
  (tables `IyuBoards`, `IyuBoardRevisions`, `IyuBoardPublications`), `ModelBuilder.ApplyIyuBoardTables()` for a context you write,
  `DbContextOptionsBuilder.UseIyuBoardTables()` to add them to a context that is generated and not edited, and
  `AddIyuUBoard<TContext>()` over them, so a host needs no row types of its own. The adapter now references
  `Microsoft.EntityFrameworkCore.Relational` (the mapping names tables).
- A source catalog: `AddIyuUBoard(o => o.Catalog())` adds `GET {prefix}/catalog`, the entities, properties (name, type, nullable, readable,
  and the members of an enum) and links a board can be built from, as the signed-in caller may read them. The port is `IBoardSourceCatalog`,
  which a host implements for the way it serves its data; a host that does not register one does not start. Without `showUnreadable` an
  entity or property the caller may not read is not listed; with it, it is listed and marked not readable, and nothing names the policy.
- `Iyu.UBoard.MainServer`, an adapter in a package of its own (on the shared `Iyu.*` number): `AddIyuUBoardMainServerCatalog()` implements the catalog over the OData
  model of `Iyu.MainServer` and the read policies declared with `Authorize` and `AuthorizeProperty` (or the host's fallback policy), so the
  catalog agrees with what the OData surface would let that caller read.
- An assistant for a board's chat, behind a port: `IBoardAssistant` takes one turn of a conversation about the open board — the conversation so far, the board as stored, and the tools the caller can run — and answers with the tools to run or the assistant's words. The package depends on no model library: the model, its key and the loop that talks to it are an implementation's to provide. A turn is state-free (the history an answer returns is handed back, unread, with the next request) and the tools run where the caller is, as the person, so one question can take several turns. With an implementation registered, `MapIyuUBoard` also serves `POST {prefix}/boards/{id}/turn`; with none the route is not mapped.
- Every turn is asked of `IBoardAccess` before the assistant hears of it. A caller who may not view the board gets 404 whatever they sent; a caller who may view but not edit gets an answer-only turn: a tool the screen did not declare as only reading (`edits: false` on its declaration) is withheld from the assistant, and the answer says `answerOnly: true`. The declaration is the screen's own word, so this keeps the assistant from being offered an edit the person may not make and does not itself stop one — saving a revision is still refused with 403. A board that has not been saved yet is an empty one that its first save would make, so whoever may make boards may start it. A request must be JSON, same-origin and at most 1 MiB (counted as it is read), name at most 32 tools in plain words, and be either a message or the results of the tools the last answer asked for; anything else is 4xx and never reaches the assistant. A failure is answered with its kind only (`BoardAssistantException.Kind`; 429 for `ratelimit`, 502 otherwise) and what the service said stays in the host's log.
- `GET {prefix}/access` answers `{ create, assistant, catalog, dataRoot }`: whether the caller may make boards, whether an `IBoardAssistant` is registered (so a screen leaves its chat out when there is none), whether the source catalog is on, and where the host serves its OData.
- `Iyu.UBoard.IronHive`, an adapter in a package of its own (on the shared `Iyu.*` number): `AddIyuUBoardIronHive(o => { o.BaseUrl = …; o.ApiKey = …; o.Model = … })` registers an `IBoardAssistant` that runs `IronHive.Agent` over a model service reached through IronProw — any OpenAI-compatible service. The address, key, model and the most a reply may take are the host's alone and are set only there (the adapter reads neither the environment nor configuration on its own); a host that names no address or model does not start, and the message names what is missing, never a value. The assistant is asked not to think before it answers, a failure reaches the caller as its kind only (`ratelimit`, `timeout`, `network`, `authentication`, `contextlimit`, `guard`) and cancelling the request ends the turn. The model service is built on a provider of the adapter's own, so it is not the host's `IChatClient`.
- The board screen, carried by the package: `AddIyuUBoard(o => o.Boards().Screen())` and `MapIyuUBoard()` serve `{prefix}/ui` (the boards the caller may open, each with what they may do to it, and a dialog that makes a new one when `IBoardAccess` lets them) and `{prefix}/ui/boards/{id}` (one board: the viewer, the revision history, publishing and rolling back, and — when an `IBoardAssistant` is registered — the assistant's chat, which answers questions or changes the board by talking). The screen shows what the person may do (`can` on each board) and every route still enforces it: a person who may only read a board gets an answer-only chat and no Publish or Restore, a person who may not make boards gets no new-board button. A page is asked of `IBoardAccess` like the board's data: 404 for a person who may not view it, the same 404 as for a board that is not there. `Screen(dataRoot)` names where the host serves its OData (default `/$data`), which the screen's boards read their values from. The screen has no catalog pane: what a person may read is the assistant's to look up.
- The board list renames and deletes: each row has a menu with Rename and Delete, offering only what the host's `can` says the person may do (`edit` for a rename, `delete` for a delete; a row with neither has no menu), and the routes refuse the rest whatever the page shows. A delete asks first and says that the revisions and the publication history go with the board. The list is read a page of 50 boards at a time, and it offers the rest exactly when the host says there is more to look at (see the board list's `X-UBoard-Next-Skip` header above) — a short or even an empty page is not taken for the end, so boards that sit beyond a long run of boards the person may not open are reached.
- What a saved edit drew is read back to the assistant. After a board edit is saved as a revision, the screen draws each part the edit touched the way the viewer does — the same data reads, the same resolution into what the part shows — and returns the result with the answer to the edit, so a model that wrote a total at a pointer the read does not hold, a chart over a field its rows do not have, or a value that comes out 0 although the read holds other numbers sees that while it can still fix it, in the same turn. The answer lists, per part, what it drew (`drew`: a value, the points of a chart and their range, the rows of a table), what is wrong with it and why (`problems`), and the parts whose read matched nothing (`empty`, which is not an error). The model is asked to correct a part that did not draw as intended at most twice in a turn and is told not to edit again after that, so a turn always ends; a look that fails or takes longer than ten seconds leaves the saved edit's answer as it was. The step in the chat says when a part did not draw as intended.
- Every page carries a `Content-Security-Policy` that lets it load only from its own host and run no inline script (`default-src 'none'; script-src 'self'; …; frame-ancestors 'none'`), `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer` and `Cache-Control: no-store`; the files it loads have content-hashed names and are kept for good. The routes keep the same-origin rule of the board routes - a request another site makes (a script, a frame, a fetch) is 403 - with one exception: a person who arrives at one of the two pages by a top-level navigation from another site (a link in a mail, or an identity provider sending them back after sign-in) gets the page. Where the routes are mounted is read from the route the request matched, so `app.MapGroup("/api").MapIyuUBoard()` works. The third-party notices travel with the screen at `{prefix}/ui/third-party-notices.txt` and in the package as `THIRD-PARTY-NOTICES.txt`.
- The screen is built from the web sources in this package's project when it is built, with Node.js 22.12 or later, and embedded in the assembly; nothing built is committed. A build without Node.js still succeeds and says so: such a build has no screen, the host logs that at start, and the screen's routes answer 503 with words that say why (the board routes are not affected). `dotnet pack` refuses to make the package without its screen. `-p:UBoardWeb=false` leaves the screen out on purpose.
- What the screen is made of: `@iyulab/u-board`, `@iyulab/u-board-mcp`, `@iyulab/chat-components`, `@iyulab/components` and `@iyulab/house-style`, at the exact versions the lockfile holds, with React and their dependencies. Every package must be under a permissive licence on an allow-list (MIT, ISC, BSD-2-Clause, BSD-3-Clause, 0BSD, Apache-2.0, and OFL-1.1 for the bundled font), and the build stops, and a test fails, when one is not or when a package has no licence text to ship.
- The board list says who made each board and when it last changed. `BoardSummary` carries `CreatedBy` (who saved the first revision),
  `UpdatedAt` and `UpdatedBy` (when and by whom the current revision was saved) — null when a store does not know — and each entry of
  `GET {prefix}/boards` carries them as `createdBy`, `updatedAt` and `updatedBy`. `Iyu.UBoard.EntityFrameworkCore` reads them from the
  revision table, so no column is added to the board table; a host's own `IBoardStore` can leave them null. The screen's list shows them as
  "Created by" and "Updated". "Created by" is the author of the first revision, not an owner: who owns a board is the host's permission model.
