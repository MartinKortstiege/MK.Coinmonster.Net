## Offene Tasks

### Sicherheit und Stabilität

## 🟡 Open — improvement idea: portfolio-wide actions when Copytrading config changes on an already-open book

Motivated by a live investigation of a real Copytrading link (CoinTech03 → Copy03, real-money accounts on
both sides) where the user's actual next question was exactly this: "if I raise/lower Factor as capital
scales up/down, does the whole book follow?" Today the answer is no, for **every** link/group config field,
not just Factor - every change only ever takes effect at the margins (the next Master event, the next
reconciliation sweep, an explicit per-position dashboard click), never as one deliberate "apply this to my
whole current portfolio" action. Fine for a handful of positions, tedious and risky (manual per-position
clicking, easy to miss one) for a real book with dozens of open symbols - confirmed live: the investigated
link had 24 open position-sides, spread across 12 symbols in Hedge mode.

None of the below is designed or implemented yet - listed here as candidate follow-ups, roughly in the order
they came up investigating the live case:

- **Factor rescale (grow *and* shrink) as one bulk action.** Raising Factor only ever grows opportunistically
  today (subject to the same price-favorability gate as any other Automatic-recovery grow, plus the stuck-ID
  bug below); lowering Factor doesn't shrink anything at all -
  `PositionReconciliationService.TryOpportunisticAutomaticRecoveryAsync` explicitly skips an oversized Child
  ("left for the exit-divergence pass/manual review, unchanged" per its own comment) - confirmed by reading
  that method directly, not assumed. A "Rescale to new Factor" action that runs the existing
  `SyncChildToMasterAsync` across every open position on the link, in whichever direction each one needs,
  would let a Factor change actually take effect across a whole book in one action instead of N manual Copy
  clicks. Needs batching/rate-limiting so a large book doesn't fire a burst of Market orders against the same
  child account's REST connection all at once (same concern already documented in the "Copy syncs fired
  back-to-back all showed as timeout" incident above).
- **Preview before a bulk resize: aggregate projected realized PnL across every affected position**, not
  just a per-position dialog buried inside a loop of individual clicks. Extends the existing single-position
  "Confirmation dialog before a Copy-sync realizes a loss" (above) to portfolio scope - show the combined
  gain/loss across everything that would shrink before committing to a Factor decrease.
- **EquityGuard threshold: show current combined unrealized PnL for the link right next to the input, and
  warn if the new value is already breached (or within its own warning tier) at save time.** Directly
  motivated by this project's own `live-verification-real-money-risk` incident (a real threshold was saved
  without checking current PnL state first, and the guard fired within seconds) - `EquityGuardService`
  re-reads link config on its own ~30s sweep with no restart needed, so a newly-lowered threshold can trigger
  almost immediately after saving. A live preview at the moment of editing would make that risk visible
  before the click, not after.
- **Retroactively re-apply `DefaultTpPct`/`DefaultSlPct` to already-open positions still on the fallback.**
  `CopyTradeExecutor.ApplyDefaultTpSlFallbackAsync` only ever runs once, at entry time, for a position with
  no Master-set TP/SL yet. Changing the link's default percentages afterward has zero effect on positions
  that already got the *old* fallback values - only brand-new entries from that point see the new default.
  An explicit "re-apply current defaults to every open position still on the fallback" action (must not
  touch a position whose TP/SL was later explicitly set by the Master) would close that gap.
- **Catch-up sync when re-enabling a stopped link or symbol.** Both `CopyLink.CopyingStopped` (link-wide) and
  the per-symbol pause (`CopyLinkSymbolBlocks`) have no backfill by design - turning either back off only
  affects entries from that point forward, never the one(s) silently rejected while paused (confirmed
  repeatedly this session, including live on CoinTech03/Copy03). Re-enabling could offer a one-click "sync
  anything now out of sync as a direct result of having been paused" pass instead of relying on the user to
  notice and manually Copy each affected symbol.
- **Switching a link to Automatic recovery mode should sweep existing divergences immediately**, not wait for
  the next trigger. Today, flipping `OutOfSyncRecoveryMode` to Automatic only changes how *future*
  divergences get handled - anything already flagged `RequiresManualSync` at the moment of the switch just
  sits there until the next Master event or reconciliation-opportunistic check happens to fire for that
  exact symbol. An immediate one-time sweep on save would match what a user turning this on would expect.
- ~~Real bug: `TryOpportunisticAutomaticRecoveryAsync`'s synthetic recovery event permanently stuck once
  found unfavorable once.~~ **Fixed - see the entry directly below.**
