# Choosing the optional modules

Which module fits something an application needs, when it does not fit, and what it asks of the host. Read it when you
plan a feature, and again when you find the application growing its own version of one of these. How each module is wired
is in the [README](../README.md); its limits are in [limitations.md](limitations.md).

## Start from the application, not from the list

A module earns its place when the application already shows the need: people ask for it, it is on the plan, or a
hand-written version exists and keeps growing. Without one of those, leave it out. A module nobody uses is one more package
to upgrade.

Then ask three questions, in this order:

1. **Does the second column describe your need?** It names what the application looks like when the module fits.
2. **Does the third column describe you instead?** Then the module is the wrong tool, however close the name sounds.
3. **Can the host give it what it asks for?** See [What a module asks of the host](#what-a-module-asks-of-the-host).

## Which module for which need

| Module | It fits when | It does not fit when |
|---|---|---|
| [`Iyu.Lowline`](../README.md#learning-from-confirmed-records-iyulowline) — suggests values for a form's fields from the records people confirmed | people enter the same choices again and again, and the right one depends on the other fields; or you fill in «the last value used» by hand-written lookup and people often correct it | a rule decides the value (a price formula, a contract term) — write the rule. The field is a measurement. Hardly anyone confirms records in that form, so there is nothing to learn from |
| [`Iyu.UBoard`](../README.md#keeping-boards-and-their-history-iyuuboard) — boards people build and publish, by hand or by talking to an assistant | each site, team or role wants its own dashboard, and every change to one is a development request today | one fixed screen with agreed figures — build the page. Links and widgets arranged on a home page |
| [`Iyu.Notifications`](../README.md#telling-people-what-happened-iyunotifications) — events, recipients, an inbox, a record of who was not reached | several features each write their own notice table or decide recipients on their own; requests must be closed by someone | the application already has one place that does all of this and it holds up. One e-mail from one screen |
| [`Iyu.BulkImport`](../README.md#importing-tables-people-fill-in-iyubulkimport) — tables people fill in, checked, fixed, committed and reverted | people upload spreadsheets, some rows are wrong, and someone must fix them or undo an upload | a one-time migration a developer runs. Machine-to-machine feeds |
| [`Iyu.DataQuery`](../README.md#questions-about-data-iyudataquery) — questions in words, answered from the data the caller may see | people ask questions no screen answers, and the figures are in PostgreSQL or SQL Server | the data is in another database: there is no executor for one. The same ten questions every week — build the report |
| [`Iyu.DocumentQuery`](../README.md#evidence-from-documents-iyudocumentquery) — passages from the application's own documents, as evidence | people look for the rule or the manual page, access differs per document, and an answer must cite its source | the documents are files in a folder and a vault-ai chatbot over that folder is enough (below) |
| [`Iyu.AI.Conversations`](../README.md#conversations-with-an-ai-iyuaiconversations) — a person's conversations with an AI, kept and private | people talk to an AI inside the application, or an operator must be able to read what was asked, what was answered and from what. The answering part may be your own engine | a single «summarise this» button: call the model through `Iyu.AI` |
| [`Iyu.AI`](../README.md#connecting-a-model-iyuai) — the host's one model connection, with limits and refusals read the same way | any feature calls a model, including your own code. Take it before the second such feature | the application calls no model |
| [`Iyu.VaultAI`](../README.md#scheduled-reports-iyuvaultai) — scheduled reports and folder chatbots | the site runs a vault-ai server | there is no vault-ai server, or data may not leave the application for one |
| [`Iyu.Report`](../README.md#document-templates-iyureport) — fills Office templates | people keep the form as a workbook and change its look themselves | the page itself is what gets printed |
| [`Iyu.DocConvert`](../README.md#document-conversion-iyudocconvert) — Office documents to PDF | a document must leave as PDF | no Gotenberg instance can run beside the application |
| [`Iyu.FileServer`](../README.md#file-gateway-iyufileserver) — a token-gated file gateway | files belong to records and only some people may open them | public static files |

## What a module asks of the host

Every module here runs on .NET 10 or later, and those that serve routes in an ASP.NET Core application. Beyond that they differ:

| Module | Needs | Storage |
|---|---|---|
| `Iyu.Lowline` | the values of a saved record, read by one hook per form | two ports, or `.EntityFrameworkCore` over your tables |
| `Iyu.UBoard` | your rule for who may see and edit a board; OData sets to read | one port, or `.EntityFrameworkCore` |
| `Iyu.Notifications` | who the users and roles are | ports, or `.EntityFrameworkCore` |
| `Iyu.BulkImport` | what a row means and how it is written, one class per target | ports, or `.EntityFrameworkCore` |
| `Iyu.AI.Conversations` | an engine that answers | a port, or `.EntityFrameworkCore` |
| `Iyu.DataQuery` | a model, a read role and views registered for questions | PostgreSQL or SQL Server |
| `Iyu.DocumentQuery` | an embedding model, and your document table read through one class | PostgreSQL with pgvector 0.8 or later |
| `Iyu.AI` | an OpenAI-compatible service (`.IronHive`) or your own `IChatClient` | none |

### A host that does not use `AddIyuMainServer`

An application built on another data layer can take these modules one at a time. None of the packages in the table above
references `Iyu.MainServer`. One adapter does — `Iyu.UBoard.MainServer`, which lists what a board can read from
the host's OData model. Such a host leaves it out and describes its own sets through `IBoardSourceCatalog`.

- **Without Entity Framework**, implement the module's storage ports. For `Iyu.Lowline` there are two: the engine's
  `ILowlineStore`, and `ILowlineRecordIndex`. A store written for the engine alone — `Lowline.Sqlite` is one — supplies only
  the first; the second is two methods, listing the scopes and the ids of a scope.
- **Routes ask for a signed-in caller.** Name a policy that carries your application's authentication scheme, or a signed-in person
  is answered `401`.
- **Do not wrap a module in a layer of your own** that repeats its options. The wrapper has to follow every release, and what
  it leaves out is not reachable.

## Taking one in

1. **One need, one screen.** Take the form or the list where people complain most, and take it all the way to the page.
2. **Put the model connection first** when the feature uses one. `UseScripted` answers without a model service, so the feature can be
   built and tested before the service is chosen.
3. **Take versions that were released together.** Several modules have a version line of their own and some adapters carry
   the shared one — [Upgrading](../README.md#upgrading) lists them. A module and its adapters go up in one change.
4. **Remove what it replaces in the same change.** Two inboxes, or two sets of suggestions, are worse than either.
5. **Decide beforehand what would show it was worth it**, and look after some weeks: how often a suggestion is taken as it is, boards
   made without a developer, uploads fixed without a developer. If it is not used, take it out.

Two of these are written out step by step from a generated application:
[a dashboard people build by talking and read by asking](recipes/dashboard-page.md) and
[questions about the application's data, kept as conversations](recipes/ask-your-data.md).

When a module nearly fits and one missing thing keeps you from it, open an issue that says what you tried to do. That is more
use than a second implementation.
