# Changelog — Iyu.DataQuery

All notable changes to `Iyu.DataQuery` are recorded here. It is versioned on its own line, separate from the other `Iyu.*` packages.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.8.0] - 2026-12-26

### Added

- `SqlServerDataQueryOptions.AcceptedDatabases` — the other databases of the server the SQL Server read user may enter (see Fixed).

### Changed

- On SQL Server a statement is no longer analysed before every run, only after one that failed, to tell the statement's own error from
  one a row caused. SQL Server keeps no plan for that analysis: over a view of nested views it took about 1.8 seconds of every
  question, however fast the statement itself was.

### Fixed

- On SQL Server the read user could read another database of the same server when that database lets its `guest` connect: whatever
  `public` may read there, although the user is meant to read the registered views and nothing else. `SqlServerGuard` refuses a name
  with a schema, so a statement it passed did not reach there. Every run now asks which other databases the user may enter and refuses
  to run while there is one. **After upgrading**, a server with such a database closes the executor until `REVOKE CONNECT FROM guest`
  is run in it, or `AcceptedDatabases` names it; the log names the databases. The application's login must be able to see every
  database (`VIEW ANY DATABASE`, which `public` has by default). `master`, `tempdb` and `msdb` need their `guest`: what `public` may
  read there stays readable to the user, and the guard is what keeps a statement out.

## [0.7.0] - 2026-12-26

### Added

- **`Iyu.DataQuery.SqlServer`** — questions answered from SQL Server. `AddIyuDataQuerySqlServer` registers `SqlServerGuard`, which reads
  a statement with Microsoft's T-SQL parser, and an executor that runs it as a database user without a login on a connection that
  cannot go back to the application. A registered view that filters must read a multi-statement function: SQL Server has no
  `security_barrier`, and a plain view lets a statement's condition see the rows it filters out. New dependencies of this package:
  `Microsoft.Data.SqlClient` and `Microsoft.SqlServer.TransactSql.ScriptDom` (MIT).

- `ISqlGuard.DialectNotes` — a line the prompt says about the SQL the guard reads. The SQL Server guard says there that `AVG` and `/`
  of whole numbers drop the fraction: two models asked for an average number of days both got the truncated one without it.

### Changed

- The guards' default functions include ranking and neighbouring rows: `row_number`, `rank`, `dense_rank`, `lag`, `lead`,
  `first_value`, `last_value`. «The largest order of each team» and «change from last month» were refused before.
- `DataQueryPeriod.IsUsedBy` also reads a day written `'yyyyMMdd'`, the form T-SQL is often written with.

- **Breaking:** `PostgreSqlGuard` and `PostgreSqlGuardOptions` moved to the `Iyu.DataQuery.PostgreSql` package and namespace, so that
  `Iyu.DataQuery` holds nothing of one database. A file that calls `AddIyuDataQueryPostgreSql` already has the `using`; one that names
  the guard without it adds `using Iyu.DataQuery.PostgreSql;`, and a project that uses the guard alone references that package.
- **Breaking:** `ISqlGuard` has a `Dialect`: the name of the SQL it reads, which the prompt asks the model for. A guard of the
  application's own adds it; with `PostgreSqlGuard` the prompt is what it was. `DataQueryContext.Dialect` carries it to a
  `DataQueryPrompts` that writes its own instructions.

## [0.6.2] - 2026-12-23

### Fixed

- On .NET 11 a correct answer about a `double` or `real` column could be withheld as `Unverified`: .NET 11 converts such a value to
  `decimal` without rounding, so the result was read as `49.969999999999998863…` and not as `49.97`. A `real` column had the same on
  .NET 10 (`1.1` read as `1.10000002384186`). Both are read as the number they show.

## [0.6.1] - 2026-12-23

### Fixed

- A question asked in parts lost the parts already answered when a model call of another part timed out, came back empty or was cut
  off: the exception ended the whole question. That part is now `Failed`, with the call's code (`timed_out`, `empty`, `truncated`) in
  `Code`, and the others keep their answers. 🔇 no build-time signal: code that reads `Code` of a failed part meets these three beside
  the executor's. When no part was answered and a model call was among the failures, the exception is thrown as before, and so is
  `blocked` or `not_configured` of any part.
