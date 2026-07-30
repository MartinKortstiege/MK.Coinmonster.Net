# Copytrading Master Simulator

Standalone console tool that acts as the **Master** side of an existing CopyGroup and places random Bybit
Futures trades to exercise copytrading end to end. Reads the Master account's (and every enabled Child
account's) credentials/environment straight from the app's own SQL database - it does not have its own
connection concept, it uses exactly what's configured in the CryptoManager.Net UI for that group.

Talks to Bybit's native API directly (`Bybit.Net`'s `BybitRestClient`, not `CryptoExchange.Net.SharedApis`) -
this session found several Bybit-specific bugs/gaps in the shared layer (see
`doc/Feature Copytrading/Api-Exceptions.md`), so the simulator sidesteps it entirely.

## Important: it uses whatever environment the Master account is actually configured for

If the Master account's `Environment` is `demo`, this runs on Bybit **Demo Trading**. If `testnet`, Bybit
**Testnet**. If unset, `Live` (same convention the main app itself uses). This is deliberate, not a
limitation - the real CryptoManager.Net server tracks the Master account on that exact same environment, so
using anything else here would place trades the real copytrading engine never even sees.

**The tool refuses to run against a Live-environment Master account unless you pass `--confirm-live`** - it
places random trades in a loop, so accidentally pointing it at a real-money account would be a real problem.

## Usage

```
dotnet run --project CryptoManager.Net.Copytrading.MasterSimulator -- --group <Id or Name> [options]
```

| Option | Default | Meaning |
|---|---|---|
| `--group <id\|name>` | *(required)* | CopyGroup to act as Master for |
| `--connection <string>` | local `Cryptomanager` DB | SQL connection string |
| `--coins <N>` | 5 | Concurrently open coins (a Hedge symbol with both sides open still counts as one) |
| `--mode <Long\|Short\|Hedge>` | Long | Trading mode - Hedge switches the Master to Bybit's Hedge (BothSides) position mode per symbol before its first trade |
| `--size <USDT>` | 50 | Order size in USDT for opens/enlarges/reduces |
| `--interval <seconds>` | 30 | Seconds between actions |
| `--verify-timeout <seconds>` | 30 | Max seconds to wait for a Child to reflect an action before logging it as FAIL |
| `--csv <path>` | `simulator-<timestamp>.csv` | Output CSV path (appended to if it already exists) |
| `--top <N>` | 100 | Size of the top-24h-turnover coin pool actions are picked from |

Stop with Ctrl+C - open positions are **not** auto-closed on exit (left as-is so you can inspect them).

## What it does each tick

Either opens a new position (a fresh coin from the top-N pool, or - in Hedge mode - the missing side of an
already-open symbol), or picks a random already-open position and does one of: SetTp, SetSl,
EnlargePosition, ReducePosition, ClosePosition.

## CSV output

One row per (action, Child account) pair - if a group has 3 enabled children, one action produces 3 rows.

| Column | Meaning |
|---|---|
| `TradeId` | Stable per simulated position (`SIM-1`, `SIM-2`, ...) - filter by this to see one position's full history |
| `Action` | OpenPosition / SetTp / SetSl / EnlargePosition / ReducePosition / ClosePosition |
| `MasterOrderSuccess` | Whether the Master-side order/call itself succeeded |
| `MasterDetail` | What was requested on the Master (qty, price, TP/SL) |
| `ChildAccountId` | Which Child this row verifies |
| `ExpectedChildState` / `ActualChildState` | Human-readable expected vs. observed Child position state |
| `Result` | `OK` or `FAIL` - filter on this first |
| `ErrorMessage` | The Master-side exchange error, if any |

TP/SL verification mirrors `CopyTradeExecutor.HandleTpSlEventAsync`'s actual behavior: the Child's expected
TP/SL is the *same percentage offset from its own entry price*, not a raw copy of the Master's price.
