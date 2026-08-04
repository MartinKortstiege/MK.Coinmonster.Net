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
  this assumption transfers instead of just inheriting it.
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
