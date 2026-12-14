# Changelog — Iyu.DataQuery

All notable changes to `Iyu.DataQuery` are recorded here. It is versioned on its own line, separate from the other `Iyu.*` packages.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- `AddIyuDataQuery` and `DataQueryService.AskAsync`: a question end to end over the host's `Iyu.AI` connection — the caller's views
  (`IDataViewAccess`, `DataView`), a statement the model writes, the guard, one rewrite when the refusal or the database's rejection is
  worth one, the run as the caller (`IDataQueryExecutor`, an engine adapter, with coded failures), and an answer kept only when its
  evidence check passes (`DataQueryOutcome`). A cut-off result offers no totals and accepts no sum, count or row count. Prompts in
  `DataQueryPrompts`, replaceable; each step reported through `IProgress`.
- `ISqlGuard` and `PostgreSqlGuard`: a token-level check of the read-only SQL a model writes — one statement, a `SELECT` or `WITH`
  start, registered views only (a made-up name in the registry's pattern is told apart from a table), an allow-list of functions,
  no `INTO`, locking clause, session word or catalog-lookup cast, and a reason code for every refusal (`SqlGuardCodes`). The guard is
  a second line of defence; the boundary is the database's read role and scoped views. A caller view the guard does not know is an
  `ArgumentException`, not a refusal.
- `AnswerEvidence.Check`: every number, date and code in an answer must come from its evidence — result rows, a period, totals
  (`TotalsOf`) and group counts (`CountsOf`); a `PartialList` gives its items but not its length. Korean dates, day ranges, ranks and 만 · 억 amounts with `EvidenceLanguage.Korean`.
- `CodeBlock.Extract`: the query or JSON block out of a model's reply, whatever its fences and explanation.
