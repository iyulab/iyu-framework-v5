# Changelog — Iyu.Lowline

All notable changes to this package are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## How to read a release here

**`Iyu.Lowline` is versioned on its own line.** It does not reference `Iyu.Core`, Entity Framework Core or
`Iyu.MainServer`, so a change to those packages does not move this version, and a release of this package does not
move theirs. The other `Iyu.*` packages share one number among themselves (see the repository's `CHANGELOG.md`).
`Iyu.Lowline.EntityFrameworkCore` binds to `Iyu.Core` and ships on that shared line; it depends on a minimum version
of this package, which its own release notes state.

Releases up to 0.47.0 are recorded in the repository's `CHANGELOG.md`; this file starts with the release after it.

## [Unreleased]

## [0.58.0] - 2026-12-26

### Changed

- **BREAKING: `ILowlineRecordIndex` is gone.** The engine's `ILowlineStore` now says itself which scopes it holds records for
  (`ReadScopesAsync`) and which ids a scope holds (`ReadRecordIdsAsync`), so a host registers one thing instead of two, and a
  store written for the engine alone — `Lowline.Sqlite`, `InMemoryLowlineStore` — is enough for every pass. **To upgrade:** a
  host that calls `AddIyuLowline<TContext, TRecord, TTuning>` changes nothing in its registration. A host with a store of its
  own moves `ListScopesAsync` and `ListRecordIdsAsync` onto that store under the engine's names and drops the second
  registration. Code that injected `ILowlineRecordIndex` injects `ILowlineStore`. Take `Iyu.Lowline.EntityFrameworkCore`
  of the same release with it: an earlier one was built for the interface that is gone, and the host does not start on the pair.
- **The engine is `Lowline` 0.19.0** (from 0.17.0). A host that also uses `Lowline.Sqlite` or `Lowline.Extensions.AI` takes them at
  the same version.
- A draft that says a suggestion was shown or held back for a field the form does not have is refused, and the record is not
  learned (🔇 no build-time signal). The name was dropped before, and the value counted as typed with nothing in view. What `<lowline-form>` sends
  is unaffected; a page that writes its own draft may send a misspelt name.
- A field left without a suggestion because a value it must not miss was settled before under the same key says `must-catch`; it
  said `unsure` before (🔇 no build-time signal). A page that turns the reasons into text adds this one.

### Added

- A form's definition may carry `revisions`: what became of the codes of a choice field when its list changed. Records settled
  before the change then teach by today's codes.

### Fixed

- A field that was opened empty and saved empty is no longer recorded as emptied by the person.

## [0.57.0] - 2026-12-23

An application on EF Core 11 also needs `Iyu.Lowline.EntityFrameworkCore` 0.65.4, which is versioned with the `Iyu.*` packages.

### Changed

- **The engine is `Lowline` 0.17.0** (from 0.16.0) (🔇 no build-time signal). **Before you deploy**: while a host on this
  version and one on an earlier version share a store, the earlier one fails every proposal, because it cannot read the
  tuning this one stores — replace all of them together rather than one after another. Before going back to an earlier
  version, delete the stored tunings; the engine chooses them again. From this version on, neither is needed.
- A suggestion that rests on another field's value names the record that settled it there last: `record` beside `field` and
  `value` in a proposal's `basis`. It leaves the server only when the form's hook names that record in
  `ViewableRecordsAsync`, as the `id` of a record like the one being written does; the default names none, and then it is
  `null`. A hook that implements the method is now asked for more proposals and with more ids — answer it from one query.
- Thresholds are chosen again when the settlements of one field that teach grew or shrank by a tenth, though the number of
  records stayed.

## [0.56.0] - 2026-12-20

### Changed

- **Every refusal the routes make is Problem Details with a `code`** (🔇 no build-time signal) — `form_unknown`, `record_not_found`,
  `input_refused`, `check_backlog`, `machine_caller`, … (`docs/errors.md`). The `401`, `403`, `404`, `413` and `415` had no body; they have
  one now, without a `detail`, so the form element shows what it showed. An application's `ILowlineRouteRefusals` still decides first.

## [0.55.0] - 2026-12-19

### Fixed

- **A proposal no longer names a settled record the caller may not see** (🔇 no build-time signal). A suggestion that rests on
  a record like the one being written carried that record's id to whoever asked, though records that learn together are not
  always open to the same people. The form's hook is now asked which of the named records the caller may know of —
  `ILowlineFormHook.ViewableRecordsAsync(recordIds, context, user, ct)`, once per proposal and only when one names a record —
  and every other id is `null` in `basis`. The suggestion, its kind and its similarity stay. The default names none.
  **Migrate**: if your screen links to the record a suggestion rests on, implement the method with one query over the ids;
  the engine's own form element does not read them.

## [0.54.0] - 2026-12-18

### Added

- **A refusal about one field names the field and why.** `LowlineRouteRefusal` carries `Field` (the field, by its name in
  the form) and `Reason` (the engine's `RefusalReason`) when the engine refused something about one field — for
  `InputRefused` and for `NotLearned` alike, since a field's name quotes no value. An application can put the refusal beside
  that field in its own words instead of parsing the engine's sentence. `IyuLowlineProposeOutcome` and
  `IyuLowlineSettleOutcome` carry the same two. A refusal that is not about one field leaves both `null`.
  The two are new trailing positional parameters of these three records: a call to their constructors still compiles, but
  code that deconstructs one into a fixed number of variables, or a library built against the previous version, must be
  rebuilt. For `NotOnForm` the field is the name the engine was given — from the caller, or from the form's hook — not one
  of the form's own.

### Changed

- The engine is `Lowline` 0.16.0 (from 0.14.0), which raises `LowlineRefusedException` — still an `ArgumentException` —
  for a refusal about one field. `Iyu.Lowline.EntityFrameworkCore` 0.58.0 to 0.62.0 were built against this engine (0.58.0 to 0.61.0
  against 0.15.0) but declare `Iyu.Lowline` 0.53.1, on which they fail at start with `FileNotFoundException`; with this version they work.

## [0.53.1] - 2026-12-12

### Fixed

- **A permission policy that lists authentication schemes can be a form's policy.** A policy in
  `IyuLowlineOptions.FormPolicies` that named schemes — as every permission policy `AddIyuIdentity` makes does — failed
  every request to the form with 500, so a host could not give two forms different permissions with the framework's own
  policies. Only the policy's requirements are judged now, for the caller the route group admitted: the listed schemes
  take no part and the caller is still never signed in again. A caller without the permission is 403 through the host's
  authorization result handler, as before.
- **A policy name nobody defined stops the host from starting** — `Policy`'s or a form's — instead of failing the first
  request to the routes.
- **Behind a proxy that rewrites the scheme or host, a same-origin request is no longer 403.** A browser's
  `Sec-Fetch-Site: same-origin` was compared again through its `Origin` with the address the host sees, which a proxy
  without forwarded headers (or a development proxy that rewrites the host) makes differ. The browser's `Sec-Fetch-Site`
  now decides when it is sent; the `Origin`, or failing that the `Referer`, is compared only for a client that does not
  send it.

## [0.53.0] - 2026-12-11

### Fixed

- **A proposal with a value in the wrong place is a 400, not a 500.** Several values for a field that takes one stopped
  the engine instead of being refused, so `propose` answered 500. The engine is now
  `Lowline` 0.14.0 (from 0.13.0), which refuses them as input: the route answers 400 and an `ILowlineRouteRefusals` is told
  `InputRefused`, with the engine's sentence in `Detail` when the values were the caller's own and a sentence that quotes
  none when the form's hook made them. Nothing in this package's surface changes; 0.14.0 adds an optional constructor
  parameter to `LowlineForms`, which this package does not call.

## [0.52.0] - 2026-12-08

### Added

- **A form's own authorization policy** — `IyuLowlineOptions.FormPolicies` (form name → policy name), required on top of
  `Policy`. The routes judge it before reading the body or asking the form's hook, for the caller `Policy` already admitted
  and with the form's name as the resource, and a caller it refuses is answered by the host's
  `IAuthorizationMiddlewareResultHandler` like any other policy's. It never signs the caller in again — a form policy that
  names authentication schemes is refused. A policy named for a form that is not defined stops the host from starting.
- **`ILowlineRouteRefusals`** — one optional service that answers the routes' refusals in the application's own shape. Each
  refusal comes as a `LowlineRouteRefusal` (route, form, `LowlineRefusalKind`, the status the route would answer with, and
  the retry delay of a full backlog; a settle's refusal never carries the engine's words); returning `null`, or registering
  none, keeps the responses as they were. Successful answers, cross-site requests and policy refusals do not pass through it.
  Keep the status code: the form element reads it.
- **`IyuLowlineSettleOutcome.Refusal`** (`IyuLowlineSettleRefusal`) says why a settle was refused — no account id claim, no
  record id, a draft too long, or the engine refusing the saved record (`NotLearned`: the record stays saved, nothing was
  learned).

### Changed

- **The engine is `Lowline` 0.13.0** (from 0.12.2). Nothing in this package's surface changes. Before deploying, two facts
  from the engine's release:
  - **Going back to 0.12.2 needs the stored thresholds removed first.** Once 0.13.0 has stored a scope's threshold, 0.12.2
    cannot read it and starting that scope throws `ArgumentException` (`tuning does not read`). Delete the stored thresholds
    only — the records stay — before rolling back.
  - For the same reason, nodes that share one database should not run 0.12.2 and 0.13.0 side by side: a 0.12.2 node can meet
    the same exception.
  - A threshold stored by an earlier engine is chosen again once; a judgement field that holds only spaces is not counted as
    settled.

## [0.51.0] - 2026-12-07

### Added

- **A form hook makes the engine's values and names its choices, so a form needs no propose route of its own.**
  `ILowlineFormHook.ValuesAsync(recordId, requested, context, user, ct)` makes the values the engine proposes from out of what
  the screen sent — derived evidence, the screen's keys turned into the engine's codes. It runs after `OpenAsync` admitted the
  caller, only on the `propose` route (`IyuLowlineProposeService.ProposeRequestedAsync`); `ProposeAsync(values)` still takes
  the values it is handed and reads nothing else. It has a default — the requested values unchanged — so a hook that does not
  need it is not touched. `LowlineFormContext.Choices` gives a decided field's choices as `LowlineChoice(Code, Key, Name,
  InUse)`: a field with choices is suggested only its codes in use (narrowed by `Allowed` when that names the field), and the
  route adds `"choice": { "key", "name" }` to a proposal whose suggestion is one of them. The response is otherwise the
  engine's own — still an array of the engine's proposals.

### Fixed

- **A service the host registers before `AddIyuLowline` is the one resolved.** `IyuLowlineSettleService`,
  `IyuLowlineProposeService`, `IyuLowlineRecoveryService` and `IyuLowlineHistoryService` were added with `Add…`, so the
  framework's — registered last — won over a replacement the host had already made. They are now registered only when the
  host has not registered its own. A host that registers none of them sees no change.

## [0.50.0] - 2026-11-22

### Changed

- **The Lowline engine is now 0.12.2.** A form definition that is not JSON now stops the host as it starts with an `ArgumentException` that names the form (`Form 'order' is refused: its definition is not JSON (…)`), where 0.12.1 let the parser's `JsonException` through with no form name. A definition that is JSON but not an object is refused the same way. A host that matched the old message text (`A form's definition is a JSON object.`) must match the new one; the exception type to catch is `ArgumentException`, with the parser's exception as its inner exception. The engine's own dependencies moved to `Microsoft.Data.Sqlite` 11.0.0 and `Microsoft.Extensions.AI.Abstractions` 11.0.0 (both still `net10.0`).

### Added

- **A history record the engine refuses is now named.** A pass over an `ILowlineHistorySource` used to report only how many records the engine refused, so a host could not tell which row to fix. `IyuLowlineHistoryReport.Refusals` now lists them (`IyuLowlineRefusal`: form, space, record id; the first `IyuLowlineHistoryReport.RefusalsListedLimit` = 50 of a pass, `Refused` still counts them all), and the warning the pass logs carries the same ids (with "and N more" beyond the limit). Only the id is reported: the engine's own refusal message can quote a value the record held, so it is not logged or reported — read the record from your source by its id and compare it with the form's definition. Additive; `Learned`, `Refused` and `Skipped` are unchanged.

## [0.49.0] - 2026-11-15

### Changed

- **The package page opens on a README about this package** rather than on the repository's README (more than two thousand lines, headed with the repository's name): what the package is, the install command, and a link to its section of the repository README.

