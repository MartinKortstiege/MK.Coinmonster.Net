# Checklist: adding/verifying a new exchange for Copytrading

Written after debugging the Bitget integration live (2026-08-04): every symbol-rules/position/order call
silently failed or produced zero-quantity "successful" copies for hours before being caught, because none of
this was exercised against a real account until manual live testing. This checklist exists so the next
exchange doesn't repeat the same path.

## Background: the two valid integration shapes

This codebase has two working patterns for wiring in an exchange. Pick one deliberately - don't half-do both,
which is exactly where Bitget's bugs hid.

1. **Shared (`CryptoExchange.Net.SharedApis` via `CryptoClients.Net`)** - `SdkChildTradingClient`/
   `SdkMasterEventSource` call the exchange-agnostic `_client.GetFuturesSymbolsAsync(exchange, ...)`,
   `_client.GetPositionsAsync(exchange, ...)`, `_client.PlaceFuturesOrderAsync(exchange, ...)`, etc. This is
   what Bybit and Bitget both use. Fast to wire up (mostly "just works" if the underlying `*.Net` package
   implements the shared interfaces well), but every required-parameter quirk of the underlying exchange is
   invisible until you actually call it - see below.
2. **Fully native** - Bitunix's pattern: bypass the shared layer entirely, construct the native
   `BitunixRestClient` directly and call its own typed methods (`bitunixClient.FuturesApi.Account.GetBalancesAsync(...)`).
   More boilerplate per call, but no hidden parameter-mapping surprises - what you send is what the exchange
   gets. Bitunix currently only does this for the legacy Balances page; it has **no Copytrading wiring at all**
   (not referenced anywhere in `SdkChildTradingClient.cs`/`SdkMasterEventSource.cs`) - if that's ever added,
   it needs this same checklist run against whichever shape is chosen.

Confirm which shape the new exchange's underlying `*.Net` package (Bybit.Net, Bitget.Net, Bitunix.Net, ...)
actually implements before writing anything: grep its source for `CryptoExchange.Net.SharedApis`. If it's not
referenced anywhere, the exchange doesn't participate in the shared abstraction at all - go native.

## What actually broke for Bitget, and why unit tests didn't catch it

- `BuildFuturesExchangeParameters` (duplicated in `SdkChildTradingClient.cs` and `SdkMasterEventSource.cs`)
  hardcoded Bybit's `"SettleAsset"="USDT"` for **every** exchange. Bitget needs its own `"ProductType"`
  instead - and `GetPositionsAsync` specifically needed **an additional, different** `"MarginAsset"` parameter
  on top of that. Different shared-API calls on the same exchange can require different parameter sets -
  don't assume symbol-rules and positions need the same ones just because Bybit's happen to.
- `PlaceFuturesOrderRequest`/order placement didn't call `BuildFuturesExchangeParameters` **at all** - a
  second, independent gap from the first. Auditing "does `BuildFuturesExchangeParameters` handle this
  exchange" isn't enough; every call site needs its own check for whether it passes `ExchangeParameters` in
  the first place.
- A failed/empty symbol-rules fetch degrades **silently**: `GetAllSymbolRulesAsync` returns `[]` on failure,
  and `VolumeCalculator.CalculateAsync` only rejects a computed quantity via `MinTradeQuantity`/
  `MinNotionalValue` if those fields are populated (`HasValue`). If a broken rules fetch (or one returning an
  empty match, or a genuinely-null min-quantity from the exchange) lets a quantity round to exactly 0, nothing
  currently stops that from being submitted as a real order - it should be rejected outright regardless of
  whether `MinTradeQuantity` happens to be set.
- **None of the 370+ existing tests caught any of this.** They all exercise the engine against
  `FakeChildTradingClient`, a hand-written stand-in that never round-trips through the real
  `CryptoClients.Net` dispatch or the real exchange's parameter validation. This is correct and by design for
  testing the *engine's* logic (classification, dedup, sync-status, ...) - but it means **live verification
  against a real (demo/testnet) account is not optional** for a new exchange; unit tests structurally cannot
  substitute for it.

## Checklist for the next exchange

### 1. Confirm the integration shape (see above)
Grep the exchange's `*.Net` package for `CryptoExchange.Net.SharedApis`. Shared interfaces present → shared
path. Absent → native path, matching Bitunix's Balances-page pattern.

### 2. If going the shared path, live-verify every call `SdkChildTradingClient`/`SdkMasterEventSource` make
Don't just read the code and assume it'll work because Bybit's does. For each of the following, actually call
it against a real (demo/testnet) API key for the new exchange and inspect the raw result - a quick throwaway
console script referencing `CryptoClients.Net` directly (see this session's `BitgetDiag` scratchpad project
for the pattern) is faster than redeploying the full app for each attempt:

