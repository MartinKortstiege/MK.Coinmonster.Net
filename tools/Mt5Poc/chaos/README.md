# Chaos test protocol — MT5 bridge comparison

Template for Prompt M1's chaos scenarios. Run each scenario against **both** bridges (MtApi5 and Python),
against the same Demo account/terminal where practical, and fill in a row per scenario per bridge. This
feeds directly into `../docs/ADR-001-mt5-bridge.md`'s Go/No-Go section — a bridge that can't recover from a
terminal restart without manual intervention is a strong signal against it for the production Gateway
(Prompt M3+), regardless of how good its happy-path latency looks.

## How to run a scenario

1. Start the harness (`dotnet run -- ...` or `python mt5_poc.py ...`) against the running terminal.
2. Trigger the fault at the point noted per scenario (mid-run, not before start — the interesting question is
   recovery, not just "does it fail to connect").
3. Record: did the harness crash, hang, or report a clear error? Did it recover on its own, or need a
   restart? How long until it noticed the fault (compare to the terminal's own status icon, see
   `../setup/README.md` section 3)? Any leftover state afterward (e.g. an order that fired anyway, an
   orphaned position from a Buy that "failed" but actually executed)?
4. **Always manually verify the account's actual position/order state in the terminal itself after every
   run**, independent of what the harness reported — the whole point of this test is to find cases where the
   bridge's own view of the world diverges from reality.

## Scenarios

### 1. Kill the terminal process mid-run

Trigger point: right after the harness logs `[OK] AccountInfo` but before `Market-Order`.

| Bridge | Expected | Observed | Notes |
|---|---|---|---|
| MtApi5 | ? | | |
| Python | ? | | |

### 2. Kill the terminal process during order placement

Trigger point: as close as possible to the `Market-Order (Buy, TP/SL, MinLot)` step's own network call (the
exact timing is inherently racy - run it a few times). This is the scenario that matters most for Prompt
M5's idempotency design (reconciliation-before-retry) — an order that fired on the broker's side just before
the terminal died is the case a production Gateway must detect on reconnect, not silently resubmit.

| Bridge | Expected | Observed | Notes |
|---|---|---|---|
| MtApi5 | ? | | |
| Python | ? | | |

### 3. Disconnect the network (not the terminal)

Trigger point: after `AccountInfo`, disable the network adapter (or block the broker's trade-server IP at
the firewall) for ~30s, then restore it.

| Bridge | Expected | Observed | Notes |
|---|---|---|---|
| MtApi5 | ? | | |
| Python | ? | | |

### 4. Restart the terminal (clean shutdown + relaunch via start.ini)

Trigger point: after `AccountInfo`, close the terminal normally, relaunch via
`terminal64.exe /config:start.ini`, then attempt to continue/reconnect the harness without restarting the
harness process itself.

| Bridge | Expected | Observed | Notes |
|---|---|---|---|
| MtApi5 | ? | | |
| Python | ? | | |

## Summary (fill in after all scenarios/bridges are run)

- Which bridge recovered more gracefully overall?
- Any scenario where a bridge silently lost track of a real order/position (the most disqualifying finding
  possible for production use)?
- Rough time-to-detect-fault per bridge, if measurable.