- **Documentation: Alpine is now exercised.** The package's tests (the engine, the host over two ports, the README's sample host) were run on
  `mcr.microsoft.com/dotnet/sdk:10.0-alpine` (x64, musl) and pass; the README no longer says the package has not been run there.
  The engine still needs `libgcc` at run time, which the .NET images for Alpine have. Alpine on arm64 has not been run.

- **Dependency: `Lowline` 0.11.0 → 0.12.1 — a store keeps every line of a record settled more than once.** The engine's
  `ILowlineStore` contract changed with it: `AddRecordAsync` keeps a settled record's line beside the lines kept before (a record
  reopened and saved, or audited by a second person, keeps its earlier lines); `ReadRecordsAsync` returns every line;
  `ForgetBeforeAsync` removes the records last settled before the cut-off with all their lines; `ForgetAsync` removes every line
  of a record. A host that registers its **own** `ILowlineStore` (any storage other than `Iyu.Lowline.EntityFrameworkCore`) must
  follow it, and its `ILowlineRecordIndex.ListRecordIdsAsync` must still answer each id once. The engine's `InMemoryLowlineStore`
  is the reference. `Iyu.Lowline.EntityFrameworkCore` follows it from the same release; see the repository's `CHANGELOG.md`.
- The engine's new aggregate (`LowlineForms.AggregateAsync`) is reachable from the registered `LowlineForms`; the README says how.
  This package adds no route for it.

