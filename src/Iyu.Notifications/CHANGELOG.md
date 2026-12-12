# Changelog — Iyu.Notifications

All notable changes to this package are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## How to read a release here

**`Iyu.Notifications` is versioned on its own line.** It does not reference `Iyu.Core`, Entity Framework Core or
`Iyu.MainServer`, so a change to those packages does not move this version, and a release of this package does not
move theirs. The other `Iyu.*` packages share one number among themselves (see the repository's `CHANGELOG.md`).
`Iyu.Notifications.EntityFrameworkCore` binds to Entity Framework Core and ships on that shared line; it depends on a
minimum version of this package, which its own release notes state.

## [Unreleased]

## [0.4.0] - 2026-12-12

### Added

- **The people of one occurrence.** `RaiseAsync(eventKey, payload, correlation, people)` carries groups of people by name —
  `["approver"] = [the step's approver]` — and a target of the new kind `NotificationTargetKinds.Occurrence` in the
  administrators' table chooses a group by its name. The table still decides who hears of an event; the code that raises it
  says who is in the group this time. Inactive users are left out, as a role leaves them out; a group of only inactive people
  is recorded as `NoActiveRecipient`. The kind is answered by this package before any application resolver.
- **An occurrence is told once while it stands.** Raised again with the same correlation, an occurrence is not written for a
  recipient who already has an item of it that is not withdrawn — read or handled, it stands — and is not delivered again.
  `NotificationRaiseResult.AlreadyStanding` names those recipients; `Recipients` names only the ones written now, and
  `Reached` is true when either is not empty. To tell people anew, withdraw the occurrence and raise it again. A raise with no
  correlation is written every time, as before. A notice is still cleaned up by its creation time, so a standing notice is
  told again once per retention.
- **Withdrawing only who left an occurrence.** `WithdrawAsync(eventKey, correlation, except)` keeps the items of the
  recipients in `except` — pass the people the latest raise reached, and only a replaced approver's item is withdrawn.

### Changed

- **Breaking for an inbox implementation:** `INotificationInbox.AddAsync` returns the items it wrote and skips a standing
  occurrence's recipients; `INotificationInbox.WithdrawAsync` takes the recipients to keep. A caller of
  `RaiseAsync` that passed a cancellation token by position as the fourth argument names it (`cancellationToken:`).
- Microsoft.Extensions.\* references move from 10.0.14 to 10.0.16.

## [0.3.0] - 2026-12-08

### Added

- **The record of an event that reached nobody keeps the payload.** `UnreachedNotification.Payload` is what the raise attached,
  unchanged, so the record says which occurrence reached nobody and not only which event. It is never logged.

## [0.2.0] - 2026-12-07

### Added

- **Withdrawing an occurrence that no longer holds.** `RaiseAsync` takes a `correlation` — what names the occurrence, opaque to
  this package — and `WithdrawAsync(eventKey, correlation)` marks that occurrence's items withdrawn (`NotificationItem.WithdrawnAt`)
  and returns how many. The items stay as the record of what each person was told; a withdrawn action request is not open
  (`IsOpenActionRequest`, `OpenActionRequestsOnly`), handling it answers `NotificationHandleResult.Withdrawn`, and the clean-up
  removes it by the time it was withdrawn.
- **Switching an event off.** `INotificationTargetSource.IsEnabledAsync(eventKey)`: a switched-off event writes no inbox item and
  no unreached record — that record is for what nobody set up — and `NotificationRaiseResult.Disabled` says so. Its targets stay.

### Changed — breaking

- **`RaiseAsync(eventKey, payload, correlation, cancellationToken)`.** A call that passed a cancellation token third no longer
  compiles: name it (`cancellationToken: ct`).
- **`NotificationItem` has two more positional members** (`Correlation`, `WithdrawnAt`), **`INotificationInbox` has
  `WithdrawAsync`** and **`INotificationTargetSource` has `IsEnabledAsync`.** An application that implements a port itself adds
  the member; a target source with no switch answers `true`.

## [0.1.0] - 2026-11-22

### Added

- **First release.** Host-neutral notification routing for an application that has to tell the right people when something
  happens:
  - **Events are declared in code**, each with a key, a name and a kind — a *notice* informs and is only read; an *action
    request* is closed by being *handled*. Raising an event that was not declared is refused.
  - **Recipients come from a table the administrators edit.** A target is a kind and a value. `user` and `role` are resolved
    from the host's accounts through `INotificationIdentityDirectory`; any other kind (a department, a device) is resolved by
    an `INotificationTargetResolver` the application registers, which answers before the package's own.
  - **An inbox per recipient** with read and handled state (`INotificationInbox`), and a record of events nobody could be
    reached for (`INotificationUnreachedLog`). Nothing is dropped silently: an event with no targets, a target kind nobody
    resolves, or targets that resolve to no active user is recorded and returned to the caller.
  - **Clean-up only when asked for.** `InboxRetention` defaults to none (keep everything). A notice is removed by its creation
    time and a handled request by the time it was handled; an action request nobody has handled is never removed.
  - **The host does not start** if an event is declared twice or with a blank or too long key or name, if a port is not
    registered, or if the target table names an event nothing declares.
  - **Delivery is an extension point** (`INotificationDelivery`), called only after the inbox write; a delivery that fails is
    logged and never undoes the item. No mail or push implementation ships in this package.
  - **Payloads are opaque.** What the caller attaches is stored and returned unchanged.
