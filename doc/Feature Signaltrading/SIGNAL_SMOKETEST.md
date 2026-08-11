# Signal-Trading (ST-4) - Live Testnet Smoke Test

## What was run

`CryptoManager.Net.Copytrading.LiveTests/SignalTradingLiveTests.cs`,
`ManualOpenThenClose_PlacesAndClosesARealTestnetPosition` - the "Durchstich mit der Manual-Quelle" the ST-4
plan's Verifikation section calls for.

Run on 2026-08-11 against the same real Bybit **testnet** Child account (`Test02`) already used by
`CopytradingLiveTests` (`BYBIT_API_KEY_CHILD`/`BYBIT_API_SECRET_CHILD`, hard-forced to
`BybitEnvironment.Testnet` - never mainnet). It:

1. Seeds a Manual `SignalSource` / `SignalGroup` / `SignalLink` (`FixedNotional`, 20 USDT) and one open
   `SignalPosition` (SOLUSDT, Long) directly in an InMemory DB.
2. Calls `SignalTradeExecutor.HandleOpenAsync` directly (bypassing `SignalEngineService`'s channel/group-worker
   plumbing, same "skip the engine, call the executor" shape the non-live executor tests already use) with a
   real `SdkChildTradingClientFactory` - places a real ~20 USDT SOLUSDT Market Long order on the testnet
   account.
3. Polls the DB until the `SignalTrade` reaches `Copied`, and the exchange itself (a separate, plain REST
   client) until the position actually appears.
4. Calls `HandleCloseAsync` with a Close signal referencing the Open via `RefSourceRef` - places a real
   reduce-only close order.
5. Polls until the `SignalTrade` reaches `Closed` and the exchange position is flat again.
6. `finally`: force-closes any leftover position if something failed mid-test.

## Result

**Passed**, ~6s end to end. Zero manual intervention needed; no leftover position on the account afterwards.
This confirms the full DB model (`SignalPosition`/`SignalTrade`), `AccountResolver`, `VolumeCalculator`
(sizing + rounding), and the real Bybit REST wiring (`SdkChildTradingClientFactory`) all work correctly
together for Signal-Trading, not just against `FakeChildTradingClient`.

## Not covered by this smoke test

- `SignalEngineService` itself (the channel/group-worker/correlation layer) - that's covered by
  `SignalEngineServiceTests.cs` against `FakeChildTradingClient`, not against a real exchange. Nothing in
  this smoke test proves the full pipeline (ingest -> channel -> engine -> correlator -> executor) end-to-end
  against a real exchange; it only proves the executor's own exchange calls work for real.
- `PartialClose`/`ModifyTpSl` against a real exchange (covered against the fake only).
- Any of the ST-5/ST-6 stories (approval flow, risk caps, reconciliation) - not built yet.

## Re-running

```
dotnet test CryptoManager.Net.Server/CryptoManager.Net.Copytrading.LiveTests/CryptoManager.Net.Copytrading.LiveTests.csproj \
  --filter "FullyQualifiedName~SignalTradingLiveTests"
```

Requires `BYBIT_API_KEY_CHILD`/`BYBIT_API_SECRET_CHILD` env vars (testnet-only credentials for account
`Test02`) - the test reports `Inconclusive` and does nothing if they're missing. `[Explicit]`-gated like every
other test in this project, so it never runs as part of a normal `dotnet test` pass.