- `GetFuturesSymbolsAsync` (symbol rules) - check `QuantityStep`/`QuantityDecimals`/`MinTradeQuantity`/
  `MinNotionalValue` come back as sane, non-null values for a few real symbols, not just that `Success==true`.
- `GetPositionsAsync` - **separately** from symbol rules; confirmed live that Bitget needed a different/
  additional parameter here than symbols did.
- `PlaceFuturesOrderAsync` / the request objects `PlaceMarketOrderAsync`/`PlaceLimitOrderAsync` construct -
  confirm `ExchangeParameters` is actually being passed, not just that `BuildFuturesExchangeParameters` knows
  about the exchange somewhere else in the file.
- `GetFuturesOpenOrdersAsync`, `CancelFuturesOrderAsync`, `SetFuturesTpSlAsync`/`CancelFuturesTpSlAsync`,
  `SetPositionModeAsync` - same treatment. A symbol/orderId-scoped call (`GetFuturesOrderAsync`,
  `CancelOrderAsync`) likely doesn't need `SettleAsset`/`ProductType`-style parameters (a specific
  symbol/order already disambiguates it, per Bybit's own documented "Symbol OR SettleAsset" rule) - but verify
  this assumption transfers instead of just inheriting it. **Confirmed false for Bitget (2026-08-07, see the
  resolved incident below): `GetFuturesOrderAsync`/`GetFuturesOpenOrdersAsync`/`CancelFuturesOrderAsync` all
  fail outright without `ProductType`/`MarginAsset` too**, despite being symbol+orderId-scoped. Don't assume
  this exemption transfers to a future exchange either - the doc's original wording ("likely doesn't need")
  was itself a guess that turned out wrong once actually tested live.
- If `BuildFuturesExchangeParameters` needs a branch for the new exchange, add it in **both**
  `SdkChildTradingClient.cs` and `SdkMasterEventSource.cs` (currently hand-duplicated, not shared) - and check
  whether more than one named parameter is needed, like Bitget's `ProductType` + `MarginAsset`.

### 3. Run a real end-to-end Copytrading cycle before calling it done
Add a real (demo/testnet) API key for the new exchange as a Child (and, separately, as a Master if that's
supported), create a CopyGroup against an existing Master, and manually trigger:
- A fresh entry (via a real Master trade or `MasterSimulator`) - confirm `ChildQty` on the resulting
  `CopyTrade` row is **non-zero** and matches the real filled order, not silently `0`.
- A manual Sync from the positions dashboard.
- A close (partial and full).
- TP/SL propagation, if the exchange supports it.

Query the `CopyTrades`/`CopyJournalEntries` tables directly rather than trusting the UI alone - a
`Status = Copied` row with `ChildQty = 0` looks identical to a successful copy in the UI's status dot, but is
exactly the silent failure mode this session hit.

### 4. Check the exchange-agnostic safety nets against the new exchange's actual behavior
These are tuned against Bybit's characteristics and have already needed exchange-specific carve-outs once
(Simulator) - re-examine them for a fast-moving or unusually-shaped new exchange:
- `PositionReconciliationService`'s dedup/bootstrap timing assumes REST state changes slowly relative to its
  own poll interval - fine for a real exchange under normal conditions, but confirm the new exchange's
  position/order endpoints don't have unusual propagation delay that could trip false positives.
- `CopyTradeExecutor.CheckAndApplyDailyLimitBrakeAsync`'s `Copytrading:DailyLinkTradeLimit` and
  `MasterTrackerService`'s `ProcessedMasterEvents` dedup (keyed by `(CopyGroupId, ExchangeEventId)`) both
  assume real exchange order ids are unique and never reused - true for any real exchange, but confirm the new
  exchange's order id format is actually unique per order and not, say, reused across a cancel-and-replace.

### 5. Bitunix-precedent UI/API-key wiring (only relevant to the shared path; native accounts still need this)
Regardless of integration shape, a new exchange still needs, per the Bitunix precedent:
- `ExchangesController.GetExchangeNamesAsync`/`GetExchangeEnvironmentsAsync` entries.
- `ApiKeysController.ValidateAsync` (both overloads) - a validation path that actually calls the new
  exchange, not a blind bypass.
- Confirm `ApiKeyDialog.razor` doesn't need changes (Key/Secret/Pass are already unconditionally rendered for
  every exchange; Pass is already optional) - it shouldn't, but verify for exchanges with an unusual
  credential shape (e.g. requiring more than key/secret/passphrase).

## 🟢 Resolved: Bitget Demo account balance summary always failed silently (2026-08-07)

