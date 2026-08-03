# MT5 PoC Harness (Phase 0 — Prompt M1)

Measurement tool for deciding how the CryptoManager talks to MetaTrader 5 — **not production code**, and
**nothing here is integrated into the CryptoManager solution** (no project reference, no `.sln` entry). See
`../../doc/AI/Architecture.md` and `../../doc/Feature MT5 Integration/UMSETZUNGSPLAN_MT5_Anbindung.md`
(Phase 0) for the surrounding plan and why this exists: `IChildTradingClient` already gives the app a
narrow, fake-able trading-venue seam (used today for Bybit) — this PoC measures which technology should sit
behind an `Mt5ChildTradingClient` implementation of it later (Prompt M4+), by running the *same* scripted
sequence of actions through two different MT5 bridges and comparing latency/behavior/completeness.

## What gets compared

| | `dotnet/Mt5PocMtApi` | `python/mt5_poc.py` |
|---|---|---|
| Bridge | [MtApi5](https://github.com/vdemydiuk/mtapi) (.NET terminal bridge, C#) | Official `MetaTrader5` PyPI package |
| Same CSV format | `aktion;t_ms;retcode;details` | `aktion;t_ms;retcode;details` |
| Same action sequence | Connect → Login-Verifikation → AccountInfo → SymbolInfo-Dump → Positionen → Deals-History (7 Tage) → Market-Order mit TP/SL (MinLot) → Modify TP/SL → Close | identisch |

Both refuse to run against a real-money account (see "Demo-account guard" below) and both write to the same
kind of semicolon-delimited CSV so the two runs are directly diffable.

## Prerequisites (do this first)

1. Run `setup/Install-Mt5Terminal.ps1` to install a dedicated MT5 terminal instance (own install directory —
   never reuse a terminal you also trade on manually) and get a `start.ini` for headless `/config` startup.
2. Open a **demo** account with a crypto-CFD-capable broker inside that terminal (interactively — the
   installer does not create the account, MT5 has no scripted account-opening API).
3. Follow `setup/README.md`'s Allowlist section — WebRequest/Socket allowlisting cannot be set by script,
   it's a manual step in the terminal's Options dialog, done once per terminal instance.
4. Enable AlgoTrading ("Autotrading" toolbar button) in the terminal — both harnesses refuse to place an
   order if it's off (MT5 rejects the request either way; the harnesses check first and fail fast with a
   clear message instead of a cryptic broker retcode).
5. For the .NET harness specifically: obtain `MtApi5.dll` — **not available as a NuGet package** (confirmed:
   no matching package on nuget.org under any of `MtApi5`/`MtApi`/`vdemydiuk.*`). Either build it from
   [github.com/vdemydiuk/mtapi](https://github.com/vdemydiuk/mtapi) (the `MtApi5` class library project) or
   take a compiled DLL from that repo's Releases page, and drop it into
   `dotnet/Mt5PocMtApi/libs/MtApi5.dll` (referenced as a local `<Reference>`, not `<PackageReference>` — see
   that project's `.csproj` comment). This step could not be verified in this environment (no MT5 terminal,
   no ability to compile/run against a live bridge here) — budget time for it when you first run this for
   real.

## Running a comparison pass

```powershell
# .NET harness
cd dotnet/Mt5PocMtApi
dotnet run -- --host 127.0.0.1 --port 8228 --symbol BTCUSD --csv ../../results/mtapi-run1.csv

# Python harness (same host machine, same terminal or a second instance for a fair side-by-side)
cd ../../python
pip install -r requirements.txt
python mt5_poc.py --terminal-path "C:\MT5\terminal64.exe" --symbol BTCUSD --csv ../results/python-run1.csv
```

Run each at least twice (cold start + warm) before trusting a latency number. Then work through
`chaos/README.md`'s scenarios with each bridge, and fill in `docs/ADR-001-mt5-bridge.md` from the combined
results.

## Demo-account guard (both harnesses)

Both harnesses read the account's own trade mode from the terminal itself (MT5 reports this — a script
cannot be fooled by a wrong account label) and refuse to run any action beyond `AccountInfo` if the account
is **not** Demo, unless started with `--confirm-live` (same pattern as
`CryptoManager.Net.Copytrading.MasterSimulator` in the main solution). Do not pass that flag for this PoC —
there is no reason to run a technology comparison against real money.

## Directory layout

```
tools/Mt5Poc/
  setup/Install-Mt5Terminal.ps1   - terminal installer + start.ini generator
  setup/README.md                 - Allowlist + AutoTrading manual steps (cannot be scripted)
  dotnet/Mt5PocMtApi/              - MtApi5 harness (net8.0 console app)
  python/mt5_poc.py                - MetaTrader5-PyPI harness
  python/requirements.txt
  chaos/README.md                  - kill/disconnect/restart test protocol template
  docs/ADR-001-mt5-bridge.md        - decision record template (fill in after measuring)
  results/                          - (gitignored) CSV output lands here by convention
```
