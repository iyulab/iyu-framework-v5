# Iyu.AI

One model connection for a host and every AI feature in it: options, a start-up check, the host's IChatClient registered once with its output limit, reasoning effort and time limit, empty and truncated answers turned into an exception that names the call's purpose, and a scripted client for tests. A second, named connection (`AddIyuAI("external", …)`) sits beside the default one with its own policy. Depends only on the Microsoft.Extensions.AI abstractions; a provider package supplies the model service.

```
dotnet add package Iyu.AI
```

**Documentation:** [Connecting a model (`Iyu.AI`)](https://github.com/iyulab/iyu-framework-v5#connecting-a-model-iyuai) in the repository README.

`Iyu.AI` is versioned on its own line, separate from the other `Iyu.*` packages of [iyu-framework-v5](https://github.com/iyulab/iyu-framework-v5); its [changelog](https://github.com/iyulab/iyu-framework-v5/blob/main/src/Iyu.AI/CHANGELOG.md) is shipped in this package. MIT licensed.
