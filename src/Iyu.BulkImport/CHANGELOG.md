# Changelog — Iyu.BulkImport

All notable changes to this package are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## How to read a release here

**`Iyu.BulkImport` is versioned on its own line.** It does not reference `Iyu.Core`, Entity Framework Core or
`Iyu.MainServer`, so a change to those packages does not move this version, and a release of this package does not
move theirs. The other `Iyu.*` packages share one number among themselves (see the repository's `CHANGELOG.md`).
`Iyu.BulkImport.EntityFrameworkCore` and `Iyu.BulkImport.Excel` ship on this same line, so one release moves all of them, and this changelog describes them all.

## [Unreleased]

## [0.6.0] - 2026-12-23

Raise the three packages together. The tables do not change.

### Added

- **Written forms of the application's own**: an optional `IImportValueReader` rewrites a cell the conversion does not know («2026년 10월 13일»,
  «₩1,200», «(1,200)») into a form it does, before it is converted. The columns keep their types.
- **The issues of many jobs in one list**: `IssuesAsync(query, take, after)` pages through the issues of the jobs not committed yet — by template,
  uploader, code, severity, column, cell text or approval — each with its job and the text of its row. `IssueGroupsAsync(query)` counts them by
  the cell's text, for what one value rule or one new record would settle at once. Jobs stored by an earlier version are listed too.
- **Approving a warning**: `ApproveAsync` takes a warning the target marks `Approvable`, and who, when and why stay on it as on an error. It changes
  nothing about the commit.

### Changed

- **Breaking** (a store of your own): `IImportJobStore` has `IssuesAsync`.
- 🔇 no build-time signal: a target that already marked a warning `Approvable` had its approval refused with `not_approvable`; it is accepted now.

## [0.5.0] - 2026-12-23

### Added

- **Letting an error through with a reason**: a target marks an error `Approvable`, and `ApproveAsync(jobId, issues, reason, userId)` makes its
  row committable; `WithdrawApprovalAsync` takes that back. Who, when and why stay on the issue (`ImportIssue.Approval`), through later
  validations while the target says the same about the same values. A target that checks again while it writes asks
  `ImportRow.IsApproved(issue)`. The tables do not change, and a target that marks nothing works as before.

## [0.4.0] - 2026-12-23

Raise the three packages together.

### Added

- **Committing without the wrong rows**: `CommitAsync(jobId, userId, excludeErrorRows: true)`. The rows left out stay on the job with
  their issues; `ImportJob.ExcludedRowCount` counts them and `CanCommitWithoutErrorRows` says whether the request is possible.
- **Templates kept outside the code**: `IImportTemplateSource`, and `ImportTemplate.Version`, which a job remembers and keeps to.
- **Finding the headers, and linking columns by hand**: when the template's header row does not link every required column, the
  first 20 rows are searched. When none does, the job waits in the new state `Mapping` for `MapAsync(jobId, ImportLayout)`;
  `InputAsync(jobId)` gives the first rows to show. The input is kept with the job.
- **A target can object to a revert**: `IImportTarget.CheckRevertAsync`, inside the revert's transaction. It has a default, so a
  target you have compiles unchanged.
- `RevalidateAsync(jobId)` — validates a validated job again after a value rule or the data changed.

### Changed

- **Breaking**: the tables changed. `IyuImportJobs` has four new columns — `TemplateVersion`, `Target` (text of 200, nullable),
  `Layout` (text, nullable) and `ExcludeErrorRows` (boolean, not null: give existing rows false) — and there is a new table,
  `IyuImportInputs` (`JobId`, text of 64, the key; `Cells`, binary, not null). Add a migration, or take the statements from
  `db.Database.GenerateCreateScript()`. Jobs stored before keep working; their input was not kept, so `MapAsync` throws for them.
- **Breaking**: `CommitAsync` takes `excludeErrorRows` before the cancellation token. Migration: pass the token by name.
- **Breaking** (a store or committer of your own): `IImportJobStore.AddAsync` is given the input, and the store has `InputAsync` and
  `TryReplaceRowsAsync`; `IImportCommitter.RevertAsync` is given the target. `EFImportJobStore` takes an `ImportTemplateCatalog`.
- 🔇 no build-time signal: an input that lacks a required column, has no header or has no data row is now in `Mapping` with no rows;
  it was `Validated` with an error and could only be discarded. A screen that lists states meets the new one, and a request it
  does not take is refused with the new code `mapping`.
- 🔇 no build-time signal: an input whose headers are not in the template's row, but in one of the first 20, is staged from there with
  a `header_moved` warning.
- 🔇 no build-time signal: a commit whose target writes an owned type, a many-to-many link without a class of its own, or an entity with
  complex properties is refused with a `not_revertible` issue. It was committed, and its revert failed or left those values as they
  were while the job said reverted. Give such a link a class, or map those values as columns of the entity.
- 🔇 no build-time signal: a revert is refused (`changed_since_commit`) when a record written since refers, by a cascading or an emptied
  reference, to one the revert would remove. The database deleted that record, or emptied its reference, without a word.
- An input that names no column of a template without required columns is refused as `no_header`; it became rows without a value.

### Fixed

- An issue with row 0 that a target returned from its validation was dropped, so the job could be committed. It is on the job now
  and blocks the commit when it is an error. 🔇 no build-time signal.
- An error with row 0 that a target returned from its write stayed on the job for good, and the job could never be committed. The
  next validation clears it.
- A validation wrote every row of the job back, one statement each, also when nothing about it had changed,
  and a revert read every record with a query of its own. For 3,000 rows that was about a minute each; the validation writes only the
  rows it changed, and the revert reads the records in groups.