- An answer that repeated how many rows it was shown («the first 50 of 120») was withheld as `Unverified`, although the prompt says
  so. That number is now accepted when the prompt shows fewer rows than the result holds.

## [0.6.0] - 2026-12-19

### Fixed

- The result was handed to the model with every letter outside ASCII written as a `\uXXXX` escape, so a name in Korean, or any other
  script, reached the model as codes to decode — and an answer could call a row by a name the result does not hold. Names are now
  written as they are.

### Changed

- The model reads the result as a table instead of JSON, and is told to answer in the language of the question. An application
  that overrides `DataQueryPrompts.AnswerPrompt` or `AnswerInstructions` keeps its own text.
- An answer that states a number the result does not hold is asked for once more before it is withheld: the model is told which
  numbers and writes it again, and the new answer is checked like the first. One more model call for such an answer, none for the
  others. An answer that gives a number to the wrong row is withheld at once, as before. `DataQueryOptions.AnswerRewrites = 0` keeps
  the old behaviour. The stages `answer` and `check` are reported a second time, the first `check` with the detail `rewrite`.

### Added

- `DataQueryOptions.AnswerRewrites` (default 1) and `DataQueryPrompts.AnswerRewrite(unknown)`, the follow-up it sends.

## [0.5.0] - 2026-12-18

### Fixed

- An answer that numbers its own list («1. … 2. … 3. …») was withheld as `Unverified` when a list number was not also a number of
  the result. The numbers of such a list, at the start of lines and counting up from one, are no longer read as the result's.

### Changed

- An answer that gives one row's value to another row («Meetings came to 420,000», where that is what travel spent) is withheld as
  `Unverified`, with the number in `Unknown`. It used to pass, since the number is in the result. A sentence that names one row on the
  way to another's value is withheld too.

### Added

- `AnswerEvidence.ValuesGivenToAnotherRow(answer, rows, language)`: the values an answer wrote right after the label of a row that
  does not hold them.

## [0.4.0] - 2026-12-18

### Changed

- An answer that gives the total of all rows to one of them is withheld as `Unverified`, with the number in `Unknown`. It used to pass,
  since the number is in the result: «meetings came to 605,000», where 605,000 is what every category spent together. An answer that
  names one row on the way to the total, with no number between them, is withheld too.

### Added

- `AnswerEvidence.TotalsGivenToOneRow(answer, rows, language)`: the totals an answer wrote right after the label of one row.

## [0.3.0] - 2026-12-18

### Breaking

- `DataQueryService`'s constructor takes the service provider where it took the model connection. A host that resolves the service from
  its container, as `AddIyuDataQuery` registers it, changes nothing.

### Added

- `DataQueryOptions.StatementConnection` and `DataQueryOptions.AnswerConnection` name the `AddIyuAI(name, …)` connection each half of a
  question goes to; both default to the host's own. The connection that writes the statement (and splits a question) is sent the
  question, the descriptions of the caller's views and what was wrong with a statement, never a value of a result; only the connection
  that writes the answer is. A model service outside can then write the SQL while the data stays with the host's own. A name no
  connection is registered under stops the host, and neither connection stands in for the other.
- `DataQueryExecutionException.FromStatementAlone` — the refusal follows from the statement, whatever the rows hold (an unknown column).
  When the two halves go to different connections, only such a refusal is sent back for a rewrite: that a statement failed on a value
  (a division by zero) says something about the data, so the question ends as `Failed` instead. An executor of your own sets it.

### Changed

- `Iyu.DataQuery.PostgreSql` has the database check a statement before it runs it. Only a refusal from that check keeps the database's
  message; an error while the statement runs is named by its kind, since its message may quote a row.

## [0.2.1] - 2026-12-15

### Fixed

- A column's type is written in parentheses in the SQL prompt (`booked (date) — Day booked`). Written after the name
  (`booked date — …`), a model read the two as one name and wrote a column that does not exist (`booked_date`), most often on the date
  column a question's period is filtered by.
- `PeriodIgnored` is judged on the statement that ran. When the period had already been asked about and a later rewrite (after the
  database rejected the statement) dropped it, the answer came without `PeriodIgnored` and without the warning not to present the
  result as that period's.

