# ADR-0002: The database, not the reading of a statement, is the boundary for SQL a model writes

- **Status:** Accepted
- **Date:** 2026-12

## Context

`Iyu.DataQuery` answers a question by running SQL that a model wrote. That SQL is untrusted input: the question, or text
stored in the data, can steer it. A check that reads the statement and lets good ones through has to be right about every
construct of the engine's language, including the ones added later, and a single miss gives away every table the
application's own connection can read.

## Decision

**What a statement can reach is decided by the role it runs as.** The executor opens a connection of its own with a read role
that holds a privilege on the registered views and on no other relation: not its own, not `PUBLIC`'s, not on a column. The
views filter rows to the caller's scope and are security barriers. Before each run the executor measures this on that
connection and refuses to run when it does not hold. It never falls back to the application's connection.

The caller's scope is written by the application's connection, into a table keyed by the read connection's process id, and
read by the views with their owner's privileges.

The guard that reads the statement stays, as a second line. Its first use is telling a slip the model can correct from a
reach for something it may not have.

## Consequences

- A statement the guard misread can still read only registered views, and in them only the caller's rows.
- What may be read is a list of views. A table nobody thought of is out of reach by default.
- An application has to write views and keep a second credential. Without the credential nothing runs.
- Each database engine needs an adapter that can give the same guarantee. PostgreSQL is the only one so far.
- The check costs a round trip on every run. A privilege granted by mistake is found at the next question instead of never.

## Alternatives considered

- **Rely on the guard.** Rejected for the reason in the context.
- **List the tables to protect.** Rejected: a table left off the list, or misspelled on it, passes in silence.
- **Hand the scope over with `set_config`.** Rejected: the statement can call it too, and change its own scope.
