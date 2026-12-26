# Changelog — Iyu.AI

All notable changes to this package are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## How to read a release here

**`Iyu.AI` is versioned on its own line.** It does not reference `Iyu.Core`, Entity Framework Core or `Iyu.MainServer`, so a
change to those packages does not move this version, and a release of this package does not move theirs. The other `Iyu.*`
packages share one number among themselves (see the repository's `CHANGELOG.md`). `Iyu.AI.IronHive` ships on this same line,
so one release moves both, and this changelog describes them both.

## [Unreleased]

### Changed

- `Iyu.AI.IronHive` needs `IronProw.Core`, `IronProw.IronHive` and `IronProw.FluxGuard` 0.25.10 (was 0.25.7). An application that also
  uses `Iyu.UBoard.IronHive` takes both packages from the releases made together: they share exact dependency versions.

## [0.4.2] - 2026-12-26

### Changed

- `Iyu.AI.IronHive` needs IronProw 0.25.7.

## [0.4.1] - 2026-12-23

### Changed

- `Iyu.AI` needs `Microsoft.Extensions.AI.Abstractions` 11.1.0 and `Iyu.AI.IronHive` needs IronProw 0.25.6.

## [0.4.0] - 2026-12-18

### Breaking

- `Iyu.AI.IronHive`: the guard belongs to the connection, not to its provider. `IronHiveModelOptions.UseGuard`,
  `IronHiveEndpointOptions.UseGuard` and their `Guard` property are gone; `UseGuard` is called on the builder. Migration:
  `.UseIronHive(m => { …; m.UseGuard(g => …); })` becomes `.UseIronHive(m => { … }).UseGuard(g => …)`, and
  `.UseIronHiveEndpoint<T>(e => e.UseGuard())` becomes `.UseIronHiveEndpoint<T>().UseGuard()`. The settings (`IronHiveGuardOptions`)
  and the refusal (`blocked`) are the same. On a connection whose endpoint is read for each call, the guard now judges before the
  endpoint is read, so a refused request is `blocked` even when no endpoint is set.

### Added

- `Iyu.AI.IronHive`: `IyuAIBuilder.UseGuard(…)` guards any connection — `UseScripted` and `UseClient` included — so a host that runs
  or tests with no model service refuses what it would refuse with one, the same way.
- `IyuAIBuilder.Wrap(name, …)` puts a client of the host's own in front of the provider, whichever it is, inside the connection's
  policy and time limit. A scripted model behind it still sees the call's purpose.

## [0.3.1] - 2026-12-17

### Changed

- `Iyu.AI.IronHive` depends on IronProw 0.25.1 (was 0.25.0), which takes the IronHive providers 0.85.0, so a host can use
  IronHive.Agent 0.93 or later beside it without NU1608. With it, a sampling value, reasoning effort or response format the model
  refuses with a 400 is left out and logged as a warning instead of failing the call.

## [0.3.0] - 2026-12-15

### Added

- Named connections: `AddIyuAI(name, …)` registers a further connection beside the host's own, with its own policy and provider,
  under `IyuAI.KeyFor(name)`. Neither stands in for the other; the unkeyed `IChatClient` stays the host's own connection. A named
  connection with no provider stops the host, and the message names the connection. `IyuAIBuilder.Name` and `IyuAIBuilder.Key`
  let a provider package configure its options under the connection's name.
- `AIAnswerException.NotConfigured` (`not_configured`) — the connection had no model service to reach; nothing was sent.
- `Iyu.AI.IronHive`: `UseIronHiveEndpoint<TSource>()` — a provider whose endpoint (an IronProw preset, address, key, model) is read
  from the host's `IIronHiveEndpointSource` on every call, so what an administrator enters takes effect on the next call without
  a restart. An unchanged endpoint reuses its gateway. An endpoint the preset refuses, or an address that is neither https nor
  http on this machine or on a host in `AllowHttpHosts`, is refused as `not_configured` before anything is sent.
  `IronHiveEndpointOptions.Check` and `ProbeAsync` apply the same rule for a settings page.

### Changed

- `UseIronHive` configures `IronHiveModelOptions` under the connection's name. The host's own connection keeps the default name,
  so `services.AddOptions<IronHiveModelOptions>().Bind(section)` binds it as before; for a named connection, bind
  `AddOptions<IronHiveModelOptions>(name)`.

## [0.2.0] - 2026-12-13

### Added

- `IronHiveModelOptions.UseGuard` — FluxGuard on every request before it leaves and every answer before it returns (the
  Standard preset, in-process rules), with its input scope (`ExceptSystemMessages` for an application that writes its system
  prompt alone), fail mode, flagged action and further settings. A streamed answer is held until the whole of it has been
  judged unless the host chooses `StreamingOutput = AfterDelivery`. A refusal is `AIAnswerException` `blocked`, carrying the
  call's purpose; what the guard matched stays on the inner exception, never in the message.

### Changed

- `Iyu.AI.IronHive` now depends on IronProw 0.25.0 (was 0.21.1) and on `IronProw.FluxGuard` 0.25.0.

## [0.1.0] - 2026-12-13

### Added

- `Iyu.AI` — `AddIyuAI`: the host's one model connection, an `IChatClient` registered under `IyuAI.ServiceKey` (and as the
  unkeyed `IChatClient` when the host has none of its own). Every call runs under `IyuAIOptions` — `MaxOutputTokens`,
  `ReasoningEffort` (default `None`) and `Timeout` — where it does not say otherwise. An answer with no text and no tool call,
  one that stopped at the output limit, and one past the time limit are `AIAnswerException` `empty`, `truncated` and
  `timed_out`, carrying the purpose the call was marked with (`ChatOptions.WithPurpose`) and never the address or the
  conversation; the mark is taken off before the call reaches the model service. `UseScripted` answers by script for tests;
  `UseClient` names any other provider. The host does not start without a provider.
- `Iyu.AI.IronHive` — `UseIronHive`: the provider over IronProw and IronHive for any OpenAI-compatible service, the address
  required to be https or http on this machine, IronProw kept on a container of its own.
