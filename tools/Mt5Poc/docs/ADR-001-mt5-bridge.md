# ADR-001: MT5 bridge technology (PoC/MVP)

**Status:** Proposed — content below stays a template until Phase 0's measurements are actually taken (see
`../README.md` for how to run the comparison, `../chaos/README.md` for the fault-injection protocol). Do not
fill in a decision from assumptions; every row here should trace back to a real CSV run or a real chaos-test
observation.

## Context

Per `UMSETZUNGSPLAN_MT5_Anbindung.md`'s Leitentscheidung 4: PoC/MVP needs one bridge technology chosen
between MtApi5 (.NET terminal bridge) and the official MetaTrader5 Python package, to build the read-only
Futures-Dashboard integration (Phase 1, Prompt M4) against. This is **not** the production-bridge decision
(that's Gate 1's sibling decision in Prompt M8, between a hardened MtApi5 fork and a purpose-built MQL5 EA
gateway) — this ADR only needs to unblock Phase 1 quickly and cheaply.

## Decision drivers

- Round-trip latency for each measured action (Connect, AccountInfo, SymbolInfo, Positions, Deals-History,
  Market order + TP/SL, Modify, Close).
- Behavior under the four chaos scenarios (process kill mid-run, process kill mid-order, network drop,
  terminal restart) — see `../chaos/README.md`.
- Completeness/correctness of SymbolInfo data (Contract Size, VolumeStep/Min/Max, StopsLevel, FreezeLevel,
  FillingModes, MarginMode) — Prompt M6's symbol-mapping layer depends on all of these being reliably
  available.
- Integration fit: MtApi5 is C# (same stack as the rest of `CryptoManager.Net`, no cross-process/cross-
  language bridge needed inside the future `Mt5Gateway` worker); the Python API would need the Gateway to
  shell out to / host a Python sidecar process, an extra moving part.
- Distribution: MtApi5 has **no NuGet package** (confirmed - source/DLL only from its GitHub releases),
  which is an ongoing maintenance/supply-chain consideration regardless of measured performance.

## Measurements

_Fill in from the two CSV runs (`aktion;t_ms;retcode;details`), one row per action, both bridges side by
side. Use the harnesses' own console output as a sanity check against the raw CSV._

| Aktion | MtApi5 (ms) | Python (ms) | Notes |
|---|---|---|---|
| Connect | | | |
| Login-Verifikation | | | |
| AccountInfo | | | |
| SymbolInfo (dump, all fields) | | | |
| Positionen | | | |
| Deals-History (7d) | | | |
| Market-Order (Buy, TP/SL, MinLot) | | | |
| Modify TP/SL | | | |
| Close | | | |

## Chaos-test summary

_Copy the "Summary" section from `../chaos/README.md` once all four scenarios are run against both
bridges._

## Decision

_[EINSETZEN nach Messung: MtApi | Python | eigener EA — mit Begründung anhand der Tabelle oben.]_

## Go/No-Go

_[EINSETZEN: Go for Phase 1 with the chosen bridge, or No-Go with the documented reason.]_

## Abbruchkriterien (evaluated, not just listed)

- Kein Broker liefert die benötigten Krypto-CFD-Symbole/Konditionen für ein sinnvolles Copytrading-Child →
  _[erfüllt? ja/nein, Belege]_
- Beide Bridges zeigen in den Chaos-Tests einen Fall, in dem eine reale Order/Position vom Bridge-Client
  nicht mehr korrekt erkannt wird (stiller Datenverlust) → _[erfüllt? ja/nein, Belege]_

## Broker choice

_[EINSETZEN: Name, MT5 server, why it was chosen over alternatives — crypto-CFD symbol coverage, spread/
swap conditions, demo-account availability.]_
