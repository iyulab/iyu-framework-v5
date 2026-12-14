# Iyu.DataQuery.PostgreSql

The PostgreSQL executor for Iyu.DataQuery: a statement a model wrote runs on a connection of its own read role, which can read only the registered views, in a read-only transaction with a time limit, with the caller's scope where the views read it and the statement cannot reach it. The role's bounds are checked on every run, and every failure has a code.

```
dotnet add package Iyu.DataQuery.PostgreSql
```

**Documentation:** [Questions about data (`Iyu.DataQuery`)](https://github.com/iyulab/iyu-framework-v5#questions-about-data-iyudataquery) in the repository README.

`Iyu.DataQuery.PostgreSql` is versioned on the `Iyu.DataQuery` line, separate from the other `Iyu.*` packages of [iyu-framework-v5](https://github.com/iyulab/iyu-framework-v5); its [changelog](https://github.com/iyulab/iyu-framework-v5/blob/main/src/Iyu.DataQuery/CHANGELOG.md) is shipped in this package. MIT licensed.
