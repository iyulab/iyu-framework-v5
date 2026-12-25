# Changelog — Iyu.DocumentQuery

`Iyu.DocumentQuery` and its index adapters (`Iyu.DocumentQuery.FluxIndex`) are versioned on their own line, separate from the other
`Iyu.*` packages. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

## [0.4.0] - 2026-12-25

### Added

- **`FluxIndexDocumentQueryOptions.RefillOnModelChange`** — a change of embedding model without the right to make tables. The reconcile
  pass empties the index and fills it again from the documents, in the tables it has. Before, with `AutoMigrate = false`, every pass was
  skipped and search stayed closed until the schema's owner had made a table named after the model. The new model must have the dimension
  of the table. Off by default.

### Changed

- `Iyu.DocumentQuery.FluxIndex` depends on FluxIndex 0.117.1 (was 0.114.0). **With `AutoMigrate` on, the index's tables are looked for and
  made in the first schema of the connection's `search_path` alone** (🔇 no build-time signal). Before, a table of the same name in a later
  schema was used. When yours are in a later schema, name that schema first or set `AutoMigrate = false`; otherwise the index starts empty,
  and the next reconcile pass embeds every document again.

## [0.3.1] - 2026-12-23

### Changed

- `Iyu.DocumentQuery.FluxIndex` depends on FluxIndex 0.114.0 (was 0.113.0). Its tables may now live in a schema other than `public`.
- The README says what a change of embedding model needs when `AutoMigrate` is off.

## [0.3.0] - 2026-12-18

### Added

- **The reconcile pass removes what the index still holds of a document that is gone or not in use** (🔇 no build-time signal) — one
  whose delete failed, or that was deleted past the application. Before, its passages stayed until `DeleteAsync(id)`; search never returned
  them. `DocumentReconcileResult.Removed` counts them, and one that could not be removed counts in `Failed`. `IDocumentSource.GetAsync`
  has to answer for every document it is asked about: one it leaves out is taken for deleted. Documents that something else wrote to the
  same store are left alone.

### Changed

- **Breaking** (index adapters): `IDocumentIndex` has `GetDocumentIdsAsync`, the ids of the documents the index holds. An adapter of
  your own adds the method.
- `DocumentReconcileResult` has a new trailing parameter, `Removed`: code that deconstructs it must be rebuilt with one more variable.
- `Iyu.DocumentQuery.FluxIndex` depends on FluxIndex 0.113.0 (was 0.112.0). It creates its tables on the caller's own connection, so the
  index no longer makes the first calls on a new database wait for each other.

## [0.2.0] - 2026-12-17

### Changed

- **Breaking** (index adapters): `IDocumentIndex` has `SwitchModelAsync`, and `IndexState` has `ModelChanged` (made by
  `IndexState.OtherModel(reason)`). An adapter of your own adds the method; one whose store cannot move to another embedding model
  throws from it and keeps reporting `IndexState.Closed`.
- Changing the embedding model no longer leaves search closed until someone rebuilds the index by hand. The next reconcile pass moves
  the index to the configured model: every stored passage is embedded again beside the old vectors, the new ones become the searched set
  in one step, and the old ones are removed. Search stays closed and the index refuses saves until then; a move that does not finish
  keeps the old vectors and is continued by the next pass. `DocumentReconcileResult.Reembedded` counts the passages embedded again.
- `Iyu.DocumentQuery.FluxIndex` depends on FluxIndex 0.112.0 (was 0.111.0), which keeps one embedding space per model.

## [0.1.0] - 2026-12-15

### Added

- `Iyu.DocumentQuery`: evidence from an application's own documents, limited to what the caller may see. The application supplies its
  documents through `IDocumentSource` (list the ids in use, read documents by id); `AddIyuDocumentQuery<TSource>()` registers
  `DocumentQueryService`:
  - `SyncAsync(id)` after a document's save has committed, `DeleteAsync(id)` after its delete — the index follows; a failure leaves the
    document saved and only its evidence late.
  - `ReconcileAsync()` compares every document in use with the index and writes again the ones that differ; a background worker runs it
    once after the host has started and then every `ReconcileInterval` (10 minutes by default), one process at a time.
  - `SearchAsync(question, scopes)` searches only the given scopes (an empty list searches nothing and embeds nothing) and returns
    `DocumentCitation`s read from the documents as they are now: a passage whose document is gone, not in use, out of scope or changed
    since it was indexed is not returned.
  - Every passage carries a stamp of its document's title, scope, content and the chunker's version, so a change to any of them indexes
    the document again.
  - The default chunker starts a passage at a Markdown heading or at a line matching `Chunking.HeadingPatterns`, and cuts a passage longer
    than `Chunking.MaxLength` (600) at sentence ends. Replace `IDocumentChunker` to split differently.
  - `MinScore` (none by default — the index's own default applies) and `QueryText` (an instruction around the question) are options; the
    package ships no per-model values.
  - Without an index adapter the host does not start, and the message names what is missing.
- `Iyu.DocumentQuery.FluxIndex`: the index on FluxIndex with its PostgreSQL store. Its connection pool is separate from the application's
  and small (2 by default); search closes, with a logged reason, when pgvector is older than 0.8 or when the stored vectors were made by a
  different embedding model than the one configured.