## [0.2.0] - 2026-12-14

### Breaking

- `IDataQueryExecutor.RunAsync` takes a `DataQueryStatement` — the text and the values of its positional parameters — instead of a
  string. An executor reads `statement.Sql` where it read the string and sends `statement.Parameters` with it. A call that passes a
  string still compiles: a string converts to a statement without parameters.

### Added

- `DataQueryShortcuts`: the application's own statements in the flow — `BeforeModelAsync` (a registered template, a lookup of its own)
  and `InsteadOfCannotAnswerAsync` (a default for a question the model cannot turn into SQL). Either offers a statement, never an
  answer: it meets the same guard, runs as the caller and its answer meets the same evidence check; refused or rejected, it ends
  without a rewrite. `DataQueryAnswer.Shortcut` names it; progress reports a `shortcut` step.
- `Iyu.DataQuery.PostgreSql`: a statement's parameters are sent as values.
- The question's period: `IDataQueryPeriodReader` (the application's — periods are said in a language) reads it into `DataQueryPeriod`,
  which the SQL prompt gives as dates. A statement that does not filter by it is asked for once more; the rewrite replaces it only when
  it names the period and passes the guard. A period that includes today may be the state now (`KEEP`, `PeriodIsNow`); otherwise an
  unfiltered result is answered as not that period's (`PeriodIgnored`). `DataQueryAnswer.Period`, the `period` progress step, and the
  period's days accepted as evidence. `DataQueryContext` carries `Period`.
- Questions that ask several things: split once by the model (`SplitPurpose`, `MaxBranches`, default 3) when it cannot write one
  statement, or first when `DataQueryPrompts.LooksCompound` says so (default: never). Each part takes the whole flow on its own and is
  not split again. New outcomes `Branched` (`Parts`, joined `Text`) and `AskSeparately` (`FollowUps` = the parts).
- `DataQueryAnswer.FollowUps` on a question that cannot be answered: `DataQueryPrompts.Suggestions`, by default the labels of the
  caller's views.

## [0.1.0] - 2026-12-14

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
- `Iyu.DataQuery.PostgreSql` — the PostgreSQL executor, and `AddIyuDataQueryPostgreSql(registry, o => …)`, which registers it with
  `PostgreSqlGuard` over the one registry, so the views a statement may name are the views the read role is granted. A statement runs
  on a connection of the read role (`ReaderRole`, `ReaderPassword` — a login role of its own, a member of no other role), opened for the
  run and closed after it, in a read-only transaction with a time limit (`StatementTimeout`), capped at `MaxRows` and marked `Truncated`
  past it. The caller's scope (`IDataQueryScope`, the application's own JSON document) is written by the application's connection to a
  table keyed by the read connection's process id; the application's views read it through `iyu_dataquery_scope` with their owner's
  privileges, so neither `set_config` nor `SET ROLE` in a statement changes it. Every run checks on the read connection that the role is
  bounded — no superuser or role attributes, no membership, no privilege on any relation outside the catalogs but the registered views,
  its own or `PUBLIC`'s, table or column, and every registered view a security barrier — and refuses (`unavailable`) when it is not; it
  never falls back to the application's connection. `SetUp` (on by default) creates the scope table and view, the role where the
  application's connection may (its password sent only as a SCRAM verifier, and only when the role cannot log in with it), the revokes
  and the grants of the registered views; a run that is refused or finds the role not ready sets up again, at most once a minute, and
  runs once more only when that made the role ready. `PostgreSqlDataQuerySetup.ScopeObjectsSql` gives the same scope objects for a
  schema applied from files. Without `ReaderPassword` the registration throws, and without an `IDataQueryScope` the host does not start. A rejected statement is reported in the statement's own words (`invalid_query`); a
  data error is named by its kind, without the value. Dates and times come back as ISO text, `timestamp with time zone` in `TimeZone`; a
  value the result cannot carry (a `numeric` NaN, or past `decimal`'s range) is `invalid_query`, asking for a conversion in the statement.
- `IDataQueryScope`: what the views filter rows by for one caller, for an engine adapter to put where the statement cannot reach it.
