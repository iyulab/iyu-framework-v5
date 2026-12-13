# Changelog — Iyu.BulkImport

All notable changes to this package are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## How to read a release here

**`Iyu.BulkImport` is versioned on its own line.** It does not reference `Iyu.Core`, Entity Framework Core or
`Iyu.MainServer`, so a change to those packages does not move this version, and a release of this package does not
move theirs. The other `Iyu.*` packages share one number among themselves (see the repository's `CHANGELOG.md`).

## [Unreleased]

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
