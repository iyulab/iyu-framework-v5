# Iyu.DocumentQuery

Evidence from an application's own documents, limited to what the caller may see: documents are split into passages and kept in an index that follows the application's document table, a search runs only over the caller's scopes, and every passage it returns is checked against the document as it is now — still in use, still in scope, unchanged — before it is given as a citation. The application supplies the documents through one port; an index adapter (Iyu.DocumentQuery.FluxIndex) supplies the index.

```
dotnet add package Iyu.DocumentQuery
```

**Documentation:** [Evidence from documents (`Iyu.DocumentQuery`)](https://github.com/iyulab/iyu-framework-v5#evidence-from-documents-iyudocumentquery) in the repository README.

`Iyu.DocumentQuery` is versioned on a line of its own, separate from the other `Iyu.*` packages of [iyu-framework-v5](https://github.com/iyulab/iyu-framework-v5); its [changelog](https://github.com/iyulab/iyu-framework-v5/blob/main/src/Iyu.DocumentQuery/CHANGELOG.md) is shipped in this package. MIT licensed.
