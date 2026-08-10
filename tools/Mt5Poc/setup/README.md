# MT5 terminal setup — manual steps

`Install-Mt5Terminal.ps1` handles everything that *can* be scripted (download, silent install,
`start.ini` for headless `/config` startup). The steps below cannot — MetaQuotes does not expose a
programmatic way to set them, they only exist as toggles inside the terminal's own dialogs. Do them once
per fresh terminal instance, right after the first manual login (see the installer script's own printed
"Manual steps" output).

## 1. WebRequest / Socket allowlist

The MtApi5 bridge (and, later, the production MQL5-EA-Gateway option from Prompt M8) talks to the terminal
via a local Expert Advisor. MT5 sandboxes EAs from making any outbound network call by default — every
destination host/port must be explicitly allowlisted in the terminal UI:

1. Terminal menu: **Tools → Options → Expert Advisors** tab.
2. Check **"Allow WebRequest for listed URL"** and add the bridge's own local endpoint (MtApi5 defaults to
   `http://localhost:8228` — confirm the actual port against whatever config the bridge/EA you're running
   uses; it's configurable on both sides and must match).
   Localhost geht nicht nur 127.0.0.1 !!!
3. If the bridge component also opens a raw TCP socket rather than WebRequest (check the specific bridge's
   own docs - MtApi5's client/server split has used both a WCF socket and, in the 2.0 rewrite, WebSocket
   depending on version), the same dialog's **"Allow DLL imports"** checkbox must also be enabled for any EA
   that opens sockets directly (native MQL5 sockets require DLL-import permission).
4. **AlgoTrading toggle** (the toolbar button, not this dialog) must also be ON — a red/grey icon means EAs
   cannot trade even if attached and allowlisted correctly. This is per-terminal-session, not persisted
   through every restart depending on terminal build; verify it's on after every headless start, don't
   assume the last session's state carried over.

Re-verify this allowlist after every terminal **update** — MetaQuotes has been known to reset
Expert-Advisor-tab settings on a version bump.

## 2. Attaching the bridge EA

MtApi5's terminal-side component is an `.ex5` Expert Advisor (`MtApi5.ex5`, compiled from
`mq5/MtApi5.mq5` in the [vdemydiuk/mtapi](https://github.com/vdemydiuk/mtapi) repo) that must be attached to
**any one chart** in the terminal (it doesn't matter which symbol/timeframe — the EA is the bridge server,
not a trading strategy) before the .NET/Python client can connect. Copy the compiled `.ex5` into this
terminal instance's `MQL5\Experts\` folder, then in the terminal: open any chart → drag the EA onto it →
confirm the "Allow live trading" checkbox in the EA's own properties dialog (a *second*, EA-instance-level
permission, separate from the terminal-wide AlgoTrading toggle above) → OK.

## 3. Confirming it's actually live before trusting the harness

Before running either harness for real, manually confirm in the terminal itself:
- Top-right "smiley" icon is green (connected to the broker's trade server, not just quotes).
- The attached EA's own top-right icon (on the chart) is also a green smiley, not a sad/grey one — a grey
  EA icon after enabling AlgoTrading almost always means the WebRequest/socket allowlist above is
  incomplete, not a terminal connectivity problem, and is worth checking first.
- **Account type is Demo** — check Tools → Options → "Trade type" or the account line in the Navigator panel
  (should say "Demo Account"). Both harnesses check this themselves before doing anything beyond
  `AccountInfo`, but confirming it visually first avoids ever finding out the hard way.
