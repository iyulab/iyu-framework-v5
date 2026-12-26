# iyu-framework-v5

Runtime library for the Iyu stack. Consumed by apps generated from M3L models
via [mdd-booster](https://github.com/iyulab/mdd-booster). Provides a single
`AddIyuMainServer` entry point that wires EF Core, OData, and GraphQL on top of
generator-produced entities, plus optional modules for identity, attachments,
chat, scheduled reports, office-document template rendering, and document-to-PDF
conversion.

Targets .NET 10, and runs in an application on .NET 11 with EF Core 11 (the test suite runs on both). The projects ship as separate NuGet packages. Most share one version; the modules an application can use
without the rest are each versioned on a line of their own ([Upgrading](#upgrading) lists them).

## Role in the stack

A consumer app builds directly on this framework's interfaces, abstractions, and base
classes — `IyuEntity`, `IyuDbContext`, the OData/GraphQL builders, the identity/authorization
primitives — while mdd-booster generates the model-shaped code that sits on top of them from
an M3L model. The split is deliberate: this framework owns the parts that stay the same no
matter what the model looks like (extension points, cross-cutting mechanisms, wiring), so a
consumer app doesn't reimplement them per project; mdd-booster owns the parts that depend on
the model itself. Neither side assumes anything about which app is consuming it.

Why the library is shaped this way — the few rules that hold across every module — is in
[docs/design-principles.md](docs/design-principles.md). What each package throws and answers when something goes
wrong is in [docs/errors.md](docs/errors.md), and what they do not do and the limits they hold is in
[docs/limitations.md](docs/limitations.md). The settings read from configuration are in
[docs/configuration.md](docs/configuration.md), and every route served in [docs/http-api.md](docs/http-api.md).
Which optional module fits which need, and when one does not: [docs/choosing-modules.md](docs/choosing-modules.md).
Step by step from a generated application: [a dashboard people build by talking and read by asking](docs/recipes/dashboard-page.md),
[questions about the application's data, kept as conversations](docs/recipes/ask-your-data.md).
Why the parts meet the way they do: [docs/adr](docs/adr).

## What this stack does and does not do

The stack covers an application's **data layer and the server surface in front of it**: you describe your
data in a model, and it produces the database schema, the entity code, and an OData/GraphQL API over them.
Around that sit optional server modules (identity, file transfer, chat, scheduled reports, notifications,
boards) that a host adds one by one. It is a set of four parts, each published on its own:

- **[M3L](https://github.com/iyulab/m3l)** — the model language and its parser: a `.m3l.md` file in, a JSON
  syntax tree out.
- **[mdd-booster](https://github.com/iyulab/mdd-booster)** (`mdd`) — reads the model and writes SQL, C#
  entities and API registrations, and optionally TypeScript types and forms.
- **[Schemorph](https://github.com/iyulab/Schemorph)** (`schemorph`) — compares a folder of SQL files that
  describe the schema you want with a live database (SQL Server or PostgreSQL) and applies the difference.
- **iyu-framework-v5** (the `Iyu.*` packages, this repository) — the runtime the generated C# runs on, and the
  optional server modules.

What it does not do:

- **It does not build your application.** There is no host project, deployment, or front-end application:
  you write the host, choose the database, and own the business rules. The stack generates the wiring from
  the model to the places those rules plug in, not the rules.
- **It does not ship a general UI component library.** The TypeScript output imports the components you name.
- **The parser does not generate anything.** M3L turns a model into a syntax tree and stops there.
- **The generator does not emit runtime mechanisms** that do not depend on the model — policy evaluation,
  middleware, dependency-injection wiring. Those live in the runtime.
- **The schema tool does not read models.** Schemorph takes ordinary SQL, whoever wrote it.
- **The runtime is a library, not an application.** It has no command line; it is added to a host you write.
- **It has no domain of its own.** There is no industry vocabulary or domain model in any part; the model
  is yours.

The parts exchange plain files or a standard package, so each can be used without the others: parse models
with M3L alone, run Schemorph on SQL you wrote yourself, run `mdd` and apply its SQL with another tool, or
reference only the `Iyu.*` packages a host needs. The one hard dependency is that mdd-booster reads models
through the published `M3L.Native` NuGet package.

**How much the model stands in for.** Counted as non-blank lines of output: a small shop model — five entities and an enum,
36 lines — comes out of `mdd` 0.48.0 as 34 files and 546 lines: 5 SQL files (66 lines), 27 C# entity files (428 lines) and
2 registration files (52 lines). That is the size of what you do not write, and do not keep in step with the model by hand; it is
not a measure of time saved.

## What comes with the stack

What you declare, what the generator writes from it, and what the runtime does once the host references the packages.

**The generator writes** — from the model, on every `mdd build`:

- **Schema:** a table per model with its foreign keys, an index on each foreign key, the `@unique` and `@index` declarations,
  `NOT NULL` unless the field says `?`, and the defaults the model gives; a read view that adds the lookup, rollup and
  computed fields; a view that leaves out the rows whose `deleted_at` is set (below).
- **Entities:** a write class over the table and a read class (`…Ext`) over the view, an interface both implement, the EF
  mapping, a `DbContext` with a set for each, C# enums, and attributes for required, length and decimal digits.
- **Registrations:** every entity's OData and GraphQL registration and OData controller, and — when the Api target is given a
  key template — the permission-key constants. A field marked `@system` is kept off the generic write path.
- **TypeScript,** if asked: entity types, enums and labels, a field schema, forms.

**The runtime provides:**

- **`Iyu.Core` and `Iyu.Data`:** `IyuEntity` (`Id`, `CreatedAt`, `UpdatedAt`) and `IyuDbContext`, which sets the two timestamps
  on save, stores every `DateTimeOffset` as UTC and enums by their wire names; write rules and delete rules that run at save time.
- **`Iyu.MainServer` with `Iyu.Server.OData`:** for each registered set `GET` with the OData query options, `POST`, `PATCH` and
  `DELETE`; row limits and paging; `$metadata`; one error format with stable codes, and database write failures answered as
  `400`, `409`, `412` or `422` by cause; per-entity and per-property authorization declared once; read-only sets and
  restricted verbs; `@odata.etag` and `If-Match` for a set that has a row version.
- **`Iyu.MainServer.GraphQL`:** a query field per entity, as a cursor connection. It reads; writes go through OData.
- **Identity** (in `Iyu.MainServer`): cookie and bearer sessions, permission policies built from your catalog, service
  clients, refresh tokens, external sign-in and session ends — each on by its own call, each asking for its own store.
- **The optional modules** in «Layers»: file gateway, chat, scheduled reports, document templates and conversion, learning
  from confirmed records, notifications, boards.

**You write:**

- The host: `Program`, the database and its provider, the connection string, deployment, and running the schema change.
- The rules: write rules, delete rules, and an endpoint for any change that must not be a plain `PATCH`.
- Who may do what: the permission names and which policy guards which entity; how a person signs in (there is no built-in
  human sign-in endpoint); the stores of the identity surfaces you turn on.
- The screens (the TypeScript output imports the components you name), and a partial class beside a generated entity.

**Audit-style fields — which exist without being declared? None.** The model declares them; the runtime fills some in.

| Field | Declare in the model | Then |
|---|---|---|
| `id` | `id: identifier @pk @generated` | The entity gets the property from `IyuEntity` |
| `created_at`, `updated_at` | Both, as stored fields — once in an interface your models inherit, or in each model. The Sql target alone does not need them (the smallest model below has neither); the Model target refuses a model without them | The entity gets the properties from `IyuEntity`; the runtime sets `created_at` on insert and `updated_at` on every save, whatever the application assigned |
| `deleted_at` | A nullable timestamp of that name | Reads and rollups skip the rows where it is set. Nothing in the runtime sets it, and a generic `DELETE` removes the row: soft delete is your code |
| Row version | A field of type `rowversion` | The database maintains it; the runtime serves it as `@odata.etag` and honours `If-Match` |
| Created by, updated by | Fields of your own | The stack has no such column: you fill them |

## From a model to a database

Three tools, each reading the previous one's output as plain files:

```
tables.m3l.md ── mdd build ──▶ SQL files ── schemorph apply ──▶ database
                    └───────▶ C# entities and registrations that run on this framework
```

- [M3L](https://github.com/iyulab/m3l) is the model language: a Markdown file describing the data.
- [mdd-booster](https://github.com/iyulab/mdd-booster) (`mdd build`) reads the model and writes the SQL for
  its tables and views, plus the C# this framework runs.
- [Schemorph](https://github.com/iyulab/Schemorph) reads a folder of SQL files describing the schema you
  want, compares it with a live database, and applies the difference. It takes ordinary SQL: it does not
  know mdd exists, and mdd does not know Schemorph — which is why this page, and not either README, is
  where the two are connected.

The SQL half, from an empty folder (the same layout «Previewing a model change» below builds on):

```bash
dotnet tool install -g mdd
dotnet tool install -g Schemorph

mkdir -p my-app/schema/model && cd my-app/schema/model
# save tables.m3l.md (the model, below) and mdd.json (after it) in this folder

mdd build .                                   # writes ../db/dbo/Tables_gen/*.sql
schemorph diff  --url "$CONN" --desired ../db  # prints the plan; changes nothing
schemorph apply --url "$CONN" --desired ../db  # runs it
```

`tables.m3l.md` — the smallest model that produces a table (the
[M3L specification](https://github.com/iyulab/m3l/blob/main/docs/specification.md) has the rest of the syntax):

```markdown
# Namespace: hello

## Author
- id: identifier @pk @generated
- name: string(80) @not_null
```

`mdd.json`:

```json
{
  "sources": ["./tables.m3l.md"],
  "targets": [
    { "type": "Sql", "projectPath": "../db", "schema": "dbo", "emitSqlProj": false, "emitRefreshScript": false }
  ]
}
```

With these two files `mdd build .` writes `../db/dbo/Tables_gen/Author.sql`, and `schemorph diff` / `apply` read the `../db` folder.

`emitSqlProj` and `emitRefreshScript` switch off the files only an SSDT project uses; the
[mdd-booster README](https://github.com/iyulab/mdd-booster#readme) says why a post-deployment script does not
belong in the folder you give Schemorph. For PostgreSQL, three things change: set `"dialect": "postgres"` on the Sql
target (the files land in `tables_gen/`); set `"schema": "public"` on it, or whichever schema the connection string's
`Search Path` names — Schemorph refuses SQL qualified with any other schema, and the `dbo` above is a SQL Server name;
and set `SCHEMORPH_PROVIDER=postgres` before giving Schemorph a PostgreSQL connection string, because it assumes SQL
Server until told otherwise. Keep the connection string in the
`SCHEMORPH_URL` environment variable rather than on the command line — Schemorph reads it when `--url` is absent.

Two things about the commands:

- `schemorph diff` exits `2` when changes are pending — that is not an error, and `0` is "nothing to do". It
  prints a plan fingerprint (`planHash`); `schemorph apply --expect-plan <hash>` applies only if the plan is
  still the one you reviewed.
- Changes that would delete data are left out of the plan unless `--allow-destructive` is given (see
  «Previewing a model change» for how to read that safely).

The C# half is what the rest of this page is about: «Minimum consumer» below wires the generated entities to
`AddIyuMainServer`. It asks two more things of the model and the configuration above: a `Model` target (and `Api`) beside the
`Sql` one — with the same `dialect`, since it also names the columns — and the two fields every generated entity carries,
which a shared interface declares once:

```markdown
## Timestampable ::interface
- created_at: timestamp = now()
- updated_at: timestamp = now() @on_update(now())

## Author : Timestampable
```

## Changing a model

Once a database exists, every change to the data follows the same loop:

1. **Edit the model** — `tables.m3l.md`, and `mdd.json` if the set of targets changes.
2. **Regenerate** — `mdd build .` in the folder that holds `mdd.json`. It rewrites every generated file; a model that does
   not validate stops the build before anything is written.
3. **Review what changed** — `git diff` over the generated folders, or the copy-based preview in «Previewing a model
   change» below if you want to see it before the originals are touched. A one-field change touches only that entity's files.
4. **Preview the database change** — `schemorph diff --url "$CONN" --desired ../db`: nothing is applied, and a change
   that would delete data is left out of the plan until `--allow-destructive` is given.
5. **Apply it** — `schemorph apply --url "$CONN" --desired ../db` (add `--expect-plan <hash>` to apply only the plan you
   reviewed).
6. **Build and test the application**, then commit the model and the generated files together.

What is rewritten and what is yours: folders and files whose name ends in `_gen` (`Entity_gen/`, `Tables_gen/`,
`entities_gen.ts`, …) are rewritten by every `mdd build`, so an edit made there is lost on the next one without a
warning — change the model or `mdd.json` instead. Your own code lives outside them: a `partial class` next to a
generated entity, write rules, read policies, the host.

**A new field without `?` is NOT NULL.** On a table that already holds rows there is nothing to fill the new column
with, so `schemorph diff` warns `SCHEMORPH101` and `apply` fails. Declare the field nullable (`bio: string(200)?`) or give it
a default (`age: integer = 0`); the [mdd-booster README](https://github.com/iyulab/mdd-booster#readme) describes both
in its first-run notes.

**Two people changing the same model.** Generation is deterministic — the same model, `mdd.json` and `mdd` version
always write the same files — so merge the model file, which is plain text, regenerate, and commit the result; do not
merge generated files by hand.

When the change is an upgrade of `mdd` or of the `Iyu.*` packages rather than of the model, check «Which `mdd` release
needs which `Iyu.*` release» under «Upgrading» first.

## Layers

| Project | Role |
|---|---|
| `Iyu.Core` | `IyuEntity` base class, marker attributes (`[Lookup]`, `[Rollup]`, `[Computed]`, `[Reference]`), value objects (`PhoneNumber`, `EmailAddress`, `WebUrl`), identity contracts, and the attachment contracts (`IAttachmentStorage`, `FileAccessToken`, `FileAccessTokenService`) |
| `Iyu.Data` | `IyuDbContext` base + `IyuTimestampInterceptor` (automatic `CreatedAt`/`UpdatedAt`) + `IyuDateTimeOffsetNormalizationInterceptor` (normalizes every saved `DateTimeOffset` to UTC) + EF Core `ValueConverter`s for the value objects |
| `Iyu.Data.SqlServer` | `AddIyuSqlServerErrors` — names SQL Server's error numbers by their SQLSTATE, so a failed write is classified on SQL Server (see «Write failure responses»). Reference it only on SQL Server |
| `Iyu.Server.OData` | `IyuEdmModelBuilder.AddEntityPair<TRead,TWrite>(setName)` + generic `IyuODataController<TRead,TWrite>` (CRUD), `$search` binder (searches `[Searchable]` properties when a type declares any, otherwise every string property; a `[Searchable]` reference navigation searches the referenced type's text, one step; `$apply=search(…)` applies the same search before the rest of an apply), `$filter` binder (`in` accepts `[EnumMember]` wire values like `eq`) |
| `Iyu.Server.GraphQL` | `IyuGraphQLSchemaBuilder.AddEntityPair<TRead,TWrite>(queryName, mutationPrefix)` (HotChocolate-based) |
| `Iyu.MainServer` | Composite — `AddIyuMainServer` / `UseIyuMainServer`; also `AddIyuIdentity` / `MapIyuIdentity` (cookie + JWT bearer sessions; service clients, local credentials and refresh tokens each turned on by their own call). Serves OData; carries no GraphQL dependency |
| `Iyu.MainServer.GraphQL` | The GraphQL surface for `AddIyuMainServer` — `options.GraphQL`, `/graphql`. Reference it only if the host serves GraphQL (below) |
| `Iyu.MainServer.OpenIdConnect` | `AddIyuBackChannelLogout` / `MapIyuBackChannelLogout` — receives an OpenID Connect provider's logout notices and ends the sessions opened from the session they name. Reference it only if the host signs people in through an OpenID Connect provider and wants that (see «Identity») |
| `Iyu.FileServer` | `AddIyuFileGateway` / `MapIyuFileGateway` — token-gated byte gateway with a local filesystem backend and a storage port other backends plug into |
| `Iyu.FileServer.Azure` | `AddIyuFileGateway(…, AzureBlobOptions)` — the gateway's Azure Blob backend; a connection string, or a token credential the host supplies (no account key) |
| `Iyu.Server.Chat` | `AddIyuChat` / `UseIyuChat` — bare-chat adapter |
| `Iyu.VaultAI` | `AddVaultAIReports` / `UseVaultAIReports` — scheduled report generation; `AddVaultAIFolderChatbots` — keeps vault-ai chatbots in line with folders |
| `Iyu.Report` | `AddIyuReport` — office-document template rendering via [DocuChef](https://github.com/iyulab/DocuChef); unrelated to `Iyu.VaultAI`'s scheduled reports, see below |
| `Iyu.Lowline` | `AddIyuLowline` — runs the [Lowline](https://github.com/iyulab/lowline) engine in the host over the `ILowlineStore` the host registers for keeping its records; assumes no storage technology (Alpine images: the engine carries a musl build, and this package's tests pass on an x64 Alpine image) |
| `Iyu.Lowline.EntityFrameworkCore` | `AddIyuLowline<TContext, TRecord, TTuning>` — the store over the application's own Entity Framework tables. Reference it only if the records live in your `DbContext` |
| `Iyu.BulkImport` | `AddIyuBulkImport` — host-neutral bulk import of tabular input: a template declared in code, typed conversion, value rules kept as data, staged rows with per-row issues a person can fix, and a job that commits in one step and reverts in one step, worked by a queue; assumes no storage technology and reads csv itself (see «Importing tables people fill in») |
| `Iyu.BulkImport.Excel` | `StageExcelAsync` — one sheet of an `.xlsx` or `.xls` workbook into the staged table, typed cells turned into the text the template converts, bounded by the same limits (including what an `.xlsx` unpacks to) |
| `Iyu.BulkImport.EntityFrameworkCore` | `AddIyuBulkImport<TContext>` — jobs, staged rows and the record of what a commit changed in tables the library ships (`ApplyIyuBulkImportTables`, or `UseIyuBulkImportTables` for a generated context), and commit and revert through the application's own `DbContext` in one transaction. Reference it only if the import lives in your `DbContext` |
| `Iyu.AI` | `AddIyuAI` — the host's one model connection, which its AI features share: an `IChatClient` registered once under a key, every call run under the host's output limit, reasoning effort and time limit, and an empty or cut-off answer turned into an `AIAnswerException` naming the call's purpose; a scripted model for tests. Depends only on the `Microsoft.Extensions.AI` abstractions (see «Connecting a model») |
| `Iyu.AI.IronHive` | `UseIronHive` — the model provider for `Iyu.AI` over IronProw and IronHive: any OpenAI-compatible service the host names, with its own address, key and model, and FluxGuard on requests and answers when the host turns it on |
| `Iyu.AI.Conversations` | `AddIyuAIConversations` / `MapIyuAIConversations` — a person's conversations with an AI: kept, listed, opened and deleted by their owner only, each question answered by an engine you name and streamed as it is made, a turn that finishes whether or not the page is still there; assumes no storage technology |
| `Iyu.AI.Conversations.DataQuery` | `AddDataQueryEngine` — answers those conversations from the application's data through `Iyu.DataQuery`, with follow-up questions made to stand on their own |
| `Iyu.AI.Conversations.DocumentQuery` | `AddDocumentQueryEngine` — answers those conversations from the application's documents through `Iyu.DocumentQuery`: an answer written from the passages the person may read, citing them, and withheld when it does not keep to them |
| `Iyu.AI.Conversations.EntityFrameworkCore` | `AddIyuAIConversations<TContext, TConversation, TTurn>` — the conversations and their turns over two tables of the application's own `DbContext` |
| `Iyu.DataQuery` | `ISqlGuard`, `AnswerEvidence`, `CodeBlock` — questions about the application's data answered from what the caller may see: the contract of a guard for the SQL a model writes, a check that an answer states only what its result holds, the code block out of a model's reply, and `AddIyuDataQuery` — the flow that joins them over the host's model connection and an engine adapter's read-only executor (see «Questions about data») |
| `Iyu.DataQuery.PostgreSql` | `AddIyuDataQueryPostgreSql` — `PostgreSqlGuard`, which checks the SQL a model writes, and the PostgreSQL executor: a statement runs as a read role that can read only the registered views, in a read-only transaction with a time limit, with the caller's scope where the views read it and the statement cannot reach it; the role's bounds are checked on every run. Same line as `Iyu.DataQuery` |
| `Iyu.DataQuery.SqlServer` | `AddIyuDataQuerySqlServer` — `SqlServerGuard`, which checks the T-SQL a model writes, and the SQL Server executor: a statement runs as a user without a login that can read only the registered views, on a connection that cannot go back to the application, with a time limit and the caller's scope where the views read it; the user's bounds are checked on every run. Same line as `Iyu.DataQuery` |
| `Iyu.DocumentQuery` | `AddIyuDocumentQuery<TSource>` — questions answered from the application's own documents: an index that follows the document table, search only over the caller's scopes, and every citation checked against the document as it is now |
| `Iyu.DocumentQuery.FluxIndex` | `AddIyuDocumentQueryFluxIndex` — the index on FluxIndex's PostgreSQL (pgvector) store, with a pool of its own; search closes when pgvector is too old; a changed embedding model is moved to by the next reconcile |
| `Iyu.Notifications` | `AddIyuNotifications` — host-neutral notification routing: events declared in code, recipients resolved from users and roles (and from kinds the application resolves itself), an inbox with read and handled state, and a record of events nobody could be reached for; assumes no storage technology (see «Telling people what happened») |
| `Iyu.Notifications.EntityFrameworkCore` | `AddIyuNotifications<TContext, TInbox, TUnreached, TTarget>` — the inbox, the unreached record and the administrators' target table over the application's own Entity Framework tables (and, with a fifth type, their per-event switches). Reference it only if they live in your `DbContext` |
| `Iyu.UBoard` | `AddIyuUBoard(o => o.Boards().Screen())` — host-neutral board storage and the screen that manages boards: boards as opaque JSON documents, an append-only revision history, saves that name the revision they worked from, a publication pointer with a history to fall back through, access rules the application owns, a port for an assistant's chat, and a list-and-editor screen the package carries; assumes no storage technology (see «Keeping boards and their history») |
| `Iyu.UBoard.EntityFrameworkCore` | `AddIyuUBoard<TContext, TBoard, TRevision, TPublication>` — the boards, their revisions and their publication history over the application's own `DbContext` tables |
| `Iyu.UBoard.IronHive` | `AddIyuUBoardIronHive` — fills the board assistant's port with `IronHive.Agent` over the host's `Iyu.AI` model connection |
| `Iyu.UBoard.MainServer` | `AddIyuUBoardMainServerCatalog` — what a board can be built from is the host's OData model, listed as the caller's read policies allow, with the labels and descriptions its `[Display]` attributes give |
| `Iyu.DocConvert` | `AddIyuDocConvert` — `IDocumentConverter.ConvertToPdfAsync`, backed by a self-hosted [Gotenberg](https://gotenberg.dev) instance |

## Namespaces a consumer needs

Entity classes, the context, and the controllers all sit in different packages, so
a consuming project ends up repeating the same `using` lines in most of its files.
Declaring them once — in `GlobalUsings.cs`, or any file, with `global using` — is
usually less friction:

```csharp
global using Iyu.Core.Attributes;   // Lookup, Rollup, Computed, Reference, Binding, Searchable, DecimalDigits, ElementStringLength, ElementDecimalDigits
global using Iyu.Core.Entities;     // IyuEntity
global using Iyu.Data;              // IyuDbContext
global using Iyu.MainServer;        // IyuMainServerOptions
global using Iyu.Server.OData;      // IyuODataController<,>
```

Take the lines for the packages you actually reference; a project with no OData
surface has no reason for the last one. Anything missing shows up as a normal
`CS0246` naming the type, so the fix is mechanical.

## Minimum consumer

The packages the host references — `Iyu.MainServer`, `Iyu.MainServer.GraphQL` if it serves GraphQL (see below),
and the Entity Framework Core provider package for your database:

```bash
dotnet add package Iyu.MainServer
dotnet add package Iyu.MainServer.GraphQL
dotnet add package Microsoft.EntityFrameworkCore.SqlServer   # UseSqlServer below; another database, another provider package
dotnet add package Iyu.Data.SqlServer                        # SQL Server only: tells its write refusals apart
```

`Order`, `OrderExt` and `AppDbContext` are the entity classes and the context of your own model — the ones
mdd-booster generates, or ones you write, with `AppDbContext` deriving from `IyuDbContext`. Declare their
namespaces as in «Namespaces a consumer needs» above. `WebApplication` comes from the web SDK
(`Microsoft.NET.Sdk.Web`), whose implicit usings cover it.

<!-- minimum-consumer-sample -->
```csharp
using Iyu.Data.SqlServer;               // AddIyuSqlServerErrors — SQL Server only
using Iyu.MainServer;
using Microsoft.EntityFrameworkCore;   // UseSqlServer

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddIyuSqlServerErrors();   // a duplicate, a missing reference, a value too long — not one 409 for all
builder.Services.AddIyuMainServer<AppDbContext>(
    configureDb: db => db.UseSqlServer(builder.Configuration.GetConnectionString("Default")),
    configure: options =>
    {
        options.ODataModel.AddEntityPair<OrderExt, Order>("Orders");
        options.GraphQL   .AddEntityPair<OrderExt, Order>("orders", "order");
        // ...additional pairs, or a generated RegisterEntities(options) call
    });

var app = builder.Build();
app.UseIyuMainServer();
app.Run();
```

**GraphQL is its own package.** `options.GraphQL` comes from `Iyu.MainServer.GraphQL` — reference it and the line
above compiles as written (the property is an extension in the `Iyu.MainServer` namespace); a host that serves only
OData references `Iyu.MainServer` alone and carries none of the GraphQL stack. Serving GraphQL brings HotChocolate,
whose `HotChocolate.AspNetCore` depends on `ChilliCream.Nitro.App` — distributed under the ChilliCream License 1.0,
not an OSI license, with a notice obligation for whoever ships it. A host that never touches `options.GraphQL`
maps no `/graphql`.

Resulting endpoints:
- `GET /$data/$metadata` — OData EDM document
- `GET /$data/Orders?$filter=Status eq 'confirmed'` — OData query
- `POST /graphql` with `{ orders(first: 50) { nodes { ... } pageInfo { hasNextPage endCursor } } }` — GraphQL query (a cursor connection, at most `options.GraphQL.MaxPageSize` rows per request)

### Placing your own middleware

`UseIyuMainServer()` is three calls and nothing else — `UseIyuErrorResponses()`, `UseRouting()`,
`MapIyuMainServer()`.

**Middleware added after it already runs between routing and the endpoints.** The endpoints execute at the end of
the pipeline, so this is the place for middleware that needs the endpoint routing chose — authorization, or
anything of your own that reads it:

```csharp
app.UseAuthentication();   // before or after UseIyuMainServer — it does not read the endpoint
app.UseIyuMainServer();
app.UseAuthorization();    // routing has run; the endpoint has not
app.UseMiddleware<AuditMiddleware>();
```

**When that is not the place you need, make the three calls yourself:**

```csharp
app.UseIyuErrorResponses();   // the exception handler, and error bodies for the OData route's 401/403/404/405
app.UseMiddleware<RequestTimingMiddleware>();   // e.g. something that must run before routing
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapIyuMainServer();       // the OData controllers and every optional surface's endpoints
```

Compose from these two pieces rather than from what they contain: what `UseIyuMainServer()` gains in a later
release it gains in one of them. A pipeline that leaves `UseIyuErrorResponses()` out starts and serves — the
failures under the OData route simply answer with no body — so the host says it once at startup: a warning
under the log category `Iyu.MainServer.Pipeline`. It is a warning, not a refusal to start, because a host may
write those responses itself.

## Identity

`AddIyuIdentity` wires authentication/authorization *infrastructure*: dual-scheme authentication
(cookie for browsers/API clients, JWT bearer for access tokens), per-permission authorization
policies built from a `permissionCatalog`, and the services that open a person's session. It needs
no store. Each further surface is turned on by its own call, and **only a surface that is on asks
for its store**:

| Call | Surface | The app registers |
|---|---|---|
| `AddIyuServiceClients()` | Service clients — the OAuth2 `client_credentials` grant, the owner's management endpoints, and the check of issued tokens against the store | `IServiceClientStore` |
| `AddIyuUserCredentials()` | The local password check — `UserCredentialService` | `IUserCredentialStore` |
| `AddIyuRefreshTokens()` | People's refresh tokens — `UserTokenService`, the `refresh_token` grant | `IRefreshTokenStore` |
| `AddIyuExternalSignIn()` | Sign-in through external providers | `IExternalLoginResolver` |
| `AddIyuSessionEnds()` | Ending a session for good — signing out, signing in again, revoking a refresh token, or the provider's own session behind it ending — so a copy of its cookie or an access token issued in it is refused | `ISessionEndStore` |

A host that registers a surface's store without turning the surface on is refused at startup, with
the call to add in the message. `MapIyuIdentity` maps `POST /api/auth/token` — which answers the
grants that are on, and `unsupported_grant_type` for the rest — and, with service clients on,
`/api/service-clients/*`, the owner's own management endpoints. Those answer only a request that carries a
session cookie: a bearer token — a person's or a service client's — never manages service clients, even when
the host narrows the group with a permission policy that accepts bearer tokens
(`app.MapGroup("").RequireAuthorization("identity.admin").MapIyuIdentity()` narrows who; it does not widen how).
The host's policy is met by the person whose session it is — the person the endpoints act for: a bearer token
that holds the permission, presented beside the session cookie of someone who does not, is answered `403`.
<!-- pinned-by: ServiceClientAdministrationTests.A_service_client_s_token_manages_no_service_client, ServiceClientAdministrationTests.Narrowing_the_owner_endpoints_with_a_permission_policy_does_not_open_them_to_a_bearer_token -->

**An administrator's view of every owner's service clients** is mapped separately, behind a policy the host
names — the framework knows no administrator:

```csharp
app.MapIyuServiceClientAdministration("identity.admin");   // a code from your permission catalog, or any policy
// GET    /api/admin/service-clients[?owner={id}][&issuer={id}]   every owner's clients (no secrets), revoked ones marked
// DELETE /api/admin/service-clients/{id}            revoke one, whoever owns it
// DELETE /api/admin/service-clients/owner/{owner}   revoke every active client of one owner → { "revoked": n }
```

It is the step after a password reset: a reset and a signed-out session do not end the credentials an account
issued, and the owner is the one person who cannot be asked to find them. These endpoints also require a
session cookie, and the policy is met by the person whose session it is: an administrator's bearer token
presented beside someone else's session cookie is answered `403`, as it is alone. The store answers them (`ListServiceClientsAsync`, `DeactivateAsync(id)`,
`DeactivateByOwnerAsync`), and each summary names its owner and who issued it (`ServiceClientSummary.OwnerUserId`,
`IssuedBy`).
<!-- pinned-by: ServiceClientAdministrationTests.Only_the_host_s_administrators_with_a_session_cookie_reach_it, ServiceClientAdministrationTests.An_administrator_s_bearer_token_beside_anyone_s_session_cookie_does_not_reach_it, ServiceClientAdministrationTests.An_administrator_lists_every_owner_s_clients_with_their_owner_and_no_secret -->

**An administrator can also act on a service account's behalf** — issue, rotate and re-scope the credentials held
under an account that is not a person, without holding that account's permissions. The host says which accounts
those are; until it does, an administrator issues nothing:

```csharp
builder.Services.AddScoped<IServiceAccounts, MyServiceAccounts>();   // IsServiceAccountAsync(accountId, ct)
// POST  /api/admin/service-clients                  { ownerUserId, displayName, permissions, expiresAt } → id, clientId, secret
// POST  /api/admin/service-clients/{id}/rotate      a new secret
// PATCH /api/admin/service-clients/{id}/permissions { permissions }
```

The ceiling is the service account's permissions as they are now — the same live ceiling an owner's own
credential has — not the administrator's: an accounts administrator need not hold the business permissions a
scheduler's credential carries (separation of duties). A person's account is refused (`403
owner_not_service_account`): acting in a person's name would hand the administrator that person's permissions.
What it separates is who may mint a credential, not who may use one: an issue or a rotation answers the secret
to the administrator who asked, once, and its holder obtains tokens with the service account's permissions. So each
act is logged with the administrator — refusals too — and the store records the issuer (`InsertAsync(…, issuedBy,
…)`): `?issuer=` finds what a compromised administrator account issued, since its credentials are owned by service
accounts, not by it. A store that existed before `IssuedBy` fills it for its rows with the owner — an owner's own
credential is the only kind there was.
<!-- pinned-by: ServiceClientAdministrationTests.Issuance_is_closed_until_the_host_names_its_service_accounts, ServiceClientAdministrationTests.An_administrator_does_not_act_for_a_person_s_account, ServiceClientAdministrationTests.An_administrator_issues_for_a_service_account_within_the_account_s_permissions_not_their_own, ServiceClientAdministrationTests.Re_scoping_stays_within_the_service_account_s_permissions_as_they_are_now, ServiceClientAdministrationTests.Only_an_administrator_s_session_reaches_the_acting_verbs -->

**There is no built-in human sign-in endpoint, local or federated.** That
is deliberate: how a person is authenticated — the credential check, the route, what the response
says — is the consuming app's, the same way the generic OData controller leaves business validation
to the consumer.

**A wider permission can cover a narrower one.** Each catalog code is a policy of the same name, met by
that code — and by any code declared to imply it:

```csharp
builder.Services.AddIyuIdentity(tokenOptions,
    permissionCatalog: ["orders.read", "orders.write"],
    permissionImplications: [new("orders.write", "orders.read")]);   // orders.write also meets orders.read
```

Implication is transitive, and it applies wherever the framework decides from codes: the policies, and
the rule that a service client never exceeds its owner (an owner holding `orders.write` may give a client
`orders.read`). What is issued is not expanded — a session or token carries the codes it was given.
`PermissionHierarchy.Expand(codes)` gives application code the full set, e.g. to decide what a screen shows.
A code named outside the catalog, or two codes implying each other, is refused at registration.
<!-- pinned-by: PermissionImplicationTests.A_broader_code_satisfies_the_narrower_policy_and_not_the_reverse, PermissionImplicationTests.An_owner_may_delegate_a_code_they_hold_through_implication -->

**An endpoint that names no code.** `RequireAuthorization()` takes a person, by the session cookie or by the application's own bearer
token; a service client is refused with `403`, since nothing there holds it to the codes it was given —
unless a policy on the same endpoint names a permission code, which then decides; a policy that asks for anything else does not let it in. One
for a person in a browser asks for the cookie with `IyuIdentityServiceCollectionExtensions.CookiePolicyName`. An endpoint that says
nothing at all is under the fallback policy, which takes any signed-in caller, a service client among them.
<!-- pinned-by: DefaultPolicyTests.The_applications_own_token_is_a_signed_in_caller, DefaultPolicyTests.The_session_cookie_still_is_and_nobody_is_not, DefaultPolicyTests.A_default_policy_the_application_set_first_is_kept, DefaultPolicyTests.A_service_client_is_let_in_by_a_code_and_not_by_having_signed_in -->

**What the framework does own is the step after: opening the session.** Once the app knows which
account it is, it names that account's subject and the framework assembles the session —
`UserSessionService.SignInAsync(http, subject)` for the session cookie,
`UserAccessTokenService.IssueAsync(subject)` for an access token, `UserTokenService.IssueAsync(subject)`
for an access token with a refresh token.

**A token for one surface only.** When an outside client (an agent, a desktop tool) should use one surface
of the application in the person's name — and nothing else the person can reach — register that surface as a
token resource and require its policy there:

```csharp
builder.Services.AddIyuTokenResource("boards", lifetime: TimeSpan.FromHours(8));

app.MapGroup("/agent/boards").RequireAuthorization(IyuTokenResource.PolicyFor("boards"));
app.MapPost("/account/board-token", async (HttpContext http, ResourceTokenService tokens) =>
    await tokens.IssueAsync(http, "boards") is { Ok: true } t ? Results.Text(t.AccessToken!) : Results.Unauthorized())
   .RequireAuthorization(IyuIdentityServiceCollectionExtensions.CookiePolicyName);
```

The token's audience is the resource's, so every other path refuses it without knowing the resource exists,
and the resource's group refuses everything else — also where an endpoint in it requires a permission as well.
It carries the person's permissions, is issued only to a session cookie for at most the resource's lifetime, and
ends with that session — signing out, or the external provider's session behind it ending — where
`AddIyuSessionEnds` is on; there is no refresh token. All of them ask one port, which every host registers:
<!-- pinned-by: ResourceTokenTests.The_token_names_the_resource_as_its_audience_and_carries_the_person_s_own_permissions, ResourceTokenTests.Every_path_the_application_guards_refuses_the_resource_token, ResourceTokenTests.The_resource_s_group_admits_only_the_resource_token, ResourceTokenTests.An_endpoint_in_the_group_that_asks_for_a_permission_too_still_admits_only_the_resource_token, ResourceTokenTests.It_is_issued_only_inside_a_cookie_session, ResourceTokenTests.A_token_does_not_outlive_the_lifetime_its_resource_was_registered_with, ResourceTokenTests.Signing_out_of_the_session_it_was_issued_in_ends_the_token, ExternalSessionEndTests.A_resource_token_issued_in_the_session_ends_when_the_provider_s_session_behind_it_does -->

```csharp
builder.Services.AddScoped<IUserClaimsSource, AppUserClaimsSource>();

public sealed class AppUserClaimsSource(AppDbContext db) : IUserClaimsSource
{
    // What this person may do here, or null to refuse them (no account, deactivated).
    public async Task<IReadOnlyCollection<Claim>?> GetClaimsAsync(string subject, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([Guid.Parse(subject)], ct);
        if (user is null || !user.IsActive) return null;
        return [.. (await PermissionCodesAsync(user, ct)).Select(code => IyuIdentityClaims.Permission(code))];
    }
}
```

- **The permission claims are not assembled by hand.** A sign-in endpoint that builds its own
  `ClaimsPrincipal` has to remember one claim per granted permission, under the claim type the policies
  read; leave them out and service clients work while every person gets 403. The source is asked
  instead, for the cookie and the token alike, so the two cannot describe the same person differently.
- **The identifier is the framework's to write** — from the subject, as `ClaimTypes.NameIdentifier` in
  the cookie and `sub` in the token (which the bearer handler presents as `ClaimTypes.NameIdentifier`
  too). `IyuIdentityClaims.FindSubject(user)` reads it on either. A source need not answer it; one that
  answers an identifier naming someone else is an error, not a sign-in.
  <!-- pinned-by: UserSessionSignInTests.An_answer_naming_someone_else_signs_nobody_in, UserAccessTokenServiceTests.A_source_naming_someone_else_fails_the_issue -->
- **A host with no `IUserClaimsSource` is refused at startup.** An application that signs no person in
  registers one that answers `null`.
- **A service client's owner is asked too** (with `AddIyuServiceClients`) — by the owner's id as a GUID string,
  when a client is issued or re-scoped, when it obtains a token, and while its tokens are checked. A client never
  carries more than its owner holds now; an owner the source refuses (deactivated) leaves their clients nothing.
  <!-- pinned-by: ServiceClientTokenRevocationTests.OwnerDeactivatedOrNarrowed_RejectsTokenIssuedBefore, ServiceClientServiceTests.Create_RejectsPermsExceedingOwner, ServiceClientServiceTests.Create_ByAnOwnerTheClaimsSourceRefuses_ExceedsEverything -->
- **The source is asked again while a cookie session lives** — every
  `IdentityTokenOptions.SessionRevalidationInterval` (default five minutes; `TimeSpan.Zero` asks on every
  request). A person the source now refuses is signed out; a narrowed permission set replaces the one in the
  cookie, which is re-issued. That is what a refresh does for an access token, and the interval is the longest
  a deactivation or a withdrawn permission takes to reach the cookie. A request inside the interval costs a
  timestamp comparison. The cookie is written again only when there is something to write — claims that
  changed, or, with an interval, the time of the answer (once per interval). With `TimeSpan.Zero` a session the
  source answers the same for is not re-issued at all.
  <!-- pinned-by: UserSessionRevalidationTests.After_the_interval_a_person_the_source_now_refuses_is_signed_out, UserSessionRevalidationTests.After_the_interval_a_withdrawn_permission_is_gone_and_the_renewed_cookie_carries_the_new_answer, UserSessionRevalidationTests.With_a_zero_interval_every_request_asks -->
- **A session belongs to the state of the account it was opened in — answer a security stamp to end the
  others.** Have the source include `IyuIdentityClaims.SecurityStamp(value)` in its answer, with a value that
  changes whenever every open session of the account must end: the password was changed or reset, a second
  factor was added, the person signed out everywhere. A session cookie keeps the stamp it was opened under and
  ends at its next revalidation when the source answers another; a refresh token keeps it too
  (`RefreshTokenRecord.SecurityStamp` — persist it), and presenting one issued under an older stamp revokes its
  family. The comparison is made before the session's claims are replaced by the new answer — a check of your
  own placed after the framework's revalidation sees the account as it is now and always passes, so this is
  where "is this still that session" is decided. A source that never answers a stamp changes nothing. The
  comparison runs both ways: once a source starts answering one, a session or refresh token opened without it
  ends the next time the source is asked (one sign-in at adoption) — and one opened under a stamp ends the same
  way if the source stops answering it, so an account that has a stamp keeps having one. The stamp travels in
  the cookie and in access tokens, which are readable: use a random value stored with the account or a keyed
  digest, never a credential hash itself.
  <!-- pinned-by: UserSessionRevalidationTests.A_changed_security_stamp_ends_the_sessions_opened_under_the_old_one, UserSessionRevalidationTests.A_session_opened_without_a_stamp_ends_once_the_source_answers_one, UserSessionRevalidationTests.A_session_opened_under_a_stamp_ends_once_the_source_stops_answering_one, UserTokenServiceTests.A_changed_security_stamp_ends_the_sign_ins_made_under_the_old_one -->
- **An access token is not looked at again while it lives — unless you ask for it.** By default a person's
  access token is as good as the day it was signed until it expires: a changed password or a deactivated
  account reaches it at the next refresh, which is why its lifetime is kept short
  (`UserAccessTokenLifetime`). `IdentityTokenOptions.ValidateUserAccessTokens = true` checks it on every
  request instead: the source is asked about the token's subject, and the token is refused (`401`) when the
  source declines the subject or answers a stamp other than the one the token carries — the two things that
  end a session cookie. It costs one question to the source per request that presents such a token, and it
  decides only whether the token still belongs to the account: the permissions a token carries stay the ones
  it was issued with until it is refreshed. Service-client tokens have their own check
  (`ValidateServiceClientTokens`, on by default). Separately, where session ends are on, a token issued with a
  refresh token is refused once its sign-in has ended — a store read, not a question to the source (see the
  refresh-token section).
  <!-- pinned-by: UserAccessTokenValidationTests.A_token_issued_before_the_stamp_changed_is_refused_and_one_issued_after_is_not, UserAccessTokenValidationTests.A_token_is_refused_once_the_source_declines_the_account, UserAccessTokenValidationTests.The_comparison_runs_both_ways_as_it_does_for_a_session, UserAccessTokenValidationTests.Left_off_a_token_is_not_looked_at_again_while_it_lives -->
- **A session cookie written by hand is not exempt.** One an endpoint signed in itself, without
  `UserSessionService`, is re-assembled from the source the first time it is presented, by the identifier it
  carries (`ClaimTypes.NameIdentifier` or `sub`): claims the endpoint added and the source does not answer are
  gone, and a cookie carrying no identifier is signed out. The one exception is a host that set
  `AllowExternalIdentityAsSession` (below) — there such a cookie is the provider's identity and is left as it is.
  <!-- pinned-by: UserSessionRevalidationTests.A_hand_built_session_is_reassembled_from_the_source_at_its_first_request, UserSessionRevalidationTests.A_hand_built_session_that_names_nobody_is_signed_out -->
- **An access token cannot be written by hand at all.** A bearer token is not re-assembled while it lives, so
  there is nothing to correct it later — every person's token is signed over what the source answered.
- **One signing algorithm, declared.** Tokens are signed with HMAC-SHA256 under `SigningKey`, and the bearer
  scheme accepts that algorithm and no other: a token signed with another HMAC under the same key is refused,
  as is an unsigned one (`alg: none`).
  <!-- pinned-by: BearerSigningAlgorithmTests.Another_hmac_under_the_same_key_is_refused, BearerSigningAlgorithmTests.An_unsigned_token_is_refused -->

**A cookie lasts as long as the key ring that sealed it.** Cookie sessions are protected by ASP.NET Core
Data Protection, and where its keys live is the application's choice — the framework does not pick a store.
With none configured, the keys stay in the process's own profile directory; inside a container that directory
goes with the container, and every redeploy signs every web user out. So a host that would run that way —
outside Development, no key repository, `DOTNET_RUNNING_IN_CONTAINER` set — **is refused at startup**. Persist
the ring and fix the application name:

```csharp
builder.Services.AddDataProtection()
    .PersistKeysToDbContext<AppDbContext>()      // Microsoft.AspNetCore.DataProtection.EntityFrameworkCore
    .SetApplicationName("my-app");              // or PersistKeysToFileSystem(...) on a mounted volume
```

A deployment that accepts sessions ending with the container sets
`IdentityTokenOptions.AllowContainerLocalKeyRing`. Outside a container the default store (user profile or
registry) outlives the process, so nothing is refused there.

Two recipes for a sign-in endpoint — same shape, only the way the account is established differs:

**Local username/password:**

```csharp
builder.Services.AddIyuUserCredentials();
builder.Services.AddScoped<IUserCredentialStore, AppUserCredentialStore>();   // FindUserByUsernameAsync over your users

app.MapPost("/api/auth/login", async (LoginRequest req, UserCredentialService credentials, UserSessionService sessions,
    HttpContext http, CancellationToken ct) =>
{
    var check = await credentials.VerifyAsync(req.Username, req.Password, ct);
    if (!check.Ok) return Results.Unauthorized();

    return await sessions.SignInAsync(http, check.User.Id.ToString(), ct: ct) ? Results.Ok() : Results.Unauthorized();
}).AllowAnonymous();
```

`UserCredentialService` (registered by `AddIyuUserCredentials`) finds the account, verifies the password against
`IUser.PasswordHash`, and refuses an account that is not active. An account with no password stores no hash
(`null` — `PasswordHash` is `string?`; empty means the same) and is refused as a wrong password (`CredentialFailure.WrongPassword`).
Every check costs one hash verification — an unknown name and an account without a password included — so response time does not tell which names are
accounts, and the password is verified before the account's state is read. The hasher is ASP.NET Core
Identity's `PasswordHasher<T>`: hash a password you store with the same `IPasswordHasher<IUser>`. **Stored
hashes in another format need a hasher that reads them** — register your own `IPasswordHasher<IUser>`; without
it those accounts cannot sign in (a hash it cannot parse is `CredentialFailure.UnreadableHash`, logged as an
error). What follows a check stays yours: `check.Failure` says why it failed (count `WrongPassword` toward a
lockout, but answer the person the same way for all), and a non-null `check.UpgradedPasswordHash` — the hash
was made with older settings — is the value to store in its place.
<!-- pinned-by: UserCredentialServiceTests.An_unknown_name_costs_one_verification_like_a_real_one, UserCredentialServiceTests.An_account_without_a_password_answers_like_a_wrong_one, UserCredentialServiceTests.An_inactive_account_is_told_apart_only_with_its_password -->

**A lockout is the application's to build** — the runtime checks a password and keeps no counter. The parts that
are easy to get wrong:

- **Count `CredentialFailure.WrongPassword` only, against `check.User`** (it names the account the password was
  tried on). `UnreadableHash` is a configuration fault, not a guess — counting it locks people out for your mistake.
  `UnknownUser` has no account to count against; throttle it by client instead, or a stranger can fill your table
  with names.
- **Run the check for a locked account too, then refuse it, and answer it like a wrong password.** Skipping the
  check for a locked account makes its answer faster, and a distinct "locked" answer is louder still — either
  tells a caller which names are accounts, which `VerifyAsync` is built not to do.
- **Keep an account that must never lock.** If the only person who can unlock accounts locks themselves out, no
  one can undo it. Decide which accounts those are (for example, the last active administrator) and, for them,
  slow repeated failures down instead of locking.
- **Reset the count on success, and record who unlocked an account and when.**

Password history and a forced change at first sign-in sit on the same account state and are built the same way:
your store holds the state, `IPasswordHasher<IUser>` compares a candidate with a stored hash.

Sign-out: `await sessions.SignOutAsync(http)` — it also ends the person's session at an external provider
that opened this one (below); for a session opened as above it is the cookie scheme's own sign-out.

**A sign-out removes the browser's cookie — it ends the session only with `AddIyuSessionEnds()`.** A session
cookie is held by the browser: without session ends, a copy of it kept elsewhere is accepted until the cookie
expires, and with sliding expiration that is as long as it keeps being used. Turn them on and the end is
recorded and asked about on every request that presents a session:

```csharp
builder.Services.AddStackExchangeRedisCache(o => { /* ... */ });                     // a cache every instance shares
builder.Services.AddSingleton<ISessionEndStore, DistributedCacheSessionEndStore>();
builder.Services.AddIyuSessionEnds();
```

With them on, `SignOutAsync` ends that session — the person's other sessions are untouched (the security stamp is
what ends all of them) — and `SignInAsync` on a request that already carries a session ends that one before
opening the new one. The store is read on every request that presents a session cookie (twice for one opened
through a provider, below): keep it cheap, and shared — over `AddDistributedMemoryCache()` the record lives in
one process, which is right for a single instance and ends the session on one instance only behind a load
balancer. A cookie this service did not open names no session and cannot be ended this way.
<!-- pinned-by: SessionEndTests.Signing_out_ends_the_session_so_a_copy_of_its_cookie_is_refused, SessionEndTests.Signing_out_one_session_leaves_the_account_s_other_sessions, SessionEndTests.Signing_in_again_ends_the_session_the_request_carried, SessionEndTests.Without_the_call_signing_out_and_revoking_end_only_the_cookie_and_the_refresh_token -->

**External OIDC / AD federation** (a customer-hosted IdP — common in on-premises deployments
where each site brings its own directory):

```csharp
builder.Services.AddIyuExternalSignIn();                          // the scheme that holds the provider's answer
builder.Services.AddAuthentication()
    .AddOpenIdConnect("oidc", opts => { /* Authority, ClientId, ClientSecret from config */ });
builder.Services.AddScoped<IExternalLoginResolver, AppExternalLoginResolver>();

app.MapIyuExternalSignIn();   // GET /api/auth/external/{provider}?returnUrl=…  and  GET /api/auth/external/complete

public sealed class AppExternalLoginResolver(AppDbContext db) : IExternalLoginResolver
{
    // Which local account this external sign-in is — or null to refuse it.
    public async Task<string?> ResolveSubjectAsync(ExternalLogin login, CancellationToken ct)
    {
        var account = await db.ExternalLogins
            .Where(l => l.Provider == login.Provider && l.ProviderKey == login.ProviderKey)
            .Select(l => l.UserId).SingleOrDefaultAsync(ct);
        return account == Guid.Empty ? null : account.ToString();   // or provision one here
    }
}
```

A link (or a button) to `/api/auth/external/oidc?returnUrl=/reports` sends the browser to the provider.
The handler brings it back to `/api/auth/external/complete`, which asks the resolver which local account
this is and opens that account's session with `UserSessionService` — the claims the application's
`IUserClaimsSource` answers, nothing the provider sent. Then it redirects to `returnUrl` (only a path on
this application; anything else is 400) or to `/`. The provider's answer is discarded whatever the
outcome: 401 if there was none, 403 if the resolver or the claims source refuses.
<!-- pinned-by: ExternalSignInEndpointTests.An_identity_the_application_does_not_link_is_not_signed_in, ExternalSignInEndpointTests.An_account_the_claims_source_refuses_is_not_signed_in, ExternalSignInEndpointTests.Completing_without_having_been_to_the_provider_is_401, ExternalSignInEndpointTests.A_return_address_off_the_application_is_refused_at_both_ends, ExternalSignInEndpointTests.The_session_carries_what_the_claims_source_grants_the_account -->

**The provider's identity is not the session.** An external sign-in handler stores what the provider
told it in its `SignInScheme`, and when none is named that is the default sign-in scheme.
`AddIyuExternalSignIn` makes that its own cookie (`IyuExternalSignInDefaults.AuthenticationScheme`, five
minutes), which nothing the application serves accepts. Without it, the default would be the session
cookie `AddIyuIdentity` registered, and the provider's claims would be the session as they stand: anyone
the provider authenticates is signed in whether or not a local account exists, and a claim the provider
sends under the permission claim type (`perm`) satisfies the permission policies. **A host whose handler
would sign into the session cookie is refused at startup**; an application that really means the
provider's identity to be its session (no local accounts, authorization that does not rest on those
claims) sets `IdentityTokenOptions.AllowExternalIdentityAsSession`. With `AddIyuExternalSignIn`, a
`HttpContext.SignInAsync(principal)` that names no scheme also lands in the external cookie — a person's
session is opened by `UserSessionService`, which names its scheme.
<!-- pinned-by: ExternalSignInIsolationTests.What_the_provider_says_is_not_a_session_until_the_application_completes_the_sign_in, ExternalSignInIsolationTests.A_handler_that_would_sign_into_the_application_session_stops_the_host_from_starting -->

The resolver is where each deployment's policy lives: whether a first-seen external identity is
provisioned or must already be linked, and which of its claims fill which local fields. `ProviderKey` is
the person's identifier at that provider (its `sub`) and is unique only together with `Provider` — key
links on the pair. A host that calls `AddIyuExternalSignIn` without registering a resolver is refused at
startup.

**Signing out** of a session the provider opened ends it at the provider too. `MapIyuExternalSignIn`
also maps `POST /api/auth/sign-out?returnUrl=…`, which calls `UserSessionService.SignOutAsync`: the
session cookie ends, and when the provider's handler can sign out (OpenID Connect does — RP-initiated
logout) the browser goes to the provider's end-session endpoint with the identity token the provider
issued (`id_token_hint`), then back to `returnUrl`. That token is kept in the session when the handler
keeps its tokens — set `SaveTokens = true` on it; without it the provider is asked to sign out without
knowing which session. A session with no provider behind it simply ends, and the browser goes to
`returnUrl` (or `/`). Use a form `POST`, not a fetch: the response is a redirect for the browser to follow.
With external sign-in on, a `SignOutAsync()` that names no scheme still ends the session cookie.

**When the provider's session ends somewhere else** — the person signed out of another application under
the same provider, or at the provider itself — nothing above notices: the account has not changed, so no
revalidation would end the session here. A session opened through `MapIyuExternalSignIn` remembers the
provider's session behind it (the identity token's `sid`, when the provider sends one — kept beside the
session's claims, never among them), and session ends (`AddIyuSessionEnds()`, above) make that usable:
`SessionEndService.EndProviderSessionAsync(provider, sessionId)` records that the provider's session is
over, and every session opened from it ends the next time its cookie is presented — on that very request,
whatever `SessionRevalidationInterval` is. A session whose provider sent no `sid` cannot be ended this way.
<!-- pinned-by: ExternalSessionEndTests.A_session_ends_on_the_next_request_once_the_provider_s_session_behind_it_has_ended, ExternalSessionEndTests.Ending_another_external_session_leaves_this_one_alone -->

**What calls it for an OpenID Connect provider is the provider's own logout notice** — OpenID Connect
Back-Channel Logout 1.0, received by the `Iyu.MainServer.OpenIdConnect` package:

```csharp
builder.Services.AddSingleton<ISessionEndStore, DistributedCacheSessionEndStore>();
builder.Services.AddIyuBackChannelLogout();          // turns AddIyuSessionEnds on as well
// ...
app.MapIyuBackChannelLogout();                       // POST /api/auth/external/{provider}/backchannel-logout
```

Register the endpoint's absolute address with the provider as the client's `backchannel_logout_uri`
(`https://app.example/api/auth/external/oidc/backchannel-logout` for a handler added as `"oidc"`), together
with `backchannel_logout_session_required: true`. When the person's session at the provider ends — in
another application, or at the provider — the provider posts a signed logout token there, and every
session this application opened from that session ends on its next request.

- **The token is checked against the handler itself**: the issuer and signing keys of the provider that
  `AddOpenIdConnect("oidc", …)` points at, and its `ClientId` as the audience. Nothing about the provider
  is configured a second time. An identity token is not a logout token and is refused, as is a token that
  carries a `nonce`, lacks the logout event, or is unsigned. It must be signed with an algorithm the
  handler's `TokenValidationParameters.ValidAlgorithms` lists or, when that is unset, one the provider
  advertises in `id_token_signing_alg_values_supported`; a provider that advertises none leaves it to its keys.
  A token signed with a key the provider's document does not list has the document read again once, as the
  handler does for an identity token (`RefreshOnIssuerKeyNotFound`) — a provider that rolled its keys is
  answered at once, not after the document's next scheduled refresh.
- **The token must name the session** (`sid`). One that names only a person (`sub`) is refused with a 400
  rather than half honoured — sessions are not kept by the provider's subject here. That is what
  `backchannel_logout_session_required` asks the provider for.
  <!-- pinned-by: BackChannelLogoutTests.Only_the_provider_s_signature_makes_a_notice, BackChannelLogoutTests.A_token_from_another_issuer_or_for_another_client_is_refused, BackChannelLogoutTests.The_identity_token_the_provider_issued_cannot_be_posted_as_a_notice, BackChannelLogoutTests.A_logout_token_that_carries_a_nonce_is_refused, BackChannelLogoutTests.A_signed_token_that_does_not_name_the_logout_event_is_not_a_notice, BackChannelLogoutTests.A_token_signed_with_an_algorithm_the_provider_does_not_sign_with_is_refused, BackChannelLogoutTests.A_token_that_names_a_person_and_no_session_is_refused_rather_than_half_honoured -->
- **Expiry.** The specification requires `exp` on a logout token; providers in use send none. A token that
  carries one is held to it. One that does not is accepted while it is young — five minutes from `iat` by
  default (`MaxAgeWithoutExpiration`), plus the handler's clock skew — or refused outright with
  `AddIyuBackChannelLogout(o => o.RequireExpiration = true)`.
- **Answers.** 200 with no body when the token is accepted, whether or not anyone here held a session from
  it; 400 with `{"error":"invalid_request","error_description":…}` when it is refused; 404 when
  `{provider}` is not an OpenID Connect handler. The endpoint is anonymous — the signature is what
  authenticates the provider — so it must be reachable from the provider, not only from browsers.
  <!-- pinned-by: BackChannelLogoutTests.A_token_with_an_expiry_is_held_to_it, BackChannelLogoutTests.A_token_without_an_expiry_is_accepted_only_while_it_is_young, BackChannelLogoutTests.An_application_can_require_the_expiry_the_specification_requires, BackChannelLogoutTests.Only_an_OpenID_Connect_handler_receives_notices, BackChannelLogoutTests.The_endpoint_is_the_provider_s_to_call_it_asks_for_no_session -->
- **What it does not cover.** A notice the provider failed to deliver is not retried by anything here, and
  revalidation cannot make up for it: the claims source knows the account, not the provider's session.
  An access token issued on its own (`UserAccessTokenService`) is not tied to the provider's session and is
  not ended by a notice. A refresh-token sign-in is, when the application opened it from that session —
  `UserTokenService.IssueAsync(subject, new SessionKey("oidc", sid), ct)` with the `sid` of the identity token
  it verified: the first refresh after the notice is refused and ends the sign-in, its access tokens included
  (until then, an access token already issued lives out its lifetime), and a session already ended opens no
  sign-in. The notice is kept for the longer of the session cookie's lifetime and `RefreshTokenLifetime`, so a
  refresh token left unused that long still meets it. The store must keep
  `RefreshTokenRecord.ProviderSession`.
  <!-- pinned-by: SessionEndTests.A_sign_in_opened_from_a_provider_s_session_ends_with_it_at_the_next_refresh, SessionEndTests.A_sign_in_is_not_opened_from_a_provider_s_session_that_has_ended, SessionEndTests.A_refresh_presented_again_within_the_reuse_interval_is_refused_once_the_provider_s_session_has_ended -->

**Native/mobile clients (bearer token instead of a cookie):** a client that cannot hold a cookie
session verifies the user by whichever means the app already uses (the local check above, or an
external IdP), then asks `UserAccessTokenService` for an access token — the bearer counterpart of
`UserSessionService.SignInAsync`:

```csharp
app.MapPost("/api/auth/mobile-login", async (LoginRequest req, UserCredentialService credentials, UserAccessTokenService tokens, CancellationToken ct) =>
{
    var check = await credentials.VerifyAsync(req.Username, req.Password, ct);
    if (!check.Ok) return Results.Unauthorized();

    var result = await tokens.IssueAsync(check.User.Id.ToString(), TimeSpan.FromDays(30), ct);
    return result.Ok
        ? Results.Ok(new { access_token = result.AccessToken, expires_in = result.ExpiresInSeconds })
        : Results.Unauthorized();
}).AllowAnonymous();
```

The token is assembled the way a session cookie is: the claims `IUserClaimsSource` answers for the
subject (the permission claims included), and `sub` written from the subject. A subject the source
refuses gets no token (`Ok == false`, `invalid_grant`). Nothing here authenticates — the app has done
that — and `AddIyuIdentity` registers the service; it needs nothing beyond the claims source.
The lifetime argument is optional: unset, it is `IdentityTokenOptions.UserAccessTokenLifetime`, or
`Lifetime` when that is unset too. A longer one serves a client without a refresh flow (a mobile app
queuing work offline), but **a token issued here cannot be taken back on its own** — it names no
sign-in, so neither signing out nor revoking ends it, and a person deactivated after it was issued keeps
it until it expires unless every token is checked against the account
(`IdentityTokenOptions.ValidateUserAccessTokens`). Prefer the refresh flow below for a public client
that stays signed in: with session ends on, revoking its refresh token ends its access tokens too.
<!-- pinned-by: UserAccessTokenServiceTests.A_refused_subject_gets_no_token -->

There is no public way to sign a person's token over claims the caller put together: such a token would
carry whatever permissions the caller wrote, for as long as it lives.

**Refresh tokens (short access, rotating refresh — RFC 9700 §4.14, RFC 8252):** turn them on, register
the store, and sign the person in through `UserTokenService` instead:

```csharp
builder.Services.AddIyuRefreshTokens();                                        // without it, no store is needed
builder.Services.AddScoped<IRefreshTokenStore, EFRefreshTokenStore>();        // your table of RefreshTokenRecord

app.MapPost("/api/auth/mobile-login", async (LoginRequest req, UserCredentialService credentials, UserTokenService users, CancellationToken ct) =>
{
    var check = await credentials.VerifyAsync(req.Username, req.Password, ct);
    if (!check.Ok) return Results.Unauthorized();

    var pair = await users.IssueAsync(check.User.Id.ToString(), ct);
    return pair.Ok
        ? Results.Ok(new { access_token = pair.AccessToken, expires_in = pair.ExpiresInSeconds, refresh_token = pair.RefreshToken })
        : Results.Unauthorized();
}).AllowAnonymous();
```

The client then exchanges its refresh token at the existing endpoint —
`POST /api/auth/token` with `grant_type=refresh_token&refresh_token=…` (form or JSON) — and gets the
next access token and the refresh token that replaces the one it sent. What the flow guarantees:

- **Each refresh token works once.** Presenting one a second time revokes every token descended from
  that sign-in — the server cannot tell the client from whoever copied the token. A client must keep
  the newest refresh token it received; by default, one that retries a refresh whose response it lost
  is signed out.
  <!-- pinned-by: UserTokenServiceTests.A_used_token_presented_again_ends_the_whole_sign_in, TokenEndpointRefreshGrantTests.A_replayed_refresh_token_is_invalid_grant -->
- **A lost response can be retried, if you allow it.** `IdentityTokenOptions.RefreshTokenReuseInterval`
  (default `TimeSpan.Zero` — strict) lets a used refresh token be presented again for that long after
  it was exchanged: the retry gets a new pair and the pair the lost response carried is retired, so the
  sign-in still has one live refresh token. Once that lost pair has been used, or after the interval,
  a second presentation revokes the sign-in as before. The price is that for those seconds a copy of
  the old token works too — set it to the time a retry takes (a few seconds), for clients on networks
  that drop responses.
  <!-- pinned-by: RefreshTokenReuseIntervalTests.A_retry_within_the_interval_gets_a_new_pair_and_retires_the_lost_one, RefreshTokenReuseIntervalTests.The_retired_replacement_presented_later_ends_the_sign_in, RefreshTokenReuseIntervalTests.Outside_the_interval_a_second_presentation_ends_the_sign_in, RefreshTokenReuseIntervalTests.Once_the_replacement_has_been_used_the_old_token_is_reuse_even_within_the_interval -->
- **Every refresh asks `IUserClaimsSource` again.** A deactivated person (the source answers
  `null`) cannot refresh, and a narrowed permission set reaches the next access token — within one
  access-token lifetime. Set `IdentityTokenOptions.UserAccessTokenLifetime` (e.g. 15 minutes) to keep a
  person's access token short without shortening service-client tokens; unset, it is `Lifetime`.
  <!-- pinned-by: UserTokenServiceTests.A_deactivated_person_cannot_refresh_and_the_sign_in_ends, UserTokenServiceTests.A_narrowed_permission_set_reaches_the_next_access_token -->
- **Sign-out**: `UserTokenService.RevokeAsync(refreshToken)` ends one sign-in,
  `RevokeAllAsync(subject)` every sign-in of the person (password change, deactivation). An access token
  names the sign-in it was issued in (`sid`): with session ends on (`AddIyuSessionEnds()`), the access tokens
  of a sign-in that `RevokeAsync` ended are refused from then on — and so are those of a sign-in ended by a
  reused refresh token, a changed security stamp or a declined account. `RevokeAllAsync` ends the refresh
  tokens only; the access tokens of every sign-in at once end with the security stamp
  (`ValidateUserAccessTokens`). Otherwise access tokens already issued run out on their own.
  <!-- pinned-by: SessionEndTests.A_sign_in_ended_by_a_changed_stamp_or_a_declined_account_takes_its_access_tokens_with_it, UserAccessTokenValidationTests.A_token_issued_before_the_stamp_changed_is_refused_and_one_issued_after_is_not -->
- **Lifetime**: `IdentityTokenOptions.RefreshTokenLifetime` (30 days by default), renewed at every
  refresh — a client used at least that often stays signed in.
- **The store** keeps only the token's hash (`UserTokenService.HashRefreshToken`) and must make
  `TryMarkUsedAsync` one conditional write (`… WHERE Id = @id AND UsedAt IS NULL`), so two requests
  racing with one token cannot both win. It also stores `ParentId` — the token each one was issued in
  exchange for — and answers `FindLatestChildAsync(parentId)` (the newest token with that parent; index
  the column), which the reuse interval uses to find the pair a lost response carried.

Without the two ports, `grant_type=refresh_token` answers `unsupported_grant_type` and nothing else changes.
With only one of them, a refresh request fails with an exception naming the missing one.

### Second factors, tenants and devices — where each one goes

Identity has no built-in sign-in, so the questions that hang off signing a person in are answered
by the seams above, not by more types in this package:

- **A second factor** belongs in your sign-in endpoint, between the credential check and
  `SignInAsync` / `UserTokenService.IssueAsync`: nothing is signed in until your code says so, so a
  TOTP check, a mailed code or a hardware key is one more condition there. The token and cookie
  surfaces do not change.
- **Tenant scoping** is a column your models carry and two rules: a global query filter on your
  `IyuDbContext` (`HasQueryFilter(e => e.TenantId == currentTenant)`) — every read surface, OData and
  GraphQL alike, queries through it — and a write rule that stamps or checks the column on the generic
  write path (see «Rules on the generic write path»). Which claim names the tenant is your token's
  content (`IUserClaimsSource`).
- **A device** is already a sign-in: each refresh token belongs to one, `RevokeAsync` ends it, and
  `RevokeAllAsync` ends every one. A list of trusted devices, push endpoints and the like is a model of
  your own, keyed by the person.

### Diagnosing a service client that stopped working

`ServiceClientSummary` — what `ListServiceClientsAsync` returns to an owner — carries two
timestamps that answer different questions, and the pair is what makes a failing credential
diagnosable without reading the database:

| | Means |
|---|---|
| `LastUsedAt` | When it last obtained a token, or `null` if it never has |
| `SecretRotatedAt` | When the secret was last replaced, or `null` if it is still the one issued |

Read together they separate causes that look identical from the outside — the endpoint answers
every rejection with one `invalid_client`, deliberately:

- `SecretRotatedAt` **newer than** `LastUsedAt` — the holder is presenting the previous secret.
  The credential is healthy; the rotation was never delivered.
- `LastUsedAt` is `null` on an active client — the secret never worked at all, so what was
  handed over was wrong from the start.
- Neither, and `IsActive` is false — it was revoked.

`SecretRotatedAt` names one event rather than being a general "last modified": a permission
change is not a rotation, and folding the two into one column puts the owner back to guessing
which happened.

**Implementing the store**: `IServiceClientStore.UpdateSecretAsync` receives the rotation
timestamp — persist it, and return it on the summary. The value is passed in rather than taken
from the store's own clock so that a rotation and a last-use can be compared without having been
stamped by two different machines.

**Server-side diagnosis**: rejected `client_credentials` requests are logged with the cause —
no such client, revoked, expired, or secret mismatch — at `Warning`, against the category
`Iyu.MainServer.Identity.ServiceClientTokenService`. The *response* stays one undifferentiated
`invalid_client` with equalized timing, which is what stops the endpoint confirming which client
ids exist; the log is how the operator, who already has the database, is not left with the same
information as the caller. The secret is never logged in any form.

## Read/Write pair model

Each logical entity has two CLR types:

- **Write type** (e.g. `Order`) — mapped to the base SQL table. Contains only
  stored fields. Used for POST/PATCH/DELETE inside the controller.
- **Read type** (e.g. `OrderExt`) — mapped to a SQL view. Contains stored
  fields **plus** lookups/rollups/computed fields. Exposed as the OData entity
  set and GraphQL query field.

The controller copies overlapping properties from the read body to a fresh
write entity using reflection; extras are dropped. `CreatedAt`/`UpdatedAt`/`Id`
are explicitly excluded because they are owned by the interceptor or the
caller's explicit assignment. On a `PATCH` the drop is not unconditional — an
update that could store *none* of what it was sent is refused rather than
reported as done; see [What a `PATCH` can store](#what-a-patch-can-store).

### Write failure responses

`AddIyuMainServer` wires a global exception handler (`AddExceptionHandler` + `AddProblemDetails`,
completed by `app.UseExceptionHandler()` in `UseIyuErrorResponses()`, the first thing `UseIyuMainServer`
calls) so no unhandled write-path exception
reaches a client raw. A `SaveChangesAsync` failure that surfaces as `DbUpdateException` is answered by
what kind it was, read from the standard SQLSTATE class the provider reports through ADO.NET
(`DbException.SqlState` — this framework references no Npgsql or SqlClient package):

| The data store refused the write because | Status | `code` |
|---|---|---|
| another row already has a value that must be unique (`23505`) | `409` | `UniqueViolation` |
| it removes a row others still refer to (`23503` on a write that removes a row) | `409` | `ReferencedByOthers` |
| it writes a reference to a row that does not exist (`23503` on a write that removes nothing) | `400` | `ReferenceMissing` |
| a value it requires is missing (`23502`) | `400` | `RequiredValueMissing` |
| a value is longer than its column (`22001`) | `400` | `ValueTooLong` |
| a check constraint refuses a value of the row (`23514`) | `400` | `CheckViolation` |
| a value is outside what its column holds — a number past its precision, a date out of range (any other `22xxx`) | `400` | `InvalidValue` |
| the row changed since it was read (`DbUpdateConcurrencyException`) | `409` | `ConcurrencyConflict` |
| another transaction held the same rows at the same moment — serialization failure (`40001`) or deadlock (`40P01`) | `409` | `TransientConflict` |
| anything else, or the provider reports no SQLSTATE | `409` | `Conflict` |

A serialization failure or deadlock answers `TransientConflict` also where no save wraps it — `ExecuteUpdate`,
`ExecuteDelete`, raw SQL, the commit — on any request but a read (`GET`, `HEAD`, `OPTIONS`). Any other failure outside a
save stays a `500`: without the failed rows its SQLSTATE does not say whose fault it is.

A `400` here is the request's value — sending it again fails the same way. `TransientConflict` is the one
refusal where sending the same write again may succeed. `Conflict` is what nothing classified; its sentence names no cause.

PostgreSQL's client reports SQLSTATE; SQL Server's does not — it reports the server's own error
numbers. **On SQL Server, reference `Iyu.Data.SqlServer` and call `AddIyuSqlServerErrors()`**: it
names those numbers by their SQLSTATE (`ISqlStateTranslator`), so the table above holds there too —
`2627`/`2601` unique, `547` foreign key (or `23514` for a check constraint),
`515` required value, `2628`/`8152` too long, `8115`/`220` arithmetic overflow (`22003`), `1205` deadlock victim (`40001`). Error `547` covers both kinds of constraint and only
the message names which; a server whose messages are not English leaves it the neutral `Conflict`
rather than guess. Without the package, every SQL Server refusal is `409 Conflict`,
and the first one logs a warning that says so (any provider that reports no SQLSTATE, when no translator is registered).

```csharp
builder.Services.AddIyuSqlServerErrors();   // order relative to AddIyuMainServer does not matter
builder.Services.AddIyuMainServer<AppDbContext>(...);
```

**A database without the schema** is the one failure that is neither a write's refusal nor a bare `500`. A request — a read or
a write, on the OData route or in GraphQL — that fails because the database has no table or view the host maps (the schema was
never applied: PostgreSQL `42P01`, SQL Server error 208 — which needs `AddIyuSqlServerErrors()` — or SQLite `no such table`) is
answered `500` with `code` `DatabaseObjectMissing` (`ODataErrorCodes.DatabaseObjectMissing`; in GraphQL, `errors[].extensions.code`).
In the Development environment — or wherever `IyuMainServerOptions.IncludeODataErrorDetails` is `true`, for every surface —
the message names the object and says to apply the schema; elsewhere it is the generic message and only the code says what
happened. The provider's own exception is in the server's log, once per request, at Error level.

A write rule that refuses with
`WriteRuleViolationException(code, message)` (`Iyu.Data.WriteRules`) is answered `422` with that
code and message — written for the caller, so they are sent as they are. Every other unhandled
exception still falls through to a generic, structured `500`. No response includes the provider's
message or the exception's type. No opt-in is needed; a consumer that never hits either path pays
nothing for it.

**Under the OData route these are OData errors**, like every refusal the controller makes there —
one format per route, so a client that reads `error.code` reads these too:

```json
{"error":{"code":"Conflict","message":"…","innererror":{"traceId":"00-…"}}}
```

`error.code` is one of the codes above, `DatabaseObjectMissing` (500) or `InternalServerError` (500) — all in `ODataErrorCodes` — and
`innererror.traceId` names the request in the server's logs. The rule is the route, not the cause:
any `ProblemDetails` written for a request under the OData route comes out in this shape, including
one your own exception handler writes; give it a `code` extension and that is the `error.code`.
A failure that would otherwise have no body on the route — a set policy's `401`/`403`, a path that
names no set (`404`, distinct from `KeyNotFound`), a verb nothing there answers (`405`) — carries the
same object, with the status's name as its code. Elsewhere — your `/api` endpoints — the default
`application/problem+json` stays, and body-less responses stay body-less. An
`IProblemDetailsWriter` of your own registered before `AddIyuMainServer` is asked first, so an
application with one error format for every surface keeps it.

**The messages are English sentences for a person; the `code` is the contract.** This framework does
not translate them. An application that answers in its users' language words them in its own
`IProblemDetailsWriter`, keyed by the `code` extension — and where the sentence depends on *what*
failed (which rows a removal tripped on, to say whether "deactivate it instead" is even possible),
the writer reads the classified exception from `ProblemDetailsContext.Exception`: the
`DbUpdateException` with its `Entries`, or the `WriteRuleViolationException`. That is the failure
already classified once — read it there rather than adding a handler that classifies it again. None
of this framework's writers put the exception in a response; what yours does with it is yours.

⚠ **This handling runs inside `UseIyuMainServer`, so it displaces an exception-catching middleware
placed before it.** `UseIyuMainServer` calls `app.UseExceptionHandler()` as its first step; a
`try`/`catch` middleware registered ahead of that call sits *outside* it and no longer sees a
write-path `DbUpdateException` at all. Nothing breaks loudly when this happens — the status stays
`409` and only the body changes — so a consumer that classified failures itself finds out from its
own tests, not from a compiler or a stack trace.

**A provider that reports no SQLSTATE and has no package here** is translated the same way: register
an `ISqlStateTranslator` (`Iyu.Data`) that names its errors' SQLSTATE, and the classification above
applies. **Code with no request** — a background worker, a queue consumer — reads the same SQLSTATE with
`SqlStateReader` (`Iyu.Data`; `AddIyuMainServer` registers it over every translator, or construct it with yours):
`reader.Of(exception)` finds the provider's exception anywhere in the chain, `DbUpdateException` included. **To answer what the table does not cover** — a failure of your own domain, a different status —
register your own `IExceptionHandler` before `AddIyuMainServer`. The exception-handling middleware calls
handlers in registration order and stops at the first one that returns `true`, so ordering is the whole
mechanism:

```csharp
// Yours is asked first; whatever it declines falls through to the classification above.
builder.Services.AddExceptionHandler<MyWriteFailureHandler>();
builder.Services.AddIyuMainServer<AppDbContext>(...);
```

Answer only what you recognise — return `false` for everything else rather than mapping unknown
failures yourself, and the layering stays clean: your handler owns the cases your provider lets you
name, this framework owns the rest. Give its `ProblemDetails` a `code` extension and that is the
OData `error.code`. Registering it *after* `AddIyuMainServer` reverses the order and the
framework's answer wins instead.

A request body a client sends *before* `SaveChangesAsync` is even reached can also fail — a
malformed EDM literal (e.g. a `DateTimeOffset` string with no UTC offset) fails OData's own body
binder, not the database. `Post`/`Patch` still answer `400`, but with a generic, sanitized message
in place of the binder's own error: internal vocabulary like the `Edm.*` type name or the
underlying exception's type never reaches the response. An ordinary `[Required]`/annotation-driven
validation failure is unaffected — it never carried that vocabulary to begin with, and is returned
exactly as authored.
<!-- pinned-by: WriteBindingErrorSanitizationEndToEndTests.Post_with_a_malformed_EDM_literal_returns_400_with_a_message_and_no_internal_type_name, WriteBindingErrorSanitizationEndToEndTests.Patch_with_a_malformed_EDM_literal_returns_400_with_a_message_and_no_internal_type_name -->

### Query failure responses

An invalid query option — an unknown property in `$select` or `$filter`, a malformed literal — is
answered `400` with an OData error whose `message` says what is wrong with the request. Outside the
Development environment that is all it carries: the `innererror` the OData query layer would add
(the exception type and its stack trace) is withheld, because it describes the server rather than
the request. In Development it is written, so the cause is one response away while building.

To decide independently of the environment, set `IncludeODataErrorDetails` — `true` always writes
the details, `false` never does:

```csharp
builder.Services.AddIyuMainServer<AppDbContext>(db => ..., options =>
{
    options.IncludeODataErrorDetails = false;   // e.g. a Development host exposed to testers
});
```

The `message` keeps naming the type the query was bound against. That is the EDM type name,
which `$metadata` already publishes to the same caller.
<!-- pinned-by: QueryErrorDetailEndToEndTests.Outside_development_a_query_error_keeps_its_message_and_drops_the_stack_trace, QueryErrorDetailEndToEndTests.A_host_that_names_no_environment_withholds_the_details, QueryErrorDetailEndToEndTests.The_setting_overrides_the_environment -->

### Keeping a stored value off the API surface

Every public property of a read type is reachable through `$data` and GraphQL. For a
value that is stored but must never leave the server — a password hash, a client secret —
subtract it from the model:

```csharp
configure: options =>
{
    RegisterEntities(options);   // registration you may not own — see below

    options.ODataModel.Exclude<AccountExt>(x => x.PasswordHash);
    options.GraphQL.Exclude<AccountExt>(x => x.PasswordHash);
}
```

**Name the read type.** It is the type both surfaces expose, and — because request bodies
bind to it — excluding it closes reads and writes together: `$select`, `$filter` and
`$orderby` naming the property are rejected, the GraphQL schema has no such field, and a
`POST`/`PATCH` carrying it fails before anything is stored. The write type is not part of
the exposed model, so naming it excludes nothing; both builders refuse it at startup rather
than let the call quietly do nothing.

The property is *removed*, not blanked. A blank value would be indistinguishable from "this
row has no value", and would still let a caller recover the real one a character at a time
with `$filter=startswith(...)`.
<!-- pinned-by: ExcludedPropertyEndToEndTests.Reading_an_excluded_property_is_rejected_and_never_returns_the_value, ExcludedPropertyEndToEndTests.Posting_an_excluded_property_is_rejected_and_stores_nothing, ExcludedPropertyEndToEndTests.Patching_an_excluded_property_is_rejected_and_leaves_the_value_intact, IyuGraphQLSchemaBuilderTests.Excluded_property_is_absent_from_the_schema -->

**One value is already withheld for you.** A machine credential's `SecretHash` (the entity
that derives `IyuServiceClient`, or implements `IServiceClient`) is left out of both models
by default: no caller has a use for the hash, and handing it out lets whoever reads it test
guesses offline. You do not need to `Exclude` it, and an `Exclude` you already wrote keeps
working. Only what the framework itself owns is withheld this way — a password hash lives on
your own user type, so naming it stays yours. To serve the credential hash anyway, write it
down on each surface that serves the type: `options.ODataModel.Expose<ClientExt>(x => x.SecretHash)`
and `options.GraphQL.Expose<ClientExt>(x => x.SecretHash)`; an `Expose` for a property nothing
withholds is refused at startup.
<!-- pinned-by: ServiceClientSecretEndToEndTests.By_default_the_hash_cannot_be_selected_filtered_or_sorted_on, ServiceClientSecretEndToEndTests.By_default_the_plain_read_returns_the_client_without_its_hash, ServiceClientSecretEndToEndTests.By_default_a_body_that_names_the_hash_is_refused_and_stores_nothing, IyuGraphQLSchemaBuilderTests.A_service_clients_secret_hash_is_not_in_the_schema_by_default -->

### Per-entity authorization

Beyond authentication, a caller may need a specific claim to touch an entity at all. Declare the
entity's policies **once**, and every surface that serves it enforces them — ASP.NET Core authorization
policy names, the same ones `AddIyuIdentity`'s `permissionCatalog` registers:

```csharp
RegisterGeneratedEntities(options);   // OData sets and GraphQL fields — generated or yours

options.Authorize<OrderExt>(read: "orders.read", write: "orders.write", delete: "orders.delete");
```

| Policy | OData set | GraphQL query field |
|---|---|---|
| `read` | `GET`, and every query that reaches it through a navigation — `$expand`, and a path in `$filter`, `$orderby`, `$apply`, `$compute` or `$select` | the field, and the object type wherever it is selected |
| `write` | `POST`, `PATCH` — and `DELETE` when `delete` is not given | — (GraphQL serves reads only) |
| `delete` | `DELETE`, when deleting is a different permission from editing | — |

A policy belongs to the data, not to the transport it travels over. Declared per surface, a second
surface was a second place to forget it, and the forgotten one was open under the fallback policy — so
there is no per-surface declaration. The read type is the key because it is what every surface registers;
the declaration may come before or after the registration. A declaration for a type no surface serves, or
a second declaration for one type, stops the host at startup. A policy left `null` leaves that access under
the host's `FallbackPolicy`.
<!-- pinned-by: EntityPolicyEndToEndTests.One_declaration_guards_the_OData_set_and_the_GraphQL_field_alike, EntityPolicyEndToEndTests.The_write_policy_guards_OData_writes, RestrictPolicyEndToEndTests.Get_without_authentication_is_challenged, RestrictPolicyEndToEndTests.Get_with_the_wrong_claim_is_forbidden, RestrictPolicyEndToEndTests.Post_with_only_the_read_claim_is_forbidden, RestrictPolicyEndToEndTests.Patch_and_delete_are_also_gated_by_the_write_claim, RestrictPolicyEndToEndTests.Delete_with_only_the_write_claim_is_forbidden_when_a_delete_policy_is_set -->

The first declaration wires what enforces it — the MVC `AuthorizeFilter` on the OData controllers, and the
bridge HotChocolate needs to evaluate a policy against `IAuthorizationService` (HotChocolate ships the
`.Authorize(policy)` descriptor but no handler that checks it against ASP.NET Core's authorization) — so a
host that declares nothing pays for neither.

### Property read policies

A read policy on an entity says who may read it. When only some callers may read one property of it — a phone number, a tax
id — declare that on the property, once, next to the entity's own policy:

```csharp
options.Authorize<CustomerExt>(read: "customers.read");
options.AuthorizeProperty<CustomerExt>(x => x.Phone, read: "pii.read");
```

A caller needs both: the entity's policy to read the entity, the property's to read the property. One who does not satisfy the
property's policy cannot read it in any way — not print it (`$select`, `$compute`, a `$apply` group or aggregate, `$expand`),
not test it (`$filter`), not sort by it (`$orderby`), not search it (`$search` tests every property of the sets it matches, and a searchable reference whose target has a property
policy the caller does not satisfy is left out of the search, as it is for the target set's own read policy). A
request that would print every property of the entity — no `$select`, `$select=*`, an `$expand` without a nested `$select` — is
refused to that caller too, so name the properties you may read:
<!-- pinned-by: PropertyReadPolicyEndToEndTests.A_caller_who_fails_the_policy_cannot_read_the_property_any_way -->

```http
GET /$data/Customers?$select=Id,Name       # 200 — neither names Phone
GET /$data/Customers                         # 403 — would print Phone
GET /$data/Customers?$filter=startswith(Phone,'01')&$select=Id   # 403 — tests Phone
```

The answer is `401` without an identity and `403` with one, as for an entity's read policy. Nothing is blanked: a blank value
would look like "no value", and `$filter` would still let a caller recover the real one. This is not `Exclude`, which removes
the property from the model for every caller. The framework does not know what kind of caller satisfies the policy — a person,
a service, a tool; the policy name is the host's, and a caller using the same credential as a signed-in person is the same
caller. A `POST` that would echo the created row to a caller who fails a property's policy answers `201` with the `Location`
header and no body.

The host refuses, when it is built: a type no OData set serves, a property removed with `Exclude`, a second declaration for one
property, and a type served by a surface that does not enforce property policies — a declaration one surface ignores would be a
hole. The GraphQL surface enforces them (on the field of the object type, so on the root field, through a navigation and on a
collection page alike); a surface composed in with `Surface<T>()` says whether it does with `IIyuMainServerSurface.EnforcesPropertyPolicies`.

### How far a read policy reaches

A read policy protects the **data**, not the one route you declared it on. Both surfaces enforce it
that way, and both did not always — the paragraphs below describe what the framework does now,
because the difference is invisible from a successful response.

**OData — every set a query reaches through a navigation is checked.** A set's read policy is
enforced by an `AuthorizeFilter` on the restricted set's own controller action, and a request that
reaches the set through a navigation is served by the *addressed* set's action without ever entering
the other one. So the check runs separately, against each set a navigation in the query reaches, at
any depth and in whichever option names it:
<!-- pinned-by: DeepExpandAuthorizationEndToEndTests.A_set_several_navigations_away_is_held_to_its_read_policy, NavigationPathAuthorizationEndToEndTests.A_caller_who_may_not_read_the_set_cannot_reach_it_through_a_path -->

```http
GET /$data/Orders?$expand=Customer
GET /$data/Orders?$apply=groupby((Customer/Name),aggregate($count as n))
GET /$data/Orders/$count?$filter=startswith(Customer/TaxId,'12')
GET /$data/Orders?$orderby=Customer/CreditLimit desc
```

If `Customers` carries a `readPolicy` the caller does not satisfy, each of these is refused even
though `Orders` is open — `401` without an identity, `403` with one, the same split `Customers`
produces on its own route. Printing a value (`$expand`, `$select`, `$compute`, grouping or
aggregating in `$apply`), testing it (`$filter`, where a count turns a guess into an answer) and
sorting by it (`$orderby`) are all reading it. The options nested in an expand, and what a parameter
alias stands for, are read the same way. The check runs before the query options are bound, so a
refusal costs no query.
<!-- pinned-by: NavigationPathAuthorizationEndToEndTests.A_caller_who_may_not_read_the_set_cannot_reach_it_through_a_path, NavigationPathAuthorizationEndToEndTests.A_path_hidden_behind_a_parameter_alias_does_not_get_through, ExpandAuthorizationEndToEndTests.Expand_must_not_carry_rows_from_a_set_the_caller_may_not_read, ExpandAuthorizationEndToEndTests.An_authenticated_caller_without_the_targets_policy_is_forbidden, ExpandAuthorizationEndToEndTests.The_dollar_less_expand_option_is_held_to_the_same_policy -->

A query option is read with or without its `$`. Given under both spellings at once
(`$filter=…&filter=…`), it is refused with `400` — the check does not guess which one the query
would apply.
<!-- pinned-by: NavigationPathAuthorizationEndToEndTests.An_option_given_under_both_spellings_is_refused_whoever_asks -->

**Only what a set serves is reachable.** A read type may carry a navigation to a type no entity set
serves — a model the application keeps off its API. Such a navigation is not part of the model: it
is left out of `$metadata`, `$expand` naming it is `400`, and the GraphQL schema leaves the field out
too. There is no set to take a read policy from, so being reachable would mean being unprotected.
The CLR property is untouched, for your own code. Register the target as an entity pair to expose
it through the navigation, with that pair's read policy.
<!-- pinned-by: ExpandUnregisteredTargetEndToEndTests.Expand_does_not_serve_a_target_no_set_serves, ExpandUnregisteredTargetEndToEndTests.Metadata_does_not_describe_a_target_no_set_serves, GraphQLUnexposedNavigationTests.A_navigation_to_an_unexposed_type_is_not_in_the_schema_and_neither_is_the_type -->

The policy that failed is handed on: `HttpContext.Features.Get<IIyuAuthorizationFailureFeature>()`
carries its `Policy` and `EntitySet`. A host that words its own 401/403 should read it before the
endpoint's authorization metadata, which names `Orders`' policy — one this caller may already hold.

It is deliberately **fail-closed** on a query it cannot interpret, or that uses a construct it has
no rule for: such a request is answered `400` rather than passed along, because an expression this
check rejects and the query pipeline later accepts would be a way around it. It parses with the
route's own resolver and settings, so it reads an expression the way the query does — a navigation
named in another case (`$expand=customer`, `$filter=customer/name eq 'x'`) is checked like
`Customer`, not refused.
<!-- pinned-by: PropertyReadPolicyNestedReadTests.A_nested_option_the_server_does_not_interpret_is_refused, ODataReachFeatureEndToEndTests.A_request_refused_for_a_query_the_check_cannot_account_for_carries_no_reach, ExpandAuthorizationEndToEndTests.A_navigation_named_in_another_case_is_authorized_like_its_declared_name -->

Expand **depth** is not this framework's setting: nothing here sets `MaxExpansionDepth`, so the
ceiling is the one `EnableQueryAttribute` applies. Measured against it, that ceiling is **2** — a
third hop is refused with `400` and a message naming the limit. Raise it on your own
`EnableQueryAttribute` or `ODataValidationSettings` if your app needs more.

Authorization does not rest on that number either way: the check walks an expand to the bottom, so
a set is authorized however deep it is reached, and raising the ceiling does not widen what a
caller can see without the policy.

**What a request reached is handed on too.** A host that records reads — an access log, an audit
trail, data lineage — needs the answer this check works from, not an approximation of it:
`HttpContext.Features.Get<IIyuODataReachFeature>()` carries the `EntitySet` the request addressed and
the `ReachedEntitySets` its navigations and its search read (ordinal order — empty when it read only
the addressed set). Reached means read, not returned: `Orders?$filter=Customer/TaxId eq '…'` reaches
`Customers` though no customer row is in the response, and so does a `$search` that matches a
searchable reference's text — only the references the search follows for this caller. Read it after
the request has run, from your own middleware:

```csharp
app.Use(async (http, next) =>
{
    await next();
    if (http.Features.Get<IIyuODataReachFeature>() is { } reach)
        accessLog.Record(http.User, reach.EntitySet, reach.ReachedEntitySets, http.Response.StatusCode);
});
```

It is set before any read policy is evaluated, so a request refused with `401`/`403` carries the
sets it tried to reach. It is absent when the reach was not determined — a query refused with `400`
as one the check cannot account for (nothing was read), a request outside the OData read actions.
The check runs whenever any set has a read policy; on a host with none, set
`options.ComputeODataReach = true` — which brings the check's `400` refusals along, for the same
reason the authorization needs them: a request whose reach is unknown cannot be recorded either.

**The GraphQL surface hands on its reach the same way.** A host that serves both surfaces and records reads would otherwise
miss every GraphQL read: `HttpContext.Features.Get<IIyuGraphQLReachFeature>()` carries `AddressedQueries` (the query fields at
the root of the operation) and `ReachedQueries` (the other served entities the operation selects into through a navigation —
`{ shelves { nodes { books { nodes { title } } } } }` addresses `shelves` and reaches `books`), as the query names the entities
are registered under, in ordinal order. Fragments, aliases and a request's named operation are followed; reached means *selected*,
so a field a variable-driven `@skip`/`@include` later drops still counts, and arguments are not followed. It is computed from the
document before the request is validated or any policy runs, so a refused request carries it too, and it is on whenever any query
field has a policy; on a host with none, set `IyuGraphQLSchemaBuilder.ComputeReach = true` before `ApplyTo`. It is absent for an
executor called outside an HTTP request, for a document that does not parse, and for a persisted operation sent by id alone.

**GraphQL — a document too large to read is refused.** The executor validates and compiles a document in full before any
limit of its own applies, and fragments that each spread the next one more than once grow that work exponentially with the
document's *length* — a document of a few dozen lines was measured to hold a request for minutes (seconds at twenty-four
levels). This surface counts a document's fields with every fragment sized once, right after it is parsed: more than
`IyuGraphQLSchemaBuilder.MaxDocumentSelections` (default 10,000 once expanded), or nesting deeper than 64 levels, is
refused with the error code `IYU_DOCUMENT_TOO_LARGE` before it is validated or run. It applies to every host, with or without
policies.
<!-- pinned-by: GraphQLReachFeatureEndToEndTests.A_document_past_the_size_budget_is_refused_before_it_runs_and_records_no_reach, GraphQLReachFeatureEndToEndTests.A_fragment_bomb_is_refused_at_once_by_every_host, GraphQLReachFeatureEndToEndTests.A_document_nested_deeper_than_the_limit_is_refused -->

**GraphQL — the policy is on the object type, not only on the root field.** The read policy
attaches to the query field *and* to the read type it returns. A field on some other type that
returns the protected type reaches the data without the root field's resolver being involved, so a
selection through such a field is refused at that field's own path rather than answering `null`. A
caller that holds the policy is unaffected either way.
<!-- pinned-by: GraphQLProjectionAuthorizationTests.A_selection_through_a_navigation_is_refused_at_the_navigation_itself, GraphQLProjectionAuthorizationTests.The_protected_field_refuses_the_same_caller_directly -->

**GraphQL navigations resolve.** Every query field projects its selection onto the database query
(HotChocolate projections): only the requested columns are read, and a navigation in the selection —
`{ orders { nodes { number customer { name } } } }` — is loaded by that same query. A row whose
reference is empty answers `null` for the navigation. Paging is applied around the projection, so a
page is still a slice of the key ordering. The policy on the navigation's type, above, is what keeps a
caller without it from receiving the rows that query loads.

For the same reason a read type may be exposed **once**. `AddEntityPair` throws if the type already
backs another query field: two fields are two doors to the same data, and a reader of the schema could
not tell which one the entity's policy guards. Expose it once — the exception names the field that
already holds the type.

> **When this starts to matter.** Both paths open the moment a read type carries a navigation
> property to another read type, whether you wrote it or a generator emitted it. Until then no
> selection can traverse between read types and there is nothing for either check to refuse. Set the
> policies before that property exists rather than after — an expand path is not visible in a
> response that succeeded.

**A decimal column's digits are an input contract.** `[DecimalDigits(precision, scale)]` (`Iyu.Core.Attributes` —
mdd-booster puts it on a model's `decimal(p,s)` field, as it puts `[StringLength]` on a `string(n)`) refuses a value with
more than `scale` decimal places or `precision − scale` digits before the point: the data API answers `400 InvalidBody`
with a `ValidationFailed` entry naming the field, where the database would otherwise round the extra places away (the
caller reads back a number it never sent) or fail the write. Trailing zeros are not digits (`1.2000` fits two places);
`null` is `[Required]`'s to judge.

**A list's elements keep the same rules.** On a list property `[StringLength]` and `[Length]` count the elements. For
the rule of each element there are `[ElementStringLength(max)]` and `[ElementDecimalDigits(precision, scale)]`
(`Iyu.Core.Attributes` — what mdd-booster puts on a `string(n)[]` or `decimal(p,s)[]` field): an element beyond it is the
same `400 InvalidBody` / `ValidationFailed` naming the list, and the message gives the element's position. A null list
or element is the declaration's to judge.

**`$search` — a searchable reference is searched only for a caller who may read it.** Marking a reference
navigation `[Searchable]` (a single related read type, not a collection) makes `$search` match that type's searched
text too — a list shown with its reference's name is found by that name. One step: the related type's own
navigations are not followed, and a reference to a type no set serves is not searched. When the caller may not read
the referenced set, that reference is **left out** of the search rather than refusing it — the reference is the
server's declaration, so refusing would take search away from everyone outside that one set — and the response says
which references were left out in an `Iyu-Search-Excluded` header, so a client does not mistake a narrower search
for an empty result.
<!-- pinned-by: SearchableReferenceTests.A_caller_who_may_not_gets_no_match_through_it_and_is_told_which_reference_was_left_out, SearchableReferenceTests.The_dollar_less_search_option_is_held_to_the_same_policy -->

**A total over the rows a search shows — `$apply=search(…)`.** `$apply` is evaluated before every other query option,
so `$search` next to an aggregating `$apply` searches the aggregated rows and finds nothing. The `search(…)` transformation
narrows the entity's rows first, by the same rule as `$search` — the searched properties, the step into a searchable
reference, a reference the caller may not read left out and named in `Iyu-Search-Excluded`:

```
GET /$data/Orders?$apply=search("late")/filter(Status ne 'Void')/aggregate(Total with sum as total,$count as n)
```

It is taken among the leading steps — together with any `filter(…)` steps the apply starts with, which select rows the same
way. After a `groupby` or an `aggregate` it would search their results, which is not served: `400 InvalidQuery`. A caller
refused a `$search` (a property read policy on the searched set) is refused the same search inside `$apply`.
<!-- pinned-by: ApplySearchEndToEndTests.A_total_counts_the_rows_the_list_shows_for_the_same_search, ApplySearchEndToEndTests.A_caller_refused_a_search_by_a_property_read_policy_is_refused_it_inside_apply_too, ApplySearchEndToEndTests.A_search_that_is_not_a_leading_step_or_not_a_search_is_refused_as_an_invalid_query -->

**The other options beside a grouping `$apply` see its groups, not the rows behind them.** `$filter=n gt 1` and
`$orderby=n desc` work on what the apply names. A condition on the rows goes inside it (`$apply=filter(…)/groupby(…)`), and
a related entity's property is grouped by rather than expanded; written the other way, the request is a `400 InvalidQuery`
that says so.
<!-- pinned-by: ApplyOverOptionalReferenceEndToEndTests.An_option_written_for_the_rows_beside_a_grouping_is_refused_with_where_it_belongs, ApplyOverOptionalReferenceEndToEndTests.An_option_over_what_the_apply_returns_applies -->

**The same search outside OData — `IyuSearch`.** An endpoint that starts from «the rows the list shows for this
search» — an export, a template download, a report, a bulk action — takes the search text the list sends and asks the
host's `IyuSearch` for the same selection, instead of writing a second search that drifts from the declarations:

```csharp
app.MapGet("/api/customers/export", async (string? search, ClaimsPrincipal user, IyuSearch iyuSearch, AppDbContext db) =>
{
    var filter = await iyuSearch.CreateFilterAsync<CustomerExt>(search, user);   // ArgumentException if not valid $search
    var rows = await db.Set<CustomerExt>().Where(filter.Predicate).ToListAsync();
    // filter.ExcludedNavigations: the references left out for this caller — what the list names in Iyu-Search-Excluded
    ...
});
```

The grammar is OData's `$search` (words, quoted phrases, `AND` / `OR` / `NOT`, juxtaposition as `AND`), the
properties and the reference step are the binder's, and a reference the caller may not read is left out exactly as
in the list. It filters; it does not authorize — access to the read type itself is the endpoint's to enforce.
<!-- pinned-by: IyuSearchTests.A_caller_who_may_not_selects_by_own_text_only_and_is_told_what_was_left_out, IyuSearchTests.Without_authorization_no_protected_reference_is_allowed -->

### Checking that nothing was left unprotected

Attaching a policy per entity is one thing; knowing you attached it **everywhere** is another, and
the two look identical from outside. An entity set with no policy and one whose policy the caller
happens to satisfy both answer `200` — the difference only shows when someone stands up a caller
who *should* be refused. An entity declared with `options.Authorize` is protected on every surface
that serves it; the report is what catches the entity that was never declared at all — including one a
new registration added since the last time anyone looked.

`IAuthorizationSurfaceReport` answers it from the registrations themselves:

```csharp
var report = app.Services.GetRequiredService<IAuthorizationSurfaceReport>();

// Pin it as a contract test — new entities and new surfaces widen it automatically.
Assert.Empty(report.Unprotected);
```

`Entries` is every (surface, entity, operation) triple with the policy attached to it, where the
operation is read, write, or delete; `Unprotected` is the subset whose policy is `null`. Registered
automatically by `AddIyuMainServer`.

A delete row reports the policy that actually runs: a set with no `deletePolicy` shows its
`writePolicy` there, not `null`. The row exists even then, so the report answers "what protects
deletes on this set" rather than leaving the reader to infer it.

> 🔴 **`null` means "not attached through this framework", not "reachable by anyone."**
> The report sees what `options.Authorize` declared.
> A policy applied some other way — an `[Authorize]` attribute on a hand-written controller, an MVC
> convention over controller models, endpoint metadata, a gateway in front — is **invisible here**.
>
> So an app that authorizes through a controller convention will see *every* entry come back
> `null`. That is not a finding, and reading it as one leads somewhere worse than not looking:
> a report that cries wolf gets ignored. **To make this report mean something, attach policies
> where the framework can see them** — `options.Authorize`. Doing so also removes the
> parallel entity→policy map such a convention needs, since the registration becomes the one place
> that knows.

Two entries are deliberately *not* emitted, because a row that can never be given a policy would
sit in `Unprotected` forever and make the empty-list assertion unusable:

- a set whose `readOnlyVerbs` refuse every write verb has no write half, and one that withdraws
  `Delete` alone keeps its write row but has no delete half;
- GraphQL emits reads only — it records a `mutationPrefix` but generates no mutations yet.

### Rules on the generic write path

`AddEntityPair` opens generic writes (OData `PATCH`) over an entity; the GraphQL surface emits reads only.
Guarding a field on one write entry point does not guard the others, and does not guard the next one added — so a
rule like *"this field cannot change once the order is billed"* has to sit where every entry point
converges, at save time.

Derive from `EntityWriteRule<T>` (it and `WriteRuleContext<T>` are in `Iyu.Data.WriteRules`, a namespace the
`global using` lines in «Namespaces a consumer needs» do not cover) and register by scanning:

<!-- write-rule-sample -->
```csharp
using Iyu.Data.WriteRules;

public sealed class OrderVatTypeLock : EntityWriteRule<Order>
{
    protected override void Apply(WriteRuleContext<Order> ctx)
    {
        if (!ctx.IsUpdated || !ctx.IsModified(nameof(Order.VatType))) return;
        if (ctx.Entity.BilledDate is not null)
            throw new WriteRuleViolationException("VatTypeLocked", "Cannot change VAT handling after invoicing.");
    }
}
```

<!-- write-rule-registration -->
```csharp
using Iyu.Data.WriteRules;

builder.Services.AddIyuWriteRules(typeof(Program).Assembly);
```

The context carries what a rule needs without re-deriving it: `Entity`, `IsAdded` / `IsUpdated`,
`IsModified(name)`, `Original<T>(name)` / `Current<T>(name)`, and `Db` for rules that write a row
of their own (a change log added there is saved by the same `SaveChanges`).

| Kind of rule | Shape |
|---|---|
| Conditional lock / permission | check `IsUpdated` + `IsModified`, then **throw** — the exception propagates unchanged. Throw `WriteRuleViolationException(code, message)` and the main server answers `422` with that code and message; throw your own exception type and its response mapping stays yours |
| Default, derivation, normalization | check `IsAdded` (or both) and assign to `ctx.Entity` |
| Change log | read `Original<T>` / `Current<T>`, `ctx.Db.Add(...)` the record |
| React to a delete (follow a derived record, refuse the delete) | derive from `EntityDeleteRule<T>` and override `OnDeleting` — see [Rules on deletes](#rules-on-deletes) |

Notes that matter in practice:

- **`IsModified` is always `true` on an insert** — every property of a new row is being written.
  A lock that should only guard edits must test `IsUpdated` first.
- **A value rule is not dispatched for a delete.** A rule about a field's value has nothing to say
  about a row on its way out. A rule that must act when a row is deleted derives from
  `EntityDeleteRule<T>` instead — see [Rules on deletes](#rules-on-deletes).
- **Rules run in one pass and do not see entries created by other rules** — a log row one rule adds
  is not dispatched to the others. ⚠ That guarantee covers *entries*, not *values*: a field another
  rule **assigned** is read from the live entry, so a rule that runs later does see it as modified.
  Scanning promises no order, so a pair where one rule assigns a field and another keys off that
  field being modified is order-dependent and can flip on a recompile. Keep such a pair in one rule,
  or verify it in both orders — see the boundary section below.
- A rule on a base type covers derived entities.
- **Scanning is the point, not a convenience.** A hand-written registration line per rule fails by
  omission, and an omitted rule is indistinguishable at runtime from one whose condition never
  fired: nothing throws, nothing logs, the invariant is simply not enforced.

#### Rules on deletes

A delete is the one write a value rule never sees, and it is the one a derived record has to
follow — a summary, an index entry, a tombstone, a row in another store that was computed from this
one. Left to each entry point, it is bypassed by the next one, so it gets the same place as the other
rules: save time. Derive from `EntityDeleteRule<T>`; the scan registers it with the rest.

```csharp
public sealed class RecordOrderRemoval : EntityDeleteRule<Order>
{
    protected override void OnDeleting(WriteRuleContext<Order> ctx)
        => ctx.Db.Add(new OrderRemoval { OrderId = ctx.Entity.Id });
}
```

It runs before the save, in the same pass as the other rules. Rows it adds or removes through `ctx.Db`
are saved by the same `SaveChanges` — atomically with the delete on a relational provider — and
throwing refuses the delete, the exception propagating unchanged as it does for an insert or an
update. `ctx.IsDeleted` is `true`, and the entity still holds the values it had when it was loaded.

What it is told about, and what it is not:

- **Entries the context tracks as deleted** — including dependents a cascade marked deleted because
  they were tracked when their principal was removed.
- **Not rows the database removes on its own** (an `ON DELETE CASCADE` beneath a row the context never
  loaded), and **not `ExecuteDelete`**, which bypasses the change tracker. If a derived record must
  follow those, key it to the principal and let the principal's own deletion carry it.
- **Not an effect outside the database.** The rule runs before the save is known to succeed, so a side
  effect on another system would happen even if the delete is rolled back. Write the intent as a row
  through `ctx.Db` (an outbox) and act on it after the commit.

#### What belongs here, and what does not

A consumer who first meets this primitive tends to count every `SaveChanges` interceptor they own
and expect all of them to move. Most do; some should not, and the line is worth stating rather than
letting each app rediscover it.

| The rule touches | Belongs here | Why |
|---|---|---|
| **fields of the entity it is declared for** | ✅ | This is the primitive. Lock, permission check, default, derivation, normalization, and the change-log read all live here |
| **creating another entity** (`ctx.Db.Add(...)`) | ✅ | Supported, and the change-log shape above is exactly this — the new rows are saved by the same `SaveChanges` |
| **modifying another entity's fields** | ❌ | Recomputing a parent's state from the children in this save is an aggregate concern, not a field rule — it reads entries this rule cannot see and would make the one-pass, order-free guarantee a lie |
| **anything after the save** — a second `SaveChanges`, work that needs the generated keys | ❌ | `Apply` runs *before* the write. Post-save work is `SavedChanges`/`SavedChangesAsync` on an interceptor, which is also where a second save round belongs |

The two on the right are not gaps to be filled later; they are a different axis, and a plain
`ISaveChangesInterceptor` remains the right home for them. **Moving every rule is not the goal** —
moving the ones that are field rules is, and the wiring those shed (the `SavingChanges` /
`SavingChangesAsync` double override, the `ChangeTracker.Entries<T>()` walk, the null guard, and
the hand-written registration line) is the same for every one that moves.

> ⚠ **The one and only ordering hazard, stated plainly.** A rule that assigns to a field makes that
> field `IsModified`, and a rule dispatched **after** it on the same entry sees that — a rule
> dispatched before does not. So a pair like *"copy this value in"* + *"normalize it if it changed"*
> produces different results depending on which was registered first, and **assembly scanning does
> not promise an order**: the pair can flip on a recompile, silently, with nothing thrown and
> nothing logged.
>
> This is narrower than it sounds — it needs two rules on the same entity where one writes a field
> the other keys off. If you have that pair, the reliable fix is to make it **one rule** (assign,
> then normalize, in the order you wrote). If you keep it as two, pin it with a test that runs both
> registration orders rather than reasoning about it. Both directions of this behavior are pinned by
> a test in this repo, so a change to it will be a deliberate one.

### Making one property read-only

A domain field can genuinely need to change — just never through the generic write path.
A state machine's current-state field, say, where a dedicated action endpoint is what
should apply a transition (and log it), while a plain `PATCH` naming the field directly
would let a client skip that endpoint entirely. `Exclude<T>()` above is the wrong tool: it
closes reads too, and this field should stay fully queryable.

```csharp
options.ODataModel.ExcludeFromWrite<OrderExt>(x => x.Status);
```

Unlike `Exclude<T>()`, the property stays in the model — `$select`/`$filter`/`$orderby`
are unaffected — and instead picks up the standard `Org.OData.Core.V1.Computed` term on
`$metadata` ("server-supplied, do not send on insert/update"). A `POST` naming it anyway
is not rejected: the value is silently dropped from what the generic controller copies
onto the write entity, the same way `Id`/`CreatedAt`/`UpdatedAt` already are. A `PATCH`
naming it is dropped on the same terms *unless the whole request is unwritable* — see
[What a `PATCH` can store](#what-a-patch-can-store) below. A write straight to the
write-side `DbSet` — a dedicated endpoint reached through your own controller action, for
instance — is unaffected; it never goes through the generic controller's copy step at all.

**`$metadata` says what an update can store.** `Computed` is not only for properties you
mark: every property a generic write cannot store carries it — one the read type has and the
write type does not (what a view derives: a lookup, a rollup, a computed column), `CreatedAt`
and `UpdatedAt`, and a row version (`[Timestamp]`). The term is decided by the same rule that
answers `UnwritableProperty`, so a client reading the metadata to choose what to offer for
editing sees exactly what an update would refuse. The key is not marked — a create may supply it.

Same read-type rule as `Exclude<T>()`, for the same reason: request bodies bind to
`TRead`, so name that side. Also order-independent and callable after the fact from a
generated registration, exactly like `Exclude<T>()`.

### What a `PATCH` can store

A partial update names properties on `TRead`, and not all of them have somewhere to go:
a derived column the view computes has no counterpart on `TWrite`, `ExcludeFromWrite`
marks one deliberately, and `Id`/`CreatedAt`/`UpdatedAt` are the server's.

Those are **dropped in silence whenever the same request also carries something writable**.
That is what lets a client read an object and send it back whole, derived fields included,
and still have the one field it edited applied — the ordinary round-trip, and the reason
the drop exists at all.

When **every** property in the request is unwritable, the update is refused with `400` and
a body keyed by property:

```json
{ "error": { "details": [
  { "target": "ItemCount", "message": "The property is read-only: it is derived and has no stored counterpart." }
] } }
```

The distinction the caller gets from this is the one they cannot draw themselves: a value
refused because it is derived, a value refused because the model locks it, and a value
refused because the server owns it read the same from outside. Answering `204` to a
request that could not have stored anything reads as "accepted, and the field is
protected" — which is a different fact, and callers have acted on it.

Two boundaries are deliberate:

- **An empty body is still `204`.** Nothing was sent, so nothing was refused.
- **A property the model never declares never reaches this.** Deserialization refuses it
  first, and the answer is `UnknownProperty` naming it (below). Only a property `TRead` declares
  gets this far.

### Error responses

Every refusal the generic controller makes is an OData error, `{"error":{"code","message"}}`, with a
code from `ODataErrorCodes` — branch on the code, not on the message text:

| Status | `error.code` | When |
|---|---|---|
| `400` | `InvalidBody` | the body is missing or could not be read, or a value fails the model's rules — `details[]` name each property in `target` |
| `400` | `UnknownProperty` | the body names a property the set's type does not declare — `details[]` name each one in `target`, nested ones by path (`Survey.Grde`) |
| `400` | `UnwritableProperty` | every property a `PATCH` sent is one the write side does not accept |
| `400` | `InvalidQuery` | a query option cannot be applied — an unknown property, a malformed literal, a limit exceeded, a query this server cannot interpret or one that gives an option under both spellings (`$filter` and `filter`) |
| `400` | `SharedKeyRequired` | a set that shares its key was posted to without a key |
| `404` | `KeyNotFound` | `GET`, `PATCH` or `DELETE` by a key that names no row |
| `405` | `ReadOnlySet` | the set is registered read-only for this verb |
| `409` | `SharedKeyPrincipalMissing` | a shared-key row names a principal that does not exist |
| `409` | `SharedKeyRowExists` | the principal already has its one shared-key row |
| `412` | `PreconditionFailed` | a `PATCH` or `DELETE` sent `If-Match` naming a version the row no longer has (below) |
| `501` | `UnsupportedQuery` | the options are valid, but the database behind the set cannot run what they ask for — a comparison, an order or a function its provider has no translation of; nothing is sent, and a different query, not a retry, is the way on |

On SQLite, `DateTimeOffset` properties (the `CreatedAt` and `UpdatedAt` every entity carries) are kept as the provider's
own UTC text and compared as that text, so `$filter` and `$orderby` on them run. A row stored with another offset — before
0.19.1, or by raw SQL — reads correctly but sorts by its text; `WHERE "UpdatedAt" NOT LIKE '%+00:00'` finds it. A function
the provider cannot translate on them (`year()`, say) is `501 UnsupportedQuery`. On PostgreSQL, which keeps only the instant,
the context speaks UTC to the database, so a filter literal given at any offset (`…T09:00:00+09:00`) is compared as the
instant it names.

An `InvalidQuery` message is the query library's own sentence, not this framework's: it echoes what the caller wrote and
can name an entity type of the model (the types `$metadata` already lists), in English, and its wording follows the
library's version. Show it to a developer; do not show it to an end user, and do not match on it. A stack trace is never in
it — `innererror` appears only where the host turned detailed errors on.

Each `details[]` entry carries its own `code` from `ODataErrorDetailCodes`. Where a refusal has one cause,
that is the refusal's code (`UnknownProperty`, `UnwritableProperty`, `SharedKeyRequired`). `InvalidBody`
has two, told apart by the entry: `Unconvertible` — the value could not be read as the property's type, and
the message is this framework's own sentence — and `ValidationFailed` — the value was read but a rule the
model declares refuses it, and the message is the model's. A client that shows refusals in its own language
replaces the first and keeps the second, without reading either text.

The two query-layer answers come from `IyuEnableQueryAttribute`, which the generic `Get` actions carry
in place of `[EnableQuery]`; a controller that overrides `Get` puts `[IyuEnableQuery]` on the override
to keep them. Authorization refusals (`401`/`403`) and the database errors `IyuWriteExceptionHandler`
answers are outside this table.

### Optimistic concurrency: `@odata.etag` and `If-Match`

A set whose read type has a concurrency property (`[ConcurrencyCheck]` or `[Timestamp]`) answers each
entity with `@odata.etag`, and a read by key also sends it as the `ETag` header. A `PATCH` or `DELETE`
that sends that value back as `If-Match` is applied only if the row is still that version; otherwise it
is refused with `412` `PreconditionFailed` and nothing is written — read the row again and decide.

- **Without `If-Match` the write is unconditional**, as it always was. `If-Match: *` only requires the
  row to exist.
- **A set with no concurrency property is unaffected** — it carries no ETag and ignores the header.
- If the write type maps the same property as an EF concurrency token (`IsRowVersion`, or
  `[ConcurrencyCheck]`), a change landing between the check and the save is caught by the save and
  answered with the same `412`.
- **The version travels in headers, never in the body.** A write type's concurrency token is the
  database's: a `POST` or `PATCH` body that carries it does not set it. Sent alongside other changes it is
  dropped; sent alone it is refused with `400` `UnwritableProperty`. (A `rowversion` column would refuse
  an explicit value anyway.) With distinct read and write types, give the token the same name on both —
  the ETag is built from the read type and the save check runs on the write type.
- **Either row-version shape works.** SQL Server's `[Timestamp] byte[]` and the `[Timestamp] uint` EF maps
  to PostgreSQL's `xmin` both round-trip: OData has no unsigned 32-bit type, so a `uint` version is published
  as a 64-bit integer, and `If-Match` is compared in the property's own type.
- **OData only.** The GraphQL endpoint carries no ETag — it emits reads only (see below), so writes, and
  with them `If-Match`, go through the OData set.

#### Outside OData: `IfMatchPrecondition`

A dedicated endpoint or a background worker that changes a served set's rows gets the same check — the same
version string, the same `412` — from `IfMatchPrecondition`, which `AddIyuMainServer` registers:

```csharp
app.MapPost("/orders/{id:guid}/close", async (Guid id, HttpRequest request, AppDbContext db,
    IfMatchPrecondition ifMatch, CancellationToken ct) =>
{
    var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
    if (order is null) return Results.NotFound();

    var precondition = await ifMatch.EvaluateAsync<OrderExt, Order>(request, db, order, ct); // before changing it
    if (precondition.Failed) return IfMatchPrecondition.PreconditionFailed();

    order.Closed = true;
    if (!await IfMatchPrecondition.SaveAsync(db, precondition, ct)) return IfMatchPrecondition.PreconditionFailed();
    return Results.NoContent();
});
```

- **The type arguments are the pair** — the read type whose `@odata.etag` the client holds, and the write type
  being changed. The read type must be a served set's.
- **`SaveAsync`, not `SaveChangesAsync`.** The check sets the version the save compares against to the one the
  client named, so a change landing between the check and the save makes `SaveAsync` return `false` — the same
  `412`. Without a header the write is unconditional and a lost race stays `409 ConcurrencyConflict`.
- **`PreconditionFailed()` is a problem details body with `code` `PreconditionFailed`** — the code the OData
  endpoints answer with, written the way this server's other errors outside OData are.
- **A worker passes the version it was handed:** `EvaluateAsync<OrderExt, Order>(db, order, etag)`. Text that is
  not an entity tag, or a value no version can have, fails like a stale one.
- **`ETagOf(row)`** gives a read row's version as OData would — to return in an `ETag` header after a write, so the
  client need not read the row again.

**An entity that no OData set serves** — one whose rules live in its own endpoints — needs no read type. Its version
comes from its Entity Framework concurrency token (a generated `rowversion` field is one):

```csharp
app.MapGet("/claims/{id:guid}", async (Guid id, AppDbContext db, IfMatchPrecondition ifMatch, CancellationToken ct) =>
    await db.Claims.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } claim
        ? Results.Ok(new { claim.Title, version = ifMatch.VersionOf(db, claim) })
        : Results.NotFound());

app.MapPut("/claims/{id:guid}/lines", async (Guid id, LineInput[] lines, HttpRequest request, AppDbContext db,
    IfMatchPrecondition ifMatch, CancellationToken ct) =>
{
    var claim = await db.Claims.Include(c => c.Lines).FirstOrDefaultAsync(c => c.Id == id, ct);
    if (claim is null) return Results.NotFound();

    var precondition = ifMatch.Evaluate(request, db, claim); // before changing it
    if (precondition.Failed) return IfMatchPrecondition.PreconditionFailed();

    claim.ReplaceLines(lines);
    IfMatchPrecondition.Touch(db, claim); // only its lines changed: advance the claim's version too
    if (!await IfMatchPrecondition.SaveAsync(db, precondition, ct)) return IfMatchPrecondition.PreconditionFailed();
    return Results.Ok(new { version = ifMatch.VersionOf(db, claim) }); // the version just written
});
```

- **`Evaluate` compares with the version the entity was loaded with**, and the save finds a change that landed since.
  `Evaluate(db, claim, version)` takes the string itself — from a worker's message or a form field.
- **A document whose lines changed and whose own row did not** is a row Entity Framework neither writes nor checks. A
  save that honours an `If-Match` writes it anyway, so the version is always checked. `Touch` does the same for a write
  that came without one — call it on every write that changes only the lines, or a client holding the old version is not
  told they moved.
- **The string is the one OData would give**: for a served pair whose two types name the token alike, `VersionOf` of the
  write row is the read row's `@odata.etag`.
- **An entity with no concurrency token has no version**: `VersionOf` is `null` and the header is ignored.

### The namespace the model is published under

`$metadata`, each payload's `@odata.type` and any type-cast segment name types under one EDM
namespace, `Default` — not the CLR namespace the types are declared in, which would publish how the
application organises its code to every caller.

```csharp
options.ODataModel.Namespace = "Shop";   // another name
options.ODataModel.Namespace = null;     // each type's CLR namespace (the behaviour before this setting existed)
```

Two exposed types with the same name cannot share a namespace; the model refuses to build and names
them.

### How many rows a response carries

A read of an entity set returns at most **1000 rows per response**, and a `$top` above **1000** is
refused with `400`. A result larger than a page is cut there, and the response carries
`@odata.nextLink` — the URL of the next page — so a client that wants the whole set follows links
until none is returned. `$count=true` still reports the full total. Nothing is lost, only split;
what the limit prevents is one request occupying the database, the server's memory and the
response with an entire table that grows without bound.

Both numbers are defaults on the model builder, and a set can replace them with its own:

```csharp
options.ODataModel.DefaultMaxTop   = 5000;   // null: no $top ceiling
options.ODataModel.DefaultPageSize = 500;    // null: one response holds every row

options.ODataModel.Page("Readings", maxTop: 200, pageSize: 200);   // a history table, narrower
options.ODataModel.Page("Units",    maxTop: null, pageSize: null); // a small list, always whole
```

The limits are carried on each set's read type as OData model-bound query settings, which is what
the query layer reads — so a set's page size also applies where its type is returned as a
collection inside another set's `$expand`.

**GraphQL query fields carry their own bounds.** Each field is a cursor connection: a request that
names no `first`/`last` gets **100** rows, and one asking for more than **1000** is refused. The two
surfaces name a collection differently — a set on one, a query field on the other — so each is
configured on its own builder, and setting a set's OData page does not change its GraphQL field:
<!-- pinned-by: GraphQLPagingTests.A_host_that_sets_no_bounds_answers_100_rows_and_refuses_more_than_1000 -->

```csharp
options.GraphQL.MaxPageSize     = 2000;
options.GraphQL.DefaultPageSize = 200;    // must not exceed MaxPageSize

options.GraphQL.Page("readings", maxPageSize: 200, defaultPageSize: 50);
options.GraphQL.Page("units",    maxPageSize: 500, defaultPageSize: 500); // a small list read whole
```

A collection on a read type (`ICollection<CommentExt> Comments`) is a connection too, bounded by its
element type's query field: a page of parents carries at most one page of each parent's children,
in key order, and a client walks the rest with `after`. Each parent's page is read by its own query,
so a selection that names a collection costs one query per parent on the page — keep such pages small.
The executor's cost analysis counts the nesting the same way: with both pages left at their defaults a
nested selection usually exceeds the maximum cost and is refused (`HC0047`), so a client names `first`
on both levels (`customers(first: 10) { nodes { orders(first: 5) { … } } }`).

**GraphQL query fields can take a condition and an ordering (`where`, `order`) — off until the host turns it on.**
`options.GraphQL.WhereAndOrder = true` gives every query field a `where` argument (`{ name: { eq: "x" }, and: […], or: […] }`)
and an `order` argument (`[{ rank: DESC }]`), the GraphQL counterparts of OData's `$filter` and `$orderby`; with it left off the
schema is the one it always was, and there is no per-field switch. A request that sorts is still a stable slice: the key is
the last criterion, so a page is the same rows on the next request and `after` neither repeats nor skips one. `totalCount` counts
the rows the condition lets through. The input types name the columns the output type shows — a column removed with `Exclude` or
withheld by default is not in them, and a column is compared by its plain value (text, numbers, dates, enums, ids). A condition can
also cross a single reference to another served model — `where: { customer: { name: { eq: "x" } } }`, `order: { customer: { name: ASC } }` —
and a collection, through `some`, `all`, `none` (a condition on its rows) or `any` (whether it has a row) — `where: { orders: { some:
{ total: { gt: 100 } } } }`; a collection is never something to sort by, and a reference to a model no query field serves cannot be
crossed. One difference from OData stays: text is compared by equality, containment, prefix, suffix and membership, **not by
range** (`name: { gt: "b" }` is refused as an unknown operation; numbers and dates do take `gt` / `gte` / `lt` / `lte`). Crossing reads the model it crosses into: that model's read policy (`Authorize`) applies to a caller who names it — the model
of the rows, for a collection, even when the question is only `any` — then the policy of every column named inside it, and a request
that crosses is recorded as having reached that model even when it selects nothing from it.

A column in a condition or an ordering is a column read, a bit at a time, so it takes the column's own read policy
(`AuthorizeProperty`): a caller who does not satisfy it is refused with `AUTH_NOT_AUTHORIZED` **before any query runs** — whether the
column is named inline, through a variable, inside `and` / `or`, in a list, or in a fragment, and whether or not it is compared to
`null`. A condition the server cannot read as naming known columns is refused, not skipped. A condition is bounded as a request is:
`options.GraphQL.MaxConditionDepth` (10) and `MaxConditionNodes` (200), counted on the value the request sends, so a variable does not
carry one past them; one over is refused with `IYU_CONDITION_REFUSED`.
<!-- pinned-by: GraphQLWhereOrderCrossingTests.A_caller_who_may_not_read_the_referenced_model_cannot_cross_into_it_and_no_query_runs, GraphQLWhereOrderCrossingTests.A_caller_who_may_not_read_the_rows_of_a_collection_cannot_cross_into_it_and_no_query_runs, GraphQLWhereOrderCrossingTests.A_column_with_its_own_policy_in_the_referenced_model_needs_that_policy_too, GraphQLWhereOrderTests.A_caller_who_may_not_read_a_column_cannot_filter_or_sort_by_it_and_no_query_runs, GraphQLWhereOrderTests.A_condition_nested_past_the_bound_is_refused_even_when_a_variable_carries_it_and_no_query_runs, GraphQLWhereOrderTests.A_condition_with_too_many_parts_is_refused_and_no_query_runs -->

A connection always has a page, so neither value can be `null`; a small list is served whole by a
page at least as large as the list. HotChocolate's cost analysis applies on top of these bounds — a
large page of a wide selection can exceed the executor's maximum cost (1000 by default) and be
refused, so a field with a large page may also need `ModifyCostOptions`.

### Restricting write verbs

A set backed entirely by a read-only view, or an audit-trail entity only the system itself
should write, refuses some or all of POST/PATCH/DELETE:

```csharp
options.ODataModel.AddEntityPair<OrderSummaryExt, OrderSummary>(
    "OrderSummaries", ODataVerb.Post, ODataVerb.Patch, ODataVerb.Delete);
```

The restriction is advertised on `$metadata` via the standard OData Capabilities vocabulary
(`Org.OData.Capabilities.V1.InsertRestrictions`/`UpdateRestrictions`/`DeleteRestrictions`) and
enforced by the generic controller with `405 Method Not Allowed` — a client that reads the
metadata and one that skips it are rejected identically.
<!-- pinned-by: ODataTestServerRoutingTests.Post_Is_Rejected_ThroughTheRealPipeline_WhenTheSetIsRegisteredReadOnlyForIt, ODataTestServerRoutingTests.Post_Is_Rejected_ThroughTheRealPipeline_WhenRestrictedAfterRegistration, IyuODataControllerTests.Patch_is_rejected_when_the_pair_is_registered_read_only_for_Patch, IyuODataControllerTests.Delete_is_rejected_when_the_pair_is_registered_read_only_for_Delete -->

**When the registration is not yours to edit**, e.g. a single generated file that calls
`AddEntityPair(setName)` once per set with no per-call-site control, restrict the set
afterward instead of at registration:

```csharp
RegisterGeneratedEntities(options);   // registration you may not own

options.ODataModel.Restrict("DemoDataProvenances", ODataVerb.Post, ODataVerb.Patch, ODataVerb.Delete);
```

`Restrict` requires the set to already be registered — it throws if it is not — and reaches
`$metadata` and controller enforcement identically to declaring `readOnlyVerbs` at
`AddEntityPair` time, since both read the registry's live state rather than a value captured
at registration.

### A set that is only read

A pair restricted on every verb still needs a write type. A model with no table of its own — a view
that joins or aggregates other sets — has none to give, and it does not have the audit timestamps a
written entity carries either. Register it by its read type alone:

```csharp
public sealed class OrderSummary : IKeyed          // a key, and what the view returns
{
    public Guid Id { get; set; }
    public string Customer { get; set; } = "";
    public int Lines { get; set; }
}

options.ODataModel.AddReadOnlySet<OrderSummary>("OrderSummaries");

public sealed class OrderSummariesController(AppDbContext db) : IyuODataReadOnlyController<OrderSummary>(db);
```

Map the type in your `DbContext` as you would any view (`ToView("order_summary")`, the key on `Id`).
Reading it is the same as reading a pair: query options, paging (`Page`), `$expand`, and the entity's
read policy (`options.Authorize<OrderSummary>(read: …)`). Writing is refused on every verb with the same
`405` `ReadOnlySet` a restricted pair answers, and `$metadata` says so twice — the set carries the three
Capabilities restrictions and every property but the key is `Computed`. The restriction cannot be lifted
with `Restrict` later, and `ExcludeFromWrite` or `DeclareSharedKey` on such a set is refused at startup:
there is no write type for any of them to mean something for.
<!-- pinned-by: ReadOnlySetEndToEndTests.Every_write_verb_is_refused_as_a_read_only_set, GraphQLReadOnlySetTests.There_is_nothing_to_write_it_with -->

`IKeyed` is the whole contract — a stable `Guid Id`. `IyuEntity` is `IKeyed` plus the timestamps the
runtime maintains on what it writes, so a read/write pair's types are unchanged.

On the GraphQL surface (`Iyu.MainServer.GraphQL`) the same model is
`options.GraphQL.AddReadOnlySet<OrderSummary>("orderSummaries")`: a query field like a pair's — a cursor
connection in key order, the selection projected, `Page` bounds, the entity's read policy — with no
mutation prefix, and `IsReadOnly("orderSummaries")` answers `true`. A navigation from another type to a
keyed model that no field serves is left out of the schema, as one to an unserved entity is.

### A set whose key is not its own

Some types hold optional extra facts about *one* row of another type rather than a collection of
them: a billing profile for a customer, a verification record for a document. The natural key
for such a row is the other row's key, and declaring that changes exactly one thing — who chooses
it.

```csharp
options.ODataModel.AddEntityPair<CustomerExt, Customer>("Customers");
options.ODataModel.AddEntityPair<BillingProfileExt, BillingProfile>("BillingProfiles");

options.ODataModel.DeclareSharedKey("BillingProfiles", "Customers");
```

Reads are untouched — the pair is already expressible and `$expand` already reaches it. What the
declaration changes is the generic `POST`:

| Request | Without the declaration | With it |
|---|---|---|
| No key in the body | `201`, key invented by the server | **`400`** — the key is not the server's to choose |
| A key naming no `Customers` row | `201`, a row belonging to nothing | **`409`** |
| A key whose row already exists | whatever a key collision surfaces as | **`409`** — at most one row per principal |
| Everything else | unchanged | unchanged |

Three declarations are refused where they are written, because no request could make them true: a
set cannot share its key with itself, both sets must already be registered, and a principal that
already shares *its* key with a third set is rejected — a chain has no unambiguous owner of the key.

**This is a check, not a constraint.** Under a relational provider the foreign key enforces the
same relationship at save time regardless; what the check adds is a stated status and reason in
place of whatever a constraint violation would otherwise surface as. Both layers are wanted — a
check alone races, and a constraint alone explains nothing.

#### Choosing between this and an ordinary one-to-one

Both shapes give one row at most per target, so the question is not "how many" but **whose key it
is**:

| Ask | Shared key | Ordinary one-to-one |
|---|---|---|
| Can the row exist before the other one does? | No — it *is* that row's extra facts | Yes, if the foreign key is nullable |
| What happens when the other row is deleted? | It goes too | Whatever the foreign key says |
| Does the row have an identity callers quote? | No — quoting the principal's key names it | Yes, its own |
| Can it later point at a different target? | No — that would not be an edit, it would be a different row | Yes, by updating the key |

Getting this wrong is not a code change to undo: the key *is* the row's identity, so moving between
the two shapes afterwards is a schema migration. When both readings fit, the ordinary one-to-one is
the weaker claim and the safer default — a shared key can always be adopted later, while giving one
up means rekeying rows that already exist.

> A generator may produce such a pair from a model declaration rather than hand-written
> registration. That does not change anything above: what reaches this framework is the pair and
> the declaration, and the write contract is the same either way.

### Reading what changed since last time

A collector, a cache or an offline client that follows a dataset needs the rows changed and removed since it last read,
without missing a row whose transaction commits late. Turn the change record on for the datasets it follows:

```csharp
builder.Services.AddIyuChangeFeed<AppDbContext, ChangeRecord>(o => o.Track<Order>("orders"));
```

`ChangeRecord` is an entity of your own model implementing `IIyuChangeRecord`. Declared in M3L, it is:

```markdown
## ChangeRecord : Timestampable @internal
- id: identifier @pk
- dataset: string(100)
- key: string(100)
- removed: boolean
- at: timestamp
- seq: writesequence @index
```

and one line of your own completes it: `public partial class ChangeRecord : IIyuChangeRecord { }`. `writesequence` makes
`Seq` a column the database writes — a SQL Server `rowversion`, or a PostgreSQL `xid8` defaulting to
`pg_current_xact_id()` — mapped as a computed `long`. `@internal` keeps the record off the OData and GraphQL surfaces: a set
over it would let a caller write change rows, or read every dataset's keys past their policies, so the host does not start
while one is registered on OData. Saving a tracked entity adds a record row in the same transaction. `IIyuChangeFeed.ReadAsync`
returns the changes after a token in commit order, the next token, and `CaughtUpTo` — every change committed before that
time has been read. A row is read only once no older transaction can still commit below it, so a late commit is read late,
never skipped. Take `StartFromNowAsync` before reading a whole dataset, so what changes while you read comes next time. `CaughtUpTo` stays put while any older write transaction is open — on SQL Server
one writing any `rowversion` table of the database, on PostgreSQL any write transaction of the server, since transaction
ids are shared by the whole cluster — so a long transaction delays it and never makes it wrong. Read outside a
transaction.

Set `o.Retention` to keep changes for a while only: older ones are purged, and a token from before them is refused with
`ChangeFeedTokenExpiredException` — read the dataset again. The record holds keys and kinds only; read the rows through
the dataset's ordinary read path, under its policies. Every reader the set admits may learn the keys it names, so a
dataset whose rows a query filter narrows is tracked only with `Track<T>(keysVisibleToEveryReader: true)`. Writes
that bypass `SaveChanges` (`ExecuteUpdate`, `ExecuteDelete`, raw SQL, a database cascade) are not recorded.

An OData client follows a tracked set without any code of yours: read it with `Prefer: odata.track-changes` (only `$select`
may accompany it), follow `@odata.nextLink` to the last page, and keep the `@odata.deltaLink` it ends with. Each delta link
answers the rows added and changed since — through the set's own read, under its policies — and the keys removed, as
`@odata.removed`, with the next delta link; apply them by key. A `410` means the link stands before changes no longer
kept: read the set again. The `Iyu-Caught-Up-To` header on a delta is `CaughtUpTo`. A controller that overrides `Get`
to narrow its rows offers change tracking only with `keysVisibleToEveryReader: true`. A change is a save of the tracked
entity: a value the read type derives from another table (a view's joined column) changes the delta only when that row
itself is saved.

### Field descriptions

A read type property carrying `[Display(Description = "...")]` — the standard
`System.ComponentModel.DataAnnotations` attribute, and what a generator's `@help`-style
metadata typically becomes — surfaces automatically on both API surfaces, no extra call
needed: OData exposes it as the standard `Org.OData.Core.V1.Description` term on
`$metadata`, and GraphQL exposes it as the field's `description` in schema introspection.
A property without the attribute keeps no description on either surface.

Both calls work after the pair is registered, which is the point: a registration you cannot
edit — one produced by a tool, or shared across several hosts — can still be subtracted from.

## Integration testing (TestServer)

The generated OData controllers live in the server assembly, but MVC discovers
controllers by walking the **entry assembly**'s closure. In production the entry
assembly *is* the server, so discovery finds them. Under a test host the entry
assembly is `testhost`, whose closure does not include the server — so without
help every endpoint silently returns **404**.

`AddIyuMainServer` handles this automatically: it registers the `TContext`
assembly, the registration callback's declaring assembly, and the assembly
serving `$metadata` as application parts. The standard method-group form
therefore just works over `TestServer` — entity sets, `$metadata` and the
service document alike:

```csharp
var builder = WebApplication.CreateBuilder();
builder.WebHost.UseTestServer();
builder.Services.AddIyuMainServer<AppDbContext>(
    configureDb: db => db.UseSqlite(conn),
    configure: ApiRegistration.RegisterGeneratedEntities); // method group → server assembly
```

If your controllers live in yet another assembly, or you pass the callback as a
**lambda wrapper** (whose declaring assembly is the caller, not the server), name
the controller-hosting assemblies explicitly — registration is deduplicated, so
this never double-registers:

```csharp
configure: options =>
{
    options.ControllerAssemblies.Add(typeof(SomeGeneratedController).Assembly);
    ApiRegistration.RegisterGeneratedEntities(options);
}
```

## File gateway (`Iyu.FileServer`)

A standalone host that moves bytes and nothing else. It holds no database: every
request carries an HMAC-SHA256-signed `FileAccessToken` minted by whoever owns
the attachment metadata, and the token names the storage key, so the gateway
cannot be redirected to another object.
<!-- pinned-by: FileGatewayLiveHostTests.A_request_cannot_name_another_object_than_its_token -->

```csharp
builder.Services.AddIyuFileGateway(
    gw =>
    {
        gw.SigningKey = builder.Configuration["Files:SigningKey"]!; // ≥32 bytes, shared with the minter
        gw.MaxBytes = 50L * 1024 * 1024;
        gw.AllowedContentTypes = ["application/pdf", "image/png"];  // empty = allow all
    },
    (FileSystemOptions fs) => fs.RootPath = "/var/attachments");     // or AzureBlobOptions — see below

var app = builder.Build();
app.MapIyuFileGateway();   // PUT / GET / DELETE at gw.RoutePrefix (default "/files")
```

**Azure Blob storage is its own package**, so a host that stores on disk does not ship the Azure SDK. Reference
`Iyu.FileServer.Azure` and register the same gateway with `AzureBlobOptions` (`using Iyu.FileServer.Azure;`):

```csharp
builder.Services.AddIyuFileGateway(
    gw => gw.SigningKey = builder.Configuration["Files:SigningKey"]!,
    (AzureBlobOptions blob) =>
    {
        // A storage account with shared-key access turned off: the endpoint, plus a credential you choose.
        blob.ServiceUri = new Uri("https://account.blob.core.windows.net");
        blob.Credential = new DefaultAzureCredential();   // or any Azure.Core TokenCredential; needs your own Azure.Identity reference
        blob.ContainerName = "attachments";
        // Or, with a key or a SAS:  blob.ConnectionString = builder.Configuration["Files:Blob"]!;
    });
```

Exactly one way to authenticate is set; both, or neither, is refused where it is registered. The package takes no
dependency on `Azure.Identity` — the credential is yours, and the identity needs the `Storage Blob Data Contributor` role on
the account (the gateway creates the container on first use). A host with a backend of its own registers its
`IAttachmentStorage` after `AddIyuFileGateway(gw => …)`, the overload that registers the gateway and no storage.

Behaviour worth knowing before deploying it:

- **`MaxBytes` is the authority on its own endpoint.** The upload handler aligns
  the server's per-request body limit to it, so the host's global default
  (30,000,000 bytes on Kestrel, HTTP.sys and IIS in-process) does not silently
  cap uploads below it. Ceilings the gateway cannot raise still apply and must be
  configured by the operator: IIS out-of-process (`maxAllowedContentLength`) and
  any reverse proxy.
- **An upload token writes once.** A token minted for `FileTokenOp.Upload` creates
  the object at its key; presented again while it is still valid — or for a key
  that already holds an object — it is refused with `409` and
  the code `already_exists`, and what is stored is left as it was. What your
  application recorded when the upload finished (size, hash) therefore stays true
  of the object. An upload that was refused part-way stored nothing, so the same
  token can retry it; a client that lost the response to an upload that did
  succeed sees `409` on its retry, and can treat it as done. For a key whose
  content is meant to change — a template, an avatar — mint the token for
  `FileTokenOp.Replace` instead: it writes over whatever the key holds, and
  creates the object when there is none.
  <!-- pinned-by: FileGatewayHandlerTests.Upload_token_cannot_write_the_object_a_second_time, FileGatewayHandlerTests.Upload_token_is_refused_for_a_key_that_already_holds_an_object, FileGatewayLiveHostTests.Upload_token_writes_once_and_a_replace_token_writes_over -->
- **Rejections are structured**, so a caller can tell them apart:
  Problem Details with a `code` — `413 too_large`; `409 already_exists`; `400 content_type_not_allowed` or
  `content_type_required`; `401 invalid_token`; `404 not_found`.
  An oversized body answers `413` whichever layer noticed it — the header check,
  the gateway's stream ceiling, or the host's guard.
- **`AllowedContentTypes` checks the type the token declares**, not the bytes
  that arrive. It enforces a policy the minter committed to; it does not sniff
  the payload. Matching compares `type/subtype` and ignores parameters, so
  `image/jpeg; charset=binary` satisfies an entry of `image/jpeg`; wildcards are
  not expanded. Once non-empty it fails closed — a token declaring no content
  type is rejected rather than waved through.
  <!-- pinned-by: FileGatewayOptionsBehaviourTests.Allowlist_rejects_a_token_that_declares_no_type_at_all, FileGatewayOptionsBehaviourTests.Allowlist_rejects_a_declared_type_that_is_not_listed -->
- **Downloads support `Range`**, so a large transfer can resume and a media
  client can seek. This is verified end-to-end against the filesystem backend;
  on Azure Blob it depends on the SDK's read stream reporting its length when
  opened, which is untested here (see Status). Uploads are a single request with
  **no resume**: a dropped connection restarts from zero, which is why the
  default limit is sized for document attachments rather than bulk media.
- **A missing object is 404, not 500.** Absence is a normal state — a key can be
  deleted while a still-valid token is in flight.
- **A write never damages the object it replaces.** The filesystem backend writes
  beside the object and moves the result into place, so a reader never sees a
  half-written file and an upload that fails part-way leaves what was stored there.

`IAttachmentStorage` beyond the gateway, for code that stores bytes itself:

- **`TryCreateAsync`** writes only if nothing is stored at the key and returns
  `false` otherwise, having written nothing — one step in the backend
  (`If-None-Match: *` on Blob; on disk, a move that does not overwrite on Windows
  and a hard link elsewhere), so of two concurrent writers exactly one wins. This
  is the write for an object that must not change once stored: a content-addressed
  key, or one another process may already be reading. Off Windows the filesystem
  backend therefore needs a storage root on a volume that supports hard links; on
  one that does not, the create fails and says so.
- **`OpenLocalFileAsync`** gives the object as a file path, for a tool that opens a
  path rather than a stream (a converter, a renderer, a scanner run as a process).
  The filesystem backend hands out the stored file itself, with no copy; any other
  backend gets a temporary copy by default. Dispose the result — a copy is deleted
  then, the stored file is not. Read the file; do not change it.
- Every rejection is logged under the category `Iyu.FileServer.FileGateway`
  (`FileGatewayExtensions.LogCategory`) so it can be filtered independently.
  Tokens are never logged. Successful transfers are not logged either — that is
  the host's request log.
  <!-- pinned-by: FileGatewayLoggingTests.No_log_entry_ever_contains_the_token -->

## Chat (`Iyu.Server.Chat`)

A thin adapter over BareChat (`PackageReference Include="BareChat"`) that maps iyu's own claim
conventions onto BareChat's user context, gated behind one configuration flag:

```csharp
builder.Services.AddIyuChat(builder.Configuration);   // reads the "Chat" section

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.UseIyuChat();   // must come after host authentication — BareChat reads HttpContext.User
```

```jsonc
// appsettings.json
"Chat": {
  "Enabled": true
  // every other BareChatOptions field is valid here too — the section binds straight into it
}
```

**`Chat:Enabled` is the only flag this adapter adds.** `false` or a missing section makes both
`AddIyuChat` and `UseIyuChat` complete no-ops — no services registered, no routes mounted. When
`true`, the rest of the `Chat` section binds directly into `BareChatOptions`, so every option
BareChat itself exposes is reachable here without this package re-declaring it.

**Display names, not login IDs.** iyu's claim convention puts the login ID in `ClaimTypes.Name`
and the human-readable name in `ClaimTypes.GivenName`; BareChat's default provider shows
`Identity.Name` (the login ID) as the chat display name. `IyuChatAuthProvider` replaces that
default to prefer `GivenName`, falling back to the login ID only when no given-name claim is
present. The user identifier stays `ClaimTypes.NameIdentifier`, BareChat's own standard.

For everything past these two calls — message model, moderation, storage — see BareChat's own
documentation; this package only adapts identity and toggles the feature on.

## Scheduled reports (`Iyu.VaultAI`)

A hosted scheduler plus embedded viewer SPA that generates Markdown reports via an LLM agent
and serves them at a mounted route. Registration is conditional: both
`AddVaultAIReports(configuration)` and `UseVaultAIReports()` no-op (the feature is entirely
absent — no hosted service, no routes) when the `VaultAI:Url` configuration key is blank, so
leaving the section out of `appsettings.json` is how a consumer opts out.

```csharp
builder.Services.AddVaultAIReports(builder.Configuration);   // reads the "VaultAI" section

var app = builder.Build();
app.UseVaultAIReports();   // API + SPA at VaultAISettings.BasePath (default "/vault-ai-reports")
```

```jsonc
// appsettings.json
"VaultAI": {
  "Url": "https://vault-ai.internal",
  "Token": "...",
  "ReportAgentId": "...",
  "ReportPath": "reports",  // see below
  "AllowUntrustedServerCertificate": false,   // default; see below
  "AuthorizationPolicy": null,                // null = any signed-in user
  "AllowAnonymous": false                     // default; see below
}
```

**Access is authorization-gated.** Every route the module serves — the report API under `/api/vault-ai` (including
`POST /api/vault-ai/reports/{folder}/start`, which starts a generation), the viewer at `BasePath` and the report folders
browsable at `{BasePath}-files` — requires a signed-in user by default, and the module answers `401`/`403` through your
authentication scheme like any protected endpoint. Reading, generating (an LLM call), editing and deleting reports are all
behind that one gate. Name a stricter policy with `VaultAI:AuthorizationPolicy` (register it with `AddAuthorization`; a name
that is not registered fails at `UseVaultAIReports()`). The host needs authentication configured and `app.UseAuthentication()`
before `app.UseVaultAIReports()`. A request that changes something — starting a generation, editing, deleting — and that a
browser says another site started (`Sec-Fetch-Site` other than `same-origin` or `none`, or without that header an `Origin` or
`Referer` of another origin) is refused with `403`; the viewer and non-browser callers such as a monitor are not affected.
The bundled viewer calls the API with the browser's own credentials, so a signed-in browser session means a cookie-based
scheme. `VaultAI:AllowAnonymous` = `true` turns the gate off — meant for a host whose network boundary or authenticating
reverse proxy already decides who reaches it, because anonymous callers can then start generations and read the report
folders, which hold prompts and run logs.
<!-- pinned-by: VaultAIAuthorizationTests.An_anonymous_caller_is_challenged_on_every_route_of_the_module, VaultAIAuthorizationTests.A_named_policy_forbids_a_user_who_does_not_meet_it_and_admits_one_who_does, VaultAIAuthorizationTests.A_change_refuses_a_request_another_site_started, VaultAIAuthorizationTests.Without_fetch_metadata_the_origin_or_referer_decides, VaultAIAuthorizationTests.Anonymous_access_is_an_explicit_opt_in -->

**Starting a generation by hand.** The viewer's «지금 생성» button, or `POST /api/vault-ai/reports/{folder}/start` from a
monitor, starts one run and answers `202` at once; the new output appears in the viewer's list when the run ends (a run
already going is not started twice). `POST /api/vault-ai/reports/{folder}/generate` does the same and answers when the output
is written. A `GET` never starts one: the old `GET {BasePath}/{folder}/new` answers `410` and names the route above.
<!-- pinned-by: VaultAIAuthorizationTests.The_old_get_trigger_is_gone_and_names_the_post_that_replaced_it -->

**The viewer.** The package carries a viewer built from its own sources by its build (Node.js 22.12 or later at build time;
the package from the feed always has it) together with `THIRD-PARTY-NOTICES.txt`, served at `{BasePath}/THIRD-PARTY-NOTICES.txt`.
A build made without Node.js has no viewer, and its pages answer `503` saying so; the API is not affected. The viewer draws
charts and diagrams in the blocks of the current `@iyulab/chat-components` — `block-json` with `u-chart-block`, and a `declart`
fence holding the diagram's declaration — which is what the generation instructions ask for and the content check accepts. A
report written earlier in the `view-json` form (`u-chart-view`, `u-declart-view`) is read as those blocks; the file is not changed.
<!-- pinned-by: VaultAIAuthorizationTests.The_viewer_is_served_under_the_hosts_base_path_or_says_this_build_has_none, ReportContentValidatorTests.Validate_ValidReport_IsValid, ReportContentValidatorTests.Validate_ValidDiagram_IsValid -->

**Letting everyone read but only some edit.** `VaultAI:ReportEditPolicy` names a second policy that editing a report's
description (`PATCH`) and deleting an output (`DELETE`) must also satisfy — on top of `VaultAI:AuthorizationPolicy`, which
still gates every route; reading and generating never use it. Empty (the default) leaves those two routes under the one
gate, as before. A name that is not registered fails at `UseVaultAIReports()`, and so does naming one while
`VaultAI:AllowAnonymous` is `true`: an anonymous module has nobody to hold to it.
<!-- pinned-by: VaultAIAuthorizationTests.A_named_edit_policy_holds_editing_and_deleting_to_it, VaultAIAuthorizationTests.A_named_edit_policy_leaves_reading_and_generating_to_the_module_policy, VaultAIAuthorizationTests.The_edit_policy_adds_to_the_module_policy_rather_than_replacing_it, VaultAIAuthorizationTests.An_edit_policy_beside_anonymous_access_fails_at_startup -->

**One scheduler per report folder.** The module generates scheduled reports (`info.json` `cron`) on a one-minute tick.
When several servers share a report folder, set `VaultAI:ScheduleReports` = `false` on all but one — otherwise each
generates the same report. The viewer, the report API and manual generation keep working on a host where it is `false`;
only the schedule is off, and the host logs that once at start.

**Embedding the chat widget in your own pages.** `app.MapVaultAIEmbed()` maps the server half of the chat service's browser
widget: `GET /api/vault-ai-embed/config` returns `{ enabled, origin, channelId }` (where to load the widget from, and which
channel), and `POST /api/vault-ai-embed/token` asks the chat service for a short-lived token with the key the host holds —
the key never reaches the browser, only the short-lived token and its expiry do. Loading the widget and handing it the token
stays in your page. It needs the module's settings registered: `services.AddVaultAIEmbed(configuration)` registers them
and the connection to the chat service and nothing else (the report module and the folder chatbot engine register the same, so
a host that adds either may skip it — adding both is harmless). A host that sets `VaultAI:Url` but registers none of them fails
when the routes are mapped, instead of mapping nothing. Nothing changes for a host that does not call it; it is also off until
there is a channel to serve (`config` then answers `enabled: false` and `token` answers `503`), and like the rest of the module
it maps nothing when `VaultAI:Url` is blank. The channel is `VaultAI:ChannelId` when you name one. A host that runs the folder chatbot engine can
leave it blank: the routes then serve the channel the engine made (`{Prefix}all`, the one that answers from every chatbot's
documents), read from the engine's record on each request — so nothing is copied out of the record, and a channel the engine
makes again is picked up without a restart; until the engine has made it, `config` answers `enabled: false` with the
chatbots' status. That channel is served to signed-in callers only, also where `VaultAI:AllowAnonymous` opens the routes.
<!-- pinned-by: VaultAIEmbedTests.A_token_is_asked_for_with_the_servers_key_and_only_the_two_fields_it_needs_come_back, VaultAIEmbedEngineChannelTests.An_anonymous_caller_of_a_module_opened_to_anonymous_callers_does_not_get_the_engines_channel, VaultAIEmbedTests.A_host_that_sets_the_address_but_registers_nothing_fails_when_the_routes_are_mapped -->

```csharp
builder.Services.AddVaultAIEmbed(builder.Configuration);   // not needed if AddVaultAIReports or AddVaultAIFolderChatbots is added
// …
app.UseAuthentication();
app.UseAuthorization();
app.MapVaultAIEmbed();   // or app.MapVaultAIEmbed("/my/path")
```

```jsonc
"VaultAI": {
  "Url": "https://vault-ai.internal",   // the server-side address
  "Token": "...",
  "ChannelId": "...",                    // blank = the folder chatbot engine's channel if the engine runs, otherwise "not enabled"
  "EmbedOrigin": null,                   // what the browser loads from; null = Url. Set it when Url is not reachable from a browser
  "EmbedTokenTimeout": "00:00:10"        // default; a slower chat service is answered with 502
}
```

Both routes are held to the same rule as the rest of the module: a signed-in user by default, `VaultAI:AuthorizationPolicy`
when you name one (a name that is not registered fails when the routes are mapped), and only `VaultAI:AllowAnonymous` opens
them to an unsigned caller. A browser request another site started is refused with `403` on the token route. The token route
answers every failure — the chat service refusing, unreachable, slow, or answering without a token — with the same `502` and
repeats nothing of what went wrong; the detail is in the host's log.
<!-- pinned-by: VaultAIEmbedTests.An_anonymous_caller_is_challenged_and_nothing_is_asked_of_the_chat_service, VaultAIEmbedTests.A_named_policy_forbids_a_user_who_does_not_meet_it_and_admits_one_who_does, VaultAIEmbedTests.AllowAnonymous_is_the_only_way_to_open_it_to_an_unsigned_caller, VaultAIEmbedTests.A_token_request_another_site_started_is_refused_before_the_chat_service_is_asked, VaultAIEmbedTests.A_refusal_from_the_chat_service_is_a_502_that_repeats_nothing_of_its_answer, VaultAIEmbedTests.A_chat_service_that_cannot_be_reached_is_a_502_that_repeats_nothing_of_the_failure -->

**A page that lets the user pick among several channels** names them in `VaultAI:EmbedChannels` — an allow list, independent of
`ChannelId`:

```jsonc
"VaultAI": {
  "EmbedChannels": [
    { "Id": "support", "Label": "Support" },   // Label is optional; what to show without one is the page's decision
    { "Id": "sales" }
  ]
}
```

`GET /api/vault-ai-embed/channels` returns `{ enabled, origin, channels: [{ id, label }] }` — every entry, to every caller the
module admits, so list only channels you are content to show to all of them — and `POST /api/vault-ai-embed/channels/{id}/token`
issues a token for a listed channel exactly as `token` does for `ChannelId` (same authorization, same cross-site refusal, same
`502` for every failure). The list is the trust boundary: an id that is not on it, however close to one that is, answers `404`
before the chat service is asked anything, so a caller cannot name a channel and have the server's key pay for it. Ids are
compared exactly. An entry with a blank id, an id with leading or trailing whitespace, or an id listed twice fails when the
routes are mapped. With the list empty both routes answer "not enabled" (`enabled: false` · `503`). `config` and `token` are
unchanged.
<!-- pinned-by: VaultAIEmbedTests.A_channel_that_is_not_listed_is_a_404_and_the_chat_service_is_not_asked, VaultAIEmbedTests.Ids_that_differ_only_in_case_are_two_channels, VaultAIEmbedTests.The_list_does_not_carry_the_single_channel_nor_the_servers_key, VaultAIEmbedTests.A_channel_token_request_another_site_started_is_refused_before_anything_else, VaultAIEmbedTests.The_channel_routes_are_under_the_modules_authorization -->

**The server certificate is verified.** The client sends `Token` as a bearer credential, so it checks the
server's certificate against the operating system trust store like any HTTPS client. A server that presents a
self-signed certificate is refused — the preferred fix is to add that certificate's issuing authority to the trust
store of the machine running the host. Setting `AllowUntrustedServerCertificate` to `true` turns verification off
entirely (a warning is logged at startup): the connection is then encrypted but its far end is not identified, so
anyone able to intercept it can read the token. Earlier versions never verified it.
<!-- pinned-by: VaultAIServerCertificateTests.By_default_an_untrusted_server_certificate_is_refused, VaultAIServerCertificateTests.The_default_handler_carries_no_validation_override -->

**`ReportPath` accepts an absolute path, and that is the supported way to keep report history
across deployments.** When it is relative (the default, `"reports"`), both the scheduler and
the API middleware resolve it under `IWebHostEnvironment.ContentRootPath` — the app's own
folder. A deployment pattern that replaces that folder on every release (a zero-downtime
release-folder swap, or an Azure App Service slot swap) therefore loses everything written
there, because the runtime-generated `reports/*/output` and `reports/*/logs` are not part of
the publish payload and the old folder is discarded. Setting `ReportPath` to an absolute path
outside the deploy lifecycle (e.g. `"C:/data/vault-ai-reports"`) sidesteps this entirely —
`Path.IsPathRooted` is checked before combining with `ContentRootPath`, so a rooted value is
used exactly as given, in both `ReportSchedulerService` and the middleware's request handling.

Report folders are content-addressed by name (`{ReportPath}/{slug}/info.json` +
`prompt.md`, with `output/*.md` and `logs/*.log` populated at runtime) and are not created by
this package — a consumer seeds them ahead of the first scheduled run.

## Folder chatbots (`Iyu.VaultAI`)

Each first-level folder under a root you name is one chatbot. The engine keeps a vault-ai workspace in line with
those folders: the files go into one storage, tagged by chatbot, and one agent answers from them with each chatbot as its scope.
It is a background service that is off unless you turn it on, and then it registers nothing else of your host.

```csharp
using Iyu.VaultAI;

builder.Services.AddVaultAIFolderChatbots(builder.Configuration);   // reads "VaultAI" and "VaultAI:Chatbots"
```

```jsonc
// appsettings.json
"VaultAI": {
  "Url": "https://vault-ai.internal",
  "Token": "...",                  // a key that can change vault-ai's settings
  "Chatbots": {
    "Enabled": true,               // nothing is registered while this is false
    "Path": "chatbots",            // the root; a relative path is taken from the content root
    "Prefix": "chatbot:",          // one engine per workspace and prefix - use another for development and tests
    "RescanMinutes": 10,
    "DeleteGraceHours": 24,        // how long a vanished folder's chatbot is kept before it is deleted
    "MaxFileMB": 200,
    "McpAllowedHosts": null,       // see "What the people who can write a folder can ask for"
    "Models": { "Index": "", "Answer": "", "Embedding": "", "Rerank": "" }   // vault-ai model row ids; blank picks when only one fits
  }
}
```

A host that turns the engine on without what it needs does not start: the message names the setting that is missing or wrong, never its
value. The folders are checked when the host starts and then every `RescanMinutes`; a request from a user never starts a check. A
chatbot whose folder vanished stays for `DeleteGraceHours` and is then deleted.
<!-- pinned-by: FolderChatbotRegistrationTests.Failure_messages_never_contain_the_values_that_were_wrong -->

**Models.** The ids are rows of the vault-ai workspace's models, not model names. A blank one is chosen when exactly one model of the right
kind fits (a language model with a context of at least 65,536 tokens for indexing and answering; an embedding model; optionally a rerank
model); when several fit and none is in use, nothing is guessed and a warning is logged. The embedding model in use is never replaced
by itself — changing it makes vault-ai embed the whole storage again, so only `Models:Embedding` can change it.

**Showing the chatbots.** With the engine registered, `MapVaultAIEmbed()`'s `config` answer also carries `bots` — one entry per chatbot
with its `state` and how many files are indexed, in progress or failed — for a signed-in caller (an anonymous caller never gets it). The
conversation itself happens in vault-ai's page; this package neither relays nor stores it. Any signed-in user can open any chatbot
by changing the `scope` of the page: the token belongs to the channel, not to a chatbot, so who may *see* the list is the host's to
narrow, but who may *ask* which chatbot is not something this package can enforce.
<!-- pinned-by: FolderChatbotStatusTests.An_anonymous_caller_where_anonymous_use_is_allowed_gets_the_channel_but_not_the_chatbots, VaultAIEmbedEngineChannelTests.An_anonymous_caller_of_a_module_opened_to_anonymous_callers_does_not_get_the_engines_channel -->

**What the people who can write a folder can ask for.** A chatbot's `mcp.json` names the connectors its scope uses, and a `url` entry
with a `{{KEY}}` header makes vault-ai send that workspace secret to that address. Set `McpAllowedHosts` to the hosts such addresses may
point at; left unset, any host is accepted (what installations that already run this way depend on) and the engine says so in its log. An
empty list refuses every `url` entry. A `connector` entry can only attach a connector set up for general use, never one the engine owns
for another chatbot. A link (symbolic link, junction) inside a chatbot's folder is not followed, so a file outside it cannot be uploaded by
pointing at it; the check follows the handle that was opened, but on an operating system that cannot say where a handle points (macOS) only
the path is checked — where the people who can write a folder should not be trusted with whatever the service account can read, serve the
documents from a place they cannot make links in.
<!-- pinned-by: FolderChatbotMcpConfigTests.With_a_list_an_entry_pointing_elsewhere_is_left_out_so_a_secret_reference_cannot_travel_there, FolderChatbotMcpConfigTests.An_empty_list_allows_no_url_entry_at_all_but_leaves_connector_references_alone, FolderChatbotSharedObjectsTests.A_connector_entry_cannot_attach_a_connector_an_engine_owns_for_another_bots_scope, FileSystemFolderChatbotSourceTests.A_folder_link_inside_a_bot_is_not_followed_so_files_outside_the_bot_are_never_listed, FileSystemFolderChatbotSourceTests.A_folder_swapped_for_a_link_only_for_the_instant_of_the_open_is_caught_by_where_the_open_file_really_is -->

**Taking over from an engine that already runs.** Stop the old engine first: two engines on one workspace and prefix delete each other's
files. Set `Prefix` to the old value and leave `ManifestPath` blank to read the record the old engine kept
(`App_Data/vault-ai-chatbots.manifest.json` under the content root); then nothing is uploaded again, and the line the first check
always writes (`Folder chatbot sync: applied …, failed …, skipped …, settings updated …`) says `applied 0`. `settings updated` may be 1
or 2 on that check — the shared agent's and storage's settings rewritten once where the old engine wrote them differently (no file is
involved); later checks write the line only when they did something. If the record is lost, turn `AdoptForeign` on for one check — the storage is taken over by name and files of the same name and size
are adopted — and turn it off again.

## Document templates (`Iyu.Report`)

A thin DI wrapper around [DocuChef](https://github.com/iyulab/DocuChef)'s
`Chef`/`IRecipe`/`IDish` API — nothing more. It holds no template storage and maps no
endpoints; the consumer loads a template, binds data, and saves the result:

```csharp
builder.Services.AddIyuReport();   // registers DocuChef's Chef as a scoped service

// wherever the report is generated:
using var recipe = chef.LoadExcelTemplate(templateStream);
recipe.AddVariable("Title", "Shipment Slip");
recipe.AddVariable("Items", items);   // any bindable value — collections included

using var dish = recipe.CookDish();
dish.SaveAs(outputStream);
```

**Not the same thing as `Iyu.VaultAI`'s "scheduled reports"** — `Iyu.VaultAI` schedules and
generates its own report content; `Iyu.Report` fills an Office document template (Excel,
for now) with data the caller supplies, on demand. Independent modules, independent
dependency footprint (`Iyu.Report` has no `Iyu.Core` reference and no
`Microsoft.AspNetCore.App` framework reference), no shared code.

**Non-goals: no template registry, no generation-history tracking, no endpoint mapping.**
Deciding which templates exist and where they live, recording who generated what output and
when, and exposing report generation over HTTP are all consumer-application concerns —
`Iyu.Report` only turns a template stream plus data into an output stream, and stops there by
design, not by omission.

The parts a registry and a history are made of are already here. A template is a file —
`Iyu.FileServer` stores it, and an admin replacing it is an upload with a `FileTokenOp.Replace` token. Which template a document
uses is a row of your own model (document code → attachment, active flag, version), and so is
each generated output (who, when, which template, the output's attachment) — declared like any
other entity, it gets the same read/write API and policies as the rest of your data. Rendering is
the glue between them: open the active template's stream, load it as a recipe and `CookDish()` it with
your data (above), save the result as an attachment, insert the history row.

For everything past `AddIyuReport()` — template syntax, binding rules, supported formats —
see [DocuChef's own documentation](https://github.com/iyulab/DocuChef); this package
does not wrap or re-document that surface. The few behaviours of a filled Excel template
below are the ones that decide whether an existing template can be ported, so the test suite
fills small templates and pins them:

- **A named range repeats per record, and its last row is a tail.** Give the list variable the
  range's name and write `{{item.Property}}` in the cells; every row of the range but the last
  is repeated for each record — formatting, row heights, merged cells and number formats come
  along — and the last row follows the records once. A two-row range is one template row plus a
  tail.
- **A range one column wide runs sideways.** For a list that grows downwards, make the range at
  least two columns wide.
- **So does a range one row high.** It has no tail row to tell the records apart, so the first
  record lands in the range and the rest go to its right. A list that grows downwards wants a
  range at least two rows high (the repeated row and the tail) and two columns wide.
- **The scope of the name changes nothing.** A named range made for the whole workbook repeats
  the same way as one made for a worksheet; what decides the direction is the range's shape.
  Inside the repeated row the cells read the record as `{{item.Property}}`.
- **Formulas in the template are repeated with their row** (`=B4*C4` becomes `=B5*C5`, …) and a
  total over the range (`SUM(D4:D5)`) follows the records (`SUM(D4:D6)`).
- **A saved file holds the formulas but not their values, unless you ask.** To put the computed
  values in the file — for a viewer or a converter that does not calculate — save through the
  dish's workbook: `((ExcelDocument)dish).Workbook.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = true })`
  (`ExcelDocument` is in `DocuChef.Excel`; the workbook is a ClosedXML `XLWorkbook`, which is also
  where to add what the template cannot say, such as a page break every N rows).
- **The template's view and page settings stay** — hidden gridlines and headings, sheet
  protection, fit-to-width and orientation.
- **A function registered with `recipe.RegisterFunction(name, (cell, value, parameters) => …)`
  is called once per record** with the cell the value goes to — a place to put an image, say a
  barcode your application generates. The cell is a working cell, not the final one, so size
  an image to a merged cell after the fill, from the workbook. `Iyu.Report` generates no
  barcodes and brings no library for it.
- **A function that throws does not fail the fill.** The library catches the exception, writes
  `Function error: <the exception's message>` into the cell and carries on, so `CookDish()`
  returns a file in which that cell holds the text. A function that can fail — one that needs a
  native library the host may not have, say — should catch and report its own errors, or its
  result should be checked in the saved file.

## Document conversion (`Iyu.DocConvert`)

`IDocumentConverter.ConvertToPdfAsync(source, sourceContentType)` — converts an Office or
OpenDocument file to PDF. One built-in implementation, backed by
[Gotenberg](https://gotenberg.dev) (a self-hosted, MIT-licensed HTTP wrapper around
LibreOffice — not a commercial dependency):

```csharp
builder.Services.AddIyuDocConvert(o => o.BaseUrl = "http://localhost:3000");

// wherever a PDF is needed:
using var pdf = await converter.ConvertToPdfAsync(
    docxStream, "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
```

Requires a running Gotenberg instance — `docker run --rm -p 3000:3000 gotenberg/gotenberg:8`
is the whole setup; this fits the on-prem-first deployment `AddIyuMainServer` already assumes
(the same pattern as pointing `UseSqlServer` at a connection string). `BaseUrl` must be an absolute
`http`/`https` URL and `Timeout` positive — `AddIyuDocConvert` throws `ArgumentException` at
startup otherwise, rather than letting a scheme-less `localhost:3000` fail later as an unsupported
document. `sourceContentType` must
be one of the MIME types `GotenbergDocumentConverter` maps to a LibreOffice-readable extension
(`.docx`/`.xlsx`/`.pptx`, legacy `.doc`/`.xls`/`.ppt`, OpenDocument `.odt`/`.ods`/`.odp`,
`.csv`/`.txt`/`.rtf`) — an unrecognized type throws `NotSupportedException` rather than
guessing. `source` is read but not disposed; the caller keeps ownership, same convention as
`IAttachmentStorage.SaveAsync`.

**A failure is one of four things, whichever backend is behind the interface:**

| Thrown | It means | Retry? |
|---|---|---|
| `NotSupportedException` | the content type is not one this converter handles — nothing was sent | no |
| `DocumentConverterUnavailableException` | the converter could not be reached, did not answer within `GotenbergOptions.Timeout`, or answered `502`, `503`, `504`, `408` or `429` | yes — nothing is wrong with the document |
| `DocumentConversionFailedException` | the converter received the document and could not convert it (any other status — a damaged file; Gotenberg answers `500` for a document LibreOffice cannot convert) | no |
| `OperationCanceledException` | your own `CancellationToken` was cancelled | — |

So an endpoint that serves a converted document can answer "conversion is unavailable" (a `502` or `503`)
for the second, a client error for the third, and leave everything else to its global handler — without
knowing the converter speaks HTTP. The transport's own exception is the `InnerException`. A timeout is
reported as unavailable, not as cancellation, although the HTTP client raises the same type for both.

**Not part of `Iyu.Report`.** `Iyu.Report` fills a template with data; `Iyu.DocConvert` takes
an already-produced Office file and renders it to PDF — the two compose (bind a template, then
convert the result) but neither depends on the other. `Iyu.DocConvert` has no `Iyu.Core`
reference and no `Microsoft.AspNetCore.App` framework reference, same independence as
`Iyu.Report`.

## Learning from confirmed records (`Iyu.Lowline`)

Runs the [Lowline](https://github.com/iyulab/lowline) engine — suggestions for a form's decided fields, learned from the
records people have confirmed — inside your host, and keeps what the engine hands back in **your own tables**. The
engine keeps the rules and the ports; this package is the host around them. It carries no screen and creates no table.

```csharp
builder.Services.AddIyuLowline<AppDbContext, LowlineRecord, LowlineTuning>(o =>
{
    o.Engine.Form("order", orderFormDefinitionJson);   // the engine's own options; a definition it refuses stops startup
});
```

**Which package.** `Iyu.Lowline` is the host layer — the routes, the services, the background passes. It assumes no storage
technology: it asks the host to register the engine's `ILowlineStore`, and `AddIyuLowline(o => …)` over it references neither
Entity Framework Core nor `Iyu.Core`. `Iyu.Lowline.EntityFrameworkCore` supplies the store over your own tables — reference it and add
`using Iyu.Lowline.EntityFrameworkCore;` for the call above. A host that keeps its records some other way registers a store of
its own, or one of the engine's (`Lowline.Sqlite`), and calls the overload without type arguments; a host that registered none
does not start (the message says so).

Nothing is registered until `AddIyuLowline` is called, and a host that calls it without defining a form does not
start (the message names the setting, never a value). A `Lowline.ILowlineModel` already in the container is used to
fill forms from what a person wrote. `Lowline.LowlineForms` is registered as a singleton.

**A whole host.** This is every line an application writes — its two tables, one hook, and the wiring. It is compiled
by the test suite against these packages, so it cannot drift from them.

<!-- lowline-sample -->
```csharp
using System.Security.Claims;
using Iyu.Core.Lowline;
using Iyu.Lowline;
using Iyu.Lowline.EntityFrameworkCore;
using Lowline;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// Your tables, in your own schema: two for Lowline, plus the data the form edits.
public class LowlineRecord : ILowlineRecordRow
{
    public long Id { get; set; }   // the row's own key: a record settled again has one row for each time
    public string Form { get; set; } = "";
    public string Space { get; set; } = "";
    public string RecordId { get; set; } = "";
    public DateTimeOffset SettledAt { get; set; }
    public string Json { get; set; } = "";
}

public class LowlineTuning : ILowlineTuningRow
{
    public string Form { get; set; } = "";
    public string Space { get; set; } = "";
    public string Tuning { get; set; } = "";
}

public class Order
{
    public Guid Id { get; set; }
    public string Plant { get; set; } = "";
    public string Customer { get; set; } = "";
    public string Colour { get; set; } = "";
}

public class AppDb(DbContextOptions<AppDb> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<LowlineRecord> LowlineRecords => Set<LowlineRecord>();
    public DbSet<LowlineTuning> LowlineTunings => Set<LowlineTuning>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<LowlineRecord>().HasIndex(r => new { r.Form, r.Space, r.RecordId });   // an index, not a unique key
        model.Entity<LowlineTuning>().HasKey(t => new { t.Form, t.Space });
    }
}

// The one place your domain meets the engine: how to read a saved order back. A caller sees only their own plant.
public class OrderForm(AppDb db) : ILowlineFormHook
{
    public string Form => "order";

    public Task<LowlineFormContext?> OpenAsync(string recordId, ClaimsPrincipal user, CancellationToken ct) =>
        Task.FromResult<LowlineFormContext?>(new(Plant(user)));

    public async Task<LowlineSavedRecord?> ReadSavedAsync(string recordId, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!Guid.TryParse(recordId, out var id)) return null;
        var plant = Plant(user);
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id && o.Plant == plant, ct);
        return order is null
            ? null
            : new(order.Plant, new Dictionary<string, FieldValue> { ["customer"] = order.Customer, ["colour"] = order.Colour });
    }

    // Optional: lets the recovery pass forget the records of orders that were deleted, however they were deleted.
    public async Task<IReadOnlySet<string>?> ListSourceKeysAsync(string space, CancellationToken ct) =>
        (await db.Orders.Where(o => o.Plant == space).Select(o => o.Id).ToListAsync(ct)).Select(id => id.ToString()).ToHashSet();

    private static string Plant(ClaimsPrincipal user) => user.FindFirst("plant")?.Value ?? "main";
}

public static class LowlineSample
{
    public static WebApplication Build(WebApplicationBuilder builder, string orderFormDefinition, string settlerSalt)
    {
        builder.Services.AddDbContext<AppDb>(o => o.UseSqlite("Data Source=app.db"));
        builder.Services.AddIyuLowline<AppDb, LowlineRecord, LowlineTuning>(o =>
        {
            o.Engine.Form("order", orderFormDefinition);
            o.Settler.Salt = settlerSalt;
        });
        builder.Services.AddScoped<ILowlineFormHook, OrderForm>();

        // The routes need a signed-in caller, and how callers sign in is yours: register your own scheme on the first line
        // (a bearer handler, a cookie). Both registrations are required — the two middlewares below fail to build without them.
        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapIyuLowline();
        return app;
    }
}
```

**What the sample's form definition is.** `orderFormDefinition` is the engine's JSON, for example `{"form":{"fields":[{"name":"colour","kind":"choice","choices":["red","blue"]}]}}`. A field's `kind` is one of `text`, `number`, `date`, `choice`, `flag` or `reference`; a form needs at least one field the engine can decide (a `choice`), or the engine refuses it and the host does not start.

**Without Entity Framework.** The sample's two tables and the three type arguments are the Entity Framework Core package's answer to one port. A host that keeps records elsewhere implements the port itself, registers it in the container, and calls `AddIyuLowline(o => …)` without type arguments: `Lowline.ILowlineStore` (the engine's — read and add a scope's records, read and write its tuning, list its scopes and a scope's record ids, forget a record or everything settled before a date; a record settled again keeps every line). A host that registers none does not start, and the message says so. The engine has two of its own: `Lowline.Sqlite` keeps the records in a file, and `Lowline.InMemoryLowlineStore` is for tests and for a host that learns afresh each run.

**The tables are yours.** Declare them in your own schema and give the entities these interfaces:

| Table | Entity implements | Key |
|---|---|---|
| settled records | `ILowlineRecordRow` (in `Iyu.Core`, namespace `Iyu.Core.Lowline`) — `Form`, `Space`, `RecordId`, `SettledAt` (`DateTimeOffset`), `Json` | a key of its own (a row id), and an ordinary index over `Form`, `Space`, `RecordId` — **not unique** |
| chosen thresholds | `ILowlineTuningRow` (same place) — `Form`, `Space`, `Tuning` | unique over `Form`, `Space` |

A record settled more than once keeps **one row for each time** (Lowline 0.12): the engine learns a record from its latest
row, and counts a later check — a record reopened and saved, or audited by a second person — as an audit of the decision
first settled, which the earlier row is. So the records table must not be unique over the record id; the store checks your
model the first time it is used and refuses a table that is, with the change to make. Moving a table that was unique over
the record id: drop that unique key, give the row a key of its own (or include `SettledAt` in the key), and add an ordinary
index over `Form`, `Space`, `RecordId`. The rows already there stay as they are — each is the one line its record has so far.

`EFLowlineStore<TContext, TRecord, TTuning>` (in `Iyu.Lowline.EntityFrameworkCore`) reads and writes them through your `DbContext`, one fresh scope per
call, because the engine chooses its thresholds again on a background worker after a save. A second save of one record
id adds a row beside the first. The package does not map the entities: the key, the column types and the names stay with the
schema you already run.

**Settling a saved record.** Register one `ILowlineFormHook` per form (scoped): it reads a saved record back from your
tables for a caller, or answers `null` for one that does not exist *or that caller may not settle*. Then
`IyuLowlineSettleService.SettleAsync(form, recordId, draft, user)` (scoped) settles it:

- the engine learns the **stored** row's values — the request carries only a record id and a draft, so a value the caller
  claims never becomes one;
- the memory space comes from the hook, not from the caller;
- who settled the record, its batch and the fields drawn for a check are never taken from the draft: an empty
  `Attestation` is always given, because the engine lets a draft sign a record, name a batch and claim a check unless the
  host says otherwise;
- the draft is a JSON object in the request body (`"draft":{…}` — not a string holding JSON, which is refused), the caller's own, unverified account of what was *shown* and what was done with it. It decides how a
  record is counted (a suggestion taken versus a value typed), never which values are learned. It is refused above
  `IyuLowlineOptions.MaxDraftLength` (64 KiB by default) before anything is read;
- the outcome is a status (`Settled`, `Unauthenticated`, `Forbidden`, `FormUnknown`, `RecordNotFound`, `Refused`); a refusal's
  `Detail` is for your log and can quote a stored value, so it does not belong in a response.
  <!-- pinned-by: IyuLowlineEndpointTests.Values_in_a_settle_request_are_not_read_the_stored_row_is_what_is_learned, IyuLowlineEndpointTests.A_forged_draft_over_http_does_not_sign_the_record, IyuLowlineEndpointTests.A_draft_sent_as_a_string_holding_json_is_refused_and_nothing_is_stored_while_an_object_settles, IyuLowlineEndpointTests.Propose_takes_its_memory_space_from_the_hook_not_the_request, IyuLowlineSettleServiceTests.A_draft_cannot_sign_the_record_name_a_batch_or_claim_a_check, IyuLowlineSettleServiceTests.A_draft_over_the_limit_is_refused_before_the_hook_reads_anything -->

**Values the server makes, and choices the screen names its own way.** A form whose evidence the server derives — from a
catalogue, a parent record, the caller — or whose screen holds keys of its own (a row's id) rather than the engine's codes does
not need a route of its own. Its hook's `ValuesAsync(recordId, requested, context, user, ct)` makes the engine's values from
what the screen sent; it is called only after `OpenAsync` admitted the caller, and by default hands the values over unchanged.
`OpenAsync` can answer `Choices` beside `Allowed`: by decided field, each `LowlineChoice(Code, Key, Name, InUse)`. A field
with choices may be suggested only its codes in use (narrowed by `Allowed` when that names the field too), and the `propose`
route adds `"choice": { "key", "name" }` to a proposal whose suggestion is one of them — beside the engine's own fields, which
stay as the engine's host writes them. A choice out of use is never named.
<!-- pinned-by: IyuLowlineEndpointTests.Propose_takes_the_values_the_hook_makes_and_names_the_suggestion_by_the_screens_key_and_name, IyuLowlineEndpointTests.A_choice_out_of_use_is_never_suggested_and_never_named, IyuLowlineEndpointTests.The_values_are_not_made_for_a_record_the_hook_does_not_open -->

**The records a suggestion rests on.** A suggestion made from a settled record like the one being written says which record, by
its `id` in `basis`; one that rests on another field's value names the record that settled it there last, in `record`. Records that learn together are not always open to the same people, so either id leaves the server only when the
hook's `ViewableRecordsAsync(recordIds, context, user, ct)` names it: it is asked once per proposal, with every id the proposals
name, and only when there is one. The default names none — the suggestion and its similarity stay, both ids are `null`. Implement it
(one query over the ids) when your screen links to the record.
<!-- pinned-by: IyuLowlineNamedRecordsTests.A_record_the_hook_does_not_name_is_left_out_and_the_suggestion_stays, IyuLowlineNamedRecordsTests.A_record_the_hook_names_keeps_its_id_and_the_others_lose_theirs, IyuLowlineNamedRecordsTests.A_record_behind_a_value_leaves_only_when_the_hook_names_it -->

**Proposing without the route.** `IyuLowlineProposeService.ProposeAsync(form, recordId, values, user)` (scoped) is for a host
that calls the engine from a route of its own, with values it derived itself; the route calls `ProposeRequestedAsync`, which is
the same with the hook's `ValuesAsync` in front. The values are the ones you hand over; the service reads
nothing else. It asks the hook's `OpenAsync` for the memory space and the choices the caller may pick, has the engine
propose, and — when `Settler.Salt` is set and the caller is a person with an account id — holds some answers back and keeps
the draw for the settle (below), within the same `MaxPendingChecks` limit as the route. The outcome is a status
(`Proposed`, `FormUnknown`, `RecordNotFound`, `Refused`, `CheckBacklog`) with the proposals, a refusal's `Detail`, or the
`RetryAfter` of a full backlog; `CheckBacklog` is what the route answers as 429. Use the same record id for the proposal and
for `SettleAsync`: the draw kept by one is the check the other finds.

**The two routes.** `app.MapIyuLowline()` (`"/lowline"` by default) maps `POST /{form}/propose` and
`POST /{form}/settle` with the same request and response bodies as the engine's own web host, so its form element talks
to either: `propose` takes `{ "id", "values" }` and answers what to show for each open decided field; `settle` takes
`{ "id", "draft" }` and answers `{ "id", "settledAt" }`. The hook's `OpenAsync` says which memory space a caller's
records belong to and which choices they may pick; a request cannot name its own space, and `settle` takes no values
from the request at all. The routes require a signed-in caller (or `IyuLowlineOptions.Policy`) — there is no anonymous
mode — and a request must be JSON within `IyuLowlineOptions.MaxRequestBytes` (256 KiB by default) and same-origin: a
`Sec-Fetch-Site` other than `same-origin` is 403 — or, from a client that does not send it, an `Origin` (failing that a
`Referer`) that is not this host — so a page on another site cannot act with the caller's cookie. The browser's
`Sec-Fetch-Site` decides when it is sent, so a proxy in front of the host that rewrites its scheme or host does not turn
the page's own requests away. A form that is not defined, a form with no hook, and a record the hook does not
return for the caller are all 404; a refused settle is 400 without the engine's words, which can quote a stored value.
The package now references the ASP.NET Core shared framework.
<!-- pinned-by: IyuLowlineEndpointTests.Both_routes_refuse_a_caller_who_is_not_signed_in, IyuLowlineEndpointTests.A_form_with_no_hook_is_404_on_both_routes, IyuLowlineEndpointTests.A_form_that_is_not_defined_is_404_on_both_routes, IyuLowlineEndpointTests.A_request_from_another_site_is_403_and_nothing_is_stored -->

**A form's own permission, and refusals in your shape.** Forms whose callers need different permissions name a policy each
in `IyuLowlineOptions.FormPolicies` (form → policy name), required on top of `Policy`. The routes judge it before the body
is read or the hook asked, for the caller `Policy` already admitted and with the form's name as the resource, so one policy
can also tell forms apart; a caller it refuses gets the host's answer from its `IAuthorizationMiddlewareResultHandler`, the
same as any other 403. It only narrows and never signs the caller in again: only the policy's requirements are judged, for
the caller already admitted, so the authentication schemes a policy lists take no part — the permission policies
`AddIyuIdentity` makes are named here as they are, an implied permission meeting them as it does elsewhere. A requirement
that reads the request rather than the caller (the session-cookie policy) is met by nobody here. A policy named for a form
that is not defined, and a policy name — `Policy`'s or a form's — that nobody defined, stop the host from starting. An application whose API refuses in one shape of its own (its codes, its language) registers one
`ILowlineRouteRefusals`: every refusal the routes make comes to it as a `LowlineRouteRefusal` — the route, the form, the
status the route would answer with and a `LowlineRefusalKind` (`BodyUnreadable`, `BodyTooLarge`, `NotJson`, `FormUnknown`,
`RecordNotFound`, `InputRefused`, `CheckBacklog`, `Unauthenticated`, `MachineCaller`, `AccountIdMissing`, `DraftTooLarge`,
`NotLearned`) — and what it returns is the response; `null` keeps the route's own,
Problem Details with a `code`. `NotLearned` is the settle a person should
hear about: the record stays saved, the engine learned nothing from it. A settle's refusal never carries the engine's
words, which can quote a stored value; a proposal's refusal (`InputRefused`, 400) carries them in `Detail` only when the
values were the caller's own, and a sentence that quotes none when the form's hook made them. When the engine refused
something about one field, `Field` names it and `Reason` says why (`TakesOne`, `NotAChoice`, …) — both quote no value, so
both are set for a settle too, and an application can word the refusal beside that field itself. Successful answers, a request from
another site and a policy's refusal do not pass through it. Keep the status code: the form element reads a failed call's
status, and `detail` from a Problem Details body. Callers of `IyuLowlineSettleService` get the same distinction from
`IyuLowlineSettleOutcome.Refusal`.

**Who settled a record.** The engine tells one person's settlements from another's by an opaque id, never a name. Set
`IyuLowlineOptions.Settler.Salt` (at least 32 characters, kept with your other secrets) and each record carries
`HMAC-SHA256` of the signed-in caller's account id — the claim named by `Settler.AccountClaimType`, `NameIdentifier` by
default — under a key derived from the salt (HKDF-SHA256); it cannot be turned back into the account id without the salt
and is the same for one account for as long as the salt is. **Changing or losing the salt re-attributes every later
settlement to new ids**, so do not rotate it casually. Without a salt no settler is recorded, and a salt that is present
but too short stops the host from starting. A caller who carries the service-client claim (`Settler.IsServiceAccount`) is a
machine: only a person settles a record, and the route answers 403. With a salt, a signed-in caller who has no account id
claim cannot settle.
<!-- pinned-by: IyuLowlineIdentityFormPolicyTests.A_service_client_s_token_is_403_on_the_settle_route_and_nothing_is_read, IyuLowlineSettlerIdentityTests.With_a_salt_a_caller_with_no_account_id_cannot_settle_and_nothing_is_stored -->

**Checking the suggestions.** A field that is suggested well ends up settled mostly by taking the suggestion, and the
values the engine counts its precision on — those settled with nothing in view — run out. So with a settler salt the
server holds the answer back for about one proposed field in twenty (`IyuLowlineOptions.CheckRate`) and the value the
person then settles is counted as a check. Which fields are drawn is the server's: the draw comes from a roll derived from
the salt, the held answer is left out of the `propose` response, and the draw is kept in the `IDistributedCache` under
the record and the caller's settler id for `IyuLowlineOptions.CheckLifetime` (six hours). The `settle` route reads it back
and tells the engine — so a caller can neither claim a check it was not given nor avoid one it was, and what the draft
says it was shown for a held field is replaced by what was held back. A draw is sticky — asking again with other values
adds to it and never clears it. The held answer is written into the record only if the saved record has exactly the
context the answer rested on — every value of the record other than the field itself was sent with the proposal, unchanged,
and nothing was left out; if not, the field is still a check but no answer is written, so a proposal cannot plant an answer
(not on values the record never had, and not on fewer values than it ends up with) and cannot escape the check by
disagreeing with it. For the answer to be recorded, make the last proposal before saving with every value you will save
except the field being asked about; a value filled in after it costs the answer, not the check. A settle that fails leaves
the draw for the retry. **At most `IyuLowlineOptions.MaxPendingChecks` (256) records per settler wait for their settle with a
draw kept** — a settled record, or a draw that lapses, frees its place. A proposal that would keep a draw past the limit is
refused with 429 and a `Retry-After`, not answered without the check (that would be the way round it for anyone who fills the
limit); one settler at the limit does not affect another. Within a node a settler's requests take turns, so the limit holds.
A cache has no atomic update, so with several nodes requests of one settler that reach different nodes at the same moment can
overwrite each other's list: the limit is then a bound on what the cache is made to hold, not a count to rely on. The cache
is given a fixed-size digest of the form, the space and the record id — never the id itself, which is the caller's and can be
as long as a request body. A cache that cannot be written or read fails the request; it is never treated as a record with
no draw. **One limit:** the draw is
a function of the record id, so a caller who chooses the id of a new record could try ids until one is not drawn, or ask
again under another id and read the answer that was held back. The checks guard the measurement against honest use and
against forged claims, not against a settler set on skewing their own space's numbers — closing that would hide the same
answer for the same values from that person for good. `AddIyuLowline` adds an in-memory
`IDistributedCache` if you registered none; **with more than one node register a shared cache**, because a draw made on
one node is invisible to another. A settle that finds no draw (it expired, or another node answered) is simply a record
settled with no check — the engine counts it as a value settled with nothing in view, so the effect is fewer checks, never
a wrong count. Without a salt nothing is held back.
<!-- pinned-by: IyuLowlineRecheckTests.What_the_draft_says_was_shown_for_a_held_field_does_not_replace_the_check, IyuLowlineRecheckTests.A_record_settled_with_no_draw_is_not_a_check_whatever_the_draft_claims, IyuLowlineRecheckTests.A_field_that_is_drawn_has_its_answer_held_back_from_the_response, IyuLowlineRecheckTests.A_proposal_made_on_values_the_saved_record_never_had_is_still_a_check_but_plants_no_answer, IyuLowlineRecheckTests.A_settler_at_the_limit_is_refused_instead_of_answered_without_the_check -->

**Deleting a source forgets its record.** The hook's optional `ListSourceKeysAsync(space)` lists the keys of every record
that still exists in a memory space. A background pass (`IyuLowlineOptions.RecoveryInterval`, hourly by default; zero
turns it off) compares them with the ids the store holds and has the store and the running engine forget the records
with no source — whatever removed the source: a database cascade, a bulk delete, another system. It compares rather than
watching deletes, so the delay is up to one interval. The pass reads the stored ids *before* it asks the hook, so a record
settled in between is never mistaken for a deleted one, and a pass that would forget more than
`IyuLowlineOptions.MaxForgetFraction` (half, from ten records up) of a scope leaves it alone and logs an error —
forgetting cannot be undone, and so many missing sources more likely mean a listing that came back short. A hook that does
not implement the method is skipped. `IyuLowlineRecoveryService.RunOnceAsync` runs one pass on demand.

**Starting with records you already hold.** On the first day the engine has learned nothing, so it suggests nothing until
people have settled enough new records. To start from the records the application held before, implement
`ILowlineHistorySource` for the form (scoped, next to its hook): it lists the memory spaces that have history
(`ListHistorySpacesAsync`), the ids of a space's history records (`ListHistoryKeysAsync`) and reads the ones asked for
(`ReadHistoryAsync`). A background pass (`IyuLowlineOptions.HistoryInterval`, five minutes by default; zero turns it off)
learns, per space, the records the store does not hold yet, at most `HistoryBatchSize` (500) at a time. A record the engine
refuses is counted, named by its id in the report's `Refusals` and in a warning (never by what it held — the engine's message can quote a
value), and the rest go on. `IyuLowlineHistoryService.RunOnceAsync` runs one pass on demand.

*Implementing it is a declaration:* the records it returns are learned as typed by a person with no suggestion shown, which
is the only footing on which the engine counts a record as evidence — a record handed over as the application's own doing is
stored but neither counted nor allowed to lower the threshold, so history handed over that way would never produce a
suggestion. Only the application knows which rows were typed by a person (an import, a bulk fill or a value a rule wrote is
not), so return just those — typically the rows from before the installation. The ids must also be among
`ListSourceKeysAsync`, or the recovery pass forgets them. A person who later settles one of these records supersedes what the
pass learned: the engine learns a record from its latest row. A form with no source learns from settled records only.

**Sharing how the answers went.** The engine can say how a form's answers went — for each ISO week and form version, the
counts of suggestions taken, corrected, rejected, typed over, checked and audited, per field — with no value, text, settler
or record id in it (a record settled again is the same decision, counted in the cut of its first settlement). It sends
nothing anywhere; whether to share it is the host's. There is no route for it here, because the audience is the host's call
and the memory space names in a scope are the host's data: the engine's `LowlineForms` is registered, so a host that wants
to send the aggregate on injects it with `ILowlineStore` and asks each scope of a form:

```csharp
var forms = services.GetRequiredService<LowlineForms>();
var scopes = (await services.GetRequiredService<ILowlineStore>().ReadScopesAsync()).Where(s => s.Form == "order");
foreach (var scope in scopes)
{
    LowlineAggregate aggregate = await forms.AggregateAsync(scope);   // { decisions, cuts: [{ week, form_version, usage }] }
    // send it on, or not; a scope's space is yours to name or to leave out.
}
```

**Changing a form while the host runs.** `AddIyuLowline` defines the forms once, at startup. A form whose definition is edited
while the application runs is redefined on the engine's `LowlineForms` (inject it): `forms.Define(name, definition)`
starts that form's engines again on their next use.

**Moving a hand-built host over.** An application that already wraps the engine itself can drop these, one for one:
the class that holds `LowlineForms` and redefines forms (→ `AddIyuLowline`, and `Define` above); its `ILowlineStore` over two
tables (→ give the two entities the row interfaces; the store is `EFLowlineStore`, in `Iyu.Lowline.EntityFrameworkCore`); the code that re-reads the saved row to
settle it (→ `ILowlineFormHook.ReadSavedAsync`, called by `IyuLowlineSettleService` and the routes); the background service that
forgets records whose source went (→ `ListSourceKeysAsync` and the recovery pass); and an interceptor that forgets on delete
(→ the same pass). **Two differences to expect.** Forgetting is no longer immediate: it happens within
`IyuLowlineOptions.RecoveryInterval` of the delete, so lower the interval if that matters (each pass lists the ids a scope holds and the keys its hook returns).
And there is no table of settle requests that never arrived: a record that was saved but never settled is simply not learned,
rather than learned later as a record with no source.

**Platforms.** The engine is a native library; its package carries it for Windows, Linux (glibc) and macOS, on x64 and
arm64, and (since engine 0.11.0) for `linux-musl`. **This package's tests pass on the x64 Alpine image `mcr.microsoft.com/dotnet/sdk:10.0-alpine`**
(the engine loads and runs there); the musl library needs `libgcc`, which the .NET images for Alpine have. Alpine on arm64 has
not been run; a Debian-based image such as `mcr.microsoft.com/dotnet/aspnet` remains the widest-tested choice.

## Telling people what happened (`Iyu.Notifications`)

An application that has to tell the right people when something happens builds the same plumbing each time: a table of who
should hear about what, an inbox per person, a way to mark an item read, a way to close a request that needs action, and a place
where an event that reached nobody does not vanish. `Iyu.Notifications` owns that plumbing and knows nothing of your domain;
`Iyu.Notifications.EntityFrameworkCore` keeps it in tables of your own `DbContext`.

You declare the events in code, with a **kind**: a *notice* informs and is only read; an *action request* is closed by being
*handled*. A target in the administrators' table is a kind and a value — `user` and `role` are understood from your accounts
(`INotificationIdentityDirectory`), and any other kind (a department, a device) is yours to resolve with an
`INotificationTargetResolver`. A resolver you register answers before the package's own, in whatever order you register them.

```csharp
builder.Services.AddSingleton<INotificationIdentityDirectory, AccountsDirectory>();   // who the users and roles are
builder.Services.AddIyuNotifications<AppDbContext, InboxRow, UnreachedRow, TargetRow>(o =>
{
    o.Event("work-order.delayed", NotificationKind.Notice, "Work order delayed");
    o.Event("quality.hold", NotificationKind.ActionRequest, "Quality hold");
    o.InboxRetention = null;   // the default: keep everything. How long is your business's rule, so you say.
});

// where the event happens, inside the unit of work that changed the data:
var result = await notifications.RaiseAsync("quality.hold", payload: """{"order":"WO-1"}""");
// result.Recipients: who got an item; result.Unreached: what could not be delivered (also recorded, never dropped)
```

The three row types implement `INotificationInboxRow`, `INotificationUnreachedRow` and `INotificationTargetRow`; the tables and
their migrations are yours, and the packages state only the columns they need. Each call saves what it changed, so inside a
transaction you began on the same context an item is committed or rolled back with the change that raised it.

- **Mark generated rows `@internal`.** When the row types are generated entities, put `@internal` on their models: without it the
  generated registration gives each of them a set on the OData and GraphQL surfaces, and everyone's items are read there past the
  recipient this package asks for.
- **Nothing is dropped silently.** An event with no targets, a target kind nobody resolves, or targets that resolve to no active
  user is recorded in the unreached table (the kind is named; the target's value is not) and returned to the caller, with the
  payload the raise attached — so the record says which occurrence reached nobody, not only which event. The payload goes to that
  table and never to a log; the table has no clean-up.
- **The host does not start** if an event is declared twice or with a blank or too long key or name, if a port is not registered,
  or if the target table (or the switch table) names an event nothing declares. Keys are compared exactly, including case.
  A declaration is only a name: it registers no service. A module that is switched off in this installation still declares its
  events — with its own `services.Configure<IyuNotificationsOptions>(o => o.Event(...))` beside the services it does not add — so
  the rows an administrator set up for it stay and the host starts; nothing raises them while the module is off.
- **Payloads are opaque.** What you attach is stored and returned unchanged; the package never reads it.
- **Withdrawing what no longer holds.** Raise with a `correlation` — what names the occurrence, a record's id say — and when it
  stops being true (a measurement back inside its limits, a hold lifted) call `WithdrawAsync(eventKey, correlation)`. Its items
  are marked withdrawn, not removed: they stay as the record of what each person was told, an action request among them is no
  longer open (`OpenActionRequestsOnly`, `IsOpenActionRequest`), and handling one answers `Withdrawn`. It finds the items the same
  unit of work raised. The inbox table needs the two columns (`Correlation`, `WithdrawnAt`) and an index over
  (`EventKey`, `Correlation`).
- **The people of one occurrence.** When who hears of it depends on the occurrence — the approver of this step, the employee whose
  training expires — raise it with the people by group, `RaiseAsync(key, payload, correlation, people: new Dictionary<string,
  IReadOnlyCollection<string>> { ["approver"] = [approverId] })`, and let the administrators' table choose the group with a
  target of kind `occurrence` and value `approver`. The table still decides; the raise says who is in the group this time.
- **Told once while it stands.** A periodic job that re-judges what is true and raises it again with the same correlation does
  not write a second item: a recipient who already has one that is not withdrawn — read or handled — is returned in
  `AlreadyStanding` and not delivered to again. When the people change, withdraw the ones who left:
  `WithdrawAsync(key, correlation, except: result.Recipients.Concat(result.AlreadyStanding).ToList())`. Two hosts raising the
  same occurrence at the same instant can both write; a filtered unique index over (`EventKey`, `Correlation`, `RecipientId`)
  where `WithdrawnAt` is null and `Correlation` is not turns that race into a failed save.
- **Switching an event off.** `INotificationTargetSource.IsEnabledAsync` says whether an administrator switched an event off; a
  switched-off event writes nothing — no item, and no unreached record, which is for what needs fixing — and the result says
  `Disabled`. Its targets stay for when it is switched back on. Over Entity Framework, the five-type
  `AddIyuNotifications<TContext, TInbox, TUnreached, TTarget, TSwitch>` reads the switches from a table of yours
  (`INotificationEventSwitchRow`, keyed on `EventKey`; an event with no row is on); the four-type form has every event on.
- **Clean-up** runs only when you give a retention. A notice is removed by its creation time and a handled request by the time it
  was handled, a withdrawn one by the time it was withdrawn; an action request nobody has handled is never removed while it
  stands, whatever the cut-off.
- **`Guid` keys.** The row contracts are in strings. An entity with a `Guid` key implements the members that differ explicitly —
  `string INotificationInboxRow.Id { get => Id.ToString("N"); set => Id = Guid.Parse(value); }` — and keeps its own typed
  property; the ids this package makes are `Guid`s in that form. The stores compare `Id` and `RecipientId` in the type the
  context maps them as (`string`, `Guid`, `int` or `long`), so a user id in another spelling of the same `Guid` finds its items.
- **A kind of your own.** A generated entity whose `Kind` (inbox) or `Reason` (unreached record) is an enum of the application's
  own — other names, other numbers — or text implements the contract's member over it the same way:
  `NotificationKind INotificationInboxRow.Kind { get => Kind == AppKind.action ? NotificationKind.ActionRequest : NotificationKind.Notice; set => … }`.
  The stores compare the mapped column with what your implementation writes for each contract value, so the inbox filter and
  the clean-up work on it. At start every contract value is written through your member and read back; if one comes back as
  something else, two are written alike, or one is written as `null`, the host does not start and the message says which.
  Every other member must be mapped as the type the contract gives it; a context that maps one some other way does not start
  (the check names the row, the member and the type), where it would otherwise compare a column with what it is not and find
  nothing.
  <!-- pinned-by: EFNotificationGuidKeyTests.Rows_with_guid_keys_are_listed_read_handled_and_withdrawn, EFNotificationGuidKeyTests.A_row_whose_kind_does_not_come_back_as_written_does_not_start, EFNotificationOwnKindTests.A_kind_of_the_applications_own_enum_is_written_filtered_and_read_through_the_rows_correspondence, EFNotificationOwnKindTests.The_purge_tells_a_notice_from_an_open_action_request_in_the_applications_own_kind, EFNotificationOwnKindTests.A_kind_kept_as_text_is_filtered_through_the_rows_correspondence, EFNotificationOwnKindTests.An_unreached_reason_of_the_applications_own_enum_is_written_and_read_back -->
- **Saving.** The Entity Framework stores call `SaveChangesAsync` on your context, so outside a transaction they also save
  whatever else you had added to it. To raise or withdraw inside a unit of work that saves once at its end, begin a transaction on
  the same context first: the notification rows and your changes then commit or roll back together.
- **Delivery by mail or push** is an extension point (`INotificationDelivery`) this package only calls after the inbox write; a
  delivery that fails is logged and never undoes the item.
- **SQLite** cannot order or compare a `DateTimeOffset` column in SQL, which the inbox listing and the clean-up do: map those
  columns as a number (`DateTimeOffsetToBinaryConverter`) in a context that runs on SQLite. SQL Server and PostgreSQL need nothing.

## Connecting a model (`Iyu.AI`)

An application that asks a model for something — a board assistant, a question about its data, a summary — needs the same
connection every time: an address, a key and a model kept out of every request, a limit on what one answer may take, a time
limit, and an agreed reading of an answer that came back empty or stopped at the limit. `Iyu.AI` sets that connection up once,
and every AI feature of the host uses it.

```csharp
builder.Services.AddIyuAI(o => o.MaxOutputTokens = 2048)          // the host's policy; defaults below
    .UseIronHive(m =>                                              // Iyu.AI.IronHive: any OpenAI-compatible service
    {
        m.BaseUrl = builder.Configuration["Model:BaseUrl"];         // https, or http on this machine
        m.ApiKey = builder.Configuration["Model:ApiKey"];
        m.Model = builder.Configuration["Model:Name"];
    });

// a feature, or your own code:
var chat = services.GetRequiredKeyedService<IChatClient>(IyuAI.ServiceKey);
var answer = await chat.GetResponseAsync(messages, new ChatOptions().WithPurpose("summary"));
```

- **One policy, filled in where the call is silent.** `MaxOutputTokens` (default 4,096), `ReasoningEffort` (default `None` — a
  model that thinks first can spend the whole limit thinking and say nothing; `null` leaves it to the service) and `Timeout`
  (default two minutes, a streamed answer included). A call that sets its own output limit or reasoning keeps it.
- **An answer nobody can use is an exception, read the same way everywhere.** No text and no tool call is `AIAnswerException`
  `empty`; an answer that stopped at the output limit is `truncated`; past the time limit is `timed_out` (the caller cancelling
  stays an `OperationCanceledException`). A streamed answer is delivered as it comes and refused when it ends. A provider's guard refusing the call is `blocked`. The exception
  carries the purpose the call was marked with (`WithPurpose`) and the finish reason, never the address or the conversation.
  The purpose mark is taken off before the call reaches the model service.
- **The connection is keyed.** It is registered under `IyuAI.ServiceKey`, which is what features resolve, and as the unkeyed
  `IChatClient` only when the host has not registered one — a host whose own `IChatClient` serves something else keeps it.
- **The host does not start** without a provider, or with an address that is neither https nor http on this machine, or without
  a model; the message names what is missing and never a value. A host that reads the settings from configuration binds them
  itself (`services.AddOptions<IronHiveModelOptions>().Bind(section)`).
- **Tests and local runs need no model service.** `UseScripted(turn => …)` answers by script, the same turn always the same way;
  `turn.Purpose` says which call it is, and answering `null` exercises the empty-answer path. Another provider is
  `UseClient(name, sp => yourChatClient)`.
- **A guard, when the host turns it on.** `.UseGuard(g => …)` on the connection (Iyu.AI.IronHive) runs FluxGuard on every request before it leaves and every
  answer before it returns — the Standard preset (in-process rules, no network), with `g.InputScope`
  (`ExceptSystemMessages` when the application alone writes its system prompt — then text from outside must never go there),
  `g.FailMode`, `g.FlaggedAction` and `g.Configure` for thresholds or guards of your own. A streamed answer is held until the
  whole of it has been judged (`g.StreamingOutput = AfterDelivery` streams as it arrives — then a refusal follows the text it
  refused, and the caller must take back what it showed). A refusal is `AIAnswerException`
  `blocked`; what the guard matched stays on the inner exception for your log, never in the message. The guard is the
  connection's, whichever provider it uses: `UseScripted(…).UseGuard()` refuses what the model service's connection would.
- **A client of your own in front of the provider** is `Wrap(name, (sp, provider) => new YourClient(provider))` — it sees every
  call with the policy applied, inside the time limit.
- `Iyu.AI.IronHive` keeps IronProw on a container of its own, so its registrations do not land in the host's.

### A second connection, entered at run time

Some features must reach a model service the host does not run — an administrator enters a company key on a settings page, and
one feature sends to that service and nothing else does. That is a **named connection** whose endpoint is read **when the call is
made**:

```csharp
builder.Services.AddIyuAI().UseIronHive(m => { /* the host's own model */ });
builder.Services.AddIyuAI("external", o => o.Timeout = TimeSpan.FromSeconds(90))
    .UseIronHiveEndpoint<StoredEndpoint>().UseGuard();

// your settings row, read for every call (a scoped service — it may use your DbContext):
sealed class StoredEndpoint(AppDb db, IDataProtectionProvider keys) : IIronHiveEndpointSource
{
    public async ValueTask<IronHiveEndpoint?> CurrentAsync(CancellationToken ct) =>
        await db.ModelSettings.SingleOrDefaultAsync(ct) is { } row
            ? new(new ByoEndpoint(row.Preset, row.BaseUrl, keys.CreateProtector("model-key").Unprotect(row.SealedKey)), row.Model)
            : null;
}

var outside = services.GetRequiredKeyedService<IChatClient>(IyuAI.KeyFor("external"));
```

- **Named connections never stand in for each other.** Each has its own policy and provider under `IyuAI.KeyFor(name)`; the
  unkeyed `IChatClient` is only ever the host's own connection. A named connection with no provider stops the host, naming it.
- **A change takes effect on the next call**, on every copy of the host, without a restart: the endpoint is compared by value, so
  an unchanged one reuses its gateway and a changed one builds a new gateway.
- **No endpoint, or one the connection cannot use, is `AIAnswerException` `not_configured`** and nothing is sent. The rule is the
  preset's own (`ByoPresets.Validate`) and then the address: https, or http on this machine or on a host listed in
  `AllowHttpHosts` (a model server on your own network); no query, fragment or user information. The message names the rule,
  never the address or the key.
- **Check before you store.** `IronHiveEndpointOptions.Check(endpoint)` applies the same rule without contacting anything;
  `ProbeAsync(endpoint)` applies it and then sends one short chat through the same provider a call takes.
- **Keeping the row is yours** — its permissions, its audit, and sealing the key (ASP.NET Core Data Protection, as above). The
  connection holds the value in memory only.

## Conversations with an AI (`Iyu.AI.Conversations`)

Every application that lets a person talk to an AI builds the same things around the answer: a list of earlier conversations,
questions and answers that are kept, text that appears as it is written, a stop button, an answer that is not lost because the page
was closed — and the care that nobody reads anyone else's. `Iyu.AI.Conversations` is that part. What answers is an engine you name:
one that talks through the host's model connection, or one of your own over your data or documents.

```csharp
builder.Services.AddIyuAI().UseIronHive(m => { /* «Connecting a model» */ });
builder.Services
    .AddIyuAIConversations<AppDbContext, Conversation, ConversationTurn>()      // Iyu.AI.Conversations.EntityFrameworkCore
    .AddChatEngine(o => o.Instructions = "You help the people of a warehouse.");   // or .AddEngine<MyEngine>()

app.MapIyuAIConversations();                                                       // under /ai/conversations
```

The two entities are the application's own and implement `IConversationRow` (`Id`, `OwnerId`, `Title`, `LastAskedAt`, `DeletedAt`) and
`IConversationTurnRow` (`Id`, `ConversationId`, `Question`, `AskedAt`, `State`, and the nullable `ReadAs`, `Engine`, `Text`, `Kind`, `Data`,
`Outcome`, `Diagnostics`, `EndedAt`, `Rating`, `RatingReason`); a generated entity with those fields does it in a partial class. **Mark the
models of generated ones `@internal`:** without it the generated registration gives both a set on the OData and GraphQL surfaces, where
everyone's conversations are read past the owner these routes ask for. `Text`, `Data` and
`Diagnostics` need columns without a length limit. Index the conversations over (`OwnerId`, `LastAskedAt`) and the turns over
(`ConversationId`, `AskedAt`) — and over `AskedAt` alone when the operator's routes are open. An owner kept as a `Guid`, `int` or `long` implements the string member explicitly, as the interface's
documentation shows. The host does not start when the context does not map them, when there is no engine, or when there are several and nothing chooses among them.

**An engine of your own** answers a question and says how far it is:

```csharp
public sealed class OrdersEngine(OrderAnswers answers) : IConversationEngine
{
    public string Name => "orders";

    public async Task<ConversationAnswer> AnswerAsync(
        ConversationQuestion question, IConversationProgress progress, CancellationToken cancellationToken)
    {
        progress.Stage("searching");
        var found = await answers.FindAsync(question.Text, question.Caller, cancellationToken);
        return new ConversationAnswer(found.Sentence)
        {
            Kind = "orders",                                           // how the page shows Data
            Data = JsonSerializer.SerializeToElement(found.Rows),      // given to the page as it is
            Diagnostics = JsonSerializer.SerializeToElement(found.Sql), // stored, never given to the person who asked
        };
    }
}
```

**Answering from the application's data** is `Iyu.AI.Conversations.DataQuery`, over [`Iyu.DataQuery`](#questions-about-data-iyudataquery)
set up as its section says:

```csharp
    .AddDataQueryEngine(o => o.Reply = answer => answer.Outcome switch        // the sentences, in your users' language
    {
        DataQueryOutcome.CannotAnswer => "We keep no data that answers this.",
        _ => null,                                                            // the answer's own text, or a plain English sentence
    });
```

- The answer's `kind` is `data-query`. Its `data` holds the rows, the period, and the questions to offer next; the members are in
  [docs/http-api.md](docs/http-api.md#an-answer-from-data-data-query). An answer that was withheld because it stated something the result does not
  hold is a completed turn with the outcome `unverified`, whose rows are shown instead.
- The statement, the views and the guard's reason are in the turn's `Diagnostics` and reach no page, neither in the answer nor in a
  stage.
  <!-- pinned-by: DataQueryConversationTests.An_answer_carries_its_rows_and_the_statement_reaches_only_the_table -->
- **A follow-up question** («and last month?») is first made to stand on its own, with one more call to a model. The page is given it as
  the turn's `readAs`, so a misreading can be seen. The model is sent the conversation's questions and no answer, over
  `DataQueryOptions.StatementConnection`: a service that may not see the data still does not. A rewriting that fails, takes longer than 20
  seconds or brings in a number nobody wrote is dropped, and the question asked as it was written. `RewriteFollowUps = false` turns it
  off; `RewriteFollowUps(o => …)` on the builder changes it, and gives it to an engine of your own (`ConversationQuestion.ReadAs`).
  <!-- pinned-by: DataQueryConversationTests.A_follow_up_is_made_to_stand_on_its_own_from_the_questions_alone, DataQueryConversationTests.A_rewriting_that_cannot_be_used_leaves_the_question_as_it_was_written -->

Whatever engine answers:

- **A conversation is its owner's.** The owner is the caller's subject (`ClaimTypes.NameIdentifier` or `sub`; `OwnerClaimType` names
  another claim), and a caller without it is refused. Someone else's conversation, a deleted one and one that never was answer the same
  404.
  <!-- pinned-by: ConversationRoutesTests.Someone_elses_a_deleted_and_an_unknown_conversation_answer_alike, ConversationRoutesTests.A_caller_who_is_nobody_in_particular_is_refused_and_so_is_another_site -->
- **The page makes the ids** (UUIDs) of the conversation and of each turn. The first question makes its conversation, titled by the
  question. The same turn sent again — after a lost connection — is not answered twice: it is followed from its beginning while it runs,
  and told as it ended afterwards.
- **The stream** is server-sent events: `stage` and `delta` on the way, then one last event with the whole turn as it is stored —
  `answer`, or `error` for a turn that failed. Its text replaces what was streamed. The paths and members are in
  [docs/http-api.md](docs/http-api.md#conversations-iyuaiconversations).
- **A turn runs apart from the request.** Closing the page stops nothing; the stop route does, and keeps the text written so far. The
  engine is resolved in a scope of the turn's own and has no `HttpContext`: who asks is `ConversationQuestion.Caller`.
- **Every turn ends**: `completed`, `stopped` or `failed` — by its engine, by `TurnTimeout` (default 5 minutes), or as `interrupted`
  when the host stops. One whose process was lost reads as `interrupted` once the limit has passed. A failed turn keeps no text: what
  had been streamed may be what a guard then refused.
- **The engine is given the turns before** that completed, the last `HistoryTurns` (default 10).
- **Deleting** takes a conversation out of its owner's sight at once and out of the tables after `KeepDeleted` (default 30 days; zero
  removes it at once).
- **Answering from the application's documents** is `Iyu.AI.Conversations.DocumentQuery`, over
  [`Iyu.DocumentQuery`](#evidence-from-documents-iyudocumentquery) set up as its section says. `Scopes` says which documents the
  person who asks may read, and has no default: the host does not start without it.
  ```csharp
  .AddDocumentQueryEngine(o =>
  {
      o.Scopes = (caller, services, ct) => new(ScopesOf(caller));   // the keys your documents carry
      o.Connection = "inside";                                      // the model that reads the passages; unset, the host's own
  });
  ```
  The engine, named `document-query`, searches within those scopes and has a model write the answer from the passages found, each
  statement followed by the number of its passage (`[1]`). The answer's `kind` is `document-query`; its `data` holds the passages and
  which were cited ([docs/http-api.md](docs/http-api.md#an-answer-from-documents-document-query)). The model is sent the question
  and the passages — the text of documents the person may read — and nothing of the turns before. An answer is withheld (`unverified`,
  the passages shown instead) when it cites no passage, cites one it was not given, or holds a number that is in none of the passages
  it cites: «10,000» for «10000» passes, a figure the model worked out itself does not. Before it is withheld the model is told why and
  writes it once more (`AnswerRewrites`, default 1; zero withholds at once), and the second answer is checked like the first. When nothing the person may read is close, no
  model is asked (`no_passages`); when the model says the passages do not answer, they are shown all the same (`not_answered`). The
  sentences of those three are `Reply`'s to say in your users' language. The scope keys and the scores are in the turn's
  `Diagnostics` only. A follow-up question is made to stand on its own first, as for the data engine. A list the answer numbers itself («1. … 2. …») is
  not taken for figures; a total the model worked out («three days of meals») is withheld, since no passage holds it. Measured is the
  writing of the answer from passages that were given, not the search, which is your index's: on two models, over a short staff
  handbook in Korean, the instructions as shipped, nine questions the handbook answers and six it does not, three times each — all 27
  answered with the figure the handbook gives, all 18 declined, on both; and of eight requests for lists and summaries, three times
  each, none was withheld but the worked-out total. Measured through the routes as well, with the passages found by the stored index
  (`Iyu.DocumentQuery.FluxIndex`, a 0.6B embedding model, `MinScore` 0.35), on two models, two times each: every one of 8 questions the
  person's documents do not answer was declined, no wrong answer was let through, and of 22 they do answer — five of them follow-ups —
  42 of 44 and 37 of 44 were answered; the rest were declined though the passage was there. What is not checked: a statement without a number that the passage does not make.
  The passages an answer showed are kept with the turn, as they were then: a document that is later removed or moved out of the
  person's scope stays readable in that conversation until it is deleted.
  <!-- pinned-by: DocumentQueryConversationTests.An_answer_from_the_documents_cites_the_passages_it_was_written_from, DocumentQueryConversationTests.A_person_who_may_read_nothing_close_is_told_so_and_no_model_is_asked, DocumentQueryConversationTests.An_answer_that_does_not_keep_to_its_passages_is_withheld_and_the_passages_are_given, DocumentQueryConversationTests.An_answer_that_does_not_keep_to_its_passages_is_written_once_more_with_the_reason, DocumentQueryConversationTests.With_no_rewrites_it_is_withheld_at_once, DocumentQueryConversationTests.Over_the_stored_index_a_person_is_answered_from_what_they_may_read_as_it_is_now, DocumentQueryConversationTests.The_sentences_that_are_not_the_models_are_the_applications_to_say, DocumentQueryConversationTests.The_host_does_not_start_without_the_documents_the_scopes_and_the_connection, DataQueryConversationTests.Three_engines_under_a_model_that_chooses_each_see_only_what_is_theirs -->
- **A model that chooses the engine.** `SelectEngineByModel(o => …)` is the selector that asks a model: say what each engine answers
  in your own words, and name the engine that answers when the model could not be asked, took longer than `Timeout` (10 seconds) or
  named none of them. The host does not start unless every engine is described and `Otherwise` is one of them. The model is sent the
  question — as it was rewritten, where it was — and your descriptions, through the connection you name or the host's own: no
  earlier question, no answer, nothing an engine read from your data. Which way it errs is not all the same: a question about your
  figures that reaches an engine that only talks is answered from nothing, so make `Otherwise` the engine that checks what it says or
  declines, and say of the talking engine that it sees none of your data. Measured on two models with three engines (`data-query`,
  `document-query`, `chat`) described in a line each: 26 questions the wording was never tried on, five times each, all 130 sent to
  the engine meant by the model's own reply, on both. Your
  descriptions decide how yours fares — an operator's list by `engine` shows where questions went. Without `RewriteFollowUps`, «and
  last month?» is judged by those words alone.
  <!-- pinned-by: DataQueryConversationTests.A_model_asked_which_engine_answers_is_sent_the_question_and_the_descriptions_and_no_answer, DataQueryConversationTests.A_follow_up_is_judged_by_the_model_as_it_was_rewritten, DataQueryConversationTests.A_host_that_asks_a_model_which_engine_answers_does_not_start_unless_every_engine_is_described -->
  ```csharp
  .AddDataQueryEngine().AddChatEngine()
  .SelectEngineByModel(o =>
  {
      o.Engine("data-query", "Figures from the company's records: spending, sales, orders, stock, headcount.");
      o.Engine("chat", "Greetings, small talk, help with wording. Sees none of the company's data.");
      o.Otherwise = "data-query";
  });
  ```
- **Several engines, and what chooses among them.** A host that answers from its data *and* just talks registers both engines, each
  under its own `Name`, and says which answers a question: `SelectEngine(question => …)` for a rule, or `SelectEngine<T>()` for an
  `IConversationEngineSelector` of your own (the next point is the one that asks a model). It is given the question (as it was rewritten, where it
  was) and who asks, and answers an engine's name; any other name fails the turn. The engine that answered is kept with the turn. A
  host with one engine is never asked. Every engine is handed the turns before, whoever answered them; the one that talks gives its
  model only the turns it answered itself, since another engine's answer may hold what it read from your data and the talking
  engine's connection may not be one that is to see it — `AddChatEngine(o => o.IncludeOtherEngines = true)` when it may. A follow-up
  is rewritten before the engine is chosen, so the selector judges a question that stands on its own.
  <!-- pinned-by: ConversationRoutesTests.A_host_with_several_engines_says_which_answers_each_question, ConversationRoutesTests.A_host_with_one_engine_is_never_asked_which, DataQueryConversationTests.Beside_an_engine_that_talks_an_answer_from_the_data_reaches_its_model_only_when_the_host_says_so -->
  ```csharp
  builder.Services.AddIyuAIConversations<AppDbContext, Conversation, ConversationTurn>()
      .AddDataQueryEngine()                                                         // "data-query"
      .AddChatEngine()                                                              // "chat"
      .SelectEngine(question => LooksLikeFigures(question.ReadAs ?? question.Text) ? "data-query" : "chat");
  ```
- **The person who asked rates the answer**: `good` or `bad`, with a reason if they give one (at most `MaxRatingReasonLength`
  characters, default 1000). One rating a turn — a second replaces the first, and it can be taken back. A turn is rated once it has
  ended, however it ended: no answer is something to say `bad` about too.
  <!-- pinned-by: ConversationRoutesTests.The_person_who_asked_rates_an_answer_with_one_rating_and_may_take_it_back, ConversationRoutesTests.A_turn_is_rated_once_it_has_ended_however_it_ended -->
- **An operator reads every owner's turns only when you say who that is.** `OperatorPolicy` names the authorization policy; unset —
  the default — the operator's routes are not mapped, since what people asked may be personal. With it, a list of turns (by time,
  owner, engine, state, outcome, rating) shows what was asked, by whom, how it went, how long it took and how it was rated, and one
  turn opened shows its answer and its diagnostics: what ran to make it. Nothing else gives the diagnostics to anybody, the person who
  asked included. A conversation its owner deleted stays in the list, marked so, until `KeepDeleted` has passed.
  <!-- pinned-by: ConversationRoutesTests.The_operators_routes_are_not_there_until_the_host_names_who_may_read, ConversationRoutesTests.An_operator_reads_every_owners_turns_and_nobody_else_what_ran_to_answer_them -->
  ```csharp
  builder.Services.AddIyuAIConversations<AppDbContext, Conversation, ConversationTurn>(o => o.OperatorPolicy = "ai-operator");
  ```
- **More than one process of the host** may serve the same conversations: a turn runs in the one that was asked, and another follows its
  end and stops it through the tables. It does not show the text on the way, and a stop takes up to a second to reach the turn.
- **How often a person may ask** is the host's to say: `MapIyuAIConversations()` returns the route group, for `RequireRateLimiting`.
- **SQLite** cannot order a `DateTimeOffset` column in SQL, which the list does: map those columns as a number
  (`DateTimeOffsetToBinaryConverter`) in a context that runs on SQLite.

## Questions about data (`Iyu.DataQuery`)

A question in words about an application's data — «spending by category last month», «projects running late» — becomes SQL a model
writes, and that SQL is untrusted input. The boundary is the database: a read role that can read only views registered for the
purpose, and views that filter rows to the caller's scope. `Iyu.DataQuery` adds what every application asking such questions would
otherwise rebuild around that boundary, and the flow that joins it up.

```csharp
builder.Services.AddIyuAI().UseIronHive(m => { /* see «Connecting a model» */ });
var registry = new PostgreSqlGuardOptions { ViewPrefix = "q_" };   // every view a statement may name
registry.Views.UnionWith(["q_orders", "q_expenses"]);
builder.Services.AddSingleton<IDataViewAccess, MyViewAccess>();     // which views this caller may query
builder.Services.AddSingleton<IDataQueryScope, MyScope>();           // what the views filter rows by, for this caller
builder.Services.AddIyuDataQueryPostgreSql(registry, o =>            // the guard and the executor over one registry of views
{
    o.ConnectionString = appConnectionString;
    o.ReaderPassword = builder.Configuration["DataQuery:ReaderPassword"];   // the read role's; without it nothing runs
});
builder.Services.AddIyuDataQuery(o => o.Language = EvidenceLanguage.Korean);

var answer = await dataQuery.AskAsync("Spending by category last month?", user, progress);
// answer.Outcome: Answered | Empty | Unverified (show answer.Result) | CannotAnswer | Refused | Failed | NoViews | Branched | AskSeparately
```

- **The flow.** The caller's views (`IDataViewAccess` — names, a description the model reads, columns with their codes, which columns
  add up) → a statement from the host's model connection (purpose `data-query-sql`) → the guard → the run as the caller → an answer
  from the result (purpose `data-query-answer`) → the evidence check. One rewrite (`Rewrites`) when the guard caught a slip — a
  made-up view, something unreadable, a function off the list — or the database rejected the statement; a reach for a table, a view
  outside the caller's set or a write ends the question with no second try. No rows is said without the model. An answer that states
  a number its result does not hold is first asked for once more (`AnswerRewrites`, default 1; zero turns it off): the model is told
  which numbers and writes the answer again, which is checked like the first — most often it had worked out a difference or a subtotal
  next to figures that were right. An answer that still does not hold is withheld as `Unverified`, and the rows are there to show
  instead. Measured through the flow on two models, 15 questions five times each: of the answers that reached the check (74 and 65),
  6 and 5 were written a second time, and all eleven then stated the figures as they are and left the arithmetic out. What the check
  reads is numbers, so a second answer is no surer in its words than a first. So is one that gives the
  total of all rows to one of them («meetings came to 605,000», where that is what every category spent together) — at once, with no
  second try: told the number, a model could keep the claim and drop the figure. A result the executor cut
  off gives the model no totals, and its sums, counts and row count are not accepted from the answer — they would be of the first
  rows, not the whole.
- **Which model sees the data.** Both halves go to the host's connection unless told otherwise. `o.StatementConnection = "external"`
  sends the writing of the statement, and the splitting of a question, to the connection `AddIyuAI("external", …)` set up, and keeps
  the answer on the host's: that connection is sent the question as it was typed, the descriptions and codes of the caller's views, and
  why a statement was refused — never a row, a total or any other value of a result. `o.AnswerConnection` names the other half's. A name
  with no connection stops the host, and neither stands in for the other: one that cannot be reached ends the question with its
  `AIAnswerException`. With two connections a statement the rows made fail (a division by zero) is not sent back for a
  rewrite, since that it failed says something about the data; the question ends as `Failed`. An executor of your own keeps values out
  of `DataQueryExecutionException`'s message and sets `FromStatementAlone` where the rows played no part. A question may itself hold something that must not leave; a guard on that connection is what judges it.
- **One list of views.** The caller's views must all be registered with the guard; one that is not throws, because a refusal would
  pass the host's mismatch off as the model's mistake.
- **The executor is the boundary** (`IDataQueryExecutor`, an engine adapter): a read role's own connection, a read-only transaction
  with a time limit, the caller's scope where the views read it, a cap on rows. Its failures have codes (`invalid_query`,
  `timed_out`, `denied`, `busy`, `unavailable`); it never falls back to the application's own connection. The guard lets one trailing
  semicolon and a trailing line comment through, so an executor that wraps the statement drops the one and puts the statement on
  lines of its own.
- **PostgreSQL** (`Iyu.DataQuery.PostgreSql`). The read role (`ReaderRole`, default `iyu_dataquery_reader`) logs in on a connection
  of its own, opened for one run and closed after it, and is a member of no other role, so there is nothing to `SET ROLE` back to.
  The caller's scope goes into a table keyed by that connection's process id, written by the application's connection; a scoped view
  reads it through `iyu_dataquery_scope` (one row, a `jsonb` column `s`) with its owner's privileges, so a statement that calls
  `set_config` changes nothing it sees. Every registered view must be a `security_barrier` view, so a predicate that raises an error
  never reaches a row the view filters out:

  ```sql
  CREATE VIEW q_orders WITH (security_barrier = true) AS
    SELECT o.id, o.amount, o.placed FROM orders o CROSS JOIN iyu_dataquery_scope sc
    WHERE (sc.s -> 'departments') ? o.department;
  ```

  Every run checks, on the read connection, that the role holds no superuser or role attribute, no membership and no privilege on any
  relation but the registered views (its own or `PUBLIC`'s, table or column), and that every registered view is a security barrier;
  it refuses to run otherwise. `SetUp` (default on) creates the scope table and view, creates the role where the application's
  connection may — the password goes to the server only as a SCRAM verifier — revokes and grants; turn it off when the database's
  owner does that, and apply `PostgreSqlDataQuerySetup.ScopeObjectsSql(options)` with the schema when the views are applied from files.
- **SQL Server** (`Iyu.DataQuery.SqlServer`). `AddIyuDataQuerySqlServer(registry, o => o.ConnectionString = …)` over a
  `SqlServerGuardOptions` takes the place of the PostgreSQL call; there is no second password. The read user (`ReaderUser`, default
  `iyu_dataquery_reader`) is a database user without a login. A run opens a connection of its own with the application's connection
  string, writes the caller's scope to the row of that session and becomes the read user with `EXECUTE AS USER … WITH NO REVERT`, so no
  statement can turn it back. SQL Server has no `security_barrier`: it may work out a statement's condition on rows a view then filters
  out, and the error text of a failed conversion quotes the value. So a view that filters reads a **multi-statement function**, which
  hands over only the rows it kept — every filter belongs in the function, and the view's own `SELECT` holds its
  columns and no `WHERE`, join, `TOP` or nested query; the scope comes from `iyu_dataquery_scope` (one row, a JSON text column `s`):

  ```sql
  CREATE FUNCTION orders_in_scope() RETURNS @rows TABLE (id int, amount decimal(18, 2), placed date) AS
  BEGIN
      INSERT @rows SELECT o.id, o.amount, o.placed FROM dbo.orders o
      WHERE o.department IN (SELECT j.value FROM dbo.iyu_dataquery_scope sc CROSS APPLY OPENJSON(sc.s, '$.departments') j);
      RETURN;
  END
  GO
  CREATE VIEW q_orders AS SELECT id, amount, placed FROM dbo.orders_in_scope();
  ```

  A view every caller may read whole is named in `UnfilteredViews` and needs no function. Every run checks that the user has no login,
  role, owned object or permission but `SELECT` on the registered views (its own or `public`'s), and that each registered view only
  hands on what such a function returns or is named as unfiltered; it refuses to run otherwise. It also refuses while another database
  of the server lets the user in through its `guest` — run `REVOKE CONNECT FROM guest` there, or name it in `AcceptedDatabases`
  (`master`, `tempdb` and `msdb` need theirs: [limitations](docs/limitations.md)). `SetUp` (default on) creates the scope table and
  view and the user, and grants the views; turn it off when the database's owner does that. An application that is not `db_owner` needs
  `IMPERSONATE` on the user, `VIEW DEFINITION` on the database, `SELECT` on `sys.sql_expression_dependencies`, and `SELECT`, `INSERT`
  and `DELETE` on the scope table, and must not have lost `VIEW ANY DATABASE`. The guard reads the statement with Microsoft's T-SQL parser and lets through only the kinds of
  expression, function and type on its lists; parameters are `@p1`, `@p2`. What the function costs: [limitations](docs/limitations.md).
- **The words are the host's to change.** `DataQueryPrompts` holds every prompt in plain English; derive from it and register the
  derived class for another language or vocabulary. `progress` reports each step (`split`, `branch`, `shortcut`, `sql`, `guard`,
  `period`, `rewrite`, `run`, `answer`, `check`) with what is safe to show.
- **The application's own statements.** Derive from `DataQueryShortcuts` and register the derived class: `BeforeModelAsync` offers a
  statement before the model is asked — a template an administrator registered, a lookup of the application's own — and
  `InsteadOfCannotAnswerAsync` one to run when the model says the views cannot answer. Both offer a statement, never an answer: it
  meets the same guard, runs as the caller and its answer meets the same evidence check; refused or rejected, it ends there with no
  rewrite. Values go as parameters, never into the text — `new DataQueryStatement("… WHERE placed >= $1 AND placed < $2", [from, to])`.
  `answer.Shortcut` names the one the answer came from.
- **The question's period.** Register an `IDataQueryPeriodReader` — how «last month» or «this week» is said is your language's — and
  the period goes into the SQL prompt as dates. A statement that names none of them (the first day, the last, the day after, or the
  month as `'yyyy-MM'`) is asked for once more, with the views it read that have no `date` column named; the rewrite replaces it only
  when it names the period and passes the guard. When the period includes today the model may answer `KEEP` — the question asks about
  the state now — and `answer.PeriodIsNow` says so. Otherwise the first statement runs, `answer.PeriodIgnored` is set and the answer is
  told not to present the result as that period's. `answer.Period` is the period when the statement used it; `context.Period` reaches
  `DataQueryShortcuts` for a template to bind.
- **Questions that ask several things.** A question the model cannot turn into one statement — or one `DataQueryPrompts.LooksCompound`
  says asks several things (the default says none does; telling is a language's) — is split once by the model (purpose
  `data-query-split`, at most `MaxBranches`, default 3; below 2 never). Each part takes the whole road on its own — shortcuts, period,
  guard, evidence — and is never split again. `Branched`: `answer.Parts` holds each part's answer and `answer.Text` joins them.
  A model call that times out, comes back empty or is cut off fails its part alone (`Failed`, with the call's code in `Code`); the
  exception is thrown when no part was answered, and always for `blocked` and `not_configured`.
  `AskSeparately`: no part could be answered, and `answer.FollowUps` holds the parts to ask one at a time.
- **Something to offer instead.** A question that cannot be answered (`CannotAnswer`, or a made-up view twice) carries
  `answer.FollowUps` — the labels of the caller's views by default; override `DataQueryPrompts.Suggestions` to offer whole questions.
- **The pieces stand alone.** The guard (in the package of its database), the evidence check and `CodeBlock` run without the flow:

```csharp
var check = new PostgreSqlGuard(guardOptions).Check(sqlFromTheModel, viewsThisCallerMayRead);   // check.Code on refusal
var evidence = AnswerEvidence.Check(answer, new { rows, totals = AnswerEvidence.TotalsOf(rows) }, EvidenceLanguage.Korean);
```

- **The guard is a second line of defence.** What follows is PostgreSQL's, read as tokens; SQL Server's holds to the same rules. One statement; a `SELECT` or `WITH` start; no write, DDL, transaction or
  session word anywhere (a data-modifying `WITH` included); no `INTO` or locking clause; every relation a registered view or a `WITH`
  name in scope (PostgreSQL's scoping, so a `WITH` name cannot hide a catalog); every call on an allow-list
  (`PostgreSqlGuardOptions.DefaultFunctions` — aggregates, rounding, dates, text, ranking — an empty list refuses every call) and none
  schema-qualified; no cast to a catalog-lookup type. Strings, quoted identifiers, dollar quoting, `E''` escapes and nested comments
  are taken out before the check; what cannot be read with certainty is refused. Its reading of strings assumes
  `standard_conforming_strings = on`.
- **Every refusal has a code** (`SqlGuardCodes`), so a flow can tell a model's made-up view (`unknown_view`, a name in the registry's
  pattern that the registry does not hold — worth one rewrite) from a reach for a table (`table_not_allowed`) or for a view outside
  the caller's set (`view_not_allowed`).
- **An answer states only what its evidence holds.** `AnswerEvidence.Check` reads the answer and the evidence into the same tokens: codes
  and UUIDs whole, dates as dates, numbers with thousands separators and trailing zeros normalised, a list's length as a number. Sums
  and group counts a summary may state count only when they are in the evidence (`TotalsOf`, `CountsOf`). `EvidenceLanguage.Korean`
  also reads Korean dates, day ranges, ranks and 만 · 억 amounts.
- **A number the evidence holds may still be said of the wrong thing.** `AnswerEvidence.TotalsGivenToOneRow(answer, rows)` names a
  column's total written right after the label of one row — a text value that tells rows apart — with no other number between them. A
  total after two labels or more is the total of a list and passes. A sentence that names one row on the way to the total («with
  meetings, 605,000 in all») is caught too, and its rows are shown instead: that is the price. A label the answer writes in other
  words than the row's (a code's meaning) is not seen. `AnswerEvidence.ValuesGivenToAnotherRow(answer, rows)` reads the same words for
  one row's value written after another row's label («Meetings came to 420,000», where 420,000 is what travel spent), at the same
  price: «more than meetings: 420,000, for travel» is caught too. A number that two rows hold passes under either, and so does one
  that may be a count or a total. A name the result does not hold at all («dining») is not a label, and what is said of it is not
  checked. The service asks both of every answer whose result was not cut off. The numbers of a list the answer counts itself
  («1. … 2. … 3. …» at the start of lines) are not read as the result's.
  <!-- pinned-by: AnswerEvidenceTests.A_total_given_to_one_row_is_named_though_every_number_is_the_results, AnswerEvidenceTests.A_sentence_that_names_one_row_on_the_way_to_the_total_is_taken_for_a_total_given_to_it, AnswerEvidenceTests.A_rows_value_given_to_another_row_is_named_though_every_number_is_the_results, AnswerEvidenceTests.A_value_said_of_its_own_row_passes, AnswerEvidenceTests.A_value_is_not_looked_for_where_the_number_may_be_something_else_or_two_rows_share_it, AnswerEvidenceTests.A_sentence_that_names_one_row_on_the_way_to_anothers_value_is_taken_for_a_value_given_to_it, AnswerEvidenceTests.The_numbers_of_a_list_the_answer_counts_itself_are_not_the_results -->
- **`CodeBlock.Extract(reply, "sql")`** takes the one block to use out of a model's reply, whatever its fences and explanation.

## Evidence from documents (`Iyu.DocumentQuery`)

A question answered from an application's own documents — rules, manuals, notices — needs passages to cite, and a citation is only
worth giving if the caller may read the document and the document still says it. An index is a copy, and a copy lags: a save it has
not seen yet, a delete that failed, a document moved to another department. `Iyu.DocumentQuery` keeps the index following the
application's document table, and decides every citation from the document as it is now, never from the index alone.

```csharp
builder.Services.AddIyuDocumentQueryFluxIndex(o =>                    // the index, in the application's PostgreSQL (pgvector 0.8 or later)
{
    o.ConnectionString = appConnectionString;
    o.Embedding = b => b.UseEmbeddingGenerator(embeddingGenerator);   // the module ships no model
});
builder.Services.AddIyuDocumentQuery<MyDocuments>(o => o.MinScore = 0.35);   // MyDocuments : IDocumentSource, over your own table

await documentQuery.SyncAsync(document.Id);                           // after the document's own save has committed
var citations = await documentQuery.SearchAsync(question, scopesOfThisCaller);
// each: DocumentId, Title, Scope, Heading, Seq, Content (read from the document now), Score
```

- **The application's documents stay the application's.** `IDocumentSource` reads them — `GetAsync(ids)` returns each as
  `SourceDocument(Id, Title, Scope, Content, Active)`, and `ListActiveIdsAsync(after, limit)` pages the ids of those in use. It is
  registered scoped, so it can use the application's `DbContext`. A document id may not contain `:`.
- **A passage carries the document's stamp.** Documents are split into passages (`DocumentChunker`: a new passage at each Markdown
  heading and at any line `Chunking.HeadingPatterns` matches, cut at sentence ends past `Chunking.MaxLength`, default 600 characters).
  Each passage's id holds a stamp of the document's title, scope, content and the chunker's settings, so the set of ids alone says
  whether the index matches the document. `SyncAsync` writes only when it does not, and removes the passages of a document that is
  gone or out of use.
- **Search returns only what the caller may see, as it is now.** An empty list of scopes searches nothing — there is no unfiltered
  search. The index filters by the caller's scopes, and then every hit is checked against the document read again: a document no
  longer in use, moved out of the caller's scopes or changed since the passage was indexed gives no citation. The citation's text
  is the document's current passage, not the indexed copy. `MinScore` drops weak hits; its right value depends on the embedding model
  and the documents, so measure it on your own questions. It does not tell an answerable question from one that is not: on a 0.6B
  embedding model the closest passage scored 0.35 to 0.78 for questions the documents answer and 0.25 to 0.60 for ones they do not. Keep it low
  enough to lose no answer, and let what reads the passages decline. `QueryText` wraps a question before it is embedded, for models that want an
  instruction on the query side only.
- **The index catches up by itself.** A save whose `SyncAsync` failed is saved all the same; only its evidence is late. A background
  reconcile runs once the host has started (never during start-up) and then every `ReconcileInterval` (default 10 minutes; zero runs
  the first pass only; `BackgroundReconcile = false` turns it off), pages the documents in use and repairs what differs, then removes
  what the index still holds of a document that is gone or not in use (a delete that failed, or one made past the application);
  documents another use of the same store wrote are left alone.
  One process reconciles at a time (a PostgreSQL advisory lock); a document that fails is counted and tried again next time.
  `ReconcileAsync()` runs a pass on demand and says what it did. `IDocumentSource.GetAsync` must answer for every document,
  whoever asks: one it leaves out is taken for deleted, and its passages go until it is listed again.
- **The extension is yours to install** (`Iyu.DocumentQuery.FluxIndex`). The index makes its own tables, not the extension, which a database
  owner adds once: `CREATE EXTENSION vector`. Until then nothing is indexed and search is closed, with the reason in the log. The tables are
  made in the first schema of the connection's `search_path`, and looked for only there; with `AutoMigrate = false`, in any schema of the path.
- **On EF Core 11, name the PostgreSQL provider yourself** (`Iyu.DocumentQuery.FluxIndex`). The index brings
  `Npgsql.EntityFrameworkCore.PostgreSQL` 10 with it, which does not run on EF Core 11: restore warns (`NU1608`), and at run time search
  is closed with a `MissingMethodException` in the log. An application whose own database is not PostgreSQL adds a reference to
  `Npgsql.EntityFrameworkCore.PostgreSQL` 11; one that already references it has nothing to do.
- **Search closes rather than answer wrongly** (`Iyu.DocumentQuery.FluxIndex`). When the database's pgvector is older than 0.8 (a
  filtered search could return fewer passages than asked), search returns nothing and reconcile does not run, with the reason logged.
- **Changing the embedding model moves the index.** When the stored vectors were made by another embedding model than the configured
  one, search returns nothing (a question embedded by one model finds nothing true among another's vectors) and saves are refused by
  the index until the next reconcile pass has moved it: every stored passage is embedded again with the configured model beside the
  old vectors, checked, and made the searched set in one step; the old model's vectors are then removed. The pass reports how many
  passages it embedded again (`DocumentReconcileResult.Reembedded`) and goes on to write what changed meanwhile. A move that does not
  finish (the model service failing, say) leaves the old vectors in place and keeps search closed; the next pass continues where it
  stopped. An index adapter of your own implements the move as `IDocumentIndex.SwitchModelAsync` and reports a model change with
  `IndexState.OtherModel`. The index uses a connection pool of its own (`MaxPoolSize`, default 2, named by `ApplicationName`), which counts
  against the role's connection limit beside the application's pool. `AutoMigrate = false` when a schema tool owns the database.
  With it off, the move needs a table the index may not create: every pass is `Skipped` and search stays closed until the schema's owner
  has made it — like `vectors`, with the new model's dimension, under the name the logged exception gives (`vectors_…`, which depends on
  the model). `RefillOnModelChange = true` needs no table: the pass empties the index and writes every document again with the new model,
  which must have the same dimension. Until it is done, search answers from what has been written so far. Change the model on every instance
  at the same time: one that still runs the old model is refused by the index, and its own next pass moves the index back.
- **Without an index adapter the host does not start**, and the message names what is missing.

## Importing tables people fill in (`Iyu.BulkImport`)

A business application that takes a spreadsheet of results, a stock count or a master list builds the same machinery each time:
map the header to columns, convert each cell, show a person which rows are wrong and let them fix those, write everything in one
step, and undo that step when the upload was the wrong one — while a commit and a revert of the same upload cannot both run.
`Iyu.BulkImport` owns that machinery and knows nothing of your data. What the rows *mean* stays yours: an `IImportTarget`
validates them against your data and writes them through your own data access.

```csharp
builder.Services.AddScoped<IImportTarget, StockCountTarget>();   // yours: what a row means, and how it is written
builder.Services.AddIyuBulkImport<AppDbContext>(o => o.AddTemplate(new ImportTemplate("stock-count", target: "stock", columns:
[
    new("item", "Item code", Required: true) { Aliases = ["Code"] },
    new("qty", "Counted", ImportValueKind.Decimal, Required: true),
    new("shift", "Shift", ImportValueKind.Code) { Codes = ["DAY", "NIGHT"] },
])));
// the context maps the import tables: modelBuilder.ApplyIyuBulkImportTables() in OnModelCreating,
// or options.UseIyuBulkImportTables() for a generated context you do not edit. Creating the tables is yours: a migration, or —
// when the schema is kept as SQL files — the statements db.Database.GenerateCreateScript() prints for them, saved there.

var job = await imports.StageCsvAsync("stock-count", reader, source: file.FileName, userId: user);   // answers at once
// the worker validates it; a person reads RowsAsync(job.Id), fixes rows with EditRowAsync, then:
await imports.CommitAsync(job.Id, user);   // queued; refused (409-shaped) unless every row is clean — or excludeErrorRows: true
await imports.RevertAsync(job.Id, user);   // later, if the upload was wrong: undoes exactly what the commit wrote
```

- **A job is a state machine, and the state is the queue.** `Validating` → `Validated` → `Committing` → `Committed` →
  `Reverting` → `Reverted` (or `Discarded` before a commit). A request only moves the job into a queued state and returns; the
  hosted worker (or `ProcessNextAsync` wherever your host runs work) takes it under a lease. A request that conflicts with the
  state — a revert while the commit runs, a commit while it reverts, a second commit — is refused with a code from
  `ImportRefusalCodes`, never queued behind the first.
- **Headers are found, or a person points at them.** Headers match by text or alias in the template's `HeaderRow`; when that row does
  not link every required column, the first 20 rows are searched for one that does (a `header_moved` warning says which). When none
  does, the job waits in `Mapping`, without rows, its `Layout` the best guess: show `InputAsync(job.Id)` — the first rows as they
  came — and send what the person chose to `MapAsync(job.Id, new ImportLayout(headerRow, columns))`, both numbered from 1 (header row 0:
  the input has none). The input is kept, so nothing is uploaded again; `MapAsync` also corrects a validated job, whose edited rows
  are then read from the input again.
- **The wrong rows can stay behind.** `CommitAsync(job.Id, user, excludeErrorRows: true)` writes the rows without an error; the others
  stay on the job with their issues, counted by `ExcludedRowCount`, and are never written by it — the person uploads those again.
- **A person can let an error through, with a reason.** A target marks an error that is a rule of the business, not a value it could not
  write, with `Approvable = true`; `ApproveAsync(job.Id, issues, reason, user)` then makes the row committable, and who, when and why stay
  on the issue. It takes the issues as they were read, so one that says something else by now is refused (`stale`). The approval lasts through
  later validations while the target says the same about the same values: editing the row, or a message that reads differently, asks
  again — keep a figure out of the message unless it matters to the decision. `WithdrawApprovalAsync` takes it back before the commit.
  A target that checks again in `WriteAsync` asks `row.IsApproved(issue)` of what it finds (`context.Job.IsApproved` for row 0) and returns
  only what was not approved: an error returned from the write always refuses.
  Who may approve is yours to decide before the call. A warning marked `Approvable` is approved the same way: it never stood in the way
  of the commit, and the approval says who looked at it.
- **What waits for a person is one list, over every job.** `IssuesAsync(new ImportIssueQuery { … }, take, after)` gives the issues of the jobs
  not committed yet, page by page, each with its job, its row's `Raw` text and the `Text` of the cell it is about; narrow it by template,
  uploader, code, severity, column, text, or whether it was approved, and pass a page's `Next` for the one after. `IssueGroupsAsync` counts
  the same issues by what would settle them together — one unknown vendor name in forty rows of three uploads is one line, with the
  jobs to `RevalidateAsync` once the vendor or a value rule is there. It reads every issue asked for, so narrow it when uploads are large.
  Which jobs a person may see is yours to decide before the call.
- **Templates can live outside the code.** Register an `IImportTemplateSource` for templates people edit while the host runs. Each has a
  `Version`; a job remembers the one it was staged against and is validated and committed with it, so the source keeps every version
  that was used. A version that is gone stops the job with a `template_missing` issue; a committed job can still be reverted.
  A template declared in code goes before one of the same key in the source.
- **Conversion is a closed list** (`ImportValueKind`): text, whole and decimal numbers (with group separators), yes/no, dates,
  times and date-times in the usual written forms and as spreadsheet serial numbers, and codes from a declared list. A cell that
  does not convert is an issue on that row and column; a required column missing from the header is an issue on the input.
  Headers are compared ignoring case and spaces, in any order.
- **Written forms of your own are read by your `IImportValueReader`** (optional): it rewrites a cell the conversion does not know into one it does, and
  returns null for the rest — so the column keeps its type, and what still does not convert is an issue that shows the text as it was written.

  ```csharp
  builder.Services.AddSingleton<IImportValueReader, LocalForms>();

  sealed partial class LocalForms : IImportValueReader
  {
      [GeneratedRegex(@"^(\d{4})\s*[년.]\s*(\d{1,2})\s*[월.]\s*(\d{1,2})\s*[일.]?$")] private static partial Regex Date();

      public string? Read(ImportTemplate template, ImportColumn column, string text) =>
          column.Kind == ImportValueKind.Date && Date().Match(text) is { Success: true } d
              ? $"{d.Groups[1].Value}-{d.Groups[2].Value}-{d.Groups[3].Value}"   // «2026년 10월 13일» → 2026-10-13
              : null;                                                            // left as it is
  }
  ```

  It is asked for every cell that is not empty, after the value rules, at every staging, edit and validation. Reading an amount as `(1,200)`
  is the same: return `-1200` for a `Decimal` column.
- **Value rules are data.** An `IImportRuleSource` (optional) gives replacements a person can add without a release — «예» →
  `true`, «주간» → `DAY`. They are applied again at every validation, so a rule added after the upload fixes the rows it covers once
  the job is validated again: `RevalidateAsync(job.Id)`.
- **Commit and revert are all or nothing.** `IImportCommitter` runs the target's write, records what it changed, and stores the
  job's new state in one transaction, written over the version the worker claimed — so a worker that lost its lease writes
  nothing. A revert undoes the record in reverse order; a record another write changed since the commit refuses the whole revert
  with an issue naming it. A revert is never partial.
- **The target can object to a revert.** The records may be as the commit left them and something may still have been built on them:
  received stock that was issued since. `IImportTarget.CheckRevertAsync` runs inside the revert's transaction before anything is undone;
  an error it returns refuses the revert and stays on the job. The default objects to nothing.
- **The target does not record how to undo itself.** Under `Iyu.BulkImport.EntityFrameworkCore` the target writes through your
  `DbContext` (register it scoped — the committer's transaction runs on the same context), saving as often as it likes; the
  committer watches the context save and records every entity added, changed or deleted, with its key, its values before and
  after (as the database stored them), and its concurrency token. A revert checks each record against the token when it has one, and against every value the
  commit wrote when it does not, inside a serializable transaction so nothing changes between the check and the undo. Records
  the database deletes, or whose reference it empties, along with one the target deletes are recorded too, as the model declares the
  reference. Writes that bypass the change tracker (`ExecuteUpdate`, raw SQL), and what a trigger does to other records, are not seen
  and cannot be reverted; putting back a deleted record
  re-inserts its key, which a database-generated key column may refuse. A write the record cannot hold — an owned type, a many-to-many
  link without a class of its own, an entity with complex properties — refuses the commit with `not_revertible`.
- **Failures keep the job.** A target that refuses a row on write, or throws, leaves nothing written and the job back where it
  was, with the issue on the row (or a `failed` issue on the job, whose message does not carry the exception — that goes to the
  host log). A validation that throws leaves the job `Validated` with `validation_failed`, and it cannot be committed until
  `RevalidateAsync` goes through. Your `DbContext` may retry on failure (`EnableRetryOnFailure`): the target's write is then run again from
  the start, so keep effects outside the database out of it. The next attempt clears a `failed` issue; an issue of the target's own, on a row or on the job (row 0), is cleared by the
  next validation.
- **Input is bounded.** `MaxRows` (default 50,000), `MaxInputChars` (64 million) and `MaxColumns` (1,000) are enforced while
  reading, not after — one enormous row or a quote that never closes stops at the limit; `CsvTable` reads RFC 4180 csv and a
  tab-separated paste. The stager takes a table of cells, so another reader is another package.
- **Spreadsheets come through `Iyu.BulkImport.Excel`.** `StageExcelAsync(templateKey, stream, sheet)` reads one sheet of an
  `.xlsx` or `.xls` (`ExcelTable.SheetNames` lists them for a picker) under the same limits, `MaxInputChars` read as bytes — of
  the file, of what an `.xlsx` unpacks to (counted as it unpacks rather than taken from the sizes it declares), and of the cell
  text the sheet yields (a string stored once can fill any number of cells). Typed cells
  become the text the conversion reads: whole numbers without a decimal point, dates, times and date-times in ISO form, an error
  cell as its error text (so a typed column refuses `#DIV/0!` instead of reading it as empty), a formula as its last value.
  An encrypted workbook — with a password, or with the spreadsheet's default one — or an unreadable file is `ImportInputException` `malformed`; a sheet name that is not there is `no_sheet`.
- **The host does not start** without a template or an `IImportTemplateSource`, with a template declared twice, without an `IImportJobStore` or an
  `IImportCommitter`, or with a template whose target is not registered.
- **SQLite** cannot compare a `DateTimeOffset` column in SQL, which the worker's queue read does: map those columns as a number
  (`DateTimeOffsetToBinaryConverter`) in a context that runs on SQLite. SQL Server and PostgreSQL need nothing.

## Keeping boards and their history (`Iyu.UBoard`)

An application that embeds a board viewer and editor has to keep the boards somewhere: the document as it stands, every earlier
revision so an edit can be undone, which revision readers see, and a way to fall back when a published revision turns out to be
one the viewer refuses. `Iyu.UBoard` owns that bookkeeping and never looks inside a document; `Iyu.UBoard.EntityFrameworkCore`
keeps it in tables of your own `DbContext`.

<!-- uboard-sample -->
```csharp
builder.Services.AddIyuUBoard<AppDbContext, BoardRow, BoardRevisionRow, BoardPublicationRow>();
builder.Services.AddSingleton<IBoardAccess, EveryoneSignedInBoardAccess>();   // who may do what to which board is yours to say; this one lets every signed-in person

// in a request:
var made = await boards.CreateAsync("plant", "Plant overview", firstDocumentJson, user);
var saved = await boards.SaveAsync("plant", editedJson, expectedRevision: 1, user);
if (saved.Status == BoardChangeStatus.Conflict) { /* saved.Board is the board as it now stands: reload and try again */ }
await boards.PublishAsync("plant", revision: 2, user);
```

The three row types implement `IBoardRow`, `IBoardRevisionRow` and `IBoardPublicationRow`; the tables and their migrations are
yours. The revision table must be unique over (`BoardId`, `Revision`) and the publication table over (`BoardId`, `Sequence`), in
that order — as the primary key, or as a unique key or index beside a surrogate primary key of the table's own, whose value
the database or EF makes. The board table is keyed on `Id` (a string).

**Or use the tables the package ships.** `IyuBoardRow`, `IyuBoardRevisionRow` and `IyuBoardPublicationRow` map to `IyuBoards`,
`IyuBoardRevisions` and `IyuBoardPublications`. In a context you write, call `modelBuilder.ApplyIyuBoardTables()` from `OnModelCreating`; for a
generated context nobody edits, add `.UseIyuBoardTables()` to its options (it adds the tables to the model the context builds, beside those of any
other package added the same way, such as `.UseIyuBulkImportTables()`; a host that replaces EF's `IModelCustomizer` itself calls
`ApplyIyuBoardTables()` from it instead). Then `builder.Services.AddIyuUBoard<AppDbContext>()` needs no row types of your own. Options built anywhere else
for the same context — a test that seeds the host's in-memory database through options of its own, say — need the same call: without it
EF Core builds a second internal service provider, and the two no longer share the in-memory store.

- **A save names the revision it worked from.** A save made on a revision the board has moved past changes nothing and answers
  `Conflict` with the board as it stands. The database decides — of two saves made together on one revision exactly one wins.
- **Revisions only accumulate.** Rolling a publication back is publishing an older revision: the history gains a line and the
  board's pointer moves, and no revision is touched. `WithdrawAsync` adds a line that names no revision.
- **A lower revision number is not necessarily a published one.** `FindLastAcceptedPublicationAsync` walks the publication
  history, newest first, for the newest earlier publication that your function accepts, so a draft is never mistaken for a fallback.
- **Documents are opaque.** Only that the text is JSON is checked; what a valid board is belongs to the board language.
- **Listing, renaming and deleting.** `ListAsync(skip, take)` returns boards by id without their documents. `RenameAsync` changes
  the name only — no revision is made. `DeleteAsync` removes the board with every revision and its whole publication history in one
  step; a host that must keep that history as a record does not call it and hides the board with a column of its own.
- **The host does not start** if `AddIyuUBoard` names no part, if the store or the `IBoardAccess` is not registered (silence is not permission: a host with no board-level rules registers `EveryoneSignedInBoardAccess` by name, as above), or if your context does not map the
  three tables with those keys. Nothing is registered until you call it.
  <!-- pinned-by: BoardAccessTests.A_host_that_turns_the_boards_on_without_saying_who_may_do_what_does_not_start -->
- **Transactions.** A call joins the transaction you began on the same context; without one it begins its own through the context's
  execution strategy. On a context with a retrying strategy, begin your own transaction through the strategy as well.

**Routes.** `app.MapIyuUBoard()` (default prefix `/uboard`) puts the board store behind routes under `{prefix}/boards`, for a page that reads and
writes boards: `POST {id}?name=` (201, or 409 with the board that is already there), `GET {id}`, `PUT {id}?expected=` (200, 404, or 409 with the
board as it now stands), `PUT {id}/name?name=`, `DELETE {id}` (204), `GET revisions` and `GET revisions/{n}`, `POST {id}/publish?revision=`,
`POST {id}/withdraw`, `GET {id}/publications`, `GET {id}/published` (204 while nothing is published), `GET {id}/fallback`, and the list
`GET boards?skip=&take=` (the boards the caller may view, in id order, `skip` an offset into the store; when the store has more to look at the
answer names where to go on in the `X-UBoard-Next-Skip` header, so a short page is not the end, and one request looks at no more than 1000 boards).
A board is sent as `{ id, name, revision, publishedRevision, document }` with the document as the JSON it is. The
routes need a signed-in caller (or `IyuUBoardOptions.Policy`) and a same-origin request, a body must be `application/json`, a value the
service refuses (a blank id, a document that is not JSON, a page out of range) is 400, and the history names the caller by name, else by
the `sub` claim.
<!-- pinned-by: BoardRoutesTests.A_caller_who_is_not_signed_in_gets_401_on_every_kind_of_route, BoardRoutesTests.A_policy_the_host_names_is_what_the_board_routes_require, BoardRoutesTests.A_request_from_another_site_is_403_whether_it_reads_or_writes, BoardAccessTests.A_board_the_caller_may_not_view_is_not_there_for_them_on_every_route_and_looks_like_a_board_that_does_not_exist, BoardAccessTests.A_list_holds_only_the_boards_the_caller_may_open_and_says_what_they_may_do_to_each -->

**What a board can be built from.** `AddIyuUBoard(o => o.Boards().Catalog())` adds `GET {prefix}/catalog`, which lists the entities,
properties and links a board can read as the signed-in caller may read them: `{ "entities": [ { "name", "readable", "properties":
[ { "name", "type", "nullable", "readable", "members"? } ], "links": [ { "name", "target", "collection" } ] } ] }`. `Catalog()` needs a
source registered by the host; `Iyu.UBoard.MainServer` describes an `Iyu.MainServer` host with
`services.AddIyuUBoardMainServerCatalog()` — the sets and properties of its OData model, kept to what the caller's read policies allow
(`Authorize`, `AuthorizeProperty`, or the fallback policy for a set that names none). What the caller may not read is left out. With
`Catalog(showUnreadable: true)` it is listed and marked `"readable": false` instead, with no word about which policy guards it.
<!-- pinned-by: MainServerSourceCatalogTests.A_property_the_caller_may_not_read_is_not_listed_while_the_rest_of_its_entity_is, MainServerSourceCatalogTests.An_entity_whose_read_policy_the_caller_fails_is_not_listed_and_no_link_leads_to_it, MainServerSourceCatalogTests.With_the_opt_in_what_the_caller_may_not_read_is_listed_and_marked_and_nothing_names_the_policy, MainServerSourceCatalogTests.A_set_that_names_no_read_policy_is_held_to_the_hosts_fallback_policy -->

**An assistant for a board's chat.** `IBoardAssistant` is the port a board's chat talks to: one turn of a conversation about the open board,
answered with the tools the caller has to run or with words. `Iyu.UBoard` depends on no model library, so the model and the loop behind
the port are an implementation's — register one and `MapIyuUBoard` also serves `POST {prefix}/boards/{id}/turn`; register none and the route is
not mapped, and `GET {prefix}/access` answers `{ "create": …, "assistant": false }`, so a screen leaves its chat out. A turn is state-free: send the
history an answer returned with the next request, either `message` or the `results` of the tools the last answer asked for (with an optional
`final` that closes the turn with words of your own), and `tools`, each `{ name, description, schema, edits }`; a field the route does not take
is 400. The tools run where the caller is, as the person. The instructions are the host's, never the request's: the route writes them from
the board language's rules for what the caller may do (`BoardAssistantTurn.System`), and passes the board as the store keeps it apart from
them (`Context` — the screen saves every change before the next round, so that is the board the conversation works on). The board is text
its editors wrote, so an implementation gives it to the model as a message, where the connection's guard reads it, not as instructions; and
it refuses a history that carries instructions of its own or a tool call answered other than once. Each turn is asked of `IBoardAccess` first: a board the caller may not view is 404, one whose draft they may not see is 403 (they ask at `published/turn`, below), and a caller who may see the draft but not edit gets an
answer-only turn — the assistant is offered only the tools declared `"edits": false`, and the answer carries `"answerOnly": true`. That is
the screen's own declaration, so it keeps an edit from being offered rather than preventing one; the save is what is refused (403).
`POST {prefix}/boards/{id}/published/turn` is the same turn about the board as its readers see it: the context is the publication in force — or, with
`?revision=`, an earlier publication a page fell back to because it could not draw the newest — read from the store by the route, never named by the
request, and the turn only answers, whoever asks. Nothing published, or a revision that never was, is 404.
`Iyu.UBoard.IronHive` is an implementation over `IronHive.Agent` and the host's model connection: `services.AddIyuUBoardIronHive()` beside
`services.AddIyuAI(…).UseIronHive(…)` (see «Connecting a model») — the address, key, model, reply limit and guard are the connection's, the same for
every AI feature of the host, and the host does not start without one. Each call is marked with the purpose `board-assistant`.
<!-- pinned-by: BoardAssistantTurnTests.A_caller_who_may_not_view_the_board_is_told_it_is_not_there_and_the_assistant_never_hears_of_it, BoardAssistantTurnTests.A_caller_who_may_view_but_not_edit_gets_an_answer_only_turn_and_the_assistant_is_offered_no_tool_that_edits, BoardAssistantTurnTests.A_caller_who_may_not_edit_still_cannot_change_the_board_by_running_an_edit_themselves, BoardAssistantTurnTests.A_turn_that_names_a_field_it_does_not_take_is_refused_and_the_assistant_never_hears_of_it, BoardAssistantTurnTests.The_instructions_follow_what_the_caller_may_do_and_a_board_not_saved_yet, IronHiveBoardAssistantTests.A_history_the_page_made_up_is_a_bad_request_and_the_model_is_not_asked -->

**A turn told as it happens.** A request whose `Accept` names `text/event-stream` gets the turn as server-sent events, and the screen asks so:
`delta` (`{ text }`, a piece of the words being written) and `tool` (`{ name }`, a tool the model has named while it still writes the call) as they come,
then one last event, `answer` with the body any other caller gets as JSON, or `error` with the kind of failure. What was written is provisional: a turn
may go on to ask for tools or fail after it has spoken, and the screen then drops it. A turn that fails before its first event is refused with a status,
as without events. `IBoardAssistant.TakeTurnAsync` gives these events in that order (`BoardAssistantText`, `BoardAssistantToolChosen`, last the
`BoardAssistantAnswer`); an implementation that does not stream gives the answer alone. With a guard on the model connection the words come when the
whole answer has been judged, unless its `StreamingOutput` says otherwise (see «Connecting a model»).
<!-- pinned-by: BoardAssistantTurnTests.A_caller_that_takes_events_is_told_the_words_and_the_tools_as_they_come_and_the_whole_answer_last, BoardAssistantTurnTests.A_turn_that_fails_before_it_says_anything_is_refused_with_a_status_whether_or_not_the_caller_takes_events, BoardAssistantTurnTests.A_turn_that_fails_after_it_has_spoken_ends_with_the_kind_of_failure_and_nothing_it_said, IronHiveBoardAssistantTests.The_tool_is_named_once_while_the_model_is_still_writing_its_call -->

**The screen.** `AddIyuUBoard(o => o.Boards().Screen())` makes `MapIyuUBoard` also serve a screen that manages boards, so the application writes no page:
`{prefix}/ui` lists the boards the caller may open (and makes a new one when `IBoardAccess` lets them), and `{prefix}/ui/boards/{id}` is one board — the
viewer, its revision history, publishing and rolling back, and, when an assistant is registered, a chat that answers questions or changes the board by
talking. The application decides who may do what (`IBoardAccess`); the screen shows only what the caller may do and the routes enforce it, so a person who may
see a draft but not edit it (`ViewDraft`) gets an answer-only chat and no Publish, a person who may only `View` is taken to the reader's page below and gets nothing of the draft from any route, and a person who may not make boards gets no new-board button. A row of the list has a menu with Rename and
Delete for the people `IBoardAccess` lets do them (a delete asks first and takes the board's whole history with it), and the list is read 50 boards at a time. After the
assistant saves an edit the screen draws the parts it touched the way the viewer does and hands the assistant what each one drew, so a total that comes out empty or a
chart over a field its rows do not have is corrected in the same turn instead of being left for the person to find. A page is 404 for a person who may not
view the board, the same as for a board that is not there, and carries a restrictive `Content-Security-Policy` (its own host only, no inline script, no
framing). `{prefix}/ui/view/{id}` is the reader's page: the publication (or the earlier one the viewer falls back to), and — when an assistant
is registered — a panel that only answers, about that publication, through the published turn. It hands the assistant a tool that reads what the screen
shows (each tile's drawn values, with the board's variables as the person set them), so an answer can quote the numbers on screen and the tiles it came
from are marked. The words of every page follow the browser's language (Korean or English); the assistant answers in the language it is asked in. It is the one page a
page of the same origin may frame (`frame-ancestors 'self'`, `X-Frame-Options: SAMEORIGIN`), so an application shows a published board inside its own
page with one `<iframe>`; another site may not. `Screen("/odata")` names where the host serves its OData if it is not `/$data`. The screen is built from web sources when the package is built, with Node.js
22.12 or later, and embedded; a build without Node.js still builds and runs, but has no screen — its routes answer 503 and the host logs it at start — and
`dotnet pack` refuses to make the package without one. The notices of the packages the screen is made of are at `{prefix}/ui/third-party-notices.txt` and in
the package as `THIRD-PARTY-NOTICES.txt`.
<!-- pinned-by: ScreenRoutesTests.A_page_does_not_say_which_boards_exist_a_board_the_person_may_not_view_and_one_that_is_not_there_are_the_same_404, ScreenRoutesTests.The_policy_lets_a_page_load_only_from_its_own_host_runs_no_inline_script_and_is_framed_by_nobody, ScreenRoutesTests.A_request_from_another_site_or_from_no_one_is_refused_like_every_board_route -->

## Previewing a model change

Rebuilding after a model change overwrites the generated files, and applying them changes the
database. To see what a change would do to the data *before* either happens, build the new model
in a copy of the project and compare — nothing is applied. With
[mdd-booster](https://github.com/iyulab/mdd-booster) and
[Schemorph](https://github.com/iyulab/Schemorph):

```bash
cp -r my-app/schema my-app/schema-preview            # 1. the whole folder: model/, db/ and pre/ (rename scripts)
cp new-tables.m3l.md my-app/schema-preview/model/tables.m3l.md   # 2. only the copy gets the new model
mdd build my-app/schema-preview/model                 # 3. generate into the copy — the original files stay as they are
git diff --no-index my-app/schema my-app/schema-preview          # 4a. what the generated files would become
schemorph diff --desired my-app/schema-preview/db \
               --pre my-app/schema-preview/pre         # 4b. what that would do to the database (--pre only if pre/ exists)
```

`schemorph diff` reads the database from `--url` or `SCHEMORPH_URL` and applies nothing. Three things
to know before trusting the plan it prints:

- **The exit code alone does not say a change is safe.** A change that would delete data — a dropped
  column, a dropped table — is left out of the plan unless `--allow-destructive` is given, and then
  `diff` exits `0` ("nothing to apply") with the change listed under `excluded` and a
  `SCHEMORPH001` warning. Run it twice: with `--allow-destructive` to see which changes are
  destructive (`risk: destructive`), and without to see what applying would actually do.
- **Diff the folder, not only `db/`.** A renamed entity shows in `db/` as one table file removed and
  another added; the rename scripts in `pre/` are what say it is a rename and keeps its rows.
- **SQL Server cannot plan past pending rename scripts.** The plan then reports
  `atomicity: partial` and `SCHEMORPH014` and lists only the scripts; apply them, then diff again to
  see the rest. PostgreSQL plans the whole change in one pass.

## Upgrading

Per-release changes — including every breaking change and the packages each release
actually touched — are in
[CHANGELOG.md](https://github.com/iyulab/iyu-framework-v5/blob/main/CHANGELOG.md), a copy
of which ships inside every package.

All `Iyu.*` packages except `Iyu.Lowline`, `Iyu.Notifications`, `Iyu.UBoard`, `Iyu.BulkImport`, `Iyu.AI`, `Iyu.AI.Conversations`, `Iyu.DataQuery` and `Iyu.DocumentQuery` share one version, so a new number does not by itself mean the
code you depend on moved. Those eight are each on a line of their own, with their changelog shipped inside them, and their adapters follow them — except four,
which carry the shared number: `Iyu.Lowline.EntityFrameworkCore`,
`Iyu.Notifications.EntityFrameworkCore`, `Iyu.UBoard.MainServer` and `Iyu.UBoard.IronHive`. Each release entry opens with **Packages affected**; if yours is
not listed, the upgrade is a version bump and nothing else. When skipping releases, read
every entry between your current version and the target — each one states its own breaking
changes only.

### Which `mdd` release needs which `Iyu.*` release

Code that [`mdd`](https://github.com/iyulab/mdd-booster) generates uses types from the packages that share one version. These are
the floors its changelog states, by the `mdd` release that introduced the dependency. A floor applies from that
`mdd` release on, and only to models that use the feature (the first row, to every model):

| `mdd` release | What the generated code uses | `Iyu.*` at least | If lower |
|---|---|---|---|
| 0.11.0 | simple type names — the consumer declares the `global using` lines («Namespaces a consumer needs») | **0.10.0** | `CS0246` on the type name; the 0.10.0 README is the first that lists the lines |
| 0.34.0 | `[Searchable]` on `@searchable` fields | **0.33.0** | `CS0246` |
| 0.34.0 | a shared-key declaration for each `::aspect` model | **0.32.0** | the declaration exists from 0.30.0, but the shared-key refusals do not carry their named codes (`SharedKeyRequired`, …) |
| 0.40.0 | `[Searchable]` on the navigation of a `@searchable` reference key | **0.37.0** | compiles; the navigation adds nothing to a search |
| 0.41.0 | `[DecimalDigits]` on `decimal(p,s)` fields | **0.39.0** | `CS0246` |
| 0.41.0 | a read-only set for each keyed `::view` | **0.38.0** | the registration it calls is missing; mark the view `@internal` to keep generating only its SQL |
| 0.45.0 | `[ElementStringLength]` and `[ElementDecimalDigits]` on list fields (`string(n)[]`, `decimal(p,s)[]`) | **0.43.0** | `CS0246` |
| 0.46.0 | lists of enum values (`states: doc_state[]`) | **0.44.0** | compiles, but the list is stored under the CLR names and the data API refuses the wire names |

The floor of a model is the highest one among the features it uses. For `mdd` releases and features not listed
there is no floor stated in either changelog; the lowest runtime such a release compiles against is **not established**.
Where a row says to raise the runtime, raise it first and regenerate afterwards — the order the `mdd` changelog gives for the
`[Searchable]` change.

## Build & test

```bash
dotnet build IyuFramework.slnx
dotnet test  IyuFramework.slnx
```

All warnings are treated as errors across every project in the solution.

The PostgreSQL tests (`Iyu.DataQuery.PostgreSql`, `Iyu.DocumentQuery.FluxIndex`) run when `IYU_TEST_POSTGRES` holds the connection
string of a role that may create databases and roles; each run creates its own databases and drops them. The server needs the
`vector` extension, 0.8 or later — for example the `pgvector/pgvector:pg18` image:

```bash
docker run -d --name iyu-test-pg -e POSTGRES_PASSWORD=<password> -p 127.0.0.1:5432:5432 pgvector/pgvector:pg18
IYU_TEST_POSTGRES="Host=127.0.0.1;Username=postgres;Password=<password>;Database=postgres" dotnet test IyuFramework.slnx
```

The SQL Server tests (`Iyu.DataQuery.SqlServer`) run when `IYU_TEST_SQLSERVER` holds the connection string of a login that may create
databases and logins; they too create their own and drop them:

```bash
docker run -d --name iyu-test-sql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD=<password> -p 127.0.0.1:1433:1433 mcr.microsoft.com/mssql/server:2022-latest
IYU_TEST_SQLSERVER="Server=127.0.0.1;User Id=sa;Password=<password>;TrustServerCertificate=True" dotnet test IyuFramework.slnx
```

Without them those tests are skipped, except under CI (`CI` set), where a missing server fails them.

## Status

Version **0.66.0**. Unit and integration tests run against every project on each
build, and warnings are errors. The OData/GraphQL runtime, identity, attachments, chat, and
scheduled-report modules are all in place and consumed in production.

Known gaps, in rough priority order:

- `Iyu.Report` is new and validated against an anonymized template fixture covering the
  structural complexity DocuChef exposes (merged-cell headers, variable-row tables,
  free-text blocks, multi-sheet duplication) — it has not yet been validated against a
  production template.
- `Iyu.DocConvert` is new. `GotenbergDocumentConverter` is covered by unit tests against a
  stubbed HTTP handler (request shape, content-type mapping, error surfacing); it has not yet
  been round-tripped against a live Gotenberg instance in this repo's own test suite.
- `Iyu.FileServer.Azure` is covered up to the Azure SDK's door: its options, the two ways to
  authenticate, registration and the container address are tested, and no test talks to a storage
  service — the gateway tests use a fake and the local filesystem backend. Backend-specific failure
  modes, and a managed identity's role assignment, are therefore not caught here.
- Resumable (chunked) upload is **not** supported. A GB-scale upload that drops
  restarts from zero. Adding it means a resumable protocol plus session state,
  which the gateway deliberately does not have today.
- The gateway has no request-timeout or minimum-data-rate policy of its own, so
  a slow but legitimate upload is subject to the host's slow-POST defences
  (Kestrel's `MinRequestBodyDataRate`, 240 bytes/second by default).
