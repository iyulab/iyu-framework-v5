# Iyu.DocumentQuery.FluxIndex

The FluxIndex index for Iyu.DocumentQuery, on FluxIndex's PostgreSQL (pgvector) store: a connection pool of its own and small, search filtered by the caller's scopes on the server, search closed — with a logged reason — when pgvector is too old for filtered search, and a change of embedding model carried out by the next reconcile, which embeds every passage again beside the old vectors and switches to them in one step.

```
dotnet add package Iyu.DocumentQuery.FluxIndex
```

**Documentation:** [Evidence from documents (`Iyu.DocumentQuery`)](https://github.com/iyulab/iyu-framework-v5#evidence-from-documents-iyudocumentquery) in the repository README.

`Iyu.DocumentQuery.FluxIndex` is versioned on the `Iyu.DocumentQuery` line, separate from the other `Iyu.*` packages of [iyu-framework-v5](https://github.com/iyulab/iyu-framework-v5); its [changelog](https://github.com/iyulab/iyu-framework-v5/blob/main/src/Iyu.DocumentQuery/CHANGELOG.md) is shipped in this package. MIT licensed.
