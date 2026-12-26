# Limitations

What the packages deliberately do not do, cannot do yet, and the fixed limits a consumer can run into — so it is
learned here rather than in production. Where the [README](../README.md) already states a limit in its section,
this page links there; what the README does not state is spelled out here. What each package throws or answers
when a limit is hit is in [errors.md](errors.md).

## The stack as a whole

The runtime is a library, not an application: no host project, deployment, front end, command line or domain of
its own, and no built-in sign-in page for people — see
[What this stack does and does not do](../README.md#what-this-stack-does-and-does-not-do). Soft delete and
created-by / updated-by columns are the application's. What has not been exercised against a real dependency yet
is listed in the README's status section.

## Data and change feed (`Iyu.Data`, `Iyu.Data.SqlServer`)

- **The change feed runs on SQL Server and PostgreSQL.** On any other provider the host does not start unless
  `IyuChangeFeedOptions.Dialect` supplies one. It cannot be read inside a transaction.
- **A tracked entity needs a single-column key the application sets** (a `Guid`), not one the database generates —
  checked at startup, like the database-computed, indexed `Seq` column.
- Writes that skip `SaveChanges` (`ExecuteUpdate`/`ExecuteDelete`, raw SQL, cascades) are not recorded, and
  `CaughtUpTo` waits for older open transactions — see
  [Reading what changed](../README.md#reading-what-changed-since-last-time).
- `Retention` defaults to keeping every change; a purge deletes in batches of 1,000 (fixed).
- **SQL Server write failures are classified only with `Iyu.Data.SqlServer`** — without it every refusal is the
  neutral `409`. With it, error 547 (foreign key or check) is told apart from SQL Server's English message text;
  a server whose messages are in another language leaves it the neutral conflict. See
  [Write failure responses](../README.md#write-failure-responses).

## Data endpoints (`Iyu.Server.OData`, `Iyu.MainServer`)

- A response carries at most 1,000 rows per page and `$top` at most 1,000, both changeable per set — see
  [How many rows a response carries](../README.md#how-many-rows-a-response-carries). `$expand` nests two levels.
- A change-tracking (delta) page holds 100 rows unless the set or the attribute sets a page size. Only `$select` of
  the set's own properties may accompany it; it is refused on a single entity, on a set that composes its own
  query, and on an untracked set.
- A query construct the authorization check has no rule for is refused (`400`), not run unchecked.
- `If-Match` / ETags are OData only; outside it, use
  [`IfMatchPrecondition`](../README.md#outside-odata-ifmatchprecondition).
- A set added read-only cannot be made writable later — see
  [A set that is only read](../README.md#a-set-that-is-only-read).

## GraphQL (`Iyu.Server.GraphQL`, `Iyu.MainServer.GraphQL`)

Reads only — no mutations yet. Pages hold 100 nodes by default and 1,000 at most; `where`/`order` are off until
enabled and then limited to depth 10 and 200 nodes; a document is limited to 10,000 selections and depth 64. The
GraphQL server's own cost limit can refuse nested pages left at their defaults.

## Identity (`Iyu.MainServer`, `Iyu.MainServer.OpenIdConnect`)

| Option (`IdentityTokenOptions`) | Default |
|---|---|
| `Lifetime` — access token | 1 hour |
| `UserAccessTokenLifetime` | `Lifetime` |
| `RefreshTokenLifetime` | 30 days |
| `ServiceClientValidationWindow` | 30 seconds |
| `SessionRevalidationInterval` | 5 minutes |

A token issued here cannot be revoked on its own; `grant_type=refresh_token` needs the refresh-token ports; a
missed back-channel logout notice is not retried, and a session whose provider sent no `sid` cannot be ended. See
[Identity](../README.md#identity).

## File gateway (`Iyu.FileServer`, `Iyu.FileServer.Azure`)

`MaxBytes` defaults to 50 MiB, and limits in front of the gateway (IIS, a reverse proxy) still apply. There is no
resumable upload and no request-timeout policy of its own — Kestrel's minimum data rate applies. Off Windows the
storage root must support hard links. `AllowedContentTypes` does not sniff content or expand wildcards. See
[File gateway](../README.md#file-gateway-iyufileserver).

## Document conversion (`Iyu.DocConvert`)

Only content types with a known Office/OpenDocument mapping convert; `GotenbergOptions.Timeout` defaults to
120 seconds. See [Document conversion](../README.md#document-conversion-iyudocconvert).

## Reports (`Iyu.Report`)

Excel templates only; no template registry, generation history or endpoints; no barcode library. A function that
throws writes its error into the cell instead of failing the fill.

## Lowline (`Iyu.Lowline`, `Iyu.Lowline.EntityFrameworkCore`)

Every limit is an option with its default in
[Learning from confirmed records](../README.md#learning-from-confirmed-records-iyulowline), except two fixed
ones: a history report names at most 50 refusals, and retention deletes keys in batches of 500. There is no
anonymous mode and no route for aggregates; several nodes need a shared `IDistributedCache`, and the pending-check
count is approximate across them.

## Notifications (`Iyu.Notifications`, `Iyu.Notifications.EntityFrameworkCore`)

An event key or name is at most 200 characters. `InboxRetention` defaults to keeping everything; the clean-up runs
hourly. On SQLite the timestamp columns need `DateTimeOffsetToBinaryConverter`. A failed delivery is logged and
does not undo the inbox item. See [Telling people what happened](../README.md#telling-people-what-happened-iyunotifications).

## Bulk import (`Iyu.BulkImport` and its packages)

At most 50,000 rows, 1,000 columns and 64,000,000 characters of input per import; an id, key or name in the
shipped tables is at most 200 characters; the worker polls every 2 seconds. Writes that bypass the change tracker
cannot be reverted. See [Importing tables](../README.md#importing-tables-people-fill-in-iyubulkimport).

## Boards (`Iyu.UBoard` and its packages)

| Limit | Value |
|---|---|
| A board document | 4 MiB (`413`) |
| An assistant turn request | 1 MiB (`413`) |
| Tools one turn may declare | 32 |
| A board id or name | 200 characters |
| Boards examined per list request | 1,000 |

These are fixed. Board documents are opaque — only JSON validity is checked. A build without Node.js has no
screen. See [Keeping boards](../README.md#keeping-boards-and-their-history-iyuuboard).

## Models (`Iyu.AI`, `Iyu.AI.IronHive`)

`MaxOutputTokens` defaults to 4,096 and `Timeout` to 2 minutes. An endpoint must be `https` (or `http` to this
machine or a host in `AllowHttpHosts`). See [Connecting a model](../README.md#connecting-a-model-iyuai).

## Conversations (`Iyu.AI.Conversations`, `Iyu.AI.Conversations.EntityFrameworkCore`, `Iyu.AI.Conversations.DataQuery`, `Iyu.AI.Conversations.DocumentQuery`)

One engine answers a question; a host with several says which, and an answer is never put together from two. A model asked to choose is sent the question alone, so without rewriting a follow-up is judged by its own words. An answer from documents is checked for the passages it cites and for its numbers, not for what it says in words, and a figure it worked out from them is withheld. The passages it showed are kept with the turn as they were then, also after the document is removed or the person may no longer read it. A question is at most 4,000 characters, a conversation at most 200 turns and a turn at
most 5 minutes unless the options say otherwise. The search looks in titles only. A conversation is one person's: it cannot be shared,
renamed or given back after it is deleted. A page served by another process than the one that answers is told the end of the turn, not
the text on the way, and a stop it is asked for takes up to a second to arrive. While a turn runs its row is read once a second.
A follow-up question is rewritten from the questions before it and not from their answers: «the second one» of a list an answer gave is not
understood. A question that is not clearly a new subject may be given a condition of the one before it; the page shows how it was read. An answer from data keeps the rows it showed with the turn, as they were then, and opening the conversation gives them all. See
[Conversations with an AI](../README.md#conversations-with-an-ai-iyuaiconversations).

## Questions about data (`Iyu.DataQuery`, `Iyu.DataQuery.PostgreSql`, `Iyu.DataQuery.SqlServer`)

**PostgreSQL and SQL Server** — there is no guard and no executor for another database.

| Option (`PostgreSqlDataQueryOptions`, `SqlServerDataQueryOptions`) | Default | Past it |
|---|---|---|
| `MaxConnections` | 2 | — |
| `WaitForConnection` | 10 seconds | `busy` |
| `StatementTimeout` | 5 seconds | `timed_out` |
| `MaxRows` | 200 | the answer is marked truncated |

A rewrite is tried once; 50 rows go into the answering prompt. Besides the refusals the README lists, the PostgreSQL guard
refuses `U&` Unicode-escape literals and empty quoted identifiers, and assumes `standard_conforming_strings = on`.
A result column of a type the executor cannot carry is `invalid_query`.

On SQL Server:

- **A view that filters costs more there.** Its rows are copied out of a multi-statement function before the statement sees them,
  without the table's indexes. Counting 500,000 rows took 1.9 seconds that way and 0.06 without the function (one measurement, SQL
  Server 2022). Keep the function's own `WHERE` narrow, or raise `StatementTimeout`.
- **`master`, `tempdb` and `msdb` stay open to the read user** — SQL Server needs their `guest`, so what `public` may read there
  (the backup history in `msdb`, for one) is kept from a statement by the guard alone. Any other database whose `guest` may connect
  closes the executor unless `AcceptedDatabases` names it.
- A statement that fails is compiled once more to tell its own error from one a row caused, which over deeply nested views can take
  seconds of the time limit. One that runs is not.
- **How long a statement takes is not hidden** — the function keeps values out of errors, not out of timing.
- The guard refuses hints, `PIVOT`, `FOR JSON` / `FOR XML`, `OPENJSON` and every other function used as a table, temporary tables, and
  names with a schema. It compares names without regard to case, whatever the database's collation; two views whose names
  differ only in case cannot both be registered.
- A period the statement works out from `GETDATE()` is not recognised as naming the question's dates, as `current_date` is not.
- Tested on SQL Server 2022 and 2025. Earlier versions and Azure SQL Database have not been tried.

See
[Questions about data](../README.md#questions-about-data-iyudataquery).

## Evidence from documents (`Iyu.DocumentQuery`, `Iyu.DocumentQuery.FluxIndex`)

PostgreSQL with pgvector 0.8 or later; search closes on an older one, and after an embedding-model change until
the next reconcile has embedded every passage again (no search answers from the old model meanwhile). A
document id may not contain `:`. Reconciliation runs every 10 minutes, 100 documents at a time. There is no
unfiltered search. See [Evidence from documents](../README.md#evidence-from-documents-iyudocumentquery).

## Reports and chat (`Iyu.VaultAI`)

- A request to the chat service times out after 10 minutes (`RequestTimeout`); a folder chatbot skips a file larger than
  200 MB instead of uploading it (`MaxFileMB`).
- A generated report is retried at most 3 times, carries at most 8,000 characters of the previous report as
  context, and keeps the newest 30 log files — fixed.
- A folder chatbot's `mcp.json` may name a `url` or a `connector`, not both; a local process (`command`/`args`)
  is refused, and a connector entry takes no `headers`.
- Any signed-in user can ask any chatbot. Several servers sharing a report folder need `ScheduleReports=false` on
  all but one. See [Scheduled reports](../README.md#scheduled-reports-iyuvaultai) and
  [Folder chatbots](../README.md#folder-chatbots-iyuvaultai).

## Workarounds for upstream packages

Each is removed when the upstream release that fixes it is taken.

| Where | Why | Until |
|---|---|---|
| `Iyu.Data.SqlServer` pins `Microsoft.Bcl.Cryptography` | security advisory GHSA-jhxf-6qff-p2jg | `Microsoft.Data.SqlClient` carries a patched version |
| `Iyu.MainServer` pins `Microsoft.Bcl.Cryptography` | security advisory GHSA-jhxf-6qff-p2jg | `Microsoft.IdentityModel` carries a patched version |
| `Iyu.Server.OData` pages, counts and reads a single result asynchronously itself | `Microsoft.AspNetCore.OData` does these synchronously. A `PageSize` set on the attribute keeps the stock synchronous path | it does them asynchronously |
| `Iyu.Server.OData` binds enum items in a collection constant, and writes dynamic-type enum values | `Microsoft.AspNetCore.OData` does not map them through the enum member annotation | it does |
