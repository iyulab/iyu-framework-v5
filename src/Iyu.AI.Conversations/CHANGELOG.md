# Changelog — Iyu.AI.Conversations

`Iyu.AI.Conversations` and its adapters (`Iyu.AI.Conversations.EntityFrameworkCore`, `Iyu.AI.Conversations.DataQuery`, `Iyu.AI.Conversations.DocumentQuery`) are versioned on their own line, separate from the
other `Iyu.*` packages. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

## [0.4.0] - 2026-12-20

### Changed

- `Iyu.AI.Conversations.DocumentQuery`: an answer that does not keep to its passages — it cites none, or holds a number they do not —
  is written once more, with the reason, before it is withheld. One more model call for such a turn;
  `DocumentQueryEngineOptions.AnswerRewrites = 0` withholds at once as before.
- A `403` for a request from another site and a `415` for a body that is not JSON are Problem Details with a `code` too
  (`cross_site`, `not_json`); they had no body.

## [0.3.0] - 2026-12-18

### Added

- `Iyu.AI.Conversations.DocumentQuery`: `AddDocumentQueryEngine(o => …)` answers conversations from the application's documents through
  `Iyu.DocumentQuery`, within the scopes `Scopes` gives the person who asked. The answer's `kind` is `document-query`, and its `data`
  holds the passages and which of them the answer cites. An answer that cites none, cites one it was not given or holds a number its
  passages do not is withheld as `unverified`.

- `SelectEngineByModel(o => …)`: a selector that asks a model which engine answers, from what the application says each engine
  answers. The model is sent the question and those descriptions only; a reply that names no engine, a model that cannot be asked and
  one that takes longer than `Timeout` go to `ModelEngineSelectorOptions.Otherwise`. The host does not start unless every engine is
  described and `Otherwise` is one of them.

## [0.2.0] - 2026-12-18

### Added

- `Iyu.AI.Conversations.DataQuery`: `AddDataQueryEngine()` answers conversations from the application's data through `Iyu.DataQuery`. The
  answer's `kind` is `data-query`, and its `data` holds the rows, the period and what to ask next. The statement is in the turn's diagnostics only.
- `RewriteFollowUps()`: a question that leans on the ones before it is made to stand on its own before the engine is asked. The engine is
  given it as `ConversationQuestion.ReadAs`, the page as the turn's `readAs`. `AddDataQueryEngine()` turns it on.
- Ratings: `PUT` and `DELETE /{id}/turns/{turnId}/rating`. The person who asked says `good` or `bad` of an answer, with a reason if
  they like, once the turn has ended; one rating a turn. A turn carries `rating` and `ratingReason`.
- An operator's view: `GET /operator/turns` (every owner's turns, by time, owner, engine, state, outcome and rating) and
  `GET /operator/turns/{turnId}` (one turn with its answer and its diagnostics). They are mapped only when
  `ConversationsOptions.OperatorPolicy` names the policy that opens them.
- Several engines in one host: `SelectEngine(question => name)` or `SelectEngine<T>()` (`IConversationEngineSelector`) says which
  answers each question. A host with more than one engine and no selector does not start, nor does one with two engines under one name.
  The engine that talks gives its model only the turns it answered itself; `ChatEngineOptions.IncludeOtherEngines` gives it the others' too.

### Changed

- **Breaking**: `IConversationTurnRow` has `Rating` (nullable text, at most 8 characters) and `RatingReason` (nullable text, as long as
  `MaxRatingReasonLength`, 1000 unless changed). The turns' table needs the two columns; the host does not start without them. A host
  that opens the operator's routes wants an index over the turns' `AskedAt` as well.
- **Breaking**: `IConversationStore` has `RateAsync`, `LogAsync` and `FindLogEntryAsync`. A store of your own implements them; the
  Entity Framework one does.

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
