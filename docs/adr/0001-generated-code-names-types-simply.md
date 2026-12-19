# ADR-0001: Generated code names this library's types simply, and the application says where they are

- **Status:** Accepted
- **Date:** 2026-08

## Context

[mdd](https://github.com/iyulab/mdd-booster) writes C# that compiles against these packages: entities derive from a base class here,
the registration calls methods here. Written with full names (`global::Iyu.Core.Entities.IyuEntity`), that code always
compiles — and the generator then holds this library's layout as text inside its templates. Moving a type between
namespaces here would break every application until a new generator was released, and a host could not put a base class of
its own in the same place.

## Decision

**Generated code uses simple type names. The application resolves them once, in its `GlobalUsings.cs`,** with the lines
the README publishes under [Namespaces a consumer needs](../../README.md#namespaces-a-consumer-needs).

A `using` line written by the generator is the same knowledge in another form, so that is not done either.

## Consequences

- A namespace here can change with one line in each application and no generator release.
- An application that has not added the lines fails to compile with `CS0246`. That is the intended signal, and its fix is in
  the application.
- The lines are a contract, so a test compiles code of the generated shape against the section as published. The section
  cannot fall behind the packages unnoticed.
- The cost is a step a new application has to take before its first build.

## Alternatives considered

- **Keep the full names.** Rejected: it needs no step from anybody, and couples two release trains through text.
- **Let the generator emit the `using` lines.** Rejected: the same coupling, less visibly.
- **Ship the lines inside a package as build-time global usings.** Not chosen: names would enter every file of an application
  that references the package, generated or not, without the application having said so.