Reported as "Bitget demo delivers no numbers in the dashboard". Root cause: `SdkChildTradingClient
.GetAccountBalanceSummaryAsync`'s Bitget-native branch calls `_client.Bitget.FuturesApiV2.Account
.GetBalancesAsync(...)`, which threw a JSON deserialization error on **every** call against this account:
`The JSON value could not be converted to System.String. Path: $.data[0].assetList[0]`.

Confirmed live (raw-response diagnostic, `OutputOriginalData` on a throwaway `BitgetRestClient`, credentials
read directly from the `UserApiKeys` table - they're stored in plaintext, see `UserApiKey.cs`) that Bitget's
actual response includes `"assetList":[{"coin":"BTC","available":"0.5","balance":"0.5"}]` (a list of
objects - non-USDT collateral, this account has an "asset union"/cross-margin BTC balance configured), but
`Bitget.Net`'s `BitgetFuturesBalance` model types `AssetList` as `List<string>`. **Still broken in Bitget.Net
v4.3.2**, the newest version available as of this date - not something a version bump fixes, and not
something we can override without an upstream PR (this is a bug in the SDK's model, not in how we call it).
Given `CheckAndApplyDailyLimitBrakeAsync`-adjacent lesson above ("don't assume symbol-rules and positions
need the same treatment") - this is the same class of surprise, just in a third call (account balance) rather
than symbol-rules/positions.

Fix: rather than wait on upstream, `GetAccountBalanceSummaryAsync`'s Bitget branch now falls back to parsing
`accountEquity`/`available`/`unrealizedPL` directly out of the raw JSON (`WebCallResult.OriginalData`) when
the typed deserialization fails - those three fields are well-formed in the same response regardless of the
broken `assetList` field. Requires `OutputOriginalData = true` for Bitget specifically (set in `Program.cs`'s
`AddCryptoClients` call) so there's a raw string to fall back to. Verified live end-to-end after redeploying:
`GET /Futures/apikeys/24/balance` went from erroring to returning real numbers.

**Lesson for future exchanges**: an account with an unusual-but-legitimate balance shape (extra collateral
assets, a "union"/cross-margin mode, etc.) can trip a bug in the SDK's model that a plain USDT-only demo
account never would. Live-verify the balance call specifically against the account that's actually reporting
a problem, not just any demo key for that exchange - a differently-configured account on the same exchange
can behave completely differently against the same SDK code path.

## 🟢 Resolved: manual Sync on Bitget always reported "OrderNotFilled" even though the order filled (2026-08-07)

Reported as "BTC und DOGE synchronisieren hat nicht funktioniert" (group 12/link 14). The journal showed a
real market order placed successfully (got an exchange order id), followed 2.5s later by an `Error` entry
("OrderNotFilled") and the order being cancelled - `CopyTradeExecutor.PollForFillAsync` calls
`SdkChildTradingClient.GetOrderAsync` up to 5 times (500ms apart) waiting for `Status == Filled`, gives up,
and cancels what it believes is still an open order.

Confirmed live via a diagnostic trade (100 DOGE, immediately reduced back out afterward - see this session's
scratchpad probe) that the order actually filled in under 1 second. The real bug: `GetOrderAsync`'s Bitget
branch called `_client.GetFuturesOrderAsync(...)` **without** `ExchangeParameters`, which fails outright with
`"Required exchange parameter 'ProductType' for exchange 'Bitget' is missing"` - a call that looks like a
plain "check status" request actually returns an *error*, not "not found yet". `GetOrderAsync`'s
`if (!result.Success) return null` swallowed that error, and `PollForFillAsync` reads `null` as "not filled
yet" - so a manual Sync on Bitget was **guaranteed** to hit this every time, regardless of how fast the fill
actually was. This is the exact case section 2's checklist above flags as unverified for a symbol/orderId-
scoped call - now confirmed to also apply to `GetFuturesOpenOrdersAsync`/`CancelFuturesOrderAsync`, fixed the
same way in all three.

Fix: `SdkChildTradingClient.GetOrderAsync`/`GetOpenOrdersAsync`/`CancelOrderAsync`'s futures branches now pass
`BuildFuturesExchangeParameters(_account.Exchange)` like every other Bitget futures call in this file already
did - these three were simply missed when the exchange was first wired up. Verified via the same diagnostic
trade: with `ExchangeParameters` attached, the identical order-status call correctly reported `Filled` within
1 second.

**Lesson for future exchanges**: "symbol/orderId already disambiguates the request" is an assumption inherited
from Bybit's own documented behavior, not something that transfers automatically - it happened to be true for
Bitget's order-*placement* call but false for its order-*status*/*cancel* calls on the very same exchange.
Live-test each call independently rather than extending a working exchange-parameter decision from one call
to a "similar-looking" one.

## 🟢 Resolved: Bitget P&L showed gross RealizedPnl/notional-based ROI% instead of Bitget's own net/margin-based numbers (2026-08-08)

Reported as two separate mismatches against the real Bitget dashboard, same NEARUSDT/DOGEUSDT closed trades:
first the absolute PnL (6.024/3.339 shown vs. Bitget's 4.0873/2.5811), then the ROI% (0.51% shown vs.
Bitget's 5.08%).

**Absolute PnL**: `SdkChildTradingClient.GetClosedPnlAsync`'s Bitget branch read `x.ProfitAndLoss` (gross -
before open/close fees and funding) instead of `x.NetProfit` (same `BitgetPositionHistoryEntry`, already
netted) - confirmed live via a raw-response diagnostic that `NetProfit` matches Bitget's own dashboard figure
exactly for both trades. Fixed by switching to `NetProfit`.

**ROI%**: `FuturesController`'s `SinceStartPct`/`TodayPct`/`ProfitPct` all divided RealizedPnl by full
notional (`EntryPrice * Qty`), not margin (`Notional / Leverage`) - correct only at 1x. Off by exactly the
leverage factor (10x on this account, 0.51% vs. 5.08% is a ~10:1 ratio). `FuturesTrade` had no `Leverage`
column at all before this fix. Source availability differs sharply by exchange:
- **Bybit**: `BybitClosedPnl.Leverage` already exists per-trade in the closed-PnL response - was simply never
  read. Exact fix, no extra API calls.
- **Bitunix**: same story, `BitunixPositionHistory.Leverage` exists per-trade already. Exact fix.
- **Bitget**: confirmed live that `BitgetPositionHistoryEntry` (the closed-position-history model) has **no
  leverage field at all**, and the SDK has no "get current leverage" endpoint either (only `SetLeverageAsync`).
  The only available source is `FuturesApiV2.Account.GetBalanceAsync(productType, symbol, marginAsset)` - a
  **per-symbol, per-request** call (`CrossMarginLeverage`) that reports the exchange's **current** configured
  leverage, not what was actually in effect when a given historical trade closed. Approximate by necessity;
  confirmed live it happened to match (NEARUSDT ROI landed on exactly 5.0857% vs. Bitget's 5.08%) since
  leverage hadn't changed since. Only Cross-margin is wired up (confirmed live); `BitgetFuturesBalance` also
  exposes `IsolatedMarginLongLeverage`/`IsolatedMarginShortLeverage` but these are unverified against a real
  Isolated position, so Isolated-margin Bitget trades still fall back to notional-only for now.

`Margin(entryPrice, qty, leverage)` (new `FuturesController` helper) falls back to notional-only whenever
`Leverage` is null (pre-fix rows, or a branch/margin-mode that can't determine it) - never breaks, just less
accurate, matching this app's existing tolerance for "approximate when the real number isn't available"
elsewhere (see the Master-fee lookup in `CopyController.BuildReconciliationRow`).

**Operational note**: fixing the read path doesn't retroactively fix already-persisted `FuturesTrade` rows -
`FuturesTradeSyncService` dedups by `ExchangeOrderId` and never re-fetches a row it already has, so old rows
keep their gross/no-leverage values forever unless deleted and re-synced. Deleting `FuturesTrades` for an
account (safe - it's exchange-recoverable cache, not user-authored data) and re-hitting any dashboard endpoint
re-populates it correctly. Discovered along the way: **a single transient failure mid-sync (e.g. a slow Bybit
response tripping the `recv_window` check) discards the ENTIRE sync's progress**, not just that one chunk -
`FuturesTradeSyncService.SyncAsync` accumulates all fetched rows in one local list and only writes to the DB
after the full `[startTime, endTime]` loop completes without error. Wiping and resyncing 10 accounts live hit
this repeatedly (two accounts needed several retries before a clean run got through uninterrupted) - worth
hardening later (e.g. commit progress per-window instead of all-or-nothing) if a wide backfill like this needs
to happen again. Also confirmed live: Bybit's closed-PnL endpoint hard-rejects `startTime` beyond 2 years back
("Can't query order earlier than 2 years") - a deliberate lookback beyond that fails outright rather than
silently truncating.

**Lesson for future exchanges**: "gross vs. net" and "notional vs. margin" are two independent gaps that can
each differ per exchange, and per field within the same exchange - Bitget needed a different fix for each
(`NetProfit` field swap vs. a whole new per-symbol API call), while Bybit/Bitunix needed no new data source
for either, just reading fields that were already there. Never assume a fix verified on one exchange (or even
one field of one exchange) generalizes - check each number against that exchange's own UI independently.