## [0.48.0] - 2026-11-09

### Added

- **`Iyu.Lowline`: `ILowlineHistorySource` — start from the records the application already holds.** A new installation's
  engine has learned nothing, so it suggests nothing until people have settled enough new records, and the host had no way to
  bring the application's older records to it (handing them over as the application's own doing is stored but never counted,
  so it cannot produce a suggestion). Implement the interface for a form (opt-in; scoped, next to its hook) and a background
  pass — `IyuLowlineOptions.HistoryInterval` (five minutes; zero turns it off), `HistoryBatchSize` (500 per space per pass) —
  learns the records the store does not hold yet as typed by a person with no suggestion shown. That is a declaration only the
  application can make, which is why the host asks for the records instead of guessing which ones qualify. A record the engine
  refuses is counted and logged and does not stop the batch. `IyuLowlineHistoryService.RunOnceAsync` runs one pass. No change
  for a form without a source.

### Changed

- **`Iyu.Lowline` and `Iyu.Lowline.EntityFrameworkCore` describe themselves on nuget.org.** Both carried the repository-wide one-line
  description of the other `Iyu.*` packages; each now says what it does and what it does not depend on. Package metadata only.

- **`Iyu.Lowline`: the engine is now `Lowline` 0.11.0.** The package carries the engine's native library for Alpine Linux as
  well (`linux-musl-x64`, `linux-musl-arm64`), so the engine can load in an Alpine-based image; it needs `libgcc` at run time,
  which the .NET images for Alpine have. Alpine has not been exercised with this package yet, so the README no longer says it
  cannot run there but still recommends a Debian-based image. 0.11.0 refuses an attestation that names a field the form does
  not decide; the settle route only attests the checks it drew for the fields the form decides, so its behaviour is unchanged.
  A store written by 0.11.0 records the score a judgement gave an answer, and a reader of the same store older than the engine's
  decider 0.10 refuses it — if other processes read the store, move them to 0.11.0 too.

### Breaking

- **Breaking — `Iyu.Lowline`: the host layer no longer assumes Entity Framework; the EF store moves to the new `Iyu.Lowline.EntityFrameworkCore`.**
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
