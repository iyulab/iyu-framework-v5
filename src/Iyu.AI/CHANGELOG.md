# Changelog — Iyu.AI

All notable changes to this package are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## How to read a release here

**`Iyu.AI` is versioned on its own line.** It does not reference `Iyu.Core`, Entity Framework Core or `Iyu.MainServer`, so a
change to those packages does not move this version, and a release of this package does not move theirs. The other `Iyu.*`
packages share one number among themselves (see the repository's `CHANGELOG.md`). `Iyu.AI.IronHive` ships on this same line,
so one release moves both, and this changelog describes them both.

## [Unreleased]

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
