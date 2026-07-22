# Copytrading — Open Items, Known Gaps & Improvement Ideas

Consolidated from the US-2/US-3/US-4 implementation sessions. Not blocking, but worth tracking so
these don't get lost. Grouped by area; each item notes where it came from and why it matters.

## 🟢 Bug — resolved: futures position tracker never re-polled once the websocket connected

Found running `CryptoManager.Net.Copytrading.LiveTests` against real Bybit testnet: a TP/SL set on the
Master took 2-3+ minutes (sometimes longer) to show up as `MasterTpSet`/`MasterSlSet` in the journal.
Root cause, confirmed by decompiling `CryptoExchange.Net`: `SdkMasterEventSource.StartAsync` passed a
bare `new FuturesUserDataTrackerConfig()` to `CreateUserFuturesDataTracker`, whose default
`PositionConfig` sets `PollIntervalConnected = TimeSpan.Zero`. `UserDataItemTracker.GetNextPollDelay()`
returns `null` (no further poll, ever) once connected if that interval is zero — so after the one
poll-at-start, the position tracker relies **entirely** on websocket pushes. Bybit's websocket does not
push a dedicated update for a TP/SL-only amendment (`SetTradingStopAsync`) — only some *other*,
unrelated position-changing event (e.g. the eventual close) forces a fresh push that happens to carry
the by-then-stale TP/SL along with it. **Fixed**: `SdkMasterEventSource.BuildFuturesTrackerConfig()` now
explicitly sets `PositionConfig.PollIntervalConnected = 30s`, matching `PollIntervalDisconnected`'s own
default, restoring real periodic reconciliation regardless of connection state. Confirmed fixed live
(poll cadence visible in logs every ~30s post-fix, vs. never before). **Residual, see next section**:
even with healthy 30s polling (confirmed via HTTP 200 responses every ~30s), `MasterTpSet` still
sometimes never appears within several minutes — but a live diagnostic (see below) ruled out Bybit-side
propagation lag as the cause. There's a second, separate bug still open.

## 🔴 Bug — NOT resolved: position tracker's poll doesn't detect a TP/SL-only change even though the data is available

With the poll-interval fix above confirmed active (position-list polled every ~30s throughout), the
`MasterTpSet` journal entry still failed to appear within a 150s/6-poll window in two separate live runs
(one from a genuinely clean, flat starting state). Added a direct diagnostic to
`CopytradingLiveTests.cs`: immediately after `SetTradingStopAsync` succeeds, poll Bybit's REST position
endpoint *directly* (bypassing `MasterTrackerService`'s tracker entirely, via a plain `ExchangeRestClient`
call) — this reflected the new TP/SL in **0.4 seconds**. So the data is available on Bybit's side
essentially immediately; **the bug is inside the tracker's own poll → diff → publish pipeline**
(`CryptoExchange.Net.Trackers.UserData.ItemTrackers.PositionTracker`, part of the third-party
`CryptoExchange.Net` package, not this codebase) — it polls successfully (HTTP 200 every cycle,
confirmed in logs) but never detects/publishes the change. Not yet root-caused further — would need
either attaching a real debugger to the tracker's `HandleUpdateAsync`/`Update()`/`GetKey()` methods, or
a targeted upstream bug report, since decompiled source review alone didn't surface an obvious defect.
Not blocking day-to-day usage as badly as it first appeared: the underlying entry-copy and exit-copy
paths both work correctly and promptly (order-fill detection via the *orders* tracker, not the
*position* tracker, is unaffected) — only TP/SL-only amendments (with no accompanying quantity change)
are impacted.

## 🟢 Bug — resolved: Bybit futures closes were always misclassified as new entries

Found while investigating why a Master position close never appeared to propagate to the Child.
`MasterOrderClassifier.ClassifyFuturesOrder` classified `EntryFilled` vs. `ExitFilled` purely from
`order.IsCloseOrder == true`. Confirmed by decompiling the entire `Bybit.Net` assembly (searched for
every reference): **Bybit's shared-API adapter never sets `SharedFuturesOrder.IsCloseOrder` anywhere** —
it's always `null`. So `order.IsCloseOrder == true` was always `false` for Bybit, meaning every real
close (a reduce-only Sell filling against an existing long) was classified as a brand new `EntryFilled`,
never `ExitFilled` — `CopyEngineService`/`CopyTradeExecutor` would try to *open* a new Child position
instead of closing the existing one. **Fixed**: added `order.ReduceOnly == true` as a fallback signal
in `ClassifyFuturesOrder` — a reduce-only order can, by definition, never open a new position from flat,
so it's an unambiguous "this is an exit" signal on any exchange that populates it (confirmed: Bybit does,
via `BybitOrder.ReduceOnly` → `SharedFuturesOrder.ReduceOnly` in `GetFuturesOrderAsync`). Confirmed fixed
live: after the fix, a Master close order was correctly classified and journaled as `ExitFilled` for the
first time (previously always `EntryFilled`), and `CopyTradeExecutor.HandleExitFilledAsync` correctly
attempted the matching Child-side close. New regression test:
`ClassifyFuturesOrder_ReduceOnlyWithNullIsCloseOrder_ProducesExitFilled`.

