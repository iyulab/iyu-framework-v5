# Iyu.DataQuery.SqlServer

The SQL Server guard and executor for Iyu.DataQuery: a statement a model wrote is read with Microsoft's T-SQL parser, then runs on a connection of its own that has become a read user for good - a user that can read only the registered views - with a time limit, with the caller's scope where the views read it and the statement cannot reach it. The user's bounds are checked on every run, and every failure has a code.

```
dotnet add package Iyu.DataQuery.SqlServer
```

**Documentation:** [Questions about data (`Iyu.DataQuery`)](https://github.com/iyulab/iyu-framework-v5#questions-about-data-iyudataquery) in the repository README.

`Iyu.DataQuery.SqlServer` is versioned on the `Iyu.DataQuery` line, separate from the other `Iyu.*` packages of [iyu-framework-v5](https://github.com/iyulab/iyu-framework-v5); its [changelog](https://github.com/iyulab/iyu-framework-v5/blob/main/src/Iyu.DataQuery/CHANGELOG.md) is shipped in this package. MIT licensed.