- **A revert of a record the target changed without reading it restored the wrong values.** `db.Update(new Item { … })` recorded the new
  values as the ones before, and `db.Remove(new Item { Id = … })` recorded defaults; the revert wrote those and the job said reverted.
  The values before are read from the database now. 🔇 no build-time signal. A job already committed that way keeps what it recorded:
  do not revert it.
- Records the database deletes, or whose reference it empties, along with one the target deletes were not recorded and did not come
  back with a revert.
- Every commit, revert and mapping failed on a context that retries (`EnableRetryOnFailure`), and so did a validation that changed a row.
- A validation that threw left the job `Validating` for good, taken again after every lease. The job is `Validated` with a
  `validation_failed` issue, which blocks the commit, until it is validated again. The same goes for a job staged before its
  template lost a column: that column is passed over.
- A timeout inside the target (`TaskCanceledException`) left the job `Committing` or `Reverting`; it is a failure like any other now.
- A job whose template is not declared any more was taken by the worker again and again. It stops with a `template_missing` issue.

## [0.3.0] - 2026-12-20

### Added

- `IyuImportService.LimitsFor(templateKey)` (`ImportReadLimits`) — the limits a reader applies while building the table, the same
  ones `StageCsvAsync` uses. A reader in another package bounds its input through this public surface.
- `CsvTable.ReadAsync` — `Read` without holding a thread while the input arrives.

### Changed

- `Iyu.BulkImport.Excel` reads its limits through `LimitsFor` instead of members internal to `Iyu.BulkImport`, so it keeps working
  with a later `Iyu.BulkImport` whose internals change.
- A host that replaces `IModelCustomizer` and also calls `UseIyuBulkImportTables()` no longer starts with one of the two silently left
  out: building the context throws and says to call `ApplyIyuBulkImportTables()` from that customizer.

### Fixed

- **A revert goes through when the database kept less than it was given.** What a commit recorded was the entity in memory, and a revert
  compared it with the stored row: a timestamp with more than PostgreSQL's microseconds, a decimal past its column's scale or a value a
  trigger set made every such record look changed, and the whole revert was refused with `changed_since_commit`. On PostgreSQL that
  was practically every entity stamped with the time it was written. The values are now read back from the database inside the commit's transaction. A job committed
  by an earlier version keeps the record it has.
- **`StageCsvAsync` and `StageExcelAsync` take a request body.** Both read their input synchronously, which ASP.NET Core refuses for a
  request body (`Synchronous operations are disallowed`), so staging straight from one always failed; only a form file, which the
  framework has already buffered, worked. They now read asynchronously.
- **`UseIyuBulkImportTables()` adds up with other packages' tables.** It replaced the context's model customizer, so a context that also
  called `UseIyuBoardTables()` kept only the tables of the call written last, and the other package failed on its first use. The
  tables now add up in any order. `Iyu.UBoard` has the same fix and both are needed: with only one of the two updated, the older one
  still replaces the customizer, and the context says so when it is first used instead of losing the tables.

## [0.2.0] - 2026-12-13

### Added

- **`Iyu.BulkImport.Excel`** — a new package on this line. `StageExcelAsync` stages one sheet of an `.xlsx` or `.xls` workbook;
  `ExcelTable.Read` and `ExcelTable.SheetNames` read one without the service. Typed cells become the text the template converts
  (whole numbers without a decimal point, ISO dates and times, error cells as their error text). The file, what an `.xlsx`
  unpacks to (counted as it unpacks), and the cell text a sheet yields are bounded by `MaxInputChars`. An encrypted workbook is
  refused as `malformed`, including one saved with the spreadsheet's default password.
- `ImportInputException.NoSheet` (`no_sheet`) — the workbook has no sheet of the name asked for.

### Changed

- A `DateTime` column reads a date with no time as midnight, and a `Date` column reads a date-time whose time is midnight — a
  spreadsheet shows a date-time cell holding only a date that way, and either form was refused before.

## [0.1.0] - 2026-12-13

### Added

- **Bulk import of tabular input.** `AddIyuBulkImport` with templates declared in code (`ImportTemplate`, `ImportColumn`):
  header matching by text or alias, typed conversion over a closed list of kinds (`ImportValueKind`, spreadsheet serial dates
  included), value rules kept as data (`IImportRuleSource`), and staged rows with per-row, per-column issues.
- **Jobs as a queue.** `IyuImportService` stages an input, lets a person fix rows (`EditRowAsync`), and queues validation,
  commit and revert; a request that conflicts with the job's state is refused with an `ImportRefusalCodes` code. A hosted
  worker (or `ProcessNextAsync`) takes queued jobs under a lease.
- **All-or-nothing commit and revert** through `IImportCommitter`: the target's writes, the record of what they changed
  (`ImportEffect`) and the job's new state commit together; a revert meeting a record changed since the commit is refused
  whole.
- **`CsvTable`** reads RFC 4180 csv and tab-separated pastes, bounded while reading by row, character and cell limits
  (`MaxRows`, `MaxInputChars`, `MaxColumns`).
- **`Iyu.BulkImport.EntityFrameworkCore`**: `AddIyuBulkImport<TContext>` keeps jobs, rows and effects in tables the library
  ships (`ApplyIyuBulkImportTables`, or `UseIyuBulkImportTables` for a generated context), claims and updates jobs with
  guarded single-statement updates, and commits and reverts through the application's own `DbContext`, recording what the
  target changed by watching the context save — checked on revert by concurrency token, or by every value when there is none.
