# Signal-Trading Simulator

Standalone console tool that drives an existing SignalGroup's **Manual** SignalSource with configurable
signal chains (Open -> ModifyTpSl -> PartialClose -> Close) to exercise the Signal-Trading pipeline end to
end against a real Child account, plus periodic "chaos" signals (broken references, duplicate Opens, stale
Closes) to probe the correlation/reject-handling paths.

Unlike `CryptoManager.Net.Copytrading.MasterSimulator` (which talks to Bybit directly, bypassing the app),
this tool talks to the app's own HTTP API - it logs in like a real user (`POST /users/login`) and posts
signals to `POST /signals/manual/{sourceId}`, then verifies the outcome via `GET
/signal/groups/{id}/positions`. It is testing this app's own ingest -> correlate -> execute -> reconcile
pipeline, not exchange execution itself - there is no native exchange client here at all. Credentials for
resolving the group/source/child-environment are still read straight from the app's own SQL database, same
convention as `MasterSimulator`.

## Important: it uses whatever environment the Child account is actually configured for

If a Child account's `Environment` is `demo` or `testnet`, signals get executed there. If unset, `Live` (same
convention the main app itself uses everywhere else).

**The tool refuses to run if any enabled Child link on the group is Live-environment, unless you pass
`--confirm-live`** - it posts real signals in a loop, which the app executes as real orders on whatever
environment each Child account is configured for.

## Usage

```
dotnet run --project CryptoManager.Net.Signals.SignalSimulator -- --group <Id or Name> --email <email> --password <password> [options]
```

| Option | Default | Meaning |
|---|---|---|
| `--group <id\|name>` | *(required)* | SignalGroup to drive - its SignalSource must be of type Manual |
| `--email <email>` | *(required)* | Login email for the account that owns the group |
| `--password <password>` | *(required)* | Login password |
| `--connection <string>` | local `Cryptomanager` DB | SQL connection string (only used to resolve group/source/child-environment config) |
| `--base-url <url>` | `https://localhost:7301` | App base URL to POST/GET against |
| `--coins <N>` | 5 | Concurrently open signal "slots", each owning one symbol at a time |
| `--interval <seconds>` | 30 | Seconds between ticks |
| `--verify-timeout <seconds>` | 30 | Max seconds to wait for a step to be reflected on the Child before logging it as FAIL |
| `--chaos-rate <0-100>` | 15 | Percent chance per tick of a chaos signal instead of a normal lifecycle step |
| `--csv <path>` | `signal-simulator-<timestamp>.csv` | Output CSV path (appended to if it already exists) |

Stop with Ctrl+C - open positions are **not** auto-closed on exit (left as-is so you can inspect them).

A group with several enabled Child links still gets every signal fanned out to all of them by the app itself
(the Manual source doesn't target a specific link) - this tool only *verifies* against the first enabled
link, printed at startup, to keep the tool itself simple.

## What it does each tick

Either opens a new position in a free slot (a random symbol from a small fixed USDT-perpetual pool), or picks
a random already-open slot and does one of: ModifyTpSl, PartialClose, Close. With `--chaos-rate`% probability
per tick, sends a chaos signal instead of any of the above:

- **Broken reference** - a Close with a `RefSourceRef` that was never issued by this tool (exercises
  `SignalJournalEventType.CorrelationNoMatch`).
- **Duplicate Open** - a second Open for a symbol that may already be open (the Manual endpoint always
  generates its own fresh `SourceRef` server-side, so wire-level idempotency isn't reachable through this
  endpoint - this instead exercises what happens when two logically-duplicate Opens for the same symbol both
  correlate to `NewPosition` and get executed independently).
- **Stale Close** - a Close for a symbol this tool has never opened at all (exercises `CorrelationNoMatch`
  the same way a real late-arriving/duplicate Close signal from an external source would).

## CSV output

| Column | Meaning |
|---|---|
| `SlotId` | Stable per concurrency slot (`SLOT-1`, `SLOT-2`, ...) or `CHAOS` for chaos rows |
| `Action` | Open / ModifyTpSl / PartialClose / Close / Chaos-BrokenRef / Chaos-DuplicateOpen / Chaos-StaleClose |
| `PostSuccess` | Whether `POST /signals/manual/{sourceId}` itself returned `Success=true` |
| `PostDetail` | HTTP status / error detail if the post failed |
| `ExpectedChildState` / `ActualChildState` | Human-readable expected vs. observed Child position state, from `GET /signal/groups/{id}/positions` |
| `Result` | `OK` or `FAIL` - filter on this first (chaos rows are expected to end up here as informational, not necessarily FAIL - a broken-ref Close correctly returning `Success=true` while never producing a matching position is the *expected*, healthy outcome) |

## Soak-testing (1-week Dauerlauf)

See `docs/SIGNAL_DAUERLAUF.md` in the repo root for the full multi-day run guide and abort criteria.
