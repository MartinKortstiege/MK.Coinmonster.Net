# Copytrading — Open Items, Known Gaps & Improvement Ideas

Consolidated from the US-2/US-3/US-4 implementation sessions. Not blocking, but worth tracking so
these don't get lost. Grouped by area; each item notes where it came from and why it matters.

## 🔴 Unresolved bug — needs investigation

- **A real Spot trade on a correctly-configured Spot Copy-Gruppe was not tracked.** After fixing an
  earlier trading-mode mismatch (group was Spot, trade was Futures), the user made a genuine Spot
  trade and it still produced no `MasterEntryFilled` journal entry and no `ProcessedMasterEvents`
  row — i.e. `MasterTrackerService` never classified the fill at all. We were mid-diagnosis (asked
  the user to restart the server and share console output around `"Started master tracking session
  for group ..."`) when the conversation moved on to US-4. **This was never resolved or root-caused.**
  Needs a fresh look: confirm the session actually starts for the group, confirm the tracker's
  websocket/poll is receiving order updates at all, check for a silently-swallowed exception in
  `MasterTrackerService.ReconcileSessionsAsync`/`HandleEventAsync`.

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
- **No live-exchange test exists for the executor.** All US-4 correctness is verified via the
  fake-exchange integration tests (`FakeChildTradingClient`/`FakeExchangeState`), matching what the
  prompt itself asked for — but real order placement against a Testnet account has never been
  exercised.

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
