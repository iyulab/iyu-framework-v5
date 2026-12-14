# Iyu.DataQuery

Questions about an application's data answered from what the caller may see: a guard for the read-only SQL a model writes (one statement, registered views only, an allow-list of functions, a reason code for every refusal), a check that every number, date and code in an answer comes from the result, the code block taken out of a model's reply, and the flow that joins them over the host's Iyu.AI model connection and an engine adapter's read-only executor.

```
dotnet add package Iyu.DataQuery
```

**Documentation:** [Questions about data (`Iyu.DataQuery`)](https://github.com/iyulab/iyu-framework-v5#questions-about-data-iyudataquery) in the repository README.

`Iyu.DataQuery` is versioned on its own line, separate from the other `Iyu.*` packages of [iyu-framework-v5](https://github.com/iyulab/iyu-framework-v5); its [changelog](https://github.com/iyulab/iyu-framework-v5/blob/main/src/Iyu.DataQuery/CHANGELOG.md) is shipped in this package. MIT licensed.
