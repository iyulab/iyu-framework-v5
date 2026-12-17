# Board chat sample

A host that serves dummy sales data over OData, keeps the boards people build from it, and lets an assistant — any OpenAI-compatible
model — build them from a conversation. It is thin on purpose: the data model is `model/tables.m3l.md`, the entities, context and
controllers are generated from it (`Entities_gen`, `Server_gen`), and everything else comes from libraries — `Iyu.MainServer` (OData at
`/$data`), `Iyu.UBoard` (boards at `/uboard/boards`, the source catalog at `/uboard/catalog`, one assistant turn at
`/uboard/boards/{id}/turn` — and `/uboard/boards/{id}/published/turn` for a reader — the **screen** that manages them at `/uboard/ui`,
and the **reader's page** of a board at `/uboard/ui/view/{id}`). `Program.cs` only switches those on. What the sample writes itself is what
any application has in its own form (`SamplePages.cs`): a start page that says who you are, and a page of the application that frames a
published board. The assistant is `Iyu.UBoard.IronHive`: the loop and the model service behind it are
[IronHive.Agent](https://github.com/iyulab/ironhive-agent) and [IronProw](https://github.com/iyulab/iron-prow), and the tools that check,
save and read as the signed-in person run in the screen the library serves.

**This is a sample, not a template for production.** The sign-in is a stand-in: a request is made by the user named in the
`X-Sample-User` header, else by the one the start page put in a cookie (`/as/{user}`), else by `analyst`. `finance` may read the protected columns (an order's `Margin`, a customer's
`Email`); `analyst` may not, and the assistant is told so. Who may make and change boards is `SampleBoardAccess` in `SampleUsers.cs`:
`analyst` and `finance` may; anyone else signed in (say, `viewer`) may read what a board publishes and ask the assistant about it, and a `reviewer` also sees the draft. A `partner` may open only the boards
whose id starts with `shared-`, and the board list holds only those.

## Run it

You need .NET 10. The library builds its screen with Node 22.12 or later (a build without Node still runs; the screen's routes then say
so with a 503).

```
dotnet run --urls http://127.0.0.1:5188
```

and open `http://127.0.0.1:5188/`. The start page has the two ways of using a board, each as the person it is for:

- **Build by talking** — as the analyst, the board's editing screen: ask the assistant for a chart, a filter or a change; each saved
  change is a revision; publish one when it is ready.
- **Read and ask** — as a viewer, the reader's page: the published board, and a panel that answers questions about it from the values
  on the screen and the data the viewer may read. It changes nothing. Change the board's *Status* above the tiles and ask again: the
  answer follows what is shown, and the earlier answer says it was for the earlier choice.
- **Inside an application page** — the same reader's page in an `<iframe>` of a page of this host (`/app/sales`).

The screen's words follow the browser's language (Korean or English). `/uboard/ui` lists the boards the person may open, with a
new-board button when they may make one; *Be someone else* on the start page switches the person.

The database is `boardchat.db` next to the build output, or the file named by `--Database <path>`; the first time it is created it is
filled with dummy orders (about 640 over twelve months, five regions, twelve products, sixty customers) and one board,
`boards/sales-overview.json`, saved and published as the analyst (`--SampleBoard false` leaves it out). Delete the file to start over.

## The model

The assistant's model is named in configuration, which `Program.cs` reads and hands to the host's model connection (`AddIyuAI(…).UseIronHive(…)`, which the assistant uses; the libraries read none
itself); without it the host still runs, the screen has no chat, the turn route is not there, and `GET /uboard/access` says
`assistant: false`:

```
Model__BaseUrl=https://your-service.example/v1   # any OpenAI-compatible service; https, or http on this machine
Model__ApiKey=...
Model__Name=the-model-to-use
Model__MaxOutputTokens=4096                      # optional: the most a reply may take
```

The host asks the model not to think before it answers (IronHive's `ReasoningEffort.None`, which it turns into the switches a
service understands): a model that reasons first spends the reply's tokens on it, and a long think can pass the time a gateway in
front of the service will wait.

The key, the model, the limits and the instructions are the host's: a request from the screen carries the conversation and the
screen's tools (each saying whether it edits), and nothing else — a field it does not take is turned away. The host writes the
instructions from the board language's rules for what the person may do, and gives the model the board as the host keeps it, as a
message of its own. The route turns away another site, anything that is not JSON, a body over
1 MiB and a tool that is not a plain name; a board the person may not view is not there, and a person who may view a board but not
edit it is answered by an assistant that is offered none of the screen's editing tools.

## The browser run

`src/Iyu.UBoard/web/e2e/run.mjs` drives the screen in a real browser against this host, with a scripted model service standing in for the
model: it builds the sample, starts it, and walks a board from nothing to published, then a reader, a person who may only read, and the
page's Content-Security-Policy (a violation fails it). It needs Chrome, Chromium or Edge (`CHROME_PATH` names one) and prints
`E2E-OK steps=N`.

## What is generated, and how

`model/mdd.json` and `model/tables.m3l.md` are the input of [mdd-booster](https://github.com/iyulab/mdd-booster):

```
mdd build model
```

writes the two `_gen` folders. An order's read type is a view over the names it points to (region, customer, product). The generated
SQL creates it for a real database; this sample uses SQLite, whose `EnsureCreated` makes tables only, so `SampleData.cs` creates that
one view itself.

The board tables come from the library (`UseIyuBoardTables()` on the context's options), so the generated context needs no board
code.