## 🟢 Bug — resolved: Child futures close order was never reduce-only, so it could flip the position short

Observed twice during live testing (including once from a genuinely clean, flat starting state, ruling
out "leftover positions from earlier runs" as the cause): after the classifier fix above correctly
triggered an auto-copied exit, the Child account ended up **short** instead of flat. Root cause:
**`IChildTradingClient.PlaceMarketOrderAsync` had no `reduceOnly` parameter at all**, and
`CopyTradeExecutor.HandleExitFilledAsync` never set one when placing the Child's closing order —
`SdkChildTradingClient` built the `PlaceFuturesOrderRequest` without `ReduceOnly`, so it defaulted to
`null`/not-reduce-only. A plain (non-reduce-only) market Sell for `trade.ChildQty` doesn't get
clamped/rejected by the exchange if that quantity is even slightly more than what's actually held (e.g.
from a redelivered event or a quantity-tracking drift) — it just keeps selling straight through zero
into a short position. **Fixed**: added a `reduceOnly` parameter to
`IChildTradingClient.PlaceMarketOrderAsync` (and `SdkChildTradingClient`'s `PlaceFuturesOrderRequest`
construction); `CopyTradeExecutor.HandleExitFilledAsync` now passes `reduceOnly: true` for the exit
close, `HandleEntryFilledAsync` passes `reduceOnly: false` for the entry open. Ignored for Spot (no
leverage/position concept there). `FakeChildTradingClient`'s signature updated to match; existing tests
unaffected (the fake doesn't simulate exchange-side clamping). **Confirmed fixed live**: a subsequent run
hit the exact same duplicate-`ExitFilled`-delivery scenario that previously caused the short-flip (visible
in the logs as a second `CopyEngine ... failed processing event ExitFilled/...` at shutdown) and the
Child ended up flat, not short — `reduceOnly: true` correctly protected against the duplicate.

Along the way, also found and fixed a **test-only** bug in `CopytradingLiveTests.cs`'s own cleanup
helpers: `SharedPosition.PositionSize` is an **unsigned magnitude** (confirmed against real data — the
short position still reported `PositionSize` as positive), with direction carried separately in
`PositionSide`. `TryCloseLeftoverPositionAsync`/`GetOpenPositionAsync` assumed sign-encodes-direction,
computed the wrong close side, and got rejected by Bybit ("reduce-only order has same side with current
position") — fixed to use `PositionSide` instead.

## ✅ Verified end-to-end against a real trade

After the SettleAsset fix (below), a live Bybit Futures SOL/USDT long on the Master account was:
tracked (`MasterEntryFilled`, 12.9 SOL @ 77.14), copied to the Child (`Copied`, filled @ 77.13,
−0.013% slippage journaled), and the Master's TP/SL being set was independently tracked too
(`MasterTpSet`/`MasterSlSet` via the futures position-diff path). First real confirmation that the
full US-3 → US-4 pipeline works end-to-end, not just against the fake-exchange integration tests.

## 🟢 Bug — resolved: spurious TpSet/SlSet at Price=0 on session start

Found from the raw journal data of the trade above: `MasterTpSet`/`MasterSlSet` fired ~30s *before*
the entry even filled, with `Price: 0` and `PositionSize: 0` in the raw snapshot. Cause: Bybit
reports `TakeProfitPrice`/`StopLossPrice` as `0` (not `null`) on the very first, flat position
snapshot after a tracking session starts — `ClassifyPositionDiff`'s `null`-only check
(`oldPrice == null`) treated that `0` as "a real price was just set." **Fixed**: added
`MasterOrderClassifier.NormalizePrice` (treats `<= 0` the same as "not set") applied to both sides of
the diff before comparing. Two regression tests added
(`ClassifyPositionDiff_InitialFlatPositionWithZeroTpSl_ProducesNoEvents`,
`ClassifyPositionDiff_TakeProfitValueToZero_ProducesTpCancelled`). Low real-world impact today (just
journal noise, since TP/SL sync to Children isn't built yet — US-6), but would have caused a garbage
Price=0 Child TP/SL order attempt once US-6 lands, so worth having caught now.

## 🟢 Bug — resolved (took two attempts)

- **Master tracking sessions for Bybit Futures (`PerpetualLinear`) groups failed to start.** Root
  cause chain:
  1. `MasterTrackerService.StartSessionAsync` was retrying forever with only a bare
     `"Failed to start ... will retry"` log line — `SdkMasterEventSource.StartAsync` discarded the
     SDK's actual `CallResult.Error`, so there was no way to see *why*. **Fixed**:
     `IMasterEventSource.StartAsync` now returns `(bool Success, string? Error)`, surfaced in full in
     the warning log.
  2. That surfaced the real error: `InvalidParameter: 'SettleAsset': Either the Symbol request
     parameter or the SettleAsset exchange parameter is required.` — Bybit's V5 API requires either a
     specific symbol or a settlement-currency filter (`SettleAsset`) when listing futures
     orders/positions/symbols without a symbol filter, which is exactly what the tracker does on
     startup (and what `VolumeCalculator`'s live symbol-rules fetch does too).
  3. **First fix attempt didn't work**: passed `new ExchangeParameters(new ExchangeParameter(exchange,
     "SettleAsset", "USDT"))` as the per-call `exchangeParameters` argument to
     `CreateUserFuturesDataTracker`/`GetFuturesSymbolsAsync`. Restarting produced the *exact same*
     error. Root cause of *that*: decompiling `CryptoClients.Net.ExchangeTrackerFactory` showed its
     Bybit branch of `CreateUserFuturesDataTracker(exchange, tradeMode, userIdentifier, credentials,
     config, environment, exchangeParameters)` **never forwards `exchangeParameters` to
     `Bybit.CreateUserFuturesDataTracker(...)` at all** — only Bitget/HTX's branches use it (for their
     own differently-named parameters). `BybitTrackerFactory.CreateUserFuturesDataTracker` (in
     `Bybit.Net.dll`) doesn't even have an `exchangeParameters` parameter in its signature. The
     per-call plumbing this repo built in `SdkMasterEventSource`/`SdkChildTradingClient` was correct
     in spirit but silently a no-op for Bybit specifically.
  4. **Actual fix**: `CryptoExchange.Net.SharedApis.ExchangeParameters` has a process-wide static
     fallback (`ExchangeParameters.SetStaticParameter(exchange, key, value)` /
     `ExchangeParameters.ResetStaticParameters()`) — `HasValue`/`GetValue`'s static overloads always
     check this global list when no per-call value is found, independent of whether any given
     exchange's tracker factory bothers to forward a per-call `ExchangeParameters` instance. Added
     `ExchangeParameters.SetStaticParameter("Bybit", "SettleAsset", "USDT")` once at startup in
     `Program.cs` (right after `AddCryptoClients`). This is what actually fixes Bybit; the per-call
     `ExchangeParameters` additions in `SdkMasterEventSource`/`SdkChildTradingClient` were left in
     place as harmless, possibly-useful-for-other-exchanges belt-and-suspenders, but are *not* what
     makes Bybit work.

  **New limitation introduced by the fix**: the `"USDT"` settle asset is a single global default —
  there's no per-group/per-exchange settle-asset selection anywhere in the schema/UI (v1 only exposes
  "Futures" as a single `PerpetualLinear` choice). A Master or Child trading **USDC-margined**
  perpetuals on Bybit will silently only see/trade the USDT-margined market. If USDC-margined support
  is ever needed, `SetStaticParameter` would need to become a per-request `ExchangeParameters`
  decision instead (which in turn would require CryptoClients.Net's Bybit factory branch to actually
  forward it — currently a dead parameter there, see point 3 above).

  **Lesson for next time**: when a `CryptoClients.Net`/`CryptoExchange.Net` SDK call takes an
  `ExchangeParameters?` argument and passing one per-call doesn't fix a validation error, check
  whether the specific exchange's factory method in `CryptoClients.Net.ExchangeTrackerFactory` (or
  the equivalent REST client factory) actually forwards it before assuming the parameter name/value
  is wrong — several exchange branches silently drop it.

## US-3 — MasterTrackerService

- **Spot entry-price bootstrap gap (accepted, but still a real limitation).** A spot position bought
  *before* tracking started (group activated late, or a service restart happens mid-position) has no
  known entry price — `MasterOrderClassifier` can't classify any TP/SL trigger order for that symbol
  until the master's *next* fresh entry. No REST-based bootstrap was built. Consider a
  `GetSpotOpenOrdersAsync`/recent-fills lookup on session start if this turns out to matter in
  practice.
- **`ProcessedMasterEvents` has no retention/cleanup.** Grows forever, one row per classified event.
  Not a practical problem yet (bounded by real trading volume), but no job exists to prune old rows.
- **`MasterTradingMode` is restricted to `Spot`/`PerpetualLinear` only** in the API/UI validation
  (`ApiErrors.UnsupportedTradingMode`). `DeliveryLinear` and inverse-contract variants are accepted
  by the DB column (it's the raw SDK enum) but rejected at the controller. Revisit if inverse/delivery
  futures support is ever needed.
- **`SharedFuturesOrder.IsCloseOrder == null` is treated as "not a close"** (→ `EntryFilled`).
  Documented caveat: an exchange integration that never populates this field on a genuine reduce-only
  close would misclassify it as a new entry. No better native signal exists in the shared SDK model.
- **The `"MKO-"` ClientOrderId prefix filter is speculative.** Nothing in this repo (or any known
  external system) actually produces `MKO-`-prefixed orders — it's filtered defensively per the
  original spec but has never been validated against a real "bot framework."
- **`MasterOrderClassifier` only handles full fills** (`SharedOrderStatus.Filled`) — there is no
  `PartiallyFilled` handling at all. This is the root cause of the US-4 aggregation-window
  simplification below; if partial-fill tracking is ever wanted, it needs to be added here first (a
  US-3-scoped change, not US-4).

## US-4 — CopyEngineService

- **Copy-rules (`MinProfitRatePct`, `MinProfitAmount`, `MaxSlPct`, `TrailingSlPct`) are stored on
  `CopyLink` but never evaluated.** US-4 only implements volume rounding + quote-mismatch checks
  (`VolumeCalculator`). The actual rule-evaluation engine (`RuleEvaluator`, `RuleCode` enum,
  Force-Copy path) is explicitly US-5 scope per the docs and has not been started. Right now every
  enabled link with `Factor > 0` copies unconditionally regardless of its configured rules.
- **Aggregation window is cosmetic only.** Because `MasterOrderClassifier` can't report partial
  fills (see above), the "5s aggregation window" from the architecture doc couldn't be built as
  literally specified. It currently only tags a journal entry `IsFollowupBuildout: true`/`false` —
  zero effect on order placement, quantity, or idempotency. If real partial-fill aggregation is
  wanted later, both `MasterOrderClassifier` (US-3) and this bookkeeping need to be redesigned
  together.
- **No `CopyTrade.RealizedPnl` column.** Realized PnL and entry/exit slippage are only ever written
  into `CopyJournalEntry.MessageJson` (JSON blob), not a queryable column. Chosen deliberately to
  keep US-4 schema-neutral, but flagged at the time: a future "open/closed trades with live PnL"
  dashboard (US-7) will need to either recompute unrealized PnL from `ChildEntryPrice` + current
  price, or parse journal JSON for realized PnL history — awkward for a sortable/paged UI table. A
  one-line model change + migration would fix this if it becomes a real pain point.
- **Fill-price poll bound (5 attempts × 500ms ≈ 2.5s) is an arbitrary default**, not validated
  against any real exchange's typical market-order fill latency. Configurable via
  `Copytrading:FillPollAttempts`/`Copytrading:FillPollDelayMs`, but the defaults themselves are a
  guess.
- **Daily-limit counts *all* `CopyTrade` rows in the last 24h, including `Rejected` ones** (not just
  executed/`Copied`). Deliberate simplification (confirmed with the user) — a link generating lots of
  rejects still trips the safety brake, which was judged acceptable. Revisit if that turns out to be
  too aggressive in practice (e.g. a link with a persistently-too-small factor pausing the whole
  group after 50 harmless rejects).
- **TP/SL child-order cleanup on exit is best-effort only.** `CopyTradeExecutor.HandleExitFilledAsync`
  cancels `ChildTpOrderId`/`ChildSlOrderId` defensively (swallows errors) but nothing in US-4 ever
  *sets* those fields in the first place — full TP/SL sync to children is US-6, not started.
- **Sequential (not parallel) link fan-out within a single event.** `CopyEngineService.ProcessEventAsync`
  processes each enabled link one at a time, not via `Task.WhenAll`. Chosen for v1
  simplicity/determinism/testability; adds latency proportional to `(number of links) ×
  (fill-poll time)` per event. Each link already runs in its own DI scope, so parallelizing later is
  low-risk if this latency becomes a problem.
- **No `/Copy/trades` read endpoints exist yet** (`GET /Copy/trades`, force-copy, manual close) —
  useful for manually inspecting US-4's behavior via the UI/API, but explicitly scoped to US-2/US-7
  in the architecture doc and not built here. Right now the only way to inspect `CopyTrade` rows is a
  direct DB query.
- **`VolumeCalculator`'s cache-expiry-after-TTL path is untested.** Cache-hit (no refetch within TTL)
  and independent-cache-keys behavior are covered by tests; actual expiry after the TTL elapses is
  not (would need either a real time delay or a clock abstraction — skipped for time).
- **Live-exchange executor coverage now exists, but is narrow.** `CryptoManager.Net.Copytrading.LiveTests`
  (new project, see its own section below) exercises real order placement against Bybit testnet, but
  only the single-link, single-symbol, 1x-factor, full-fill happy path. The fake-exchange integration
  tests (`FakeChildTradingClient`/`FakeExchangeState`) remain the only coverage for multi-link
  fan-out, rejects, restart-idempotency, and the daily-limit brake.

## `CryptoManager.Net.Copytrading.LiveTests` — new live-exchange integration test

Added `CryptoManager.Net.Copytrading.LiveTests` (mirrors `CryptoManager.Net.Bybit.LiveTests`'s
`[Explicit]` + env-var-credential pattern), a single test
(`CopytradingLiveTests.FullLifecycle_EntryCopiedTpSlTrackedExitCopied`) that runs the real
`MasterTrackerService` + `CopyEngineService` (via a hand-built `ServiceCollection`, not
`Program.cs`/ASP.NET host, backed by an InMemory `TrackerContext`) against two real Bybit testnet
accounts ("Test01" = Master, "Test02" = Child):

1. Opens a ~100 USDT SOLUSDT long on Master (`SharedQuantity.Quote(100m)`), polls until the
   `CopyTrade` reaches `Copied`, and confirms a real matching position appears on Child.
2. Sets TP 10% / SL 5% on Master via `BybitRestClient.V5Api.Trading.SetTradingStopAsync` (Bybit-native
   call — no shared-API equivalent exists), then polls for `MasterTpSet`/`MasterSlSet` journal entries.
   **Deliberately does not assert propagation to Child** — TP/SL sync to children is US-6, unbuilt.
3. Closes the Master position (reduce-only Market sell for `CopyTrade.MasterQty`), polls until the
   `CopyTrade` reaches `Closed`, and confirms Child's position is actually flat on the exchange.

Requires `BYBIT_API_KEY_MASTER`/`BYBIT_API_SECRET_MASTER`/`BYBIT_API_KEY_CHILD`/
`BYBIT_API_SECRET_CHILD` env vars; `[Explicit]`, so it never runs in CI or a normal `dotnet test`.
Has a precondition check (fails `Inconclusive` if either account already has an open SOLUSDT
position) and a `finally` block that best-effort force-closes any leftover position on both accounts
if an assertion fails mid-run — but a *prior* failed run could still leave a position open, so check
manually if this test ever fails. Not yet actually run against real credentials (no testnet keys were
available in this session) — compiles and is correctly skipped as `[Explicit]` under a credential-less
`dotnet test`, but the real-exchange path itself is unverified.

## Cross-cutting / pre-existing repo notes (not caused by this work, but discovered along the way)

- **`ExchangeSymbol.PriceStep` is silently never populated.** `SymbolsProcessService`'s bulk-upsert
  `PropertiesToInclude` list omits it even though the upstream `Symbol` model carries it. Pre-existing
  bug, unrelated to Copytrading, but relevant because it's why `VolumeCalculator` couldn't reuse the
  local `ExchangeSymbol` table and had to live-fetch its own symbol rules instead.
- **No futures symbol pipeline exists anywhere in this repo.** `ExchangeSymbol` is populated by a
  Spot-only path (`SymbolPublishService` → `GetSpotSymbolsAsync`). Not a problem for Copytrading
  (`VolumeCalculator` fetches live), but worth knowing if anything else ever assumes `ExchangeSymbol`
  covers futures.
- **Two same-named `IBackgroundService` interfaces exist in different namespaces**
  (`CryptoManager.Net.Publish.IBackgroundService`, the one actually driven by
  `BackgroundServiceManager`, vs. an apparently-dead `CryptoExchange.Net.Tracker.Publish.IBackgroundService`
  copy under `CryptoManager.Net.Process`). Easy to import the wrong one; worth deleting the dead one
  or renaming to avoid future confusion.
- **`AccountResolver.ResolveDefaultAsync` is built but still unused.** Added during US-1/US-2 work
  for the "no explicit account → use exchange default" fallback, but never wired into
  `OrdersController`/`BalancesController`/`TradesController`. Deferred intentionally, not forgotten.