- **Leverage is never inspected or managed at all** - not copied from Master, not settable per-link, not
  part of any sync-status/divergence check. Whatever leverage the Child already has configured per-symbol is
  silently whatever any Copy order uses; a Factor change changes capital-at-risk with no leverage-aware
  sizing check alongside it. Worth at least surfacing (e.g. a warning badge if Child leverage differs from
  Master's for a symbol) before considering actively managing it.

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

- ~~Copy-rules (`MinProfitRatePct`, `MinProfitAmount`, `MaxSlPct`, `TrailingSlPct`) stored on `CopyLink`
  but never evaluated.~~ **`MinProfitRatePct`/`MinProfitAmount`/`MaxSlPct` fixed - see the "Copy-rules
  evaluation engine (US-5)" entry in Geschlossene Tasks below. `TrailingSlPct`/`CopyTradeSlMode.EngineManaged`
  (US-6's trailing-stop) remains open - deliberately deferred, meaningfully more complex (a continuously-
  running per-position price watcher).**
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

### Nice to have

- **No symbol-name translation between exchanges when Master and Child are on different exchanges.**
  `CopyTradeExecutor.cs` passes `evt.Symbol` (the Master's own literal symbol string) straight through to
  the Child order placement everywhere (e.g. lines constructing the `CopyTrade`/order request always use
  `Symbol = evt.Symbol`) - there is no lookup translating a Master-exchange symbol to whatever the Child
  exchange calls the same coin. Confirmed to matter in practice while setting up the e2e suite's
  Bybit→Bitget scenario: Bybit lists some low-priced coins with a `1000`-multiplier prefix (`1000PEPEUSDT`,
  `SHIB1000USDT`), while Bitget lists the same coins under their plain ticker (`PEPEUSDT`, `SHIBUSDT`,
  scaled instead via `minTradeNum`) - a Master fill on `1000PEPEUSDT` would silently fail to mirror onto a
  Bitget Child, since no symbol named `1000PEPEUSDT` exists there. Today this is worked around at the test
  level (only using symbols with identical names on both exchanges, e.g. `DOGEUSDT`/`ADAUSDT`/`XRPUSDT`),
  not fixed in the engine. A real fix would need a per-exchange symbol-mapping table (base/quote asset ->
  each exchange's own ticker string), used wherever a Master event's symbol is translated into a Child
  order. Not started.
- **Copytrading's `MasterTrade.RealizedPnl`/`CopyTrade.RealizedPnl` are gross, not net of trading fees** -
  `MasterTradeTracker.HandleExitFilledAsync`/`CopyTradeExecutor.HandleExitFilledAsync` both compute
  `(exitPrice - entryPrice) * qty * direction` directly, with no fee subtraction at all, for any exchange.
  Discovered while fixing a related-but-separate bug on the plain (non-Copytrading) Futures dashboard: Bitget's
  closed-position API returns a `NetProfit` field distinct from the gross `ProfitAndLoss` one, and that
  dashboard was reading the wrong one (see `CheckExchangeApiImplementation.md`'s 2026-08-08 resolved
  incident) - fixed there since that dashboard sources PnL straight from the exchange's own closed-PnL
  endpoint. Copytrading's numbers don't have that specific bug (they never call that endpoint at all, they
  compute PnL themselves from tracked fill prices), but they share the same *end result*: what's displayed
  isn't the real, fee-adjusted take-home profit. `CopyController.BuildReconciliationRow` already does a live
  per-symbol fee lookup for the reconciliation table's separate "Fees" column - fully netting `RealizedPnl`
  itself would mean subtracting that same fee data from the stored/displayed PnL number too, not just showing
  it alongside. Not started.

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

## Geschlossene Tasks

## 🟢 Feature: Copy-rules evaluation engine (US-5) - MinProfitRatePct/MinProfitAmount/MaxSlPct + Force-Copy

`CopyLink.MinProfitRatePct`/`MinProfitAmount`/`MaxSlPct` existed on the model, editable in `CopyLinkDialog.razor`,
bounds-validated by `CopyLinkRuleValidator` on save - but were never evaluated at trade-execution time
(confirmed by reading every reference before starting: only CRUD/DTO mapping and the save-time validator,
no `RuleEvaluator`/`RuleCode` existed anywhere). Original rule semantics recovered from
`doc/Feature Copytrading/FEATURE_Copytrading_Userstories.md` US-5/US-6/US-7 rather than guessed (direction-
aware TP/SL-relative-to-entry percentages; missing Master TP/SL while a rule is set is itself a violation).
`TrailingSlPct`/`CopyTradeSlMode.EngineManaged` (US-6's trailing-stop) is a separate, meaningfully more
complex feature (a continuously-running per-position price watcher) - deliberately deferred, not built here.

- **New `CopyRuleCalculator`** (`Copytrading/CopyRuleCalculator.cs`) - pure, direction-aware math
  (`ProfitRatePct`/`ProfitAmount`/`RiskPct`/`CapSlPrice`), mirrors `CopySyncCalculator`'s style/location.
- **New `RuleCode` enum + `RuleEvaluator`** (`Copytrading/RuleEvaluator.cs`) - evaluates a link's configured
  rules against the Master's live TP/SL (fetched the same way `EvaluateAutomaticRecoveryAsync` already
  resolves Master's live position - no new plumbing) at the moment of copying; first violation wins, no
  rules configured always passes (today's unconditional-copy behavior, unchanged).
- **Wired into `HandleEntryFilledAsync`/`HandleEntryOrderPlacedAsync`** via a new
  `CheckAndApplyRuleEvaluationAsync`, called right after `CheckAndApplyDailyLimitBrakeAsync` - same
  reject-and-save shape every other gate in these methods already uses.
- **`MaxSlPct`'s ongoing half**: `HandleTpSlEventAsync` now caps the Child's SL at the configured maximum
  (via `CopyRuleCalculator.CapSlPrice`) instead of following if the Master later moves its own SL further
  away - per US-6 point 2 ("bleibt der Child-SL beim erlaubten Maximum stehen"), journalled as `Capped: true`.
- **Force-Copy override**: `HandleEntryFilledAsync`'s order-placement tail was extracted into a new shared
  `PlaceEntryOrderAsync` so the new `CopyTradeExecutor.ForceCopyRejectedTradeAsync` can re-attempt a
  specific rule-rejected trade (reconstructing a minimal `MasterEvent` from the `CopyTrade` row's own
  already-persisted fields - the original event was never itself persisted) without duplicating any
  placement logic. Scoped specifically to rule-rejections (not a general "force any rejection" - `DailyLimit`/
  `SymbolCopyingStopped` have their own separate resolution paths). New `POST
  groups/{id}/copy-trades/{copyTradeId}/force-copy` (`CopyController.ForceCopyAsync`, ownership-checked
  against the current user before delegating - `CopyTradeExecutor` has no per-request user context of its
  own). UI: `ApiCopyPosition.ForceCopyableTradeId` (computed in `GetPositionsAsync` alongside `IsInSync`)
  drives a new "Trotzdem kopieren" button on `CopytradingPositionsPage.razor`, shown only for a
  rule-rejected row, same in-flight-feedback pattern the existing Sync button already has.
- 35 new tests: `CopyRuleCalculatorTests.cs`/`RuleEvaluatorTests.cs` (pure math/logic, Long/Short, boundary-
  exactly-at-threshold-passes), `CopyRuleEnforcementTests.cs` (end-to-end via `CopyTradeExecutor`: each rule
  rejects correctly, rules passing/unconfigured copies normally, the `MaxSlPct` cap engages on a later
  Master SL move but not when still within the cap, Force-Copy bypasses rules and places the order, Force-
  Copy refuses a non-rule rejection reason). 459 tests passing (424 + 35 new).

## 🟢 Incident — resolved: DailyLinkTradeLimit safety brake silently paused the whole group, Master trades went unmirrored

Reported live: Master closed MASKUSDT at 11:15:32 (real, profitable) but nothing happened on the Child.
Root-caused via journal + log, not a bug: `CopyTradeExecutor.CheckAndApplyDailyLimitBrakeAsync` tripped at
11:14:24 for link 7 (CT02-Demo) - 75 `CopyTrade` rows in the last 24h vs. the default
`Copytrading:DailyLinkTradeLimit` of 50 (mostly from today's heavy manual Copy-button testing, which creates
a row per click/retry same as automatic entries). The brake doesn't just reject the one triggering trade -
it sets `group.Status = CopyGroupStatus.Paused` for the **whole group**, which `MasterTrackerService`'s
config-watch loop picks up within seconds and fully stops Master-event tracking for that group
(`Stopped master tracking session for group 6` at 11:14:51) - confirmed still stopped at the time of
reporting, no `GroupResumed` since. Every Master trade from that point on (confirmed: the MASKUSDT close,
and anything after) was never even observed by the app, let alone mirrored.

**Concrete fallout found**: `CopyTrades` row 204 (MASKUSDT Long, `ChildQty=1573.5`) is still `Status=Copied`
with no `ClosedAt` - the Child's real position was very likely never closed to match Master's exit. Not a
real-money risk here specifically (this group's Child account is Bybit Demo Trading, virtual funds), but
needs a manual Copy-button sync once the group is active again (`GetPositionsAsync` reads live exchange
state, so the dashboard will correctly show the now-flat Master vs. the still-open Child and let a normal
Copy click close it out - no special-casing needed).

**Action taken (immediate mitigation)**: raised `Copytrading:DailyLinkTradeLimit` to `10000` in
`appsettings.Development.json` (explicit user request, aimed at "practically disabled" for a dev/testing
account) - server restart required to take effect. **Still needs the user to do manually, unaffected by the
code fix below**: resume the group that was already paused by this specific incident (Pause/Resume are
deliberately never auto-reversed) and re-check/re-sync the positions dashboard for anything that drifted out
of sync during the pause window - the fix prevents this exact failure mode going forward, it doesn't
retroactively fix this group's current `Paused` status or the stale MASKUSDT `CopyTrade` row.

**Fixed (root cause, not just the config band-aid above)**: `CheckAndApplyDailyLimitBrakeAsync` no longer
sets `group.Status = CopyGroupStatus.Paused` when it trips. It still rejects the one over-limit entry
(`RejectReasonCode = "DailyLimit"`) and still logs the `DailyLimitExceeded` journal warning (which
`CopyJournalTelegramDecorator` already forwards to Telegram - confirmed end-to-end, not just at the
decorator-unit-test level). The safety purpose is unaffected: the same check re-runs on every future entry
event and keeps rejecting them for as long as the rolling 24h count (which already counted Rejected rows)
stays over the limit - a runaway link still can't place new/enlarging entries. What changes is that the
group is never fully paused anymore, so `MasterTrackerService` keeps its tracking session alive and every
other event type - exits, TP/SL, and every other link in the same group - keeps flowing normally, exactly
matching the "exits/loss-avoidance always run" posture already established everywhere else in this file
(`CopyingStopped`, `RequiresManualSync`). A real, profitable Master close like the MASKUSDT one in this
incident is now mirrored immediately, even while the same link's entries are still being throttled.

New tests (`DailyLimitBrakeTests.cs`): tripping the brake leaves the group `Active` (the core regression
guard), a Telegram alert is still sent, and an already-open position on the same link still closes normally
on the next Master exit even after the brake has tripped. 424 tests passing (421 + 3 new).

## 🟢 Bug — resolved: Automatic recovery could get permanently stuck on the first unfavorable price, even once conditions later turned favorable

Found live while investigating a stalled real-money link (CoinTech03 → Copy03, see the portfolio-management
ideas entry directly above - this bug was pulled out of that list and fixed on explicit request). Root cause,
confirmed via the DB journal, not assumed: `PositionReconciliationService.TryOpportunisticAutomaticRecoveryAsync`
republishes a synthetic `EntryFilled` `MasterEvent` every ~15-30s reconciliation sweep for as long as an
out-of-sync (symbol, side) needs to grow - by design, its `ExchangeOrderId` is stable per (symbol, side,
Master's *current* position size), specifically so a later sweep can pick up a still-undecided evaluation
once the price becomes favorable. But `CopyTradeExecutor.HandleEntryFilledAsync`'s generic duplicate-fill
guard (`trade.Status != Pending` → treat as an already-finished, redelivered event) doesn't distinguish *why*
a trade is no longer `Pending` - a `Rejected` row with `RejectReasonCode = "AutoRecoveryWaitingForBetterPrice"`
(the "still waiting" outcome) looks identical to a genuinely finished one. The very first unfavorable
evaluation therefore permanently claimed that `MasterOrderId`, and every later republish of the same event -
however favorable the price had since become - was silently swallowed as `"DuplicateEvent"`. Confirmed live:
2,240+ such self-rejected retries over 6 hours on one stuck link, directly contradicting
`TryOpportunisticAutomaticRecoveryAsync`'s own doc comment ("every sweep gets a free re-check").

**Fixed**: `HandleEntryFilledAsync`'s duplicate check now excludes exactly that one reject reason -
`Status == Rejected && RejectReasonCode == "AutoRecoveryWaitingForBetterPrice"` falls through instead of
returning early, reusing the same `CopyTrade` row for a genuinely fresh re-evaluation (it never got past the
`RequiresManualSync` gate before, so `ChildEntryOrderId` is still null - the ordinary "fresh entry" code path,
not the resume-after-crash one). Every other terminal outcome (`AutoRecoverySynced`, `ManualSyncRequired`,
`SymbolCopyingStopped`, an actual placed/filled order, ...) is untouched and still short-circuits as a
duplicate, exactly as before.

New tests in `AutomaticRecoveryTests.cs`:
`AutoRecoveryWaitingForBetterPrice_ReEvaluatedOnceMasterAveragePriceTurnsFavorable_NotTreatedAsDuplicate`
(fires the same event twice, Master's live average price moves favorably in between - asserts the second
call actually places an order instead of being swallowed) and
`AutoRecoverySynced_SameEventFiredAgain_StillTreatedAsDuplicate` (the other direction - a genuinely finished
outcome must still short-circuit on a repeat publish). 293 tests passing (291 + 2 new).

## 🟢 Feature: Copytrading dashboard realized performance + chart (Phase 2)

Explicit ask: "den Rest vom Dashboard" - the pieces Phase 1 deferred (performance since sync start/today,
the "vs. average daily profit" risk ratio chips, and the performance chart popup from the approved mockup).

**Real bug found and fixed first**: `CopyTradeExecutor.HandleExitFilledAsync`'s RealizedPnl calculation
(`(exitPrice - ChildEntryPrice) * childQtyForTrade`, previously only ever journaled as JSON, zero test
coverage) had no sign correction for Short trades - a Short profits when price falls, so every Short close
came out with an inverted sign. Fixed by multiplying by `trade.Side == Buy ? 1 : -1` (same direction
`exitSide` already used); covered by 3 new tests (`RealizedPnlTests.cs`) including the exact regression
(profitable Short close must be positive) and partial-close accumulation.

**Design decision, confirmed with the user**: "Performance" = realized PnL only, not a full equity curve.
This avoided the daily-snapshot-job/new-background-service infrastructure a full equity curve would have
needed - everything is derivable from trade-level records once `RealizedPnl` is actually persisted (it
previously wasn't, at all - only logged to `CopyJournalEntry.MessageJson` as unstructured JSON). Trade-off:
"Performance today" doesn't reflect intraday floating swings on still-open positions (Phase 1's "Unrealized"
row covers that separately). Percentage figures are return-on-notional (`RealizedPnl / Σ(EntryPrice × Qty)`
for the trades in the period), null when notional is zero rather than a misleading "0%" - chosen over "% of
wallet balance" since a leveraged futures account's idle balance shouldn't dilute the return metric, and
notional is already sitting right there in the trade records.

- **`CopyTrade.RealizedPnl`** (new nullable column) accumulates across every close (partial or final) on a
  trade, alongside a new **`LastRealizedAt`** timestamp - deliberately separate from `ClosedAt` (which stays
  null until the FINAL close), needed so a partial-close's contribution can still be found by a "today" date
  filter on a trade that's still open overall.
- **New `MasterTrade` table + `MasterTradeTracker`** (`Copytrading/MasterTradeTracker.cs`) - the Master side
  never had ANY structured trade-lifecycle tracking before this (only unstructured JSON per event), so
  Master performance needed a Child-`CopyTrade`-equivalent built from scratch: same FIFO-matching/partial-
  close shape, entry/exit/RealizedPnl, but group-level (no `CopyLink`) since a Master position exists
  regardless of whether anyone currently copies it. Hooked into `CopyEngineService.ProcessEventAsync`
  directly (not `CopyTradeExecutor`) because that's the one place `EntryFilled`/`ExitFilled` events reach
  regardless of link count - `CopyTradeExecutor`'s own per-link fan-out never runs at all for a 0-link group.
- **One-time migration backfill**: existing closed `CopyTrade` rows had their `RealizedPnl` reconstructed
  from historical `CopyJournalEntry` JSON (`JSON_VALUE` on `MessageJson`, summed per trade across however
  many partial-close journal rows it had, with the same sign fix applied) - so "since sync start" shows real
  history instead of starting at zero for existing users. Master cannot be backfilled the same way (no
  historical structure existed at all before this shipped) - Master performance genuinely starts from
  deploy date, an accepted, unavoidable gap.
- New `GET copy/groups/{id}/performance` and `GET copy/groups/{id}/performance-chart` endpoints
  (`ApiCopyGroupPerformance`/`ApiCopyGroupPerformanceChart`) - the chart endpoint returns a daily cumulative
  series (gap-filled: a day with no closes repeats the prior value, so a paused stretch reads as a flat
  line, not a gap) for `7d`/`30d`/`month`/`all`.
- UI: `CopyGroupStatsCard.razor` gained Since-start/Today rows and the two ratio chips (green `<1x`, amber
  `1-3x`, red `>3x`, computed client-side from the already-fetched `/performance` + Phase 1's `/pnl`). New
  `CopyGroupPerformanceChartDialog.razor` renders the chart as plain SVG built directly in the component's
  `@code` block (no chart library in this codebase, confirmed via `ChartComponent.razor` being a
  TradingView-widget wrapper, not reusable) - hit one Razor quirk: SVG's own `<text>` element collides with
  Razor's reserved `<text>` transition tag (`RZ1023: cannot contain attributes`), worked around by rendering
  axis labels as absolutely-positioned HTML `<div>`s over the SVG instead.
- 15 new tests: `RealizedPnlTests.cs` (the Short sign regression + partial-close accumulation on the Child
  side), `MasterTradeTrackerTests.cs` (entry dedup, FIFO exit matching, Short sign fix, partial vs. full
  close), `CopyGroupPerformanceTests.cs` (since-start/today aggregation, null-%-on-zero-notional, gap-filled
  cumulative chart series).

## 🟢 Feature: Copytrading dashboard tiles + live stats (Phase 1)

Explicit ask: turn `/copytrading` into a tile/dashboard layout (one card per Copy Group instead of a plain
table), and show the same stats to the right of the positions table for the currently open group. Backed by
an approved Artifact mockup showing a much larger stat set (performance since sync start, performance today,
"vs. average daily profit" risk ratios, a historical performance chart) - investigating the real codebase
found none of that has a data source today: Master fills are only ever logged as unstructured JSON in
`CopyJournalEntry.MessageJson` (no persisted entry/exit price column), Child `RealizedPnl` is computed at
close time in `CopyTradeExecutor.cs` but also only logged to JSON, and there is no per-account daily
balance/performance history anywhere (`UserValuation`/`UserPortfolioSnapshotService` is hourly and
per-*User*, summing across *all* of a user's exchange keys, not separable into Master vs. Child). Shipped as
Phase 1 instead: everything honestly derivable from real, already-persisted or live data. Performance-since-
start, the avg-daily-profit ratios, and the chart are deferred to a future project (needs a persisted
`RealizedPnl` column, structured Master fill tracking, and a new daily snapshot job).

- `ApiCopyGroup`/`ApiCopyGroupDetails` gained `MasterAccountExchange` and `OutOfSyncLinksCount` (both cheap -
  no live calls, `ComputeSyncStatus`'s own already-fetched `EnabledLinks` list). New
  `ICopyGroupSummary` interface (UI only) lets one shared component work from either DTO.
- New `GET copy/groups/{id}/trades-today` (`ApiCopyGroupTradesToday`): Child counts come straight from
  `CopyTrade.CreatedAt`/`Side` (pure DB read, always reliable); Master counts come from today's
  `CopyJournalEntry` rows with `EventType.MasterEntryFilled`, deserializing `MessageJson` back into
  `MasterEvent` for the Long/Short split, skipping any row that fails to parse instead of failing the
  request. Gotcha hit while building this: `CopyJournal.LogAsync` wraps every payload as `{ Before, After }`
  and serializes enums as strings via `JsonStringEnumConverter` - deserializing the raw JSON straight into
  `MasterEvent` with default options "succeeds" (no exception) but silently leaves every property at its
  default (`PositionSide` always read back as `Long`) instead of throwing. Fixed by deserializing into a
  small `{ After }` wrapper record with the matching `JsonStringEnumConverter` registered.
- New `GET copy/groups/{id}/pnl` (`ApiCopyGroupPnl`): live unrealized PnL, Master fetched once (not
  re-fetched per child - a naive per-child loop reusing the existing single-child `GetPositionsAsync` would
  redundantly re-fetch Master's full position set N times for N children), Child summed across `Enabled`
  links only. Each child fetch is independently try/caught; one broken API key sets `PartialFailure = true`
  and is skipped rather than blanking out the whole group's number.
- New `CopyGroupStatsCard.razor` (`Components/Copytrading/`) renders sync badge/status chip/trades-today/PnL
  from the two new endpoints, self-loaded (mirrors `BalanceWidget.razor`'s pattern), reused by both
  `CopytradingGroupsPage.razor` (now a `MudGrid` of tiles instead of a `MudTable`) and
  `CopytradingPositionsPage.razor` (new `MudItem xs="12" md="4"` beside the positions table, independent of
  the child-account filter dropdown - always the whole group's aggregate). The 5-state sync icon/color/
  tooltip switch expressions, previously private to `NavMenu.razor`, moved to a shared
  `CopySyncStatusDisplay` static class so both places render the exact same scheme.
- 4 new tests (`CopyGroupStatsTests.cs`) covering the today-only date filter, the JSON-parsing Long/Short
  split (including the malformed-row-skip path), Master-once/Child-summed-across-enabled-links aggregation,
  and the partial-failure path via an intentionally unresolvable child account.

## 🟢 UX: menu status icon vertical alignment + positions table shows the same checkmark

Two follow-ups to the 5-state sync status icon, both visually verified live (Runtime instance, via
Playwright/Edge - `getBoundingClientRect`/`getComputedStyle` on the actual rendered DOM, not guessed):

- **Menu icon was ~4px off-center from the group name text.** Root cause: the icon renders as an SVG with
  `display:inline-block`, which defaults to `vertical-align:baseline` - it was aligning to the surrounding
  text's baseline, not centering against it. `align-items:center` on the containing flex row didn't fix
  this because the actual misalignment was *inside* `MudTooltip`'s own root element (which turned out to
  be `display:block`, not flex, so `align-items` on it was a no-op regardless of whether it was set via
  `Class` or `Style`). Fixed at the source: `vertical-align:middle` directly on the `MudIcon`. Residual gap
  after the fix: ~1px (down from ~4px) - visually imperceptible, confirmed via screenshot.
- **Positions table status dot never showed a checkmark**, even when the selected link had Automatic
  recovery mode - always a plain `Circle`, unlike the menu. `CopytradingPositionsPage`'s `StatusIcon` now
  follows the same shape-signals-mode split as the menu (`CheckCircle` when `SelectedLinkRecoveryMode ==
  Automatic`, plain `Circle` otherwise), independent of `StatusColor` which still signals in/out-of-sync.

## 🟢 Feature: 5-state sync status icon in the Copytrading menu

Explicit ask: for a user with several Copy groups, the NavMenu previously only showed Active (green
check)/Paused (red X) per group - no indication of whether a group actually needed attention right now.
Extended to 5 states, reusing 3 icon shapes x 3 colors: `Cancel`+Error (Paused, always wins regardless of
link state), `Circle`+Warning (out of sync, Manual mode - needs a human), `CheckCircle`+Warning (out of
sync, Automatic mode - being handled), `Circle`+Success (in sync, Manual mode), `CheckCircle`+Success (in
sync, Automatic mode). The checkmark's meaning changed from "is Active" to "is Automatic recovery mode" -
a deliberate change, since Active/Paused is now carried entirely by icon shape (`Cancel` vs. not) instead.

New `ApiCopyGroup.SyncStatus` (`CopyGroupSyncStatus` enum), computed server-side in
`CopyController.ListGroupsAsync` from data that already exists - `CopyLink.RequiresManualSync` (maintained
by `PositionReconciliationService`, no live exchange call needed for this) and `CopyLink.OutOfSyncRecoveryMode`
across the group's `Enabled` links. Priority: a Paused group is always `Paused`. Otherwise: any out-of-sync
link → `OutOfSync{Manual,Automatic}` (Automatic only if *all* the out-of-sync links are Automatic - a mixed
group doesn't get a false "fully handled" checkmark); no out-of-sync links → `InSync{Manual,Automatic}` on
the same "all Automatic" rule (a group with zero enabled links defaults to `InSyncManual`, not a vacuous
checkmark). 8 new tests (`CopyGroupSyncStatusTests.cs`) covering the priority order and the mixed/disabled-
link edge cases.

## 🟢 Bug: duplicate "Copied" CopyTrade rows crashed every Copy-sync for the affected symbol

Live on the Runtime instance: "alle Copy-Versuche schlagen fehl" - every sync attempt threw an unhandled
`System.InvalidOperationException: Sequence contains more than one element` from
`CopyTradeExecutor.SyncChildToMasterAsync`'s `SingleOrDefaultAsync(... x.Status == CopyTradeStatus.Copied ...)`
lookup. Root cause: 34 symbol/side combinations on link 7 had **two or three** simultaneously "Copied"
rows in `CopyTrades` - a business invariant ("at most one open Copied row per link/symbol/side") that got
violated, most likely from the burst of concurrent Automatic-Recovery reconciliation activity while the
Debug session and this Runtime instance were both live against the same real accounts (see
`doc/Local-Runtime.md` for that risk). Once violated, `SingleOrDefaultAsync` doesn't just fail once - it
permanently breaks *every* future sync for that symbol until someone fixes the data by hand, since the
same ambiguous query runs on every attempt.

Fixed two ways:
1. **Data**: closed the older duplicate row(s) in the Runtime DB, keeping only the highest-Id (most
   recent) "Copied" row per link/symbol/side (34 rows affected).
2. **Code**: `CopyTradeExecutor.cs` - `.OrderByDescending(x => x.Id).FirstOrDefaultAsync()` instead of
   `SingleOrDefaultAsync`. Not a fix for *why* duplicates can occur (that's the dual-instance parallel-
   operation risk, already documented, not something to solve here), but makes this specific query
   self-healing instead of a hard, permanently-broken failure if it ever happens again.

## 🟢 Feature: Confirmation dialog before a Copy-sync realizes a loss

Explicit ask: when the Child position is oversized and a manual Copy-sync would reduce it back to
Master*Factor, that reduction is a real trade closing part of the position - if the position is currently
underwater, syncing locks in that loss. `CopytradingPositionsPage.SyncAsync` now computes the projected
realized PnL scoped to just the portion that would actually be closed (`PositionRow.ProjectedReducePnl`,
using the same entry-price/live-price/side-sign math the existing PnL column already uses - no new API
call or server change needed, all inputs were already in memory) and shows a confirmation dialog ("Sie
realisieren mit dem Sync Verluste von X {QuoteAsset}. Wollen Sie wirklich synchronisieren?") before
proceeding, reusing the existing `MessageDialog` component (same pattern as the price-tolerance retry
prompt right below it in the same file). No dialog when the projected result is a gain, or when the sync
would enlarge rather than reduce (nothing gets realized in that case) - Copy proceeds exactly as before.

## 🟢 Feature: Production Azure infrastructure + deployment scripts (separate subscription)

Part of the production-readiness rollout (`doc/Production-Readiness.md`, steps 2+5). `infra/main.bicep`
(previously dev-only, hardcoded F1/no-Always-On/free-limit SQL) is now parameterized
(`appServicePlanSkuName`/`appServicePlanSkuTier`/`alwaysOn`/`sqlAutoPauseDelay`/`sqlUseFreeLimit`) so the
same template serves both environments - `infra/main.parameters.json` (dev, unchanged behavior) and the
new `infra/main.parameters.prod.json` (B1 Basic + Always On, SQL without auto-pause or the free-limit
offer). Prod targets a separate Azure subscription (`8f76793e-56ad-4e01-ae9b-819be7464c38`), isolating it
from anything that happens in `dev`. Three new root-level scripts (`DeployServer.Prod.ps1`,
`DeployUi.Prod.ps1`, `UpdateDatabase.Prod.ps1`) mirror the existing dev scripts but are fixed to the prod
subscription/resource names - no parameter to get wrong and deploy to the wrong environment. None of this
has been executed against the real subscription yet - provisioning/deploying real, billable infrastructure
is left as an explicit user-run step, documented in `infra/README.md` ("Prod-Umgebung").

## 🟢 Feature: Telegram alerting for Copytrading journal Warning/Error entries

Part of the production-readiness rollout (`doc/Production-Readiness.md`) - closed the "no alerting exists
at all" gap identified there. `CopyJournalTelegramDecorator` wraps `ICopyJournal` (registered in
`Program.cs` in place of the plain `CopyJournal`) and best-effort forwards every entry logged at
`CopyJournalLevel.Warning` or `.Error` to a Telegram chat via `TelegramNotifier`
(`https://api.telegram.org/bot<token>/sendMessage`). The underlying journal write always happens first and
is never skipped or delayed by a Telegram failure - `TelegramNotifier.NotifyAsync` swallows/logs any
HTTP exception rather than throwing, and is a safe no-op whenever `Telegram:BotToken`/`Telegram:ChatId`
aren't configured (empty by default everywhere - local, `dev`, `prod`). An app-startup notification
(`Program.cs`, `app.Lifetime.ApplicationStarted`) additionally closes the "was the app down and nobody
noticed" blind spot behind the MASK/NEAR/SUSHIUSDT incidents below.

Found and fixed a real gap while wiring this up: `PositionReconciliationService.SetRequiresManualSyncAsync`
only ever logged via `ILogger` (file/console only), never via `ICopyJournal` - so the single most
alert-worthy event in the whole feature (a link silently going out of sync) would never have reached
Telegram at all. Added a `CopyJournalEventType.RequiresManualSyncChanged` entry (Warning when flipping
true, Info when a later sweep finds it back in sync) - a real journal/audit-trail improvement independent
of Telegram, since this transition previously had zero trace in `CopyJournalEntry` at all.

Azure wiring: `infra/main.bicep` gained two new optional deploy-time parameters (`telegramBotToken`
secure/Key-Vault-backed, `telegramChatId` plain) - see `infra/README.md` for how to obtain them via
@BotFather. Still needs real credentials from the user before it alerts anywhere in a deployed environment.

## 🟢 UX: positions table defaults to "Copy needed" first, Symbol ascending

Explicit ask: the sort/filter feature added earlier this session required manually clicking the "Copy
needed" toggle every time the page loads - positions needing attention weren't on top by default.
`CopytradingPositionsPage._copyFirst` now defaults to `true` (the Symbol/ascending sort was already the
default for the other two fields, `_sortField`/`_sortDescending`, so no change needed there) - combined,
the table now opens with out-of-sync rows grouped to the top, sorted by Symbol ascending within that group,
exactly matching the additive "Copy-first, then chosen field" behavior already built, just applied as the
initial state instead of only after a manual toggle. Verified via UI build only (no Razor-component test
harness in this codebase for this kind of initial-state assertion).

## 🟢 Bug — resolved: SyncChildToMasterAsync never persisted ChildEntryPrice when enlarging/reducing an already-tracked position

Follow-up to verifying the SUSHIUSDT automatic recovery (entry below): asked to confirm the resulting
average entry price was actually better than before, and found the DB had never recorded it at all -
`ChildEntryPrice` stayed `NULL` across two real syncs of the same position. Root cause:
`CopyTradeExecutor.SyncChildToMasterAsync`'s "update an existing CopyTrade row" branch only ever touched
`MasterQty`/`ChildQty` - `ChildEntryPrice` was exclusively set on the "create a brand new row" branch, so
any symbol that had already been bootstrapped/synced once before (the common case after the first sync)
never got its entry price written again, no matter how many real fills happened afterward.

**Fixed**: three cases, all computed from the *live* pre-order Child position snapshot already fetched
earlier in the same call (not the DB's own possibly-stale `ChildEntryPrice`, which is exactly what was
broken):
- Pure reduction (`reduceOnly`): the average of what remains is unchanged by definition - backfilled from
  the live snapshot only because it had never been recorded before, not because the reduction itself
  changes it.
- Opening from flat, or flipping straight through zero to the opposite side: the entire resulting position
  was acquired at this order's own (chunk-blended, for a split sync) fill price.
- Enlarging in the same direction: blends the live pre-order position with this order's fill price,
  weighted by size - the same formula `CopySyncCalculator.IsAutomaticRecoveryFavorable` already uses for
  its own favorability check, now also used for the bookkeeping that actually gets persisted.

The `ManualSync` journal entry (both the manual dashboard button and the automatic-recovery path above) now
also logs `ChildEntryPrice` in both `before` and `after`, so a sync's real price impact - not just the
quantity change - is visible in the position's Detail history afterward.

New tests in `CopyControllerPositionsTests.cs`: opening from flat records the fill price directly,
enlarging blends correctly, reducing leaves the average untouched. 214 tests passing (211 + 3 new).

## 🔴 Bug — resolved: Automatic recovery mode could get permanently stuck on a divergence caused by downtime

Reported live: SUSHIUSDT's Master Short grew from 752.1 to 1470.7 entirely during a ~1h42min server outage.
`PositionReconciliationService` correctly flagged the link `RequiresManualSync` on reconnect, but nothing
ever re-synced it despite the link being set to `Automatic` - the Child sat at the stale size indefinitely.

Root cause: `CopyTradeExecutor.EvaluateAutomaticRecoveryAsync` (the entry below) only ever runs when a real
`MasterEntryFilled`/`EntryOrderPlaced` event fires. `MasterOrderClassifier.ClassifyPositionDiff` - the
poll-based diff detector that runs on reconnect - only ever synthesizes an `ExitFilled` event (position
dropping to zero), never an entry event for a position that *grew*; growth is normally only ever detected
from the Master's live order-fill push stream. Since the actual fill happened entirely during the outage,
that push notification was never delivered and Bybit doesn't redeliver it after reconnecting - so Automatic
mode had no trigger to react to at all, and would have waited forever unless the Master traded that exact
symbol again.

**Fixed**: `PositionReconciliationService.ReconcileSyncStatusAsync` gained a second Automatic-mode trigger,
`TryOpportunisticAutomaticRecoveryAsync` - for any out-of-sync (symbol, side) where the Child needs to
*grow* (same direction as Master, undersized or flat - an oversized or wrong-side Child is still left for
the exit-divergence pass/manual review, unchanged), it fetches a live ticker price and pre-checks
favorability itself before deciding whether to publish a synthetic `MasterEntryFilled` event onto the same
channel `CopyEngineService` already consumes - reusing the exact existing pipeline
(`CopyTradeExecutor.HandleEntryFilledAsync` → `EvaluateAutomaticRecoveryAsync` → `SyncChildToMasterAsync`)
rather than duplicating order-placement logic. The price math itself was extracted into a new shared
`CopySyncCalculator.IsAutomaticRecoveryFavorable`/`IsBetterPrice` (previously private/inline in
`CopyTradeExecutor`) so both call sites use identical logic.

**Spam safety, deliberately designed in**: this pre-check means a *still waiting* sweep publishes nothing
at all - no CopyTrade row, no journal entry - so every ~15s reconciliation sweep gets a free re-check
without ever risking `CheckAndApplyDailyLimitBrakeAsync`'s 24h counter (a naive "publish every sweep
regardless" design would have created a new Rejected row every ~15s on a slow-moving market, tripping the
daily-limit safety brake within minutes - exactly the kind of self-inflicted incident this session already
hit once today from unrelated causes). The synthetic event's `ExchangeOrderId` is stable per distinct Master
position size (not time-stamped) - `HandleEntryFilledAsync`'s own existing "already-finished trade for this
MasterOrderId" duplicate check makes a repeat publish for the same size a safe no-op, so it only becomes
eligible to fire again once the Master's position size itself changes further.

This intentionally differs from the auto-correction approach reverted earlier this session (see "Trade 84"
below) in the one way that matters: that version corrected *unconditionally* for every group; this one only
ever acts for a link the user explicitly opted into Automatic mode for, and only when the price-improvement
gate says it's genuinely favorable - never blindly re-entering at a stale post-outage price.

New tests in `PositionReconciliationServiceTests.cs`: favorable/unfavorable live price, Manual mode's
unaffected-behavior regression guard, and an oversized-Child guard (this path never handles reductions).
211 tests passing (207 + 4 new). Not yet applied to the live SUSHIUSDT case that surfaced this - that link
still needs a manual Copy click for this specific occurrence; the fix only prevents the *next* one.

## 🟢 Feature: per-Child "out-of-sync recovery mode" - opportunistic automatic re-sync as an alternative to Manual

Explicit ask: give each Child link a choice for how it recovers once flagged out of sync
(`CopyLink.RequiresManualSync`) - today's **Manual** (unchanged: blocked until a dashboard Copy click, red
status dot) or a new **Automatic** mode (yellow dot) that self-heals opportunistically instead of waiting
for a human.

**Automatic's exact rule** (`CopyTradeExecutor.EvaluateAutomaticRecoveryAsync`, called from the same
`RequiresManualSync` gate inside `HandleEntryFilledAsync`/`HandleEntryOrderPlacedAsync` that Manual mode
already had - exits/TP-SL remain fully unconditional, untouched): on the *next* Master entry event for that
symbol, compare this fill's price against a reference, direction-aware (Long: lower is better, Short:
higher is better):
- **Child flat**: compare against the Master's own current average entry price.
- **Child holds a wrong-sized position**: compute the Child's *hypothetical* blended average if enlarged to
  the full target size at this fill's price, and compare that against the Child's own current average -
  never enlarges into a worse average (explicit requirement).

Only if favorable does it act - and then, per explicit choice, as a single full catch-up to
`MasterQty × Factor` (not a gradual multi-step approach), reusing the existing, already-hardened
`SyncChildToMasterAsync` (order-splitting, chunk-failure handling, etc.) unchanged rather than writing new
order-placement logic. Unfavorable → stays rejected (new `RejectReasonCode`:
`AutoRecoveryWaitingForBetterPrice`, distinct from Manual's `ManualSyncRequired`) and waits for the next
Master action.

**New**: `CopyLink.OutOfSyncRecoveryMode` (`CopyLinkRecoveryMode.Manual`/`Automatic`, migration
`OutOfSyncRecoveryMode`, defaults to `Manual` so every existing link keeps today's behavior unchanged) -
editable in `CopyLinkDialog.razor`, shown in `CopytradingGroupPage.razor`'s links table. The positions
dashboard's status dot is now 3-way (green/yellow/red), derived **client-side** with no new API field
needed - `CopytradingPositionsPage` already loads the selected child's full `ApiCopyLink` (including the
new mode) via `_group.Links`, and the page only ever shows one child at a time. The Copy button stays
manually clickable regardless of mode (an always-available override, not replaced by Automatic).

New `AutomaticRecoveryTests.cs`: favorable/unfavorable price for both the flat-Child and wrong-sized-Child
cases, Manual mode's unchanged-behavior regression guard, and an exit-events-still-unconditional regression
guard. 207 tests passing (201 baseline + 6 new).

## 🟢 UX: paused groups were invisible in the UI - now clearly flagged in two places

Direct follow-up to the DailyLinkTradeLimit incident below: after that pause, the user landed back on the
paused group's positions page via a refresh/deep link and had **no way to tell it was paused** except that
its entry had silently vanished from the side menu.

- **`NavMenu.razor`**: was filtering to `Status == Active` only. Now lists every group, each with a status
  icon - green check (Active) / red X (Paused), tooltip "Läuft"/"Pausiert" - instead of Paused groups
  disappearing without explanation.
- **`CopytradingPositionsPage.razor`**: a filled, full-width error `MudAlert` now appears above the table
  whenever `_group.Status == Paused` - "Synchronisation ist pausiert - Master-Trades werden aktuell nicht
  auf den Child übertragen" - with a "Neu starten" button that calls the existing `ResumeCopyGroupAsync`
  (disabled while the request is in flight, same immediate-feedback pattern as the Copy button). On success
  this reloads the group (clearing the banner) and - since `ResumeCopyGroupAsync` already fires
  `CopyService.GroupsChanged` - the NavMenu's icon flips back to green in the same moment, no separate wiring
  needed.

Verified via UI build only.

## 🟢 UX: Positions page polish - dialog widths, blank line, filter/sort, unified notification format

Five explicit asks in one pass, all on the positions dashboard / its dialogs:

1. **Detail-history dialog too narrow, forced a horizontal scrollbar.** The inner content had a hardcoded
   `width: 600px`, and long unbroken values (`RawJson`, `ClientOrderId`, etc.) had no wrap CSS, so they
   forced overflow regardless of dialog width. Fixed: content is now `width: 100%` inside the dialog
   (`PositionHistoryDialog.razor`), the caller passes `DialogOptions { MaxWidth = Medium, FullWidth = true }`
   (`CopytradingPositionsPage.ShowHistoryAsync`), and both the header and every field value get
   `overflow-wrap: anywhere` / `word-break: break-word` so nothing can force horizontal scroll again.
2. **Price-tolerance-retry dialog had no visible blank line between the error and the question**, even
   though the message string already had `\n\n` in it - plain HTML collapses newlines. Fixed:
   `MessageDialog.razor`'s content now renders with `white-space: pre-line`, so existing `\n` sequences in
   any caller's message (not just this one) actually produce line breaks.
3. **Filter + sort on the positions table**, for faster triage with many open positions (68 in the reported
   case). Added: a Symbol text filter (toolbar textbox, live substring match); click-to-sort headers for
   Symbol, Value, and PnL (one active at a time, arrow indicator, click again to reverse direction) plus a
   small "€/%" toggle next to PnL controlling which value is used to sort (both are always displayed
   regardless); and a "Copy needed" toggle on the status-icon column that groups rows still needing a Copy
   to the top *in addition to* whichever of Symbol/Value/PnL is active, not as an alternative to it (explicit
   requirement - e.g. "all Copy-needed first, then Symbol ascending" within that group). Symbol sort always
   keeps Long before Short within the same symbol regardless of direction. The Copy button's own `Disabled`
   condition and the "Copy needed" grouping now share one `CanCopy` predicate so they can't drift apart.
4. **Notification format unified**: Copy/Close Snackbar toasts (success and failure) now read
   `"{Symbol}: {Aktion} / erfolgreich|fehlgeschlagen"` (e.g. `"BTCUSDT: Copy to Child / fehlgeschlagen"`)
   instead of the old free-form text and the generic app-wide `NotifyError` formatting - built as a small
   `NotifyAction` helper local to this page rather than changing `RestService.NotifyError` itself, since that
   helper is shared app-wide and this format was only requested for Copy/Close here. Error detail that used
   to ride along in the toast text is gone from the toast itself - it's still fully available in the
   Detail-history popup (point 5), which was already the intended home for it per that dialog's own comment.
5. **Detail-history entries reformatted to match point 4**: each entry's header is now
   `"{Symbol}: {Aktion} / erfolgreich|fehlgeschlagen"` too (`PositionHistoryDialog.HeaderText`), instead of
   the raw `EventType` enum name. Aktion prefers the payload's own `Action` field when present (ManualSync →
   "Copy to Child", ManualClose → "Close", AutoSync → "Auto Copy" - more specific than the EventType a
   failure gets logged under, e.g. a failed manual sync is logged as `EventType.Error`) and falls back to a
   friendly label per `EventType` otherwise. Status suffix comes from `Level` (Error → fehlgeschlagen, Info →
   erfolgreich, Warning → no suffix, since e.g. a `RequiresManualSync` flag flip isn't a pass/fail outcome).

Verified via UI build only (no Razor-component test harness in this codebase) - needs a manual check on the
real 68-position group for the sort/filter interactions and dialog widths.

## 🔴 Bug — resolved: Positions page froze the whole UI under real ticker load

Reported live: "Die Copytrading Positionsseite mit den 68 Positionen ist viel zu langsam... Browserfenster
vergrössert und das Layout war nach 2 min immer noch nicht angepasst. Ich kann in dieser Zeit kein Copy
anklicken." Root cause: `CopytradingPositionsPage.OnTicker` called `StateHasChanged()` on *every single*
incoming price tick. `PositionRow` is a plain object, not its own Blazor component, so each call re-rendered
the *entire* `MudTable` (all ~30-40 concurrently subscribed symbols across 68 positions). Blazor WASM is
single-threaded - with real Bybit Demo Trading market activity producing multiple ticks/second across that
many symbols, this meant dozens of full-table re-renders per second, permanently pinning the UI thread and
starving everything else (clicks, resize/layout) for as long as the page stayed open.

Two contributing factors, also fixed:
- `EnabledExchanges` was unset app-wide, so `TickerPublishService` subscribed to *every* supported exchange
  (including OKX) regardless of what the user actually trades (all 10 `UserApiKeys` are Bybit) - visible in
  the logs as constant "OKX Ping timeout, reconnecting" noise adding extra background instability. Set to
  `"Bybit"` in `appsettings.Development.json` (server restart required to take effect - config is read once
  at startup by each singleton service's constructor).
- The scrolling symbol-price header (`SymbolScollerComponent`) ran unconditionally on every page, adding its
  own 30s poll + re-render on top. Now hidden on all `/copytrading` routes (`MainLayout.razor`).

**Fixed (main fix)**: `OnTicker` no longer calls `StateHasChanged()` directly - it just updates
`row.LivePrice` and sets a `_renderPending` flag. A single `System.Threading.Timer` (started once in
`OnInitialized`, 500ms interval) is now the only thing that calls `StateHasChanged()`, and only when there's
actually a pending update. This decouples render frequency from tick frequency entirely: render rate is
capped at 2/s regardless of how volatile the market or how many symbols are subscribed, while all rows still
update live (just batched) since the underlying `LivePrice` writes are untouched. Verified via build; not
unit-testable (pure Blazor rendering-cadence behavior, no `CopyControllerPositionsTests`-style harness
exists for Razor components in this codebase) - needs a manual re-check on the real 68-position group to
confirm the freeze is gone.

## 🔴 Bug — resolved: reconnect storms flooded the Snackbar queue and froze the UI

Reported live: "Zwischendurch war die UI eingefroren. Notifications bleiben sichtbar und ich kann sie nicht
wegklicken." Root cause found in `UserSubscriptionService.ProcessConnectedChange`
(`CryptoManager.Net.Server/CryptoManager.Net.Subscriptions.User`): each user-data tracker (Balance, Order,
Trade) reports its own connect/disconnect independently via `OnConnectedChange`, and every single one of
those fired its own "Websocket auth subscription restored/interrupted" Snackbar in `MainLayout.razor` -
with no `type` even included in the `SubscriptionEvent` sent to the client, so the 3 near-simultaneous
toasts weren't even distinguishable, just noise. Confirmed live in the log: the browser's own websocket to
this app's backend reconnects periodically (`UserSubscriptionService: Connecting user subscriptions for
user 1`, seen roughly every few minutes) - each reconnect tears down and rebuilds every tracker from
scratch (`UnsubscribeAsync` fully closes the socket once the last browser tab disconnects), so every
reconnect produced a fresh burst of "Restored" toasts. With `MaxDisplayedSnackbars = 5` and no dedupe, a
burst like this queues up and drains slowly (each visible toast waiting out its own auto-dismiss timer)
faster than the next burst arrives with more - explaining both symptoms: the notifications that seemingly
"wouldn't go away" (new ones kept queuing behind them) and, very plausibly, the perceived UI freeze (the
render thread working through a backlog of toast animations).

**Fixed**: `ProcessConnectedChange` now tracks, per `(userId, exchange)`, how many of that exchange's
tracker types are currently disconnected, and only forwards a status event on the aggregate 0→1
(Interrupted) or 1→0 (Restored) transition - collapsing what used to be up to 3 near-duplicate toasts per
blip down to exactly 1. Verified via build + full existing suite (201 tests still passing) - no dedicated
regression test added since this is a low-level connection-plumbing aggregation, not business logic, and
`UserSubscriptionService` has no existing test harness to extend cheaply.

## 🔴 Bug — resolved: Copy syncs fired back-to-back all showed as "timeout" even though they succeeded

Reported live: "mehrere Copy direkt nacheinander gestartet. Diese haben alle Timeouts." Checked the DB
journal for the affected link (group 6 / link 7, CT02-Demo): both underlying manual syncs (CRVUSDT,
APEUSDT) actually completed successfully - their `CopyTrade` rows show `Status=Copied` with `ChildQty`
exactly matching the target, timestamped only ~1s apart - a few seconds after the UI had already reported a
timeout for both. Root cause: `SyncPositionAsync` deliberately runs with `CancellationToken.None` (a
client-side disconnect must never abort a real, in-flight exchange order - see the comment already on that
line), so the *server* keeps working past the UI's HttpClient timeout, but the *browser* still shows a
false-failure toast the moment its own timeout fires. 45s (already raised once before, from an original
15s) still wasn't enough headroom for a burst of several manual syncs fired close together, since their
sequential exchange calls (position-mode lookup, max-qty lookup, order placement, fill-confirmation poll -
possibly repeated per chunk for a split order, see the max-order-quantity fix above) queue up against the
same child account's REST connection instead of running in isolation, so worst-case latency scales with how
many are in flight, not just one request's own cost.

**Fixed (partial, pragmatic)**: raised the UI's HttpClient timeout from 45s to 90s
(`CryptoManager.Net.UI/Program.cs`) - enough headroom for the observed case. Combined with the Copy-button
spinner above (which stops the *same* row from being fired twice), this should cover normal usage. Not a
complete fix for an unbounded burst of manual clicks across many rows - a proper server-side per-account
queue would be the robust long-term answer if this keeps recurring, but wasn't warranted yet given the
concrete evidence only showed a two-request burst.

## 🟢 UX: Copy button gives immediate feedback while a manual sync is in flight

Explicit ask: clicking Copy gave no visible feedback until the REST round-trip finished, so a slow/failed
sync looked identical to "nothing happened" at the moment of the click. `CopytradingPositionsPage`'s
`PositionRow` gained an `IsSyncing` flag, set the instant `SyncAsync` is invoked (before the awaited call) -
the button disables immediately and swaps its label for a `MudProgressCircular` spinner. On success the flag
is deliberately never reset: `LoadPositionsAsync` replaces `_rows` with fresh `PositionRow` instances anyway,
so the button naturally lands in its normal disabled-because-in-sync state without a visible re-enable
flicker in between. On failure (including a declined price-tolerance retry) the flag is reset and the button
re-enabled so the user can immediately retry.

## 🔴 Bug — resolved: positions dashboard only ever showed 20 of 68 real Master positions on Bybit

Reported live: "Bybit CT02" Master account holds 68 open positions, group "CT02-Demo" only ever showed 20.
Root cause confirmed by cloning `Bybit.Net` at the exact installed tag (6.13.0) and reading its shared-API
adapter source directly: `CryptoExchange.Net.SharedApis.GetPositionsRequest` has no limit/pagination
parameter at all, and Bybit.Net's own shared `IFuturesOrderRestClient.GetPositionsAsync` implementation
calls the native endpoint with no `limit` and no cursor-following - silently capped at Bybit's own default
page size (20) for that endpoint, with no way to reach the rest through the shared layer.

**Fixed**: `SdkChildTradingClient.GetPositionsAsync` bypasses the shared wrapper for Bybit + PerpetualLinear
(same bypass pattern as the other Bybit-only lookups in this file), calling the native
`Bybit.V5Api.Trading.GetPositionsAsync` directly with `limit: 200` and following `NextPageCursor` in a loop
until exhausted, for both the USDT and USDC settle assets (a single `SettleAsset` exchange parameter only
ever returns one of the two margin currencies - the same limitation `GetPositionMarginModesAsync` already
had to work around). Not unit-testable through `FakeChildTradingClient` (the fake doesn't simulate Bybit's
artificial page cap or cursor pagination) - verified by build + full existing suite (201 tests still
passing) plus manual confirmation against the real Master account.

## 🔴 Bug — resolved (severe): manual sync failed outright when the required delta exceeded Bybit's max Market order size

Reported live: MASKUSDT Long in group "CT02-Demo" (Master on Bybit Live, Child freshly linked to Bybit
**Demo Trading** - the earlier price-tolerance investigation's recommended fix) couldn't be synced, while
every other symbol in the same group succeeded. Journal showed a *different* error from the earlier
30208/30209 price-band cases: Bybit `10001 "The number of contracts exceeds maximum limit allowed: too
large, order_qty:1300550000000 > max_qty:1200000000000"`. Root cause: the link runs Factor 5x, and the
Master's MASK position was large enough that the resulting Child delta (13,005.5 MASK) exceeded Bybit's cap
on a single Market order for that symbol (~12,000 MASK) - nothing to do with price/slippage, a completely
separate exchange-side limit this app never checked before placing an order.

**Fixed**: new `IChildTradingClient.GetMaxMarketOrderQuantityAsync` (Bybit-native, `LotSizeFilter.
MaxMarketOrderQuantity` - not exposed by `SymbolRules`/SharedApis at all, same bypass pattern as the other
Bybit-only lookups in this file). `SyncChildToMasterAsync` now splits a delta larger than that limit into
several sequential Market orders (each rounded to the symbol's quantity step, the last chunk absorbing any
rounding remainder so the total still lands exactly on the desired quantity) instead of sending one
oversized order and failing outright. A normal sync - the overwhelming majority - still places exactly one
order, unchanged.

**Partial-fill safety**: if a later chunk fails (placement rejected, or accepted but never filled) after
earlier chunks already succeeded, the DB bookkeeping now records only what *actually* filled - not the
original full target - and the link stays flagged `RequiresManualSync`. This mirrors the same
"DB must match reality, not intent" principle the single-order fill-confirmation poll already enforces;
without it, a partially-split sync could silently under-report what's really on the Child account. New
tests: `SyncPositionAsync_DeltaExceedsMaxOrderQuantity_SplitsIntoMultipleOrdersSummingToTarget`,
`SyncPositionAsync_MiddleChunkFails_RecordsOnlyTheActuallyFilledQtyAndStaysFlaggedOutOfSync` (the latter
needed a new `FakeExchangeState.FailPlaceOrderCallNumber` - fails a specific call by number rather than
just "the next one", since a middle-chunk-fails scenario needs earlier chunks to succeed first). 201 tests
passing.

## 🟢 Feature: allow deleting a group/link even with open trades (explicit override)

Explicit ask, arising from Coin02's Master/Child environment mismatch (Master on Bybit Live, Child on
Testnet - see the price-tolerance investigation above) making its trades effectively un-syncable and the
configuration worth just removing. `DeleteGroupAsync`/`DeleteLinkAsync` gained an optional `force` parameter
(default `false` - existing behavior unchanged) that bypasses the open-trades guard. Deliberately still a
two-step flow, not a silent bypass: the normal delete confirmation runs first; only if the server actually
rejects it for open trades does a second, explicit dialog appear ("still has open copy trades... any real
position on the exchange stays open and needs closing separately - delete anyway?"), and only on confirming
that does the client retry with `force: true`. Force-deletes are still journaled with the open-trade count
(`ForcedWithOpenTrades`/`OpenTradeCount`) so an abandoned-with-open-trades deletion is visible after the
fact, not just silently allowed. New tests: `DeleteLinkAsync_HasCopiedTradeWithForce_DeletesAnyway`,
`DeleteGroupAsync_LinkHasOpenTradeWithForce_DeletesAnyway` (alongside the existing non-forced tests, which
still pass unchanged - the default behavior is untouched). 199 tests passing.

**Not touched by this**: deleting never affects the actual exchange position - only this app's DB
tracking/awareness of it. Any real open position from a force-deleted config needs closing separately
(Close button before deleting, or manually on the exchange).

## 🟢 Feature: proactive "not tradable on Child" check + a price-tolerance retry prompt for manual sync

Two explicit asks, both from real live friction on the positions dashboard.

**1. FILUSDT couldn't be manually copied - it isn't listed on the Child exchange at all.** Clicking Copy for
a symbol the Child doesn't trade only ever surfaced as an opaque order-placement failure after the click.
`CopyController.GetPositionsAsync` now checks, for every row where the Child doesn't hold the position yet,
whether the symbol is even tradable there (`IChildTradingClient.GetAllSymbolRulesAsync`'s existing
`SymbolRules.Trading` flag - already used for order sizing, just never checked here). New
`ApiCopyPosition.ChildSymbolTradable` - when false, the Copy button is disabled (with a tooltip) and a
journal entry is written so the reason is visible in the row's Detail history, instead of only failing
silently after a click. The check is deduped against the most recent trade-less journal entry for that
exact position, so repeated page loads/refreshes while the condition persists don't spam a fresh entry every
time. New tests: `GetPositionsAsync_ChildDoesNotHoldSymbolAndItIsNotTradableThere_MarksChildSymbolTradableFalseAndLogsOnce`
(including the dedupe check) and `GetPositionsAsync_ChildAlreadyHoldsSymbol_ChildSymbolTradableStaysTrueRegardlessOfListing`.

**2. Repeated Bybit price-band rejections (1INCHUSDT Short, again after the earlier LINK/NEAR fixes)** -
instead of just failing, the manual sync flow now offers a one-click escalation. `PlaceMarketOrderAsync`'s
Bybit-native slippage tolerance (previously hardcoded 5%, see the improvement above) is now an optional
parameter threaded all the way from `CopyController.SyncPositionAsync` down to the native Bybit call - a
manual sync can request a larger tolerance explicitly. The raw Bybit error code is now embedded in the
returned error message (`"[30208] ..."`) so the UI can reliably detect this specific rejection class rather
than pattern-matching human-readable text. On that specific failure, `CopytradingPositionsPage` shows a
dialog with the error and asks whether to retry with a larger tolerance (10%, Bybit's documented max) - "No"
logs the decision via a new `POST .../sync-retry-declined` endpoint (visible in Detail history alongside the
original failure), "Yes" retries once with the higher tolerance. `RestService.NotifyError` widened from
`protected` to `public` so the page (holding `CopyService` by composition, not inheritance) can still show
the exact same default error snackbar for every other failure without duplicating its formatting. New tests:
`SyncPositionAsync_OrderPlacementFails_ErrorMessageWrapsRawErrorCodeInBrackets`,
`SyncPositionAsync_WithCustomSlippageTolerance_PassesItThroughToTheOrder`,
`LogSyncRetryDeclinedAsync_WritesAJournalEntryVisibleInPositionHistory`.

197 tests passing. Both server and UI build clean.

## 🔴 Bug — resolved (severe, upstream SDK bug worked around): GetPositionModeAsync crashed for any symbol already synced on both Hedge sides

Reported live: manually syncing MASKUSDT in group "Coin02" failed with
`Unknown | Sync Copy Position | Sequence contains more than one element` - visible in the UI for the first
time thanks to the exception-handling fix above, which is exactly what let this get diagnosed instead of
just showing "Internal server error".

Confirmed via direct DB query: the Child already held **both** a Long and a Short MASKUSDT `CopyTrade`
(`Status = Copied`) on that link - i.e. a symbol already fully Hedge-synced on both sides. Traced the crash
to Bybit.Net's own `SharedApis` adapter (cloned the exact installed `Bybit.Net 6.13.0` tagged source from
GitHub to confirm, not guessed): `IPositionModeRestClient.GetPositionModeAsync` calls
`Trading.GetPositionsAsync(category, symbol, limit: 1, ...)` and then `result.Data.List.Single()`, assuming
`limit: 1` guarantees at most one row back - but Bybit's API returns **both** position rows for a symbol
already holding Hedge-mode Long+Short regardless of that limit, so `.Single()` throws exactly this generic
LINQ exception. This is an upstream SDK bug, not something in this app's own code - and it sits on the hot
path of both `SyncChildToMasterAsync` (manual sync) *and* the automated copy path
(`ResolveOrderPositionSideAsync`, called from every entry/exit/TP-SL handler), so it would have silently
broken **automated** copying too for any symbol that reaches this fully-both-sides-synced state, not just
manual syncs - MASK just happened to be the one manually retried while already in that state.

**Fixed**: `SdkChildTradingClient.GetPositionModeAsync` bypasses the shared wrapper for Bybit (same
established pattern as the slippage-tolerance and margin-mode workarounds above) - calls
`_client.Bybit.V5Api.Trading.GetPositionsAsync(Category.Linear, symbol: ..., ct: ct)` without a limit and
derives the mode itself (any row with `PositionIdx != OneWayMode` → Hedge, otherwise OneWay) instead of
relying on there being exactly one row. Documented in the new `Api-Exceptions.md` (section 1.2) alongside
the other Bybit-specific bypasses, explicitly flagged as an upstream bug rather than a SharedApi gap.

**Not unit-testable** for the same reason as the other native-Bybit-client bypasses - `FakeChildTradingClient`
exercises the app's own abstraction, not the real SDK. 192 tests passing (unchanged - this fix only touches
the real-SDK code path).

## 🟢 Feature: per-position history popup on the positions dashboard

Explicit ask: a "Detail" button (sheet icon) in the positions table's last column, opening a popup showing
every action for that specific position - entry, TP/SL changes, enlargements, manual sync/close attempts,
errors - newest first, with the copy status/error message visible directly (not just in a snackbar that
disappears).

The underlying journal infrastructure (`CopyJournalEntry`, `ICopyJournal.LogAsync`, the paginated
`GET copy/journal` endpoint) already existed from an earlier phase, logging a `{Before, After}` JSON blob
per event - but nothing in the UI ever consumed it, and it has no way to filter down to one specific
position (only groupId/eventType/date range).

**New**: `GET copy/groups/{id}/positions/{symbol}/history?childAccountId&side`
(`CopyController.GetPositionHistoryAsync`) - not paginated (a single position's history is expected to stay
small, unlike the group-wide journal). Combines two sources: entries tied to a `CopyTrade` for this exact
(link, symbol, side) - covers the bulk of the lifecycle - plus trade-less entries (manual sync/close errors,
the One-Way/Hedge-mode refusal, etc., which fire before or without ever creating a `CopyTrade` row) matched
by inspecting their JSON payload's `Symbol`/`LinkId` fields directly, since those aren't queryable columns.
New `PositionHistoryDialog.razor`, opened from a new icon button in the existing "Actions" column, renders
each entry generically from its raw JSON (Level icon, EventType, timestamp, then every non-null field from
the payload with `Message`/`Reason`/`RejectReasonCode`/`ErrorCode` surfaced first) rather than hand-formatting
per event type - robust to future payload shape changes without needing this dialog touched again.

**Bug fixed along the way**: the UI's `CopyJournalEventType` enum (`ApiCopyJournalEntry.cs`) was missing
12 values that exist server-side (`ManualSync`, `ManualClose`, `PartiallyClosed`, `DailyLimitExceeded`, all
8 granular Master TP/SL/entry/exit event types) - `JsonStringEnumConverter` throws on an unrecognized name
rather than defaulting, so the (previously unused) journal endpoint would have thrown and broken the whole
response the moment a group's history included any of these - which, for this exact feature, is immediately
and often (`ManualSync`/`ManualClose` are core to what this popup shows).

New test: `CopyControllerPositionsTests.GetPositionHistoryAsync_ReturnsTradeLinkedAndTradelessEntriesForThisPositionOnly_NewestFirst`.
192 tests passing.

## 🟢 Verified (no change needed): the positions dashboard's Copy button already reflects live exchange state, never the DB

Asked explicitly: after a server restart, a position that's actually in sync (by volume) must not have an
active Copy button - checked against the real exchange state, not the DB.

Traced end to end: `CopytradingPositionsPage.razor`'s Copy button (`Disabled="@(context.Data.IsInSync || ...)"`)
uses `ApiCopyPosition.IsInSync`, which `CopyController.GetPositionsAsync` computes fresh on every page
load/refresh from `masterClient.GetPositionsAsync(ct)`/`childClient.GetPositionsAsync(ct)` - live REST calls
to the exchange, via `CopySyncCalculator.IsInSync`. It never reads `CopyLink.RequiresManualSync` (the DB
flag) at all - that flag only gates whether the *automated* entry-copy path
(`CopyTradeExecutor.HandleEntryFilledAsync`) may open/enlarge a Child position; the dashboard button doesn't
need or use it. `PositionReconciliationService.ReconcileSyncStatusAsync` (which sets/clears that DB flag) is
independently also live-based, for the same reason. No DB-derived staleness path exists here today - already
satisfies the requirement, nothing changed. If this is still observed live, it's most likely stale
client-side Blazor state from a page that was already open *before* the restart (this app has no periodic
position polling - only an explicit page load or the Refresh button re-fetches) rather than a fresh load
after restart; a hard refresh (F5) after the restart should already show correct state.

## 🟢 Improvement: unhandled exceptions reached the UI as an opaque "Internal server error" instead of the real message

Reported live: LINK and LTC manual syncs kept failing (LTC specifically as a bare "internal server error"),
but there was no way to see *why* from the UI - and the underlying cause needed a real error message to
diagnose further, not another guess.

Root cause: `RestService.ParseError` (`CryptoManager.Net.UI/Services/Rest/RestService.cs`) special-cased
HTTP 500 with a hardcoded `"Internal server error"` message, discarding whatever the response body actually
contained - and every `GetAsync`/`PostAsync`/`PutAsync`/`DeleteAsync` variant only ever read the response
body when `IsSuccessStatusCode` was true, so a 500's body was never even parsed in the first place. On the
server side there was no global exception handler either - an unhandled exception (a bug, not a normal
`ApiResult.Error(...)` business failure) fell through to a bare, bodyless 500 with nothing useful to read
even if the client had tried.

**Fixed**: new `ExceptionHandlingMiddleware` (`CryptoManager.Net.Server/CryptoManager.Net/ExceptionHandlingMiddleware.cs`),
registered first in the pipeline (right after CORS, so the error response still carries CORS headers) -
catches any exception that escapes a controller action and returns the same `ApiResult` JSON shape the UI
already parses everywhere else (`Success: false`, the real `ex.Message`), instead of an empty 500.
`RestService`: the body is now read for a 500 response too (all 15 call sites), and `ParseError` uses the
parsed error when available, only falling back to the generic message if the body genuinely couldn't be
parsed (e.g. a failure that somehow occurs outside the new middleware).

**Not a fix for LINK/LTC itself** - this only makes the *next* attempt's real error visible in the UI
instead of guessing from server logs. Needed a full rebuild+restart of *both* the server and the Blazor UI
(client-side fix, not just server) before retrying.

## 🔴 Bug — resolved (severe, corrects an earlier misdiagnosis): Bybit Market orders were rejected by Bybit's own slippage protection, unrelated to the reference-price fix below

Reported live, persisting *after* the "stale reference price" fix below had already been deployed: LINKUSDT
manual sync kept failing identically - `-10020 ... order price is higher than the maximum buying price`
(Bybit error `30208`). Since the previous fix specifically targeted the reference price, an unchanged error
after deploying it meant that fix's premise needed re-checking rather than assuming a second, unrelated
cause.

Verified by reflecting on the actually-installed `Bybit.Net 6.13.0`/`CryptoExchange.Net 11.2.1` packages
(cloned the matching tagged source from `JKorf/Bybit.Net` and `JKorf/CryptoExchange.Net` on GitHub, plus a
throwaway console app to inspect the live object graph - the pattern already used earlier this session for
`AutoTimestamp`): Bybit's shared `PlaceFuturesOrderAsync` implementation declares **zero**
`RequiredOptionalParameters` for `Price` (`new PlaceFuturesOrderOptions(true)`, confirmed via
`opts.RequiredOptionalParameters.Count == 0` at runtime). `SdkChildTradingClient.PlaceMarketOrderAsync`'s
own gate (`if (... RequiredOptionalParameters.Any(x => x.Name == "Price")) futuresPrice = referencePrice;`)
therefore always evaluated to `false` for Bybit - **no reference price, fresh or stale, was ever actually
being sent to Bybit for a Market order, before or after that fix**. The fix wasn't wrong to make (a fresher
reference price is still correct for Spot and any future non-Bybit futures exchange, where the gate can be
`true`), but it could never have addressed this specific rejection, since Bybit Market orders here really
are plain, priceless Market orders.

The real cause: Bybit's own V5 API applies an **internal slippage-protection band** to Market orders
(rejecting a fill that would move too far from the current price) using an *undocumented default tolerance*
- independent of anything the client sends - which is apparently tight enough to reject on some
symbols/conditions (confirmed live and repeatable for `LINKUSDT`, previously also the underlying mechanism
behind the `NEARUSDT` "accepted but never fills" case investigated earlier, which was actually the *same*
protection rejecting/starving the order, not a stale-price coincidence). Bybit's native API (undocumented in
`CryptoExchange.Net`'s exchange-agnostic SharedApis, only on Bybit's own client) exposes an explicit override
for exactly this: `slippageToleranceType`/`slippageTolerance` on `/v5/order/create`, confirmed via Bybit's
own API docs (`Percent` type: `slippageTolerance` is a plain percentage, range `[0.01, 10]`, formula
`highest buy price = ask1 × (1 + slippageTolerance × 0.01)`).

**Fixed**: `SdkChildTradingClient.PlaceMarketOrderAsync`'s futures branch now special-cases Bybit, bypassing
the shared `PlaceFuturesOrderAsync` wrapper entirely and calling the native
`_client.Bybit.V5Api.Trading.PlaceOrderAsync(...)` directly (same bypass pattern already established by
`GetPositionMarginModesAsync` for a different Bybit-only gap) with `slippageToleranceType:
SlippageToleranceType.Percentage, slippageTolerance: 5m` - comfortably inside Bybit's allowed range and
generous enough not to reject under normal conditions, while still protecting against a genuinely broken
price. Applies to every `PlaceMarketOrderAsync` caller uniformly (manual sync, automated entry copy, manual
close, exit copy) since it's the same shared method - not just the manually-reported LINK case.

**Not unit-testable**: this is exchange-SDK integration code (constructs and calls the real
`Bybit.Net`/`CryptoExchange.Net` types directly, bypassing the app's own `IChildTradingClient` abstraction
that `FakeChildTradingClient` stands in for) - the existing 191 unit tests don't and can't exercise this
branch, they only cover `FakeChildTradingClient`'s independent fake implementation. Confirmed to *compile*
cleanly against the real installed packages; actual behavior against Bybit itself is unverified until
retried live. `CryptoManager.Net.Copytrading.LiveTests` exists for exactly this kind of verification but
requires live Bybit credentials this session doesn't have configured.

## 🟢 Improvement: proactively switch a still-OneWay Child to Hedge mode instead of only refusing/self-healing around it

Follow-up to the One-Way/Hedge netting bug above, requested explicitly: rather than only detecting and
refusing the dangerous case, actively switch the Child to Hedge mode for the symbol before it becomes a
problem, where that's actually possible.

New `IChildTradingClient.TrySetHedgeModeAsync(baseAsset, quoteAsset, ct)` (`SdkChildTradingClient`: Bybit's
shared `SetPositionModeAsync`, symbol-scoped). Returns `false` without throwing on an exchange rejection -
expected and common, since Bybit refuses a position-mode switch outright while the symbol has **any** open
position or active order, on either side. A `false` result changes nothing; callers keep using whatever
mode `GetPositionModeAsync` already reported.

Wired in at two different granularities, per the very different latency budgets of each call site:

- **Manual sync** (`SyncChildToMasterAsync`, the "Copy" button - explicitly user-triggered, comparatively
  rare): always attempts the switch first when the Child is still OneWay for the symbol, before any of the
  existing self-heal/refuse logic runs. In practice this only actually succeeds while the Child is flat for
  that symbol (Bybit's restriction above) - but that's exactly the common case for a first-time manual sync
  of a symbol the Child has never traded, so the account ends up correctly configured *before* it would
  otherwise hit the refusal case later.
- **Automated entry-copy** (`HandleEntryFilledAsync`): unconditionally checking/switching on every single
  trade would add an extra REST round-trip to the hot path for no benefit in the overwhelmingly common
  case. Only attempted inside the existing narrow branch that already detected a genuine opposite-side
  conflict (Master holds both sides, Child is OneWay and already holds the other one) - i.e. exactly the
  case that otherwise gets rejected. Per Bybit's restriction, this will typically still fail here too
  (there's already an open position on the symbol), so this mostly just means the rejection path is
  unchanged in practice - but costs nothing extra since that branch already does a `GetPositionsAsync` call,
  and it correctly self-resolves the rare case where the conflicting position closed in the meantime.

**Does not retroactively fix an existing conflict**: once the dangerous case has already been reached (Child
OneWay, holding the opposite side, Master holding both), the switch will almost always fail because that
open position is exactly what blocks it - manual intervention on the exchange itself (close one side, or
switch mode directly) is still required in that specific situation. This only prevents *reaching* that
situation in the first place, going forward.

New tests: `CopyControllerPositionsTests.SyncPositionAsync_ChildFlatInOneWayMode_SwitchesToHedgeBeforeOpening`
(switch succeeds, order placed with the correct `PositionSide`) and the existing OneWay-conflict tests for
both the manual and automated paths continue to pass unchanged, now exercising the switch-attempt-then-
fallback path (`FakeChildTradingClient.TrySetHedgeModeAsync` mirrors Bybit's "no open position" restriction
so both outcomes are actually covered, not just assumed). 191 tests passing.

## 🟡 Bug — resolved: manual Copy sync used a stale reference price, causing real (not just theoretical) order rejections

Reported live, follow-up to the fill-confirmation fix below: manually syncing LINK kept failing with
`Unknown | Sync Copy Position | -10020 Order placement failed: Failed to submit order(s). The order price is
higher than the maximum buying price.` The order type sent really is `Market` - but Bybit's futures adapter
declares `Price` as a required optional parameter even for Market orders (used internally as a price-band
anchor to simulate one, since Bybit's V5 API has no true unconditional Market order for this product type -
see the fill-confirmation entry below for the full mechanism). `SyncChildToMasterAsync` was passing
`masterPosition.AverageOpenPrice` for this - the Master's cost basis, which can be days/weeks stale for a
long-held position and far enough from the live price to fall outside Bybit's allowed band, so the order is
rejected outright before it ever has a chance to fill.

**Fixed**: added `IChildTradingClient.GetLastPriceAsync` (Futures: ticker `LastPrice`, falling back to
`MarkPrice`; Spot: ticker `LastPrice` - `SdkChildTradingClient` implementation uses the existing
`IExchangeRestClient.GetFuturesTickerAsync`/`GetSpotTickerAsync`, no new client/connection needed).
`SyncChildToMasterAsync` now fetches a fresh price via this and uses it as the reference price, falling back
to the old `AverageOpenPrice` behavior only if the ticker call itself fails. New test
`CopyControllerPositionsTests.SyncPositionAsync_UsesFreshTickerPriceNotStaleMasterEntryPrice`. 190 tests
passing.

**Not fixed / follow-up**: the automated entry-copy path (`HandleEntryFilledAsync`) still uses
`evt.Price` (the Master's own just-filled price) as the reference for its Market orders - not touched here,
since that price is inherently fresh at the moment of that event (unlike a manual sync against a
possibly-long-held position) and changing it wasn't part of what was reported.

## 🟡 Bug — resolved: a client-side UI timeout could abort a real, in-flight exchange order

Reported live: a manual "Copy" (sync) for LINK Long showed a Timeout exception as a browser snackbar right
after a fresh server restart, with **no trace at all** in the server log for that attempt (no Bybit calls,
no journal entries) - odd given the server was confirmed freshly built and running.

Root cause: `CopyController.SyncPositionAsync`/`ClosePositionAsync` passed `HttpContext.RequestAborted` as
the cancellation token all the way down into `CopyTradeExecutor`'s real order-placement and
fill-confirmation-poll calls. The UI's shared `HttpClient.Timeout` was 15s
(`CryptoManager.Net.UI/Program.cs`) - and the manual-sync flow's fill-confirmation poll (added in the fix
above) plus its several sequential Bybit REST calls can legitimately take longer than that under real
network/exchange latency. When the client gives up at 15s, its `HttpClient` aborts the underlying request,
which the server observes as `HttpContext.RequestAborted` - cancelling `ct` mid-flight, which can throw
inside whatever Bybit call happens to be running at that moment before it gets a chance to log anything,
explaining the complete absence of server-side log evidence. Worse than a UX annoyance: this can abort a
real order operation that's already been submitted to the exchange, mid-poll, with the app never finding
out whether it filled.

**Fixed**: `SyncPositionAsync` and `ClosePositionAsync` now pass `CancellationToken.None` to the
executor/exchange calls instead of `HttpContext.RequestAborted` - once the app has decided to place a real
order, a client disconnect/timeout can no longer cancel it mid-flight; the operation runs to a determinate
outcome (filled, rejected, or the existing fill-confirmation timeout) regardless of whether the browser is
still waiting. Also bumped the UI's `HttpClient.Timeout` from 15s to 45s
(`CryptoManager.Net.UI/Program.cs`) so a genuinely slower-but-successful sync doesn't surface a confusing
false-failure toast to the user.

**Not fixed / follow-up**: this same `HttpContext.RequestAborted` pattern is still used for read-only
endpoints in `CopyController` (positions list, sync-status) - left as-is deliberately, since cancelling a
read has no side effects and saves resources when the user navigates away.

## 🔴 Bug — resolved (severe): a Child stuck in One-Way position mode could have an existing position silently closed/replaced instead of getting an independent second one

Reported live: the Child had a real, standalone NEARUSDT **Short** position (opened earlier, no matching
Master counterpart at the time). The Master later independently opened a NEARUSDT **Long** (Master runs
Hedge mode, so both sides coexist there). Manually syncing that Master Long via the dashboard's "Copy"
button **replaced** the Child's Short with a Long instead of opening an independent Long alongside it - the
Short was gone.

Root cause: `CopyTradeExecutor.SyncChildToMasterAsync` and the automated `HandleEntryFilledAsync` path both
resolve whether to pass an explicit `PositionSide` to the exchange based on the Child's *current* position
mode (`GetPositionModeAsync` - Bybit sets this **per symbol**, not account-wide). For a One-Way-mode
symbol, orders are placed without a `PositionSide` and the exchange nets them against whatever the account
currently holds for that symbol - by design, this is also what lets the app self-heal a Child that's
genuinely on the wrong side by mistake (see `SyncChildToMasterAsync`'s doc comment, and the existing test
`SyncPositionAsync_ChildWronglyLongWhileMasterShort_FlipsToShortInOneOrder`). That self-heal assumption
silently broke when the Master itself legitimately holds **both** sides for a symbol at once but the Child
is still stuck in One-Way mode for it: the Child's single position slot isn't a mistake to correct, it's a
real, independent position - and a plain netting order against it closes/overwrites it instead.

**Fixed**: both `SyncChildToMasterAsync` (manual "Copy" button) and `HandleEntryFilledAsync` (automated
entry-copy path) now check, before placing an order for a One-Way-mode Child: does the Child already hold
an *opposite-side* position for this symbol, **and** does the Master also independently hold that opposite
side? If so, the order is refused instead of placed - no netting, existing position left untouched. Manual
sync journals a `CopyJournalEventType.Error` (`Reason: "ChildAccountNotInHedgeMode"`) and returns
`SyncOutcome.OrderFailed` with a message telling the user to switch the Child to Hedge mode for that symbol
first; the automated path rejects the `CopyTrade` with `RejectReasonCode: "ChildAccountNotInHedgeMode"` (the
existing `RequiresManualSync`/rejection UI surfaces this the same way as any other rejection). New tests:
`CopyControllerPositionsTests.SyncPositionAsync_ChildOneWayModeHoldsOppositeSideMasterHasBoth_RefusesInsteadOfNetting`
and `CopyEngineServiceTests.EntryFilled_ChildOneWayModeHoldsOppositeSide_RejectsWithoutNettingAgainstIt`. 189
tests passing.

**Action required on the exchange, not just in the app**: this only prevents the *app* from causing the
same damage again - it does not (and structurally cannot) restore the NEAR Short that was already replaced,
and it does not fix the underlying account configuration. On Bybit, switch the Child account to Hedge mode
specifically for **NEAR-USDT** (Contracts → Preferences → Position Mode, per-symbol) before syncing that
symbol again; the same per-symbol gap likely applies to any other symbol the Child has never manually
switched to Hedge mode, not just NEAR - worth checking for other Hedge-mode Master symbols against the
Child's actual per-symbol mode on Bybit before relying on Copy for them.

## 🔴 Bug — resolved (severe): manual "Copy" sync could mark a position as synced in the DB while the actual order never filled on the exchange

Reported live: after manually syncing 4 positions (AAVE Long, AAVE Short, NEAR Long, NEAR Short) via the
dashboard's "Copy" button, NEAR Short showed as synced (green dot briefly, `CopyTrade.ChildQty` matching
Master in the DB) but was **not actually present on the Child account** on Bybit. Traced via direct DB/log
inspection (group 4 "CoinTech01", link 5):

1. The Master's NEARUSDT Short position was fully closed and immediately reopened at a new size (136.8 →
   0 → 139) within ~100ms, right around when the user was syncing - two independent, already-correct
   safety nets handled this cleanly (the stale bootstrap row closed via `AlreadyFlatOnChild`; the new
   position's real `EntryFilled` event was correctly rejected with `ManualSyncRequired` since the link was
   still flagged) - reconciliation re-bootstrapped NEARUSDT Short a sweep later, and the user's follow-up
   manual sync then ran against it.
2. That manual sync's `CopyController.SyncPositionAsync` → `CopyTradeExecutor.SyncChildToMasterAsync` calls
   `PlaceMarketOrderAsync` with `masterPosition.AverageOpenPrice` as the reference price (used by exchanges
   that don't support a true unconditional Market order and instead simulate one via an aggressively-priced
   Limit order - confirmed live: **Bybit is one of these**). `AverageOpenPrice` is the position's *cost
   basis*, not a current market price - for a position that's been open even a couple of minutes, if the
   market has since moved away from it, Bybit either **rejects the order outright** (confirmed live and
   reproducible: `LINKUSDT` manual syncs failed repeatedly, even on retry, with
   `30208/30209: Failed to submit order(s). The order price is higher/lower than the maximum/minimum
   buying/selling price.`) or - the more dangerous case, confirmed for `NEARUSDT` Short - **silently accepts
   it as a resting, unfilled Limit order**. `SyncChildToMasterAsync` treated a successful order *submission*
   (`result.Success`) as equivalent to a successful *fill*, immediately writing the desired quantity into
   `CopyTrade.ChildQty` and clearing `RequiresManualSync` - with no confirmation the order ever actually
   executed. The stray, unfilled order was left resting on the exchange, invisible to the app.

**Fixed**: `SyncChildToMasterAsync` now reuses the same `PollForFillAsync` fill-confirmation helper
`HandleEntryFilledAsync` already relies on for the normal event-driven entry-copy path (this manual-sync
path never had it at all). If the order doesn't confirm filled within the poll window, the stray order is
best-effort cancelled (`CancelOrderAsync`), a `CopyJournalEventType.Error` is logged
(`Reason: "OrderNotFilled"`), and the method returns `SyncOutcome.OrderFailed` - `RequiresManualSync` stays
set and no `CopyTrade` row is created/updated, so the dashboard continues correctly showing the position as
out of sync instead of falsely marking it done. Also now uses the *confirmed fill price* (not the Master's
possibly-stale entry price) for `ChildEntryPrice` when bootstrapping a new `CopyTrade` row, since it's now
available. New test `CopyControllerPositionsTests.SyncPositionAsync_OrderAcceptedButNeverFills_ReturnsFailureCancelsOrderAndDoesNotMarkSynced`
(uses `FakeExchangeState.AutoFill = false` to simulate an order that's accepted but never fills). 187 tests
passing.

**Follow-up now fixed too**: the root *cause* of the stale reference price (`AverageOpenPrice` passed to
`PlaceMarketOrderAsync`) was left open here deliberately, on the reasoning that the remaining risk was a
*visible*, retryable rejection rather than a silent one. That turned out to still actively block real usage
(reported live: `LINKUSDT` manual sync kept failing with `-10020 ... order price is higher than the maximum
buying price`, i.e. exactly the predicted rejection, on every retry) - see "manual Copy sync used a stale
reference price" below for the actual fix (a new `IChildTradingClient.GetLastPriceAsync`).

## 🟢 Bug — resolved (cross-cutting, not Copytrading-specific): every Bybit REST call could silently fail account-wide due to local clock drift

Reported live as "no positions shown" on both the Futures Balances page and a Copytrading positions
dashboard for a specific account/group ("CoinTech01") - initially investigated as if it might be
account/config-specific (checked `CopyGroup.MasterTradingMode`, `UserApiKey.Invalid`, Master/Child
environment mismatch - all ruled out via direct DB inspection). The *actual* fix needed first was
upgrading two previously-silent failure paths (`BalancesController.ListFuturesPositionsAsync` was logging
at `Debug` - invisible at this app's default `Information` Serilog level; `SdkChildTradingClient.GetPositionsAsync`
wasn't logging failures *at all*) to `Warning` with the full Bybit error - see the "USDC settle-asset gap"
and observability fixes below. Once that was in place, the real log output showed the true cause, and it
had nothing to do with `CoinTech01`, hedge mode, or any Copytrading-specific code at all: **every** Bybit
REST call across **multiple, unrelated** API keys (`Bybit Test02`, `Coin01`, ...) was failing identically
with `10002 invalid request, please check your server timestamp or recv_window param`.

**Root-caused**: comparing the logged `req_timestamp`/`server_timestamp` values showed this machine's
clock running consistently ~1.6s *ahead* of Bybit's server clock. Bybit's timestamp validation allows a
request timestamp to be behind server time by up to `recv_window` (this app uses the 5000ms default), but
only allows it to be *ahead* by a fixed ~1000ms, independent of `recv_window` - so no amount of increasing
`recv_window` would have fixed this; the request was always going to be rejected once local-vs-server drift
exceeded that fixed ~1s ahead-tolerance. `CryptoExchange.Net`/`Bybit.Net` ship an `AutoTimestamp` option
specifically for exactly this (measures the client/server offset via a preliminary call and compensates
every signed request's timestamp with it, re-measured every `TimestampRecalculationInterval` - 1h default)
- but it **defaults to `false`**, and `Program.cs`'s `AddCryptoClients(...)` call never enabled it.

**Fixed**: `Program.cs` now passes a `bybitOptions` callback to `AddCryptoClients` setting
`options.Rest.AutoTimestamp = true`. Scoped to Bybit specifically (the only exchange with live evidence of
this) rather than all ~20 configured exchanges, to keep the change precisely scoped to what was actually
reproduced and verified - the same underlying local-clock-drift condition would equally affect any other
signature-based exchange API this app talks to, so revisit if the same symptom ever appears for a
different exchange. Recommend the user also check their machine's own clock sync (Windows time service) -
this app-level fix compensates for it going forward regardless, but a persistently-drifting local clock is
worth fixing at the OS level too.

Also fixed the same gap in `CopytradingLiveTests.cs`'s standalone `CreateBybitRestClient` helper - it
builds its own `BybitRestClient` directly rather than through `Program.cs`'s `AddCryptoClients` DI
registration, so it didn't inherit the fix and would hit the identical `10002` error if run on a
clock-drifted machine. Confirmed **not** needed for WebSocket connections (live tracking, ticker streams):
`BybitSocketOptions.AutoTimestamp` already defaults to `true` in the SDK (only the REST side defaulted to
`false`) - the symptom was always REST-only.

**When testing another exchange and seeing similarly inexplicable "empty results" or
auth/timestamp-flavored REST errors**: check the (now `Warning`-level, see above) logs for a timestamp
validation error first, then add that exchange's own equivalent of
`xxxOptions: options => { options.Rest.AutoTimestamp = true; }` to the same `AddCryptoClients(...)` call in
`Program.cs`, alongside the existing `bybitOptions` one - the property name/path may differ slightly per
exchange's own `*.Net` options type, but the concept (and the default-off REST behavior) is shared
infrastructure from `CryptoExchange.Net`, so it very likely applies the same way everywhere.

## 🟢 Bug — resolved: deleting a real, previously-used Copy group failed with an internal server error

Reported live directly after the fix above: "Ich kann die Copy Gruppe 'Bybit Test' nicht löschen internal
server error" (deleting the group now correctly passes the "any open trades?" check - `Cancelled` is no
longer mistaken for open - but the delete itself then throws). Root cause: `CopyJournalEntry.CopyTradeId ->
CopyTrade` is configured `DeleteBehavior.Restrict` in `TrackerContext.OnModelCreating` - not a mistake, but
forced: `CopyJournalEntry` is already reachable from `CopyGroup` via one cascading path
(`CopyJournalEntry.CopyGroupId -> CopyGroup`, `Cascade`), and SQL Server refuses to create a *second*
cascading path to the same table (`CopyJournalEntry.CopyTradeId -> CopyTrade -> CopyLink -> CopyGroup`,
all `Cascade`) - the migration would fail with error 1785 ("may cause cycles or multiple cascade paths") if
that second edge weren't `Restrict`/`NO ACTION`. Deleting a `CopyGroup` (or a single `CopyLink`) cascades
down and tries to delete its `CopyTrade` rows - but SQL Server's `NO ACTION` check on `CopyTradeId` blocks
that delete for any trade a `CopyJournalEntry` still references via `CopyTradeId`, **even though that exact
journal row would itself also be deleted a moment later** via the (unrelated, from the constraint's point
of view) `CopyGroupId` cascade path - `NO ACTION` doesn't reason about "it'll be gone anyway via a different
path" within the same statement. "Bybit Test" is a group with real trading history from this whole
session (`Copied`/`TpSlSynced`/`PartiallyClosed`/`Closed`/... journal entries, virtually all tied to a
specific `CopyTradeId`), so it hit this on the very first real-world delete attempt; the earlier
`CopyDeleteTests.cs` regression tests didn't catch it because they only seeded bare `CopyTrade` rows,
never an actual `CopyJournalEntry` referencing one via `CopyTradeId`. Manifested as an unhandled
`DbUpdateException`/`SqlException` (nothing in `DeleteGroupAsync`/`DeleteLinkAsync` catches it) -> ASP.NET
Core's default handler -> HTTP 500, not the intended `ApiErrors.CopyGroupHasOpenTrades`/`CopyLinkHasOpenTrades`.

**Fixed**: new `CopyController.DetachJournalEntriesFromTradesAsync` explicitly loads and nulls
`CopyTradeId` (not deletes - keeps the historical log entry's text/timestamp/event type intact; the column
is nullable specifically to support this) on every `CopyJournalEntry` referencing one of the about-to-be-
cascade-deleted trades, called right before the group/link removal in both `DeleteGroupAsync` and
`DeleteLinkAsync` - by the time the cascade reaches those `CopyTrade` rows, nothing references them via
`CopyTradeId` anymore, so the `NO ACTION` check passes. For `DeleteLinkAsync` specifically (group survives,
only the link goes) this also means the group's journal history for that link's trades stays visible,
just detached from the now-gone trade rows, rather than either blocking the delete or silently
disappearing. New tests `DeleteLinkAsync_TradeHasJournalEntryReferencingIt_...`/
`DeleteGroupAsync_TradeHasJournalEntryReferencingIt_...` seed a real `CopyJournalEntry` (via
`CopyJournal.LogAsync`, not just a bare trade row) to reproduce the exact shape that broke live -
**caveat**: confirmed these pass even with the fix temporarily reverted, because the EF Core InMemory
provider (all unit tests here) doesn't enforce `DeleteBehavior.Restrict`/FK constraints the way SQL Server
does - they lock in the intended new behavior (`CopyTradeId` nulled, delete succeeds) but can't reproduce
the underlying DB-engine-level constraint violation itself; this project has no SQL-Server-backed test
infrastructure to do that. 186 tests passing.

## 🟢 Bug — resolved: a Child link (or whole group) could never be deleted again once it had a single Cancelled entry order

Reported live: "In einer Copyconfig kann ich keinen Child löschen" (can't delete a Child in a Copy config).
Root cause: `CopyController.DeleteLinkAsync`'s (and `DeleteGroupAsync`'s, same pattern) "does this link have
open trades" check treated any `CopyTradeStatus` other than `Closed`/`Rejected`/`Error` as "still open" -
which also caught `Cancelled`, even though `CopyTradeStatus.Cancelled`'s own doc comment is explicit about
what it means: "a mirrored entry Limit order was queued but the Master's own order was cancelled before it
ever filled - nothing was really opened." A `Cancelled` row is a normal, safe, fully-resolved lifecycle
outcome (see the Prompt-2.4 Limit-entry-mirroring feature - `HandleEntryOrderCancelledAsync`), not an error
and not anything still open on either account - but the delete guard treated it exactly like a live
`Pending`/`Copied` position, permanently blocking deletion of any link that had ever had so much as one
cancelled entry order, with no workaround short of editing the database directly.

**Fixed**: extracted the "terminal, safe to delete" status set into one shared
`CopyController.TerminalCopyTradeStatuses` array (`Closed`, `Rejected`, `Error`, `Cancelled`), used by both
`DeleteLinkAsync` and `DeleteGroupAsync` via `!TerminalCopyTradeStatuses.Contains(x.Status)` (translates to
a SQL `NOT IN`) instead of two independently-maintained `!= && != && !=` chains - the exact kind of
duplication that let this drift out of sync with `CopyTradeStatus` in the first place (the check was written
before `Cancelled` existed, and never revisited afterward). New tests
(`CopyDeleteTests.cs`): `DeleteLinkAsync_OnlyCancelledTrades_DeletesSuccessfully` (the exact regression),
`..._OnlyClosedRejectedErrorTrades_DeletesSuccessfully`, `..._HasPendingTrade_ReturnsErrorAndDoesNotDelete`,
`..._HasCopiedTrade_ReturnsErrorAndDoesNotDelete`, and the equivalent pair for
`DeleteGroupAsync`. 184 tests passing.

## 🟡 Open — improvement idea: a smarter, bounded automatic re-sync instead of today's flag-only behavior

**Implemented, see the "Per-Child out-of-sync recovery mode" entry near the top of this file** - the
"Automatic" `CopyLinkRecoveryMode` is exactly the bounded auto-resync described below, just gated on
price-improvement rather than a fixed %/time/reward-risk bound. Left this entry in place (not deleted) as
the historical record of the original idea and the reasoning behind it; the ideas NOT adopted (a
reward-risk-ratio check, an outage-length cutoff) remain open if ever revisited.

Tracked follow-up to the entry directly below this one. Today, any out-of-sync position (including one
orphaned by a server restart) is only ever flagged (`RequiresManualSync`) - never auto-corrected - and
requires a human to click "Copy" on the dashboard. That's the safe default, but fully manual for every
case, including ones where an automatic fix would clearly be fine (e.g. a few seconds of downtime with
negligible price movement - the exact scenario the user's own restart simulation for Trade 84 hit, where
re-syncing automatically would have been harmless).

**Idea** (from the user, not yet designed or implemented): allow automatic re-sync again, but only within
safety bounds that make an unattended re-entry/enlargement order defensible even after an unknown-length
outage or a fast market move - for example:
- Only auto-correct if the Master's current price has moved less than **x%** from the Child's original
  entry price (or from the Master's own entry price) since the divergence was last known to be in sync -
  bounds the "how stale is this fix" risk directly.
- Only auto-correct if doing so still leaves at least a **y:1** reward-to-risk ratio intact relative to the
  position's existing (or Master-mirrored) TP/SL - bounds the "is this still a trade worth being in"
  risk instead of just the price-drift risk.
- Possibly: only within the first N minutes of an outage, falling back to flag-only beyond that (splits the
  difference between "restart glitch" and "genuinely long outage").

None of this is implemented yet - needs a concrete threshold design (config per group/link? global
default?) and a decision on which of the above (or a combination) the user actually wants before touching
`ReconcileSyncStatusAsync` again.

## 🟢 Feature — resolved: orphaned/out-of-sync positions after a server restart are never auto-corrected, only flagged and shown in the dashboard (red/green sync dot)

Reported live via Trade 84: after a simulated server outage (restart), the Master's ETH position was
"orphaned" (flagged out of sync, no CopyTrade action taken) - so far, correct. But once a *new*, unrelated
BTC trade triggered another reconciliation sweep, ETH got automatically re-synced (a real order placed to
bring the Child back in line with the Master) without any human confirmation. In this particular test the
price had barely moved since the original entry, so it was harmless - but the user pointed out that after a
longer outage (e.g. 1 hour) or a fast market move, an unattended re-entry/enlargement order placed at
whatever price happens to be current when the sweep runs could be placed at a materially worse price than
intended, with no human in the loop to notice before it fires. This was working exactly as designed (see
the "auto-mirrored after a startup grace period" product decision further below) - the grace period just
turned out to be far too narrow: it only protects the first ~15s after startup, not "however long the
outage actually was."

**Fixed**: `PositionReconciliationService.ReconcileSyncStatusAsync` no longer places any order under any
circumstance - it only ever sets/clears `CopyLink.RequiresManualSync`, regardless of how many sweeps have
run. Re-syncing an out-of-sync position now always requires the human to click "Copy" on the dashboard.
Removed the now-dead `_hasCompletedFirstSweep`/`isFirstSweep` plumbing and the `IServiceScopeFactory`
dependency this method used to resolve `CopyTradeExecutor` for the auto-correction call (the manual "Copy"
button in `CopyController.SyncPositionAsync` still uses `CopyTradeExecutor.SyncChildToMasterAsync` directly
via normal request-scoped DI - unaffected). The dashboard (`CopytradingPositionsPage.razor`) gained a new
first column: a green dot when `ApiCopyPosition.IsInSync` is true, a red dot (with a tooltip explaining
"manual Copy required") when false - the same live, factor-normalized comparison the sweep itself uses,
computed fresh on every page load/refresh, not dependent on `RequiresManualSync` having been written by a
sweep yet. Tests updated: the old `..._SecondSweepStillOutOfSync_Automatically...` /
`..._SecondSweep_ChildWronglyLongWhileMasterShort_AutoCorrectsByFlippingToShort` tests (which asserted the
now-removed auto-correction) replaced with
`ReconcileAllAsync_OutOfSync_OnlyFlags_NeverPlacesOrder_EvenAcrossManySweeps` and
`..._ChildWronglyLongWhileMasterShort_StaysFlaggedNeverAutoFlips_EvenAcrossManySweeps`, each running 5
sweeps and asserting zero orders are ever placed; the untracked-position bootstrap test updated to expect
`ChildQty == 0`/`RequiresManualSync == true` after bootstrap (previously asserted the bootstrap was
immediately auto-corrected in the same pass). 178 tests passing. See the entry directly above this one for
the tracked follow-up on a smarter, bounded version of automatic re-sync.

## 🟢 Feature — resolved: full Hedge-mode support (Master and Child can each hold independent, simultaneous Long AND Short positions)

Reported live: "Der Börsenaccount läuft im Hedgemodus. Also kann gleichzeitig eine Long und eine
Shortposition geöffnet sein. Aktuell ist eine XRP Long und eine XRP Short offen. In der Tabelle wird aber
nur die Short Position angezeigt." Every piece of Short-support work earlier in this project (see the
"Short position copied as Long" entry below) had been built on an explicit, then-correct assumption: the
account runs Bybit's **OneWay** position mode, so at most one position per symbol can ever be open, and a
symbol string alone is always enough to identify "the" position. Confirmed with the user that **both**
Master and Child accounts actually run **Hedge mode** - that assumption is now false everywhere it was
baked in, and every symbol-keyed lookup across the copy pipeline needed to become a (symbol, side)-keyed
lookup instead.

Two independent Bybit adapter quirks made this more than a find-and-replace:
- `SetFuturesTpSlAsync`/`CancelFuturesTpSlAsync` compute Bybit's `positionIdx` from the request's
  **`PositionMode`** field: OneWay(1) → idx 0; anything else (including an unset/default value, which is
  `HedgeMode`, **not** OneWay - `SharedPositionMode.HedgeMode = 0`) → idx derived from `PositionSide`.
- `PlaceFuturesOrderAsync` computes `positionIdx` from a **different** field entirely - whether
  `PositionSide` is supplied at all: present → Hedge idx; absent → `PositionIdx.OneWayMode`. Passing
  `PositionSide` against a OneWay account/symbol (or omitting it against a Hedge one) is rejected by Bybit
  ("position idx not match position mode").

Both mode and side must therefore be threaded through explicitly and correctly everywhere an order or a
TP/SL is placed - there is no safe "leave it unset" default, since unset resolves to Hedge, not OneWay.

**Fixed**, comprehensively, across the whole pipeline:
- `IChildTradingClient`: `PlaceMarketOrderAsync`/`PlaceLimitOrderAsync` gained a `SharedPositionSide?
  positionSide` parameter (`null` = OneWay, a value = the exact Hedge slot); `SetPositionTpSlAsync`/
  `CancelPositionTpSlAsync` gained explicit `SharedPositionMode positionMode, SharedPositionSide
  positionSide` parameters (previously hardcoded to `SharedPositionSide.Long`/`SharedPositionMode.OneWay`
  in `SdkChildTradingClient` - silently wrong for every Short position and every Hedge account already).
  New `GetPositionModeAsync(baseAsset, quoteAsset, ct)` - needed specifically for placing a brand-new entry
  order, the one case with no existing live `SharedPosition.PositionMode` to read the mode from yet
  (`IPositionModeRestClient.GetPositionModeAsync` - Bybit configures this **per symbol**, not per account).
- `CopyTradeExecutor`: every handler (`HandleEntryFilledAsync`, `HandleExitFilledAsync`,
  `HandleTpSlEventAsync`, `HandleEntryOrderPlacedAsync`, `HandleEntryOrderMovedAsync`) now resolves the
  correct `positionSide` argument via a new `ResolveOrderPositionSideAsync` helper (queries the Child's
  mode, passes the side through only if Hedge) before placing any order or touching TP/SL.
  `HandleExitFilledAsync`/`HandleTpSlEventAsync` also now filter their `CopyTrade` lookups by `Side` (derived
  from the event's `PositionSide`) - previously they could grab **both** a Long and a Short row for the same
  symbol off one Master-side event, since a symbol no longer uniquely identifies one open trade.
  `SyncChildToMasterAsync` gained a required `positionSide` parameter and now matches the Master position by
  strict (symbol, side); the Child-side match is **mode-aware** - strict (symbol, side) under Hedge
  (independent slots must never cross-contaminate), but symbol-only under OneWay (preserves the existing
  self-heal behavior for "Child ended up on the wrong side of its one slot").
- `PositionReconciliationService`: every pass (`ReconcileGroupAsync`'s exit-divergence check and its
  untracked-position bootstrap, `ReconcileSyncStatusAsync`, `ReconcileTpSlAsync`) now iterates
  (symbol, side) pairs from `masterClient.GetPositionsAsync()` directly instead of a `HashSet<string>` of
  distinct symbols - the exact data loss that produced the reported symptom ("only the Short position shows
  up") lived here: collapsing two live positions for the same symbol down to a single symbol string
  necessarily drops one of them. The untracked-position bootstrap's `_pendingBootstrapCandidates` key and
  each bootstrapped `CopyTrade.MasterOrderId` now include the side too, so a simultaneous Long+Short
  untracked pair bootstraps as two independent rows instead of colliding.
- `CopyController`: `GetPositionsAsync` now pairs Master/Child positions by (symbol, side) - a symbol with
  both a Master Short and a Child Long produces **two** independent dashboard rows (each individually
  flagged out-of-sync) rather than one row that either merges them nonsensically or silently drops
  whichever side a plain `FirstOrDefault` didn't pick. `ClosePositionAsync`/`SyncPositionAsync` (and the
  underlying `/positions/{symbol}/close|sync` routes) gained a required `side` parameter so the dashboard's
  per-row Close/Copy buttons can disambiguate which of the two possible slots to act on. `ApiCopyPosition`
  (server and UI copies) gained a `PositionSide` field for this purpose.
- UI (`CopytradingPositionsPage.razor`, `CopyService.cs`): Close/Copy now pass the row's `PositionSide`
  through to the new required route parameter; the ticker-subscription map changed from "one row per
  symbol" to "a list of rows per symbol" (`Dictionary<string, List<PositionRow>>`), since a Long row and a
  Short row for the same symbol now legitimately share one ticker subscription and must both have their
  price updated on each tick, not just whichever row a plain overwrite happened to keep.

All 180 existing tests updated/passing plus new Hedge-mode-specific coverage (`ClosePositionAsync`/
`SyncPositionAsync` tests now require an explicit `side`; `GetPositionsAsync_MasterShortChildLong_...`
reworked to assert two independent out-of-sync rows instead of one merged row). Full solution (server +
UI) builds clean.

## 🟢 Bug — resolved: TP/SL sometimes never copied at all, even the very first time (race with the entry-fill pipeline)

Reported live via Trade 74/72 (SOLUSDT): after the previous fix (below), initial TP/SL still sometimes never
appeared - not delayed, never. Root-caused by adding temporary diagnostic logging directly to
`SdkMasterEventSource` (guessing `CryptoExchange.Net`'s own internal logger category names, "Bybit" and
"CryptoExchange.Net.Trackers", surfaced nothing at Debug level - our own code's logging was the only way to
get a definitive answer). The logs proved the Position tracker was healthy and delivered `tp=80 sl=60`
starting from its very first poll after session start - **14 seconds before** the corresponding CopyTrade
row (Trade 74) was even created. `MasterOrderClassifier.ClassifyPositionDiff` only emits `TpSet`/`SlSet` on
the transition from "no TP known" to "TP known" (deduped via a key with no timestamp component, so it never
re-fires once the value stops changing) - since the Order tracker (creates the CopyTrade row via
`HandleEntryFilledAsync`) and the Position tracker (fires `TpSet`) poll/push completely independently with
no ordering guarantee between them, a TP/SL that's already set by the time the Master's brand-new position
is first observed can have its one-and-only `TpSet` event arrive before `HandleEntryFilledAsync` has created
the row to attach it to - `CopyTradeExecutor.HandleTpSlEventAsync` then finds nothing open ("nothing open on
this child for this symbol to attach a TP/SL to"), silently no-ops, and the value is lost forever since nothing
ever re-emits it. The existing TP/SL reconciliation safety net couldn't catch this either - it only compared
the Child's live TP/SL against `CopyTrade.TpPrice` (the Soll value _the same broken event path_ was supposed
to have written), so a value that was never recorded anywhere had nothing to reconcile against.

**Fixed**: `PositionReconciliationService.ReconcileTpSlAsync` no longer trusts `CopyTrade.TpPrice`/`SlPrice`
as the desired value at all - it now derives the desired Child TP/SL **fresh every sweep directly from the
Master's own live position** (`masterPositions`, already fetched once per sweep in `ReconcileGroupAsync`),
translated through the exact same entry-price-ratio math `CopyTradeExecutor.HandleTpSlEventAsync` uses
(new `PositionReconciliationService.TranslateMasterPriceToChild`, and `MasterOrderClassifier.NormalizePrice`
widened from `private` to `internal` so both call sites share the same "0 means unset" convention). This
makes TP/SL reconciliation genuinely self-healing against a missed/raced event, exactly like
`ReconcileSyncStatusAsync` already is for quantity drift - it no longer matters whether the event-driven
path ever successfully recorded anything. Guarded against two new hazards this introduces: skips the symbol
entirely (leaves the Child's TP/SL untouched) when the Master has no live position at all for it (preserves
an intentionally-orphaned Child's own safety net rather than misreading "Master absent" as "Master wants no
TP/SL"), and also skips when either entry price needed for the ratio isn't known yet (Child's own fill not
yet confirmed) rather than misreading "can't compute" as "desired is null" and wrongly cancelling a
legitimate TP/SL. `ReconcileOneSideAsync` now also always writes the freshly-derived price into
`CopyTrade.TpPrice`/`SlPrice` (previously only touched inside the correction branches), so the DB bookkeeping
stays truthful even on sweeps where nothing needed correcting on the exchange side. New tests:
`ReconcileAllAsync_MasterTpNeverRecordedOnCopyTrade_StillDerivesAndSetsFromLiveMasterPosition` (the exact
regression), `..._MasterFlatForSymbol_DoesNotTouchOrphanedChildTpSl`,
`..._ChildEntryPriceNotYetConfirmed_SkipsTpSlThisSweep`.

## 🟢 Bug — resolved: reconciliation could bootstrap a duplicate CopyTrade row racing a real, in-flight entry-fill event, crashing every later sync attempt for that symbol

Found while diagnosing the TP/SL issue above (a separate, additional bug in the same area): logs showed
`PositionReconciliationService: group 2 link 2 symbol {DOGEUSDT,SOLUSDT} auto-correction threw` /
`System.InvalidOperationException: Sequence contains more than one element` at
`CopyTradeExecutor.SyncChildToMasterAsync` on two separate real occasions. DB inspection confirmed the exact
cause both times: two `Copied` `CopyTrade` rows existed simultaneously for the same (link, symbol) - one
with a synthetic `MasterOrderId` (`BOOTSTRAP-...`, from `ReconcileGroupAsync`'s untracked-position bootstrap)
and one with a real Bybit order id, created **2-4 seconds apart**. The Master had just opened a fresh
position; the reconciliation sweep's untracked-position bootstrap ran in the narrow window before
`CopyEngineService`/`CopyTradeExecutor.HandleEntryFilledAsync` had processed the real, already-in-flight
`EntryFilled` event for that exact same position, and neither path knew about the other. Every subsequent
sweep then crashed trying to sync that symbol, since `SyncChildToMasterAsync`'s `SingleOrDefaultAsync` query
assumes at most one `Copied` row per (link, symbol) - true under the OneWay position mode this app assumes,
but violated by the duplicate.

**Fixed**: the untracked-position bootstrap is now deferred by one sweep. A new instance field,
`_pendingBootstrapCandidates` (keyed `"{groupId}|{linkId}|{symbol}"`), tracks symbols seen untracked on a
prior sweep; a symbol is only actually bootstrapped once it's *still* untracked on a later sweep (this
service's own interval, ~15-30s) - the first sighting only adds it to the candidate set. This gives the
event-driven pipeline, which normally completes an entry (order placement + a short fill-confirmation poll)
within a few seconds, time to win the race and create the real row first; by the next sweep the bootstrap
loop's own `hasTrade` check then finds it and skips bootstrapping entirely. A position that genuinely
predates tracking doesn't need to be bootstrapped instantly, only eventually, so the extra sweep of latency
is free. New tests: `ReconcileAllAsync_MasterHoldsUntrackedPosition_FirstSweepOnlyNotesCandidate_DoesNotBootstrapYet`,
`..._RealEntryEventWinsRaceBeforeSecondSweep_NoBootstrapDuplicate`; existing bootstrap tests updated to call
`ReconcileAllAsync` twice. 180 tests passing.

## 🟢 Bug — resolved: TP/SL was set correctly once, but never adjusted again on a later Master TP/SL change

Reported live via Trade 65 (DOGEUSDT): the initial TP/SL got copied to the Child correctly right after
entry (`TpSlSynced` journal entries present), but a later TP move on the Master was never mirrored - the
Child's TP stayed at the original value forever. Checked across the group's *entire* journal history: only
`MasterTpSet`/`MasterSlSet` events had ever fired, for every symbol (ETH/SOL/DOGE) - not a single
`MasterTpMoved`/`MasterSlMoved`/`*Cancelled` event had ever been recorded, meaning this wasn't specific to
Trade 65 or to DOGEUSDT, but a systemic "only the very first observation is ever detected" pattern.

**Root-caused**: a reference-aliasing bug in `MasterOrderClassifier.ClassifyPositionDiff` (this codebase,
not the SDK this time — unlike the previous two position-tracker bugs above). It diffs the incoming
`current` `SharedPosition` against a `previous` snapshot read from `MasterTrackingState.LastKnownPositions`,
then stores `current` itself (the raw object reference) back into that dictionary for next time. But
`current` isn't a fresh, independent object — it's the exact same `SharedPosition` instance
`CryptoExchange.Net`'s `PositionTracker` keeps internally and **mutates in place** on every subsequent
poll (`PositionTracker.Update()` assigns directly onto the tracked object: `existingItem.TakeProfitPrice =
updateItem.TakeProfitPrice`, confirmed by decompiling it, rather than replacing it with a new instance).
So by the time the *next* poll's diff ran, the "previous" snapshot pulled from `LastKnownPositions` had
already been silently mutated to the *new* value too — because it was literally the same object as
"current" — making `previous.TakeProfitPrice == current.TakeProfitPrice` trivially true and suppressing
every event after the first. The very first observation for any given position always worked (no
`previous` existed yet to alias), which is exactly the "Set works, Moved never does" symptom.

**Fixed**: store a defensive shallow copy (`current with { }` — `SharedPosition` is a record, and every
field it carries is a value type or an effectively-immutable reference, so `with {}` is a fully safe
snapshot) into `LastKnownPositions` instead of the raw reference, so a later in-place mutation of the
SDK-owned object can never retroactively corrupt an already-stored "previous" snapshot. Also fixes the
same latent aliasing hazard in the (mostly Bybit-unreachable, see above) zero-size-position ExitFilled
fallback path, which reads the same `previous`/`current` pair. New regression test
`ClassifyPositionDiff_SameUnderlyingPositionInstanceMutatedBetweenCalls_StillDetectsTpMoved` explicitly
mutates the *same* position instance between two calls (mirroring what the SDK actually does) and asserts
`TpMoved` still fires — this test fails against the old code and passes against the fix. 175 tests passing.

## 🔴 Bug — resolved (severe): opening a Short on the Master was copied as a Long on the Child

Reported live: "Wenn ich eine Short Position eröffne, dann wird diese als Long auf dem Child erstellt" - a
Short Master position got mirrored as a Long Child position, which is the exact opposite market exposure
(if the Master's Short profits from a price drop, the wrongly-Long Child loses instead of also profiting).

Root cause was architectural, not a single hardcoded value: `MasterEvent` never carried which side (Long/
Short) a Master order or position belonged to at all - `MasterOrderClassifier.ClassifyFuturesFill` decided
Entry vs Exit purely from `ReduceOnly`/`IsCloseOrder`, discarding `order.Side` context, and every downstream
consumer (`CopyTradeExecutor.HandleEntryFilledAsync`/`HandleEntryOrderPlacedAsync`/`HandleExitFilledAsync`,
`PositionReconciliationService`'s bootstrap/exit-divergence/sync-status/TP-SL passes, `CopyController`'s
position endpoints) either hardcoded `SharedOrderSide.Buy`/`SharedPositionSide.Long` or filtered
`PositionSide == Long`, silently treating any Short Master position as if it didn't exist. This was a
deliberate "v1 is Long-only" scoping decision from earlier in the project (documented in several now-removed
comments), not a regression - but the user asked for it to be fixed properly rather than papered over.

**Fixed** (full symmetric Short support, confirmed via a clarifying question - not just a "reject Short"
safety patch): accounts operate in Bybit's OneWay position mode (`SdkChildTradingClient` already assumed
this for TP/SL), so at most one position per symbol can ever be open at a time - true hedge-mode (parallel
Long+Short tracking per symbol) was **not** needed, only side-correctness:
- `MasterEvent.PositionSide` (new field, defaults to `Long`) is now populated by `MasterOrderClassifier`:
  for a futures fill, derived from `(order.Side == Buy) == !isExit` (a non-reduce-only Buy or a reduce-only
  Sell → Long; a non-reduce-only Sell or a reduce-only Buy → Short) rather than read from
  `SharedFuturesOrder.PositionSide`, which is only populated by Bybit's adapter in Hedge mode (confirmed via
  decompiling `Bybit.Net`); for the Limit-entry-order mirror path (Prompt 2.4) and the position-diff-derived
  TP/SL/zero-size-exit path, it's either derived the same way (`order.Side`, reduce-only already filtered
  out) or passed straight through from `SharedPosition.PositionSide`.
- `CopyTradeExecutor`: every place that opened a Child position now places `Buy` for Long / `Sell` for Short
  (`HandleEntryFilledAsync`, `HandleEntryOrderPlacedAsync`, the race-escalation branch,
  `HandleEntryOrderMovedAsync`'s cancel+replace) and records the real side on `CopyTrade.Side` (previously
  always hardcoded `Buy`, an existing-but-unused field). Closing (`HandleExitFilledAsync`) now always uses
  the *opposite* of `trade.Side`, not a hardcoded `Sell` - a Short closes via reduce-only `Buy`.
- **TP/SL required no change**: confirmed via decompiling `Bybit.Net`'s `SetFuturesTpSlAsync`/
  `CancelFuturesTpSlAsync` that `PositionIdx` (Bybit's actual side selector) is forced to `0`
  (`PositionIdx.OneWayMode`) whenever `SetTpSlRequest.PositionMode == OneWay` **regardless of
  `PositionSide`** - `SdkChildTradingClient`'s hardcoded `SharedPositionSide.Long` there is inert for this
  account setup, not a bug. The trigger-price-to-child-entry ratio math in `HandleTpSlEventAsync` was
  already direction-agnostic (a relative price offset applies the same way to either side).
- **`CopySyncCalculator.IsInSync`/`SignedQty`** (new): signed quantities (positive = Long, negative = Short)
  so a single comparison catches both magnitude drift *and* the Child sitting on the wrong side entirely -
  a magnitude-only check (the old behavior) would have called "Master Short 1 BTC, Child Long 1 BTC"
  perfectly in sync, since `1 == 1`. Used by `PositionReconciliationService.ReconcileSyncStatusAsync`,
  `CopyTradeExecutor.SyncChildToMasterAsync`, and `CopyController.GetPositionsAsync`.
- **`SyncChildToMasterAsync`** (manual "Copy" button + automatic reconciliation correction) now computes its
  delta in signed-quantity space and can self-heal a Child that's on the *wrong side entirely* (exactly the
  live-affected scenario) by placing one non-reduce-only order that closes the wrong side and opens the
  correct one in a single fill - `reduceOnly` is only set `true` when the order purely shrinks the existing
  position toward zero without crossing it, `false` whenever it would open from flat, enlarge further, or
  flip across zero (a reduce-only order would otherwise get clamped/rejected instead of correcting the
  position). Also re-corrects `trade.Side` on an existing row if it was ever recorded wrong under the old bug.
- `PositionReconciliationService`'s bootstrap and exit-divergence passes, and `CopyController.GetPositionsAsync`/
  `ClosePositionAsync`, all dropped their `PositionSide == Long` filters in favor of "the position for this
  symbol, whichever side, non-zero" (safe under OneWay's one-position-per-symbol guarantee) and derive the
  correct close/entry side from the position's own `PositionSide` rather than assuming Long.
- `ApiCopyPosition` gained `MasterSide`/`ChildSide` (string, e.g. `"Short"`) for the dashboard; `MudBlazor`
  positions table shows the real side instead of a hardcoded "Long" label, and PnL sign is flipped for Short
  (`(LastPrice - EntryPrice) * Qty * (Short ? -1 : 1)`).

New tests: `MasterOrderClassifierTests` (Short entry/exit/limit-entry-order classification, Short
`ClassifyPositionDiff` PositionSide passthrough), `CopyEngineServiceTests.FullLifecycle_ShortEntryThenExit_...`
(end-to-end Sell-to-open/Buy-to-close through the real event pipeline), `PositionReconciliationServiceTests`
(Short bootstrap, wrong-side-despite-matching-magnitude flagging, auto-correction flip),
`CopyControllerPositionsTests` (Short dashboard row, Short manual close/sync, wrong-side-flip sync), and a
new `CopySyncCalculatorTests` for the signed `IsInSync`/`SignedQty` logic directly. 174 tests passing (21 new).

## ⚠️ Product decision: enlarging/reducing the Master directly on the exchange is now auto-mirrored (after a startup grace period)

Reported live: enlarging the Master directly on Bybit (bypassing the app) never grew the Child
(`RequiresManualSync` just sat flagged, blocking any further automatic entry per the existing gate); a
partial Master reduce done the same way ended up fully closing the Child instead of reducing it
proportionally. Root-caused via the journal history: a direct-exchange order (not placed through the app,
and apparently not always reliably classified by `MasterTrackerService`'s order-stream tracking either) never
produced an `EntryFilled`/`ExitFilled` event at all - the only thing that ever caught the divergence was
`PositionReconciliationService.ReconcileSyncStatusAsync`, which (until now) only ever *flagged*
`RequiresManualSync`, never corrected it - a real fix required a human to click "Copy" every time
(confirmed live via a `ManualSync` journal entry with `"Before":{"MasterQty":0.002,"ChildQty":0.001}`, i.e.
the mismatch had existed for ~90s before the manual click fixed it). This also explains the "partial close
fully closes" symptom: an un-mirrored partial reduce eventually reached full-flat (deliberately or via lot-
size rounding), at which point the *old* exit-divergence auto-close (since reversed - previous section)
picked it up and closed the whole thing, rather than tracking it down proportionally the entire time.

**Changed** (explicit user decision after two clarifying questions): `ReconcileSyncStatusAsync` now
automatically corrects a qty mismatch on an already-tracked (`Copied`) position - both enlarging and
reducing - by placing the same delta order the dashboard's "Copy" button would, **except on the very first
reconciliation sweep after this service starts** (tracked via a new `_hasCompletedFirstSweep` field): that
one sweep only flags (`RequiresManualSync = true`), matching the user's explicit "nothing should change
automatically right after a restart" requirement - a mismatch discovered at that exact moment could stem
from literally anything that happened while the process was down. Every sweep after that (still ~15s apart)
auto-corrects. The core delta-order logic was extracted out of `CopyController.SyncPositionAsync` into a new
shared `CopyTradeExecutor.SyncChildToMasterAsync(groupId, linkId, symbol, isAutomatic, ct)` (returns a
`SyncOutcome`), so the manual "Copy" button and this automatic path share one implementation - `CopyController`
is now a thin wrapper around it. New tests: `ReconcileAllAsync_FirstSweepOutOfSync_OnlyFlags_DoesNotPlaceOrder`,
`..._SecondSweepStillOutOfSync_AutomaticallyEnlargesChildToMatchMaster`,
`..._SecondSweepStillOutOfSync_AutomaticallyReducesChildToMatchMaster`. 153 tests passing.

**Unchanged**: the untracked-Master-position bootstrap (previous section) and the "Child open, Master fully
flat" case (also previous section) both remain manual-only regardless of sweep count - this auto-correction
only applies to a symbol where **both** sides already hold a live position and a `CopyTrade` already exists,
which is a narrower and better-understood situation than "is there anything on either side at all".

**Reversed** (see the top-of-file "flag-only, never auto-corrects" entry, Trade 84): the "except on the very
first sweep" grace period turned out to be too narrow - it only protects against a mismatch discovered in
the first ~15s after startup, but an outage can last much longer, and every sweep after that first one still
placed an unattended re-entry/enlargement order at whatever price happened to be current when the sweep
ran, with no bound on how far that price had drifted from the original entry. `ReconcileSyncStatusAsync` no
longer auto-corrects at all, regardless of sweep count - see the top-of-file entry for the current behavior
and the tracked follow-up for a smarter, bounded version of this feature.

## ⚠️ Product decision (reversal): "Child open, Master flat" is no longer auto-closed - left open for manual review

Reported live: Trade 44 (BTCUSDT) got auto-closed by `PositionReconciliationService`'s exit-divergence pass
right after a server restart, when the user's intended/expected behavior was for it to stay open, show up on
the dashboard with an empty Master side, and require an explicit manual Close click. This **reverses**
Prompt 2.2's original design (`Recon.txt`) of closing a Child position unconditionally whenever Master
appears flat (built specifically to cover liquidation/ADL and other "no order-fill event ever arrives"
cases) - the user's own reasoning: this session repeatedly found real bugs (the `SdkChildTradingClient`
account-mixup cache-key bug, the empty-BaseAsset bug, both above) that could make "Master appears empty"
a **wrong** signal, so acting on it unilaterally and irreversibly (placing a real close order) is exactly
the wrong failure mode, especially right after a restart when trust in that signal is lowest.

**Changed**: `PositionReconciliationService.ReconcileGroupAsync`'s exit-divergence pass now does two
different things depending on the Child's *real, live* position for that (link, symbol) - not just the
`CopyTrade` row's DB status:
- **Child's real position is also already flat** (closed via the dashboard's Close button, or
  independently) → pure DB bookkeeping cleanup: mark the stale `CopyTrade` row(s) `Closed` directly, no
  order placement, no event synthesis - there's nothing left on either side to act on. This also directly
  answers the user's own earlier request ("alles was nicht mehr auf den Börsen ist kann aus der Datenbank
  gelöscht/deaktiviert werden").
- **Child's real position is still genuinely open** → left alone entirely (previously: synthesized an
  `ExitFilled` and auto-closed it). Only a `LogWarning` for visibility. The live positions dashboard already
  shows this exact state directly from the same REST reads (Master empty, Child populated) - the "Copy"
  button is now disabled whenever `MasterQty == 0` (both client-side in `CopytradingPositionsPage.razor` and
  server-side in `CopyController.SyncPositionAsync`, which now rejects with `CannotSyncWithoutMasterPosition`
  - "syncing" a flat Master down to a flat Child is really just a Close under a confusing label, and Sync
  must never be usable to open/re-open a Master position from the Child side, since it only ever places
  orders on the Child account anyway). Only the **Close** button is available for this row - the human must
  explicitly confirm.

**Not changed**: a *real*, event-driven Master exit (a genuine `MasterExitFilled` classified from the order
stream) still closes the Child automatically via `HandleExitFilledAsync`, exactly as before and ungated by
`RequiresManualSync` - this reversal is scoped strictly to the reconciliation safety-net's own *inference*
that Master might be flat, not to confirmed real exit events.

Tests rewritten: `PositionReconciliationServiceTests` - `ReconcileAllAsync_ChildOpenButMasterFlat_*`,
`..._LiquidationOrAdlWithNoOrderFillOrPositionUpdateAtAll_*`,
`..._MasterHasOnlyShortForSymbol_ChildLongCopyStillTreatedAsFlat_*`, and a new
`ReconcileAllAsync_ChildManuallyClosedBetweenSweeps_NextSweepMarksRowClosed` covering the DB-cleanup path;
`ExecuteAsync_RunsAnImmediateSweepBeforeWaitingOnTheTimer`/`RequestReconciliation_WakesLoopBeforeTimerIntervalElapses`
switched to a different event source (open-order `EntryOrderMoved`) since the exit-divergence pass no
longer publishes anything itself. 150 tests passing.

--------------------------------------------------------------------------------
PROMPT 3.1 - GetRestClient cache-key collision outside Copytrading
--------------------------------------------------------------------------------

Kontext: In dieser Session wurde ein schwerwiegender Bug in `SdkChildTradingClient`
gefunden und behoben (siehe "🔴 Bug — resolved" weiter unten in dieser Datei):
`IExchangeUserClientProvider.GetRestClient(userIdentifier, credentials, environments)`
(aus dem NuGet-Paket `CryptoClients.Net`, pro Börse implementiert z.B. in
`Bybit.Net.Clients.BybitUserClientProvider`) cached den REST-Client rein nach dem
String-Schlüssel `userIdentifier` - bei einem Cache-Hit wird das übergebene
`credentials`-Argument komplett ignoriert:

```csharp
public IBybitRestClient GetRestClient(string userIdentifier, BybitCredentials? credentials = null, ...)
{
    if (!_restClients.TryGetValue(userIdentifier, out var value) || value.Disposed)
        return CreateRestClient(userIdentifier, credentials, environment);
    return value; // credentials-Argument wird stillschweigend ignoriert
}
```

`SdkChildTradingClient` wurde bereits gefixt (Schlüssel jetzt
`$"{account.UserId}-{account.Id}-{tradingMode}"` statt nur `account.UserId`,
siehe `CryptoManager.Net/Copytrading/SdkChildTradingClient.cs`). Derselbe Bug
existiert aber noch unverändert an folgenden Stellen (alle nutzen weiterhin
`_clientProvider.GetRestClient(UserId.ToString(), ...)` mit dem bloßen
App-User-Id als Schlüssel):
- `CryptoManager.Net/Controllers/OrdersController.cs` (4 Stellen, Zeilen ~166,
  222, 281, 331)
- `CryptoManager.Net/Controllers/TradesController.cs` (2 Stellen, Zeilen ~136,
  292)
- `CryptoManager.Net/Controllers/ExchangesController.cs` (1 Stelle, Zeile ~177)
- `CryptoManager.Net/Controllers/BalancesController.cs` (1 von 2 Stellen ist
  bereits korrekt gefixt, Zeile ~287: `$"{UserId}-{key.Id}-{mode}"` - die ANDERE
  Stelle, Zeile ~196, nutzt noch den bloßen `UserId.ToString()`)

Auswirkung: Jeder Benutzer, der **zwei oder mehr API-Keys auf derselben Börse**
konfiguriert hat (unabhängig von Copytrading - z.B. zwei normale Bybit-Konten
für manuelles Trading), riskiert, dass ein REST-Call über einen dieser
Controller-Endpunkte am FALSCHEN Konto ausgeführt wird, sobald für denselben
Benutzer bereits zuvor ein Client für einen ANDEREN Key auf derselben Börse
gecacht wurde - je nachdem, welcher Key im Prozess-Lebenszyklus zuerst einen
Client angefordert hat. Kein Fehler, keine Exception - einfach die falschen
Handelsdaten/Orders am falschen Konto, still und ohne Hinweis.

Aufgabe: In allen oben gelisteten Call-Sites den Cache-Key von
`UserId.ToString()` auf einen key-spezifischen String ändern (Muster:
`$"{UserId}-{key.Id}-{mode}"`, exakt wie in `BalancesController.cs:287` bereits
korrekt gemacht - dort als Vorlage verwenden, `mode` ist z.B. `TradingMode`
oder wonach der jeweilige Endpunkt den API-Key gerade abfragt). Prüfen, ob
`key`/`UserApiKey` an der jeweiligen Stelle schon im Scope verfügbar ist (in
den meisten Fällen ja, da der Endpunkt ohnehin einen bestimmten API-Key aus der
DB auflöst, bevor er den Client erstellt).

Verifikation: Bestehende Tests dürfen nicht brechen (dotnet test, beide
Solutions). Manuell/live: zwei API-Keys derselben Börse im selben User-Account
anlegen, nacheinander über zwei verschiedene betroffene Endpunkte abfragen
(z.B. Balances für Key A, dann Orders für Key B) und prüfen, dass die
zurückgegebenen Daten tatsächlich zum jeweils angefragten Key gehören, nicht
zum zuerst gecachten.

## 🔴 Bug — resolved (severe, root cause of most Master/Child mixups this session): SdkChildTradingClient cached its Bybit REST client per app-user, not per API key, so Master and Child could silently share one client

Reported live: clicking "Close" for a position closed the Child but left the Master genuinely open (confirmed
both ways via direct live position checks), with no consistent, reproducible per-call error to explain it.
Root cause, found by decompiling `CryptoClients.Net`/`Bybit.Net` (`BybitUserClientProvider.GetRestClient`):

```csharp
public IBybitRestClient GetRestClient(string userIdentifier, BybitCredentials? credentials = null, ...)
{
    if (!_restClients.TryGetValue(userIdentifier, out var value) || value.Disposed)
        return CreateRestClient(userIdentifier, credentials, environment);
    return value; // cache hit - credentials argument is silently ignored entirely
}
```

`SdkChildTradingClient`'s constructor called this with `account.UserId.ToString()` as the cache key - the
**app user's own DB id**, not the specific `UserApiKey`/API-key id. A Master account and a Child account
normally belong to the *same* app user (one person's own two exchange API keys, exactly this project's
whole premise) - so `GetRestClient("1", masterCreds, ...)` and `GetRestClient("1", childCreds, ...)` hit the
**same cache key**. Whichever credentials got cached *first* for that key silently won for **every**
subsequent call using that key, for the rest of the process's lifetime - meaning "the Child client" could
literally *be* the Master client (or vice versa) depending purely on incidental call order, not on which
`UserApiKey` was actually requested. This explains the otherwise-inexplicable Master/Child mixups this
session, including probably contributing to some of the earlier "symbol invalid"/timing confusion (though
that specific incident had its own separately-confirmed empty-BaseAsset cause, above) - two REST calls
resolving both a Master and a Child client back-to-back in the same request (exactly what
`CopyController`'s Close/Sync/positions endpoints do) is exactly the shape that triggers this.
`CryptoManager.Net.Server\CryptoManager.Net\Controllers\BalancesController.cs` already worked around the
same issue in one spot with a more specific key (`$"{UserId}-{key.Id}-{mode}"`, line ~287) - this is the
general pattern that needed to apply everywhere a `UserApiKey` becomes a REST client. **Fixed**:
`SdkChildTradingClient` now keys on `$"{account.UserId}-{account.Id}-{tradingMode}"`, unique per API key,
matching that existing convention - Master and Child (or any two API keys under the same app user) can
never collide again. Confirmed fixed live: closed the two positions this bug had left stranded
(Master BTCUSDT and Master ETHUSDT, both previously silently un-closeable via the Close button) directly
against Bybit testnet after deploying the fix; both flat now on both accounts.

**Not fixed (same underlying pattern, found but out of today's scope)**: `OrdersController`,
`TradesController`, `ExchangesController`, and one call site in `BalancesController` (line ~196) all still
call `_clientProvider.GetRestClient(UserId.ToString(), ...)` with the same bare-UserId key - any user who
configures **two API keys on the same exchange** for non-copytrading use (not just Master/Child) is
latently exposed to the same silent cross-account mixup there. Left alone since it's unrelated to
copytrading and touches four other controllers - worth a dedicated follow-up if that scenario matters.

## 🟢 Bug — resolved: synthesized exit events (and bootstrapped positions) could end up with empty BaseAsset/QuoteAsset, breaking every downstream Bybit call for that trade

Reported live via server logs after the fixes above went out: repeated `Bybit.RestClient` warnings
`[ServerError.InvalidParameter] 10001: params error: symbol invalid` and `Missing some parameters... symbol
or settleCoin or baseCoin`, right around `PositionReconciliationService`'s "closing via synthesized
ExitFilled" lines. Root cause: `SharedPosition.SharedSymbol` is **not reliably populated by every exchange
adapter** - confirmed live (a real Bybit testnet position came back with `SharedSymbol == null`). Two
places trusted it blindly with a `?? string.Empty` fallback:
1. The exit-divergence pass's synthetic `ExitFilled` event derived `BaseAsset`/`QuoteAsset` from
   `masterPositions.FirstOrDefault(symbol)` - but by definition this branch only runs when Master **no
   longer reports the symbol at all**, so that lookup was reliably `null` too, not just occasionally.
2. The untracked-Master-position bootstrap (previous section) sampled the Master's own live position for
   the same fields - usually populated, but not always, per the above.
Empty `BaseAsset`/`QuoteAsset` on a `CopyTrade` means `SdkChildTradingClient` builds a `SharedSymbol` from
two empty strings for every subsequent call (`GetOpenOrdersAsync`, `PlaceMarketOrderAsync`,
`CancelPositionTpSlAsync`) - Bybit correctly rejects all of them. The existing `AlreadyFlatOnChild` fallback
(see the reduce-only-rejection fix earlier) still caught the failure and closed the trade regardless, so
this was **noisy but not silently broken** - checked all 5 trades from the affected session directly via
DB: every real entry (not a still-unsynced bootstrap) had a correctly-populated `ChildQty`/`ChildEntryPrice`,
confirming entries *were* actually copying to the Child throughout. **Fixed**: BaseAsset/QuoteAsset for the
exit-divergence event now come from the `CopyTrade` rows themselves (reliable - set once at creation and
never changed), not from re-sampling `masterPositions`. The bootstrap path now falls back to splitting the
combined `Symbol` string on this project's existing single-quote-asset assumption
(`CopySyncCalculator.SplitUsdtQuotedSymbol` - SettleAsset is hardcoded to `"USDT"` everywhere already, see
the SettleAsset fix earlier in this doc) whenever `SharedSymbol` is null, instead of giving up to empty
strings. Also manually repaired the one already-broken row in the local dev DB. New tests:
`PositionReconciliationServiceTests.ReconcileAllAsync_ChildOpenButMasterFlat_PublishesSyntheticExitFilled`
(extended) and `..._SharedSymbolNull_FallsBackToSplittingSymbolString`.

## 🟢 Bug — resolved: a Master position that predates tracking (server restart while it's already open) was never bootstrapped into a CopyTrade, so it stayed permanently untracked

Reported live by the user, together with "the position still open on the Master doesn't show up on the new
positions page either" - both symptoms trace to the exact same gap. `PositionReconciliationService`
already handled "Child open, Master flat" (auto-closes via a synthesized `ExitFilled`, see the `Qty = 0`
fix above) but "Master open, no CopyTrade on any enabled link" was **log-only by design** (see
`Recon.txt`, Prompt 2.1) - a position that predates tracking, or a genuinely missed `EntryFilled`, produced
one warning log line per sweep, forever, and never became trackable. **Fixed**, matching the user's own
spec for what startup initialization should do (read Master exchange -> write its positions into the DB ->
read Child exchange -> reconcile): `ReconcileGroupAsync` now bootstraps a real `CopyTrade` row (`Status =
Copied`) per affected enabled link, using the Master's real qty/price and the Child's real current
qty/price (0 if the Child never had anything) - not a guess. This runs on every sweep (including the
existing "run once immediately on start" pass), so it also self-heals if a position appears mid-session
without ever producing an `EntryFilled` event. Deliberately does **not** place any Child-side order itself
- the existing `ReconcileSyncStatusAsync` pass (previous section) then flags `CopyLink.RequiresManualSync`
since the bootstrapped Child qty won't match Master*Factor, and the user must explicitly click "Copy" on
the dashboard to actually place the mirroring order, per the standing safety requirement that copying must
never itself open/enlarge a position unattended. Once bootstrapped, the position is a normal `CopyTrade`
row again - TP/SL reconciliation, the exit-divergence pass, and `HandleExitFilledAsync`'s event-driven path
all pick it up like any other trade, so a later Master close correctly closes it too instead of going
unnoticed forever. Also fixed `CopyController.SyncPositionAsync` (the "Copy" button), which previously
placed the delta order but never touched `CopyTrade` at all - a manual sync would otherwise re-open exactly
the same "invisible to everything" problem for the newly-synced position. New tests:
`PositionReconciliationServiceTests.ReconcileAllAsync_MasterHoldsUntrackedPosition_*`,
`CopyControllerPositionsTests.SyncPositionAsync_NoExistingCopyTrade_CreatesOneSoFutureExitsAreTracked`.

**Not implemented**: the user's spec also mentioned "bestehende offene Positionen und Orders deaktivieren"
(deactivate existing open positions/orders) as an explicit first startup step. Left out for now - unclear
without more specifics whether this means something beyond what `ReconcileOpenOrdersAsync` (Prompt 2.4,
already existing) already does for *tracked* Pending entry orders, and cancelling real live orders/positions
speculatively felt too risky to guess at. Worth a follow-up conversation if something concrete is still
missing here.

## ✅ Feature: Positions dashboard (dynamic menu, live Master/Child table, Close/Copy buttons, manual-sync gating)

Built end-to-end this session, on top of the `Qty = 0` fix above:
- `CopyLink.RequiresManualSync` (migration `RequiresManualSync`): set/cleared by a new
  `PositionReconciliationService.ReconcileSyncStatusAsync` pass, comparing each held symbol's live Child
  qty against Master*Factor with a 2% factor-normalized tolerance (`CopySyncCalculator`, shared with the
  new positions endpoint so the threshold only lives in one place). `CopyTradeExecutor.HandleEntryFilledAsync`
  and `HandleEntryOrderPlacedAsync` reject (`RejectReasonCode = "ManualSyncRequired"`) while the flag is
  set — `HandleExitFilledAsync`/`HandleTpSlEventAsync` never check it, per the explicit safety requirement
  that exits and TP/SL must always run regardless of sync state.
- New `CopyController` endpoints: `GET Copy/sync-status`, `GET Copy/groups/{id}/positions`,
  `POST .../positions/{symbol}/close`, `POST .../positions/{symbol}/sync`. Close/Sync are direct,
  synchronous REST actions against the live exchange (new `CopyOrderTag.ManualClose`/`ManualSync`,
  `CopyOrderIds.BuildManual` — not tied to a `CopyTrade.Id`, not idempotency-tracked, since a manual button
  click isn't a background retry loop) and both trigger `IReconciliationTrigger.RequestReconciliation()`
  afterward so the normal reconciliation pass converges any DB bookkeeping onto the new exchange reality,
  rather than duplicating that logic in the controller.
- `NavMenu.razor` now lists one entry per Active Copy-Config; `CopytradingPositionsPage.razor`
  (`/copytrading/{GroupId}/positions`) shows a live Master/Child table with two-line cells, ticker-driven
  Value/PnL updates (one `StreamService` subscription per unique symbol, diffed on child-switch/reload —
  `StreamService.UnsubscribeAsync` assumes exactly one subscriber per symbol, so double-subscribing a
  symbol across rows would throw), and Close/Copy buttons. `MainLayout.razor` checks `Copy/sync-status`
  once on load and shows a warning Snackbar per out-of-sync link.
- Test coverage: `CopyEngineServiceTests` (entry blocked while flagged, exit unaffected),
  `PositionReconciliationServiceTests` (flag set/cleared at the 2% boundary), `CopyControllerPositionsTests`
  (sync-status listing, position pairing/IsInSync, close both-sides, sync-clears-flag, already-in-sync
  rejected). 145 server-side tests passing at time of writing.
- **Not yet manually verified in a real browser** (no visual browser access in this environment) — backend
  confirmed via the test suite plus a live server smoke check (clean startup, real DB migration applied,
  UI dev server serving the new route with HTTP 200). The existing `.vscode/launch.json` "Server + UI
  (Debug)" compound config is the fastest way to actually click through it.

# Copytrading — Open Items, Known Gaps & Improvement Ideas

Consolidated from the US-2/US-3/US-4 implementation sessions. Not blocking, but worth tracking so
these don't get lost. Grouped by area; each item notes where it came from and why it matters.

## 🟢 Bug — resolved: reconciliation's synthesized close event used `Qty = 0`, silently closing nothing, forever, with zero error

Reported live by the user after a server restart + DB cleanup: "nothing syncs anymore — Master still
has a position, Child has none." Traced through several layers before finding the real cause:

1. `PositionReconciliationService.ReconcileGroupAsync` correctly detects "Child has an open `CopyTrade`
   for a symbol the Master no longer holds" every ~15s sweep and publishes a synthesized `ExitFilled`
   `MasterEvent` onto the shared channel `CopyEngineService` consumes — this part worked.
2. `CopyEngineService` picked the event up, resolved the enabled link, and called
   `CopyTradeExecutor.HandleExitFilledAsync` every single sweep (confirmed via temporary trace logging)
   — so the "per-group worker Task silently dies" theory (plausible from the symptoms: an unbounded
   channel drinks writes forever while nothing downstream ever changes) turned out to be a red herring.
3. **Actual root cause**: the synthesized event hardcoded `Qty = 0m` (there's no real Master fill to
   report a quantity for — Master is simply flat). But `HandleExitFilledAsync` treats `evt.Qty` as the
   master-side "budget" to allocate across a link's open trades for that symbol
   (`remainingMasterQtyToClose = evt.Qty`), and its very first loop statement is
   `if (remainingMasterQtyToClose <= 0m) break;` — with `Qty = 0`, every single invocation exited
   instantly, before touching the DB, placing any order, or logging anything at all. Repeated every
   sweep indefinitely with zero observable effect and zero error, which is what made it so hard to
   pin down — every layer above and below this one line was working exactly as designed.
   **Fixed**: `ReconcileGroupAsync` now sums the recorded `MasterQty` of every open `CopyTrade` for that
   symbol across the group's enabled links and uses that sum as `Qty`, guaranteeing the loop's budget
   covers every tracked open trade — matching the actual intent ("Master doesn't hold this at all
   anymore, so fully close everything Child-side we're tracking"). Confirmed fixed live: previously-stuck
   `CopyTrade` immediately closed (via the already-in-place `IsChildPositionStillOpenAsync` fallback,
   see below) on the very next sweep after the fix deployed, and the repeating warning stopped.
4. Along the way, hardened `CopyEngineService` against the *actual* silent-death risk this investigation
   surfaced (real, just not the cause this time): `BackgroundServiceManager` starts each
   `IBackgroundService.ExecuteAsync` as a fire-and-forget `Task` that's only ever awaited at final app
   shutdown, and `CopyEngineService`'s per-group worker `Task.Run(...)`s are similarly unobserved — an
   unhandled exception in either would have silently halted all (or one group's) copytrading processing
   forever with no log trace. Added: a catch-all around `ExecuteAsync`'s entire body (`LogCritical` on
   any escape), a catch-all around each group worker's loop, and a hard per-event timeout
   (`Copytrading:EventProcessingTimeoutSeconds`, default 60s) so one hung REST call can never wedge a
   group's single consumer permanently.

## 🟢 Bug — resolved: `CopyTrade` left permanently stuck as `Copied` when a reduce-only close is rejected because the Child is already flat

Companion fix found while diagnosing the above (before the `Qty = 0` root cause was isolated):
`HandleExitFilledAsync`'s failure branch only journaled an `Error` and moved on, never updating
`trade.Status` — combined with reconciliation retrying every sweep, a trade whose Child-side close got
rejected (race with something else that already closed it) would loop forever, "Copied" but never
"Closed". **Fixed**: on a rejected reduce-only close, re-check the Child's real position; if genuinely
flat, mark the trade `Closed` (`Reason: AlreadyFlatOnChild`) instead of leaving it stuck. New helper
`CopyTradeExecutor.IsChildPositionStillOpenAsync`, new test
`CopyEngineServiceTests.ExitFilled_ReduceOnlyRejectedBecauseAlreadyFlatOnChild_MarksTradeClosedInstead`.

## 🟢 Bug — resolved: a partial Master close fully closed the Child instead of closing the same proportion

Reported directly by the user after the two fixes above got entry-copying working again: "wenn ich eine
Position zu 50% schliesse wird die gesamte Position auf dem Child geschlossen." Root cause:
`CopyTradeExecutor.HandleExitFilledAsync` never looked at `evt.Qty` (the amount the Master's own
reduce-only order actually filled) at all — it always closed the *entire* tracked `CopyTrade.ChildQty`
regardless of whether the Master's exit was a partial or full close. **Fixed**: `HandleExitFilledAsync`
now allocates `evt.Qty` across open trades for the symbol (oldest first / FIFO), and for a trade that
isn't being fully closed by that allocation, reduces `MasterQty`/`ChildQty` proportionally and keeps the
trade open (`Status` stays `Copied`) instead of closing it outright — only a close that actually consumes
a trade's full remaining `MasterQty` marks it `Closed`. The proportional Child quantity is rounded via a
new `VolumeCalculator.RoundToSymbolStepAsync` (step/decimals only, deliberately without
`CalculateAsync`'s `MinOrderSize`/`MinNotionalValue` reject checks — those are for opening a *new*
position, not for reducing an existing one, where even a small remaining amount must still be closeable).
A trade closed across multiple partial-close events needs a distinct `ClientOrderId` per attempt (reusing
one collides with Bybit's remembered-even-after-fill IDs, the same reason `EntryAmendCount` exists for
entry replacements) — added a matching `CopyTrade.ExitAttemptCount` column (migration
`PartialExitSupport`, applied to the local dev DB) feeding `CopyOrderIds.Build`'s `revision` parameter.
New journal event `CopyJournalEventType.PartiallyClosed` distinguishes a partial reduction from a full
`Closed` in the log. New test:
`CopyEngineServiceTests.ExitFilled_PartialClose_ClosesOnlyProportionalAmountAndKeepsTradeOpen`. Not yet
verified against a real partial close on live Bybit at time of writing — the fake-exchange test is the
only coverage so far.

## 🟢 Bug — resolved: futures ORDER tracker had the exact same "no backup poll while connected" gap as the position tracker, causing rapid successive fills to be silently dropped

Reported as "trades aren't being copied anymore" after running a DB-cleanup script and restarting the
server — turned out unrelated to the script (confirmed: `CopyGroups`/`CopyLinks` were untouched and the
group was still Active). Root-caused by fetching the Master's *real* order history directly from Bybit
(`V5Api.Trading.GetOrderHistoryAsync`) and comparing it against what got journaled:

```
19:49:26.343 Buy 0.001 -> classified as MasterEntryFilled, copied (CopyTrade 13)
19:49:30.601 Buy 0.001 -> NEVER classified, no journal entry at all
19:50:57.609 Sell 0.002 (reduceOnly, closing BOTH buys) -> classified as MasterExitFilled
19:51:01.536 Buy 0.001 -> classified as MasterEntryFilled, copied (CopyTrade 14)
19:51:01.881 Buy 0.001 -> NEVER classified (only ~0.3s after the previous fill)
```

Every time the Master filled two orders within a few seconds (once within ~0.3s) of each other, only the
*first* ever produced a `MasterEntryFilled` event — the second vanished with no error, no journal entry,
nothing. This silently drifted `CopyTrade.ChildQty` away from the Master's real position size, so when
the Master later closed its *full* (drifted) position, the exit-copy tried to reduce only the tracked
(smaller) amount — before the `reduceOnly` fix (see below) this risked flipping the Child short; after
that fix it correctly rejects with `"current position is zero, cannot fix reduce-only order qty"`, which
is safe but still means the Child never actually gets closed/kept in sync.

Root cause: **the exact same bug class as the position-tracker fix above, just on `OrdersConfig` instead
of `PositionConfig`.** `SdkMasterEventSource.BuildFuturesTrackerConfig()` only overrode `PositionConfig`;
`OrdersConfig` was left at `CryptoExchange.Net`'s library default, which also sets
`PollIntervalConnected = TimeSpan.Zero` — no backup poll while the websocket stays connected. Confirmed
by decompiling `FuturesOrderTracker.DoPollAsync`: it calls `GetClosedFuturesOrdersAsync` per tracked
symbol, which *would* have caught a fill missed by the websocket push — but with polling effectively
disabled while connected, that reconciliation path never runs. (Checked Bybit.Net's own websocket
message mapping and `CryptoExchange.Net`'s generic multi-item batch-publish logic first — both correctly
handle multiple different orders arriving in one push, so the loss happens either in Bybit's own
websocket delivery for rapid-fire fills, or somewhere not yet identified beyond that — not fixable on
our side either way, hence why the backup poll matters.) **Fixed**: `BuildFuturesTrackerConfig()` now
also sets `OrdersConfig.PollIntervalConnected = 30s`. Not yet re-verified live at time of writing (all
132 unit tests pass; the live reproduction case needs a fresh clean-slate run to confirm the missing
second fill no longer occurs).

**Known DB inconsistency needing manual reconciliation** (as of this finding, group id 2, "Bybit Test",
BTC/USDT): Master (Test01) is really Long 0.002 BTC; Child (Test02) is flat. `CopyTrade` rows 13 and 14
both show `Status=Copied` (never closed) even though the Master's full position was actually closed and
reopened in between — the DB state does not reflect exchange reality here. Needs manual cleanup/resync,
not something to infer automatically after the fact.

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

## 🟢 Bug — resolved: position tracker's poll doesn't detect a TP/SL-only change even though the data is available

With the poll-interval fix above confirmed active (position-list polled every ~30s throughout), the
`MasterTpSet` journal entry still failed to appear within a 150s/6-poll window in two separate live runs
(one from a genuinely clean, flat starting state). Added a direct diagnostic to
`CopytradingLiveTests.cs`: immediately after `SetTradingStopAsync` succeeds, poll Bybit's REST position
endpoint *directly* (bypassing `MasterTrackerService`'s tracker entirely, via a plain `ExchangeRestClient`
call) — this reflected the new TP/SL in **0.4 seconds**. So the data is available on Bybit's side
essentially immediately; the bug was inside the tracker's own poll → diff → publish pipeline
(`CryptoExchange.Net.Trackers.UserData.ItemTrackers.PositionTracker`, part of the third-party
`CryptoExchange.Net` package, not this codebase) — it polled successfully (HTTP 200 every cycle,
confirmed in logs) but never detected/published the change.

**Root-caused** by decompiling `CryptoExchange.Net`/`Bybit.Net`: `PositionTracker.HandleUpdateAsync`
silently drops every polled/pushed position whose `SharedSymbol` is `null` *before* it ever reaches the
diff/store logic (`GetKey()` needs `SharedSymbol.TradingMode`/`BaseAsset`/`QuoteAsset` to build a key,
so a null one can't even be looked up). Bybit.Net's shared-API adapter builds every `SharedPosition` via
`ExchangeSymbolCache.ParseSymbol("BybitFutures", symbol)` — a **static, process-wide, per-exchange
cache** that returns `null` until something has called `GetFuturesSymbolsAsync` for that exchange at
least once (the only place `ExchangeSymbolCache.UpdateSymbolInfo("BybitFutures", ...)` is ever
populated, confirmed via full-assembly search). Nothing on the Master tracking side ever called that —
only `VolumeCalculator.GetAllSymbolRulesAsync` did, lazily, per Child, the first time a trade needed
volume-rounding — so a Master session starting from a clean process (or before any Child trade happened)
polled positions that got silently discarded forever: no error, no retry, nothing to notice. This
explains the symptom exactly ("polls successfully but never detects/publishes the change") and why it
was scoped to TP/SL only: `FuturesOrderTracker` (which drives Entry/Exit copying) keys purely by
`OrderId`, has no `SharedSymbol` requirement, and was never affected — TP/SL Set/Moved/Cancelled comes
exclusively from `MasterOrderClassifier.ClassifyPositionDiff`, which needs `PositionsUpdated` events from
`PositionTracker` to ever fire at all.

**Fixed**: `SdkMasterEventSource.StartAsync`'s Futures branch now calls a new `WarmSymbolCacheAsync`
(a one-time, unauthenticated `GetFuturesSymbolsAsync` call via `IExchangeUserClientProvider`) *before*
creating/starting the futures tracker, guaranteeing `ExchangeSymbolCache` is warm before the position
tracker's very first poll. A failure here is treated the same as a tracker-start failure — the session
doesn't start and `MasterTrackerService` retries it on its next config-watch pass, rather than silently
running with a cold cache. `SdkMasterEventSourceFactory`/`SdkMasterEventSource` gained a new
`IExchangeUserClientProvider` constructor dependency (already registered process-wide via
`AddCryptoClients`, same provider `SdkChildTradingClient` already uses) — no other DI wiring changes
needed. 174 tests passing (unaffected — this fix has no unit-testable surface without faking the SDK's
own `ExchangeSymbolCache`; verify live).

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

