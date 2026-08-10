# Plan: stable Master↔Child row linking for the P&L/Order history view

> Status: approved, implementation starting. Written 2026-08-04 after live debugging on the local Runtime
> instance and on LaptopMK (`Cryptomanager-Runtime`, 192.168.178.24) against the real CoinTech02 account.

## Problem

`CopyController.MergeAndSort` (P&L/Order history reconciliation view) joins `MasterTrade` and `CopyTrade` rows
by `MasterTrade.ExchangeOrderId == CopyTrade.MasterOrderId` - an exact string match. In practice this
frequently fails to match a real Master trade to its real Child trade, so the user sees two (or three)
separate rows - one with Master data and an empty Child side, one with Child data and an empty Master side -
instead of the one row they'd expect, making it impossible to compare Master qty vs Child qty at a glance.

Confirmed live (LaptopMK, CopyGroup 1, CoinTech02 → Copy02, 2026-08-04):

- **1000PEPEUSDT** - two `MasterTrade` rows one minute apart for the same real position (`Id 334` real fill,
  `Id 335` a redundant `reconcile-autorecovery` re-announcement - see the separate `MasterTradeTracker` fix
  already shipped for the duplicate-row/zero-price-PnL bug). The real Child fill (3700 qty) landed under a
  disconnected `BOOTSTRAP-...` `CopyTrade` row that neither MasterTrade row's `ExchangeOrderId` matches.
- **ADAUSDT** (04:17 UTC) - the real Master fill (`8f46d2d0-...`) and the automated recovery sweep
  (`reconcile-autorecovery|...`) both declined to copy ("waiting for a better price" / "already synced"). The
  position was actually copied moments later via the manual Sync button, which writes its own
  `CPY-00000001-MS...` id (see `CopyOrderIds.BuildManual`) - again disconnected from the real Master order id.

Root cause: **four independent code paths** can create or update a `CopyTrade` row for what is, from a
trading perspective, the same real Master position, and only two of them ever populate `MasterOrderId` with
the real Master `ExchangeOrderId`:

| # | Code path | `MasterOrderId` today |
|---|---|---|
| 1 | `CopyTradeExecutor.HandleEntryFilledAsync` (`CopyTradeExecutor.cs:99`) | real `evt.ExchangeOrderId` (correct - or the synthetic `reconcile-autorecovery\|...` id when the triggering event was itself synthetic) |
| 2 | `CopyTradeExecutor.HandleEntryOrderPlacedAsync` (`CopyTradeExecutor.cs:760`) | real `evt.ExchangeOrderId` (correct, Limit-entry pending path) |
| 3 | `CopyTradeExecutor.SyncChildToMasterAsync` (`CopyTradeExecutor.cs:1368`) | `CopyOrderIds.BuildManual(...)` → `CPY-...` - **no link to any Master order** |
| 4 | `PositionReconciliationService`'s untracked-position bootstrap (`PositionReconciliationService.cs:299`) | `BOOTSTRAP-...` - **no link to any Master order** |

`MasterOrderId` is also load-bearing for each path's own idempotency (`UNIQUE (CopyLinkId, MasterOrderId)`,
duplicate-event/duplicate-race guards) - it must keep doing exactly what it does today. This plan does **not**
touch that column or its semantics; it adds a second, purpose-built link alongside it.

A ClientOrderId passed to the exchange at Child order-placement time was considered and rejected: the
ambiguity here is never about which *exchange* order something was - it's about which *internal* `MasterTrade`
row a given `CopyTrade` row belongs to, decided entirely by our own bookkeeping before any exchange call
happens (paths 3 and 4 don't even place a *new* order in the case that matters - they're reacting to a
position that already exists).

## Design

Add a new nullable FK column, `CopyTrade.MasterTradeId → MasterTrade.Id`, and populate it at all four
creation/update sites above by looking up **the currently-open `MasterTrade` row for
`(CopyGroupId, Symbol, PositionSide)`** - creating one if genuinely none exists yet (same fallback the
bootstrap path already has today, just linked instead of orphaned). This is the same lookup pattern already
added to `MasterTradeTracker.HandleEntryFilledAsync` for the duplicate-row fix, reused here for the Child
side.

`CopyController.MergeAndSort` switches its join from the string comparison to `MasterTrade.Id ==
CopyTrade.MasterTradeId` - a real FK equality, immune to which of the four paths happened to be the one that
actually placed the real order.

### Schema

```csharp
// CopyTrade.cs
public int? MasterTradeId { get; set; }
public MasterTrade? MasterTrade { get; set; }
```

Migration: `AddCopyTradeMasterTradeId` (nullable, no backfill of historical rows attempted - the old string
join stays in place as a fallback for rows created before this ships, see Rollout).

### Code changes

1. **`MasterTrade` lookup helper** - a small shared method (`CopyTradeExecutor` and
   `PositionReconciliationService` both need it): `FindOrCreateOpenMasterTradeAsync(groupId, symbol,
   positionSide, fallbackPrice, fallbackQty, ct)` → returns the open `MasterTrade.Id` for that key, creating a
   best-effort row (Status=Open, EntryPrice=fallbackPrice) if none exists - mirrors what the bootstrap path
   already does today for its own `MasterQty`/`MasterEntryPrice` fields, just centralized and reused.
2. `CopyTradeExecutor.HandleEntryFilledAsync` / `HandleEntryOrderPlacedAsync` - call the helper when creating
   a new `CopyTrade`, set `MasterTradeId`. `MasterOrderId` unchanged.
3. `CopyTradeExecutor.SyncChildToMasterAsync` - same, at its `new CopyTrade { ... }` site.
4. `PositionReconciliationService`'s bootstrap - same; since it already fetches `sample` (the Master
   `SharedPosition`) right there, this becomes an actual link instead of an orphan by construction.
5. `CopyController.MergeAndSort` - join key becomes `MasterTrade.Id == CopyTrade.MasterTradeId`. Keep the old
   `ExchangeOrderId == MasterOrderId` match as a fallback *only* for rows where `MasterTradeId` is null (pre-
   migration history), so old data doesn't regress to "always unmatched."

### Tests

- `CopyTradeExecutorTests`: each of the three `CopyTradeExecutor` creation sites sets `MasterTradeId` to the
  correct open `MasterTrade.Id`; a second call for the same open position reuses the same `MasterTradeId`
  rather than creating a second `MasterTrade`.
- `PositionReconciliationServiceTests` (bootstrap): bootstrapped `CopyTrade` gets a real `MasterTradeId`
  instead of being orphaned.
- `CopyReconciliationTests` (`MergeAndSort`): a `CopyTrade` linked via `MasterTradeId` but with an unrelated
  `MasterOrderId` string still merges into one row with its `MasterTrade`; a legacy pre-migration row (no
  `MasterTradeId`, matching `MasterOrderId`) still merges via the fallback.

## Rollout

1. Implement + migration + tests against the **local Runtime** database first (this machine).
2. **LaptopMK is a separate, live, real-money instance. Do not run the migration there before a full database
   backup of `Cryptomanager-Runtime` exists and is verified.** Redeploying LaptopMK's server (this fix plus
   the earlier `MasterTradeTracker` fixes, all still only in this repo) is its own explicit, separate step -
   not part of this plan's implementation phase.
3. No data cleanup of historical unmatched rows is planned as part of this change - `MasterTradeId` is
   forward-only; old unmatched rows stay unmatched (acceptable, same posture as the earlier P&L cleanup which
   only touched already-identified bad rows).
