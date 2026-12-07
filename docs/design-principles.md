# Design principles

The anchor of iyu-framework-v5. Deliberately short and deliberately stable: the implementation moves freely,
but changing this document changes what the project *is*.

Anything not fixed here is an open implementation decision, made when the code forces the question and not
before.

---

## 1. What stays the same belongs here; what follows the model belongs to the generator

A generated application has two kinds of code. The part that depends on the model — entity classes, the
context's mappings, the registration of each entity set — is written by
[mdd](https://github.com/iyulab/mdd-booster) from an M3L model. The part that is the same whatever the model
looks like — the entity base class, the context base, the generic controllers, the OData and GraphQL wiring,
identity, the error responses — lives here, once.

Consequences:

- A mechanism every model would need is built here as an extension point, not generated per model. A feature
  that only makes sense for one model's shape belongs in the model or the application, not here.
- Nothing here assumes which application consumes it, or what its domain is. Public names, examples and
  documentation stay domain-neutral; an application's words never become this library's API.

## 2. It depends on nothing in the stack, and it is the one place that says how the parts meet

No package of this repository references M3L, mdd or Schemorph. Code flows the other way: mdd emits code that
compiles against these packages. Being the runtime that code executes on makes this repository the one part
of the stack that has to know the whole of it, so the guidance on putting the parts together is written here
and nowhere else.

Consequences:

- Generated code names these types by their simple names and never spells out this library's namespaces. The
  application declares them once — [Namespaces a consumer needs](../README.md#namespaces-a-consumer-needs) —
  so a missing one is an ordinary `CS0246` fixed in the application's `GlobalUsings.cs`, not in the generator.
- Which generator release needs which runtime release is stated here
  ([Which `mdd` release needs which `Iyu.*` release](../README.md#which-mdd-release-needs-which-iyu-release)),
  because only the runtime can say what its own releases contain.

## 3. One entry point; every module is opt-in and costs nothing when absent

`AddIyuMainServer` wires the data surface. Everything else — identity, the file gateway, chat, reports,
document conversion, notifications, boards, learning from confirmed records — is a separate package and a
separate call. A surface a host does not serve is not referenced: GraphQL lives in its own package, so a host
that serves only OData carries no GraphQL dependency; the SQL Server error names are a package a PostgreSQL
host never references.

Consequences:

- A module does not reach into another module's package to work. Where two meet (a board catalog read from
  the host's OData model), the bridge is its own package.
- Modules that are useful outside a generated application — `Iyu.Lowline`, `Iyu.Notifications`,
  `Iyu.UBoard` — depend on nothing else here and assume no storage technology: they define ports, and an
  `*.EntityFrameworkCore` package fills them over the application's own tables. Because they depend on
  nothing else here, each is versioned on its own line.

## 4. Refuse loudly and early, never succeed silently

A wrong result that looks like a right one costs more than a failure: the failure is found the first time,
the wrong result when someone finally notices what is missing. So the library prefers, in this order: refusing
to start, refusing the request with a stated reason, and only then doing the work.

Consequences:

- A configuration that cannot work is refused when the host starts, naming what to fix — for example, the
  notification stores refuse a table row type whose mapped members do not match what they filter by, and a
  target table that names an event no module declared.
- A request that would store nothing is refused rather than reported as done
  ([What a `PATCH` can store](../README.md#what-a-patch-can-store)). Failures answer with a stable code a
  client can branch on ([Error responses](../README.md#error-responses)).
- What a host has protected can be checked rather than assumed: the authorization surface report lists every
  entity and operation with the policy attached, so a test can pin that nothing was left unprotected
  ([Checking that nothing was left unprotected](../README.md#checking-that-nothing-was-left-unprotected)).

## 5. What is stored and what is read are separate types

Each entity is a pair: a write type mapped to its table, holding only stored fields, and a read type mapped to
a view, holding those fields plus lookups, roll-ups and computed values
([Read/Write pair model](../README.md#readwrite-pair-model)). A derived value is therefore never written by
accident, and the read surface can grow without widening what a write accepts.

## 6. One version line for the shared packages; every release says what it touched

The packages that generated code compiles against share one version, so an application raises one number.
Because a shared number moves even when a given package did not, every release entry opens with the packages
it actually affected, and states its own breaking changes with what to do about them
([Upgrading](../README.md#upgrading)).
