# Iyu.AI.IronHive

The model provider for Iyu.AI over IronProw and IronHive: any OpenAI-compatible model service the host names, with the host's own address, key and model, and FluxGuard on requests and answers when the host turns it on. `UseIronHiveEndpoint<TSource>()` reads an endpoint the host stores (address, key, model) when each call is made, so one entered at run time takes effect on the next call.

```
dotnet add package Iyu.AI.IronHive
```

**Documentation:** [Connecting a model (`Iyu.AI`)](https://github.com/iyulab/iyu-framework-v5#connecting-a-model-iyuai) in the repository README.

`Iyu.AI.IronHive` is versioned on the `Iyu.AI` line, separate from the other `Iyu.*` packages of [iyu-framework-v5](https://github.com/iyulab/iyu-framework-v5); its [changelog](https://github.com/iyulab/iyu-framework-v5/blob/main/src/Iyu.AI/CHANGELOG.md) is shipped in this package. MIT licensed.
