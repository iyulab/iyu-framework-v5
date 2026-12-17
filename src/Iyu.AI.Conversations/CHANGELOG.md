# Changelog — Iyu.AI.Conversations

`Iyu.AI.Conversations` and its adapters (`Iyu.AI.Conversations.EntityFrameworkCore`, `Iyu.AI.Conversations.DataQuery`) are versioned on their own line, separate from the
other `Iyu.*` packages. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added

- `Iyu.AI.Conversations.DataQuery`: `AddDataQueryEngine()` answers conversations from the application's data through `Iyu.DataQuery`. The
  answer's `kind` is `data-query`, and its `data` holds the rows, the period and what to ask next. The statement is in the turn's diagnostics only.
- `RewriteFollowUps()`: a question that leans on the ones before it is made to stand on its own before the engine is asked. The engine is
  given it as `ConversationQuestion.ReadAs`, the page as the turn's `readAs`. `AddDataQueryEngine()` turns it on.

### Changed

- **Breaking**: `IConversationTurnRow` has `ReadAs` (nullable text, as long as a question may be). The turns' table needs the column; the
  host does not start without it.

## [0.1.0] - 2026-12-18

### Added

- `Iyu.AI.Conversations`: a person's conversations with an AI. `AddIyuAIConversations()` registers the layer and
  `MapIyuAIConversations()` its routes: list (with a search in titles), open, delete, ask, stop.
  - A question is answered by one `IConversationEngine`: `AddChatEngine()` talks through the host's `Iyu.AI` connection, `AddEngine<T>()`
    names one of your own. Its answer is text, a structured part a page shows by its `Kind`, and diagnostics that are stored and never
    given to the person who asked.
  - The answer is a stream of server-sent events: `stage`, `delta`, and one last `answer` or `error` with the turn as it is stored.
  - The page makes the ids, so the same turn sent again is followed or told as it ended, not answered twice.
  - A turn runs apart from the request that asked it and always ends: completed, stopped (with the text so far) or failed.
  - A conversation is its owner's: someone else's and a deleted one answer 404 like one that never was.
- `Iyu.AI.Conversations.EntityFrameworkCore`: the store over two tables of the application's own `DbContext`
  (`IConversationRow`, `IConversationTurnRow`), checked when the host starts. Deleted conversations are removed after `KeepDeleted`.
