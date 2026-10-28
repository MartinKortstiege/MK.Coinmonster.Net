---
name: run-coinmonstermaui
description: Build, start, drive and screenshot CoinMonsterMaui.Net, the Windows MAUI/Blazor trading-chart app - launch it with the WebView2 DevTools port, click watchlist/toolbar/panel buttons, switch symbol or interval, pan the chart, read the lightweight-charts state, trace time-scale calls, take screenshots, run its tests. Use when asked to run, start, test in the real app, check a chart/TradingChartPage/overlay/DCA-bot change live, or screenshot CoinMonsterMaui.
---

CoinMonsterMaui.Net is an unpackaged WinUI (MAUI) app whose whole UI is one Blazor page in WebView2. Drive it with
`.claude/skills/run-coinmonstermaui/driver.mjs`: it starts the exe with the WebView2 DevTools port (9333) open and
talks the Chrome DevTools Protocol to the page - screenshots, JS evaluation, clicks, drags. One command per call.

All paths below are relative to `CoinMonsterMaui.Net/` (the shell commands work the same in Git Bash and PowerShell).

## Prerequisites

- Windows, .NET 10 SDK with the MAUI Windows workload, Node >= 22 (verified with SDK 10.0.201, Node 24.15). No npm packages.
- **The CryptoManager.Net server at `ServerUrl` from AppSettings.json must be running** (here `https://localhost:7300`) -
  watchlist and candles come from it. Check: `node .claude/skills/run-coinmonstermaui/driver.mjs server`.
  If it is down, ask the user to start it. **Never start a server runtime yourself** - its background services can
  trade on real accounts.

## Setup: protect the user's settings

The app's only config is `%APPDATA%\CoinMonsterMaui.Net\AppSettings.json` - the user's real settings (symbol, interval,
pane heights, connection mode, feature flags). The app rewrites it on every chart change and on close. Back it up
before a session and restore it afterwards:

```bash
node .claude/skills/run-coinmonstermaui/driver.mjs settings backup
```

`settings set` and `settings restore` refuse while the app runs (it would overwrite them on close).

## Build

```bash
dotnet build CoinMonsterMaui.Net.csproj -f net10.0-windows10.0.22621.0
```

Output: `bin/Debug/net10.0-windows10.0.22621.0/win-x64/CoinMonsterMaui.Net.exe` (the driver's default). 0 errors, 2
pre-existing CS0618 warnings (`App.xaml.cs`, `MainPage`).

## Run (agent path)

```bash
node .claude/skills/run-coinmonstermaui/driver.mjs launch          # waits until the chart is loaded (~4 s), prints the symbol
node .claude/skills/run-coinmonstermaui/driver.mjs ss               # screenshot -> prints the path (%TEMP%\coinmonster-driver\shots\)
node .claude/skills/run-coinmonstermaui/driver.mjs symbol ETHUSDT   # watchlist click, waits until loaded
node .claude/skills/run-coinmonstermaui/driver.mjs interval 1H
node .claude/skills/run-coinmonstermaui/driver.mjs state            # visible range + every series' extent
node .claude/skills/run-coinmonstermaui/driver.mjs quit
node .claude/skills/run-coinmonstermaui/driver.mjs settings restore
```

Look at every screenshot (Read the PNG) - the chart is a canvas, most of what matters is not in the DOM.

Pages: Markets (`/`, the default) and the DCA-bot page `/bots` (perpetual chart with the "DCA-Futures Bot erstellen"
panel as side panel). Typing into a panel field: focus/select it via `eval`, then `type` and `press`:

```bash
node .claude/skills/run-coinmonstermaui/driver.mjs click "DCA-Bots"
node .claude/skills/run-coinmonstermaui/driver.mjs wait-idle
node .claude/skills/run-coinmonstermaui/driver.mjs eval "(() => { const c = [...document.querySelectorAll('.dca-panel .mud-input-control')].find(x => x.querySelector('label')?.innerText.trim() === 'Anfängliche Marge, USDT'); const i = c.querySelector('input'); i.focus(); i.select(); return 'focused'; })()"
node .claude/skills/run-coinmonstermaui/driver.mjs type 500
node .claude/skills/run-coinmonstermaui/driver.mjs press Tab
node .claude/skills/run-coinmonstermaui/driver.mjs click "Mittelfristig"
```

Backtests (P7): `click "Backtest"` starts one; while it runs the footer button reads "ABBRECHEN" (poll
`document.body.innerText.includes('ABBRECHEN')` until false), progress text is in `.dca-footer-status`, the result
appears in the bot list tab "Ergebnis" (`.result-heading`, `.result-tile`, `.result-assumptions`, list switch
`.result-list-tabs button` "Zyklen (n)" / "Füllungen (n)", rows `.result-list tbody tr` - the fill list is virtualized,
its first row is an empty spacer). The first 30-day BTC run downloads ~20 s of 1m data; repeats in the same UTC hour
come "aus Speicher". The footer's icon buttons have no text: `[...document.querySelectorAll('.dca-footer button')]`
is [calendar, assumptions ("Tune"), Backtest, Speichern] - click via `eval`. The assumptions card renders in
`.dca-footer-extra`; it persists to AppSettings.json (`settings show BotBacktestSettings`). MudDialogs (save/rename/compare/
"Daten verwalten") render in `.mud-dialog`; click their buttons there via `eval`, not `click` (same labels exist
outside). The bot list's resize handle is `[id^=bots-list-handle-]`; `drag` its centre.

Candle context menu on `/bots`: `rclick <x> <y>` (real right click, CSS pixels) inside the chart's plot area opens it;
the menu is the `.mud-paper` whose text starts with "Kerze …", its entries are `.mud-list-item`s ("Bot
Startzeitpunkt festlegen" / "Bot Endzeitpunkt festlegen") - click them via `eval`. The footer status then shows e.g.
"05.10. 16:00–19.10.2026 00:00 UTC". Find the chart container with
`[...document.querySelectorAll('div')].find(x => x.id && x.style.position === 'relative' && x.querySelector('canvas')).getBoundingClientRect()`.

A custom period (MudDateRangePicker in the calendar card): open the card (footer button 0), click
`.dca-period-picker input`, step back with `document.querySelector('.mud-picker-calendar-header button').click()`
(two months are shown, `.mud-picker-calendar-header-transition` names them), then click the start and end day in
the first month: `[...document.querySelectorAll('.mud-picker-calendar-container')[0].querySelectorAll('button.mud-picker-calendar-day')].find(x => x.innerText.trim() === '1').click()`.
The footer status then reads e.g. "01.07.–31.07.2026".

**After every action that could throw, check Blazor's error bar**: `getComputedStyle(document.getElementById('blazor-error-ui')).display`
is `block` once an exception escaped a component - the renderer is dead from then on and the UI looks frozen (the
red strip at the bottom of the window). Seen live: a backtest over a period without exchange data.

MudSelect/MudAutocomplete lists open in a popover outside the panel: pick an entry with
`eval "[...document.querySelectorAll('.mud-popover-open .mud-list-item')].find(i => i.innerText.trim() === 'ETHUSDT').click()"`
(`click ETHUSDT` would hit the watchlist row first).

| command | what it does |
|---|---|
| `server` | is `ServerUrl` reachable (TCP)? exit 1 if not |
| `launch [exe]` | refuses if any instance runs or the server is down; starts the exe with CDP on 9333, waits for chart ready |
| `wait-idle [ms]` | waits until no loading overlay ("Lade …") is shown in the chart |
| `ss [file.png]` | screenshot in device pixels |
| `ss-at <w> <h> <file.png> [selector]` | screenshot as if the page were w×h CSS px (scale 1), optionally cut to one element; `0 0` = window size (cut only, device pixels). The native window stays - see Gotchas |
| `eval "<js>"` | evaluates in the page (promises awaited), prints JSON |
| `click <text>` | clicks the visible button/element with that text (exact first, then prefix; case-insensitive) |
| `symbol <NAME>` | clicks the watchlist row (display name, e.g. `BTCUSDT`), waits until loaded |
| `interval <1M\|5M\|15M\|1H\|4H\|1D>` | toolbar interval, waits until loaded |
| `type <text>` | types into the focused element (real input events - setting `.value` from JS does nothing in MudBlazor) |
| `press <Enter\|Tab\|Escape\|Backspace\|ArrowDown\|ArrowUp>` | key press on the focused element |
| `drag x1 y1 x2 y2 [steps]` | mouse drag in CSS pixels; dragging right pans into the past (history loads at the left edge) |
| `rclick x y` | right click in CSS pixels (candle context menu on `/bots`) |
| `state` | `symbol`, time scale logical/visible range, all series with type, visibility, count, first..last time; `foreign=n` = points that are no candle (they stretch the time axis) |
| `trace start` / `trace dump` | records `setVisibleRange`/`setVisibleLogicalRange`/`getVisibleRange`, range changes and candle `setData` |
| `quit` | closes the window gracefully - only the instance `launch` started |
| `settings show [path] \| backup [--force] \| restore \| set <path> <json>` | see Setup |

Chasing a chart/view bug: `trace start`, do the action, `trace dump`. Example that found a real race (symbol switch
after panning into the past):

```bash
node .claude/skills/run-coinmonstermaui/driver.mjs interval 4H
node .claude/skills/run-coinmonstermaui/driver.mjs trace start
node .claude/skills/run-coinmonstermaui/driver.mjs drag 200 300 1150 300
node .claude/skills/run-coinmonstermaui/driver.mjs wait-idle
node .claude/skills/run-coinmonstermaui/driver.mjs trace dump
```

## Run (human path)

The user normally runs it from Visual Studio (F5). That instance locks the build output and shares AppSettings.json -
see Gotchas; `launch` refuses to start a second one.

## Test

```bash
dotnet test ../CryptoManager.Net.Bots.Tests/CryptoManager.Net.Bots.Tests.csproj
dotnet test ../CryptoManager.Net.Charts.Tests/CryptoManager.Net.Charts.Tests.csproj
dotnet test ../CryptoManager.Net.Bots.Indicators.Tests/CryptoManager.Net.Bots.Indicators.Tests.csproj
```

326, 36 and 62 tests pass (2026-10-28, after the template comparison). CoinMonsterMaui itself has no test project - testable logic lives in `CryptoManager.Net.Bots`
(DCA engine, backtest, optimizer, panel editor, assumptions, config export) and `CryptoManager.Net.Charts` (overlay diff/layout,
order calculator).

## Gotchas

- **Build output locked by the running app** (Visual Studio debug session or a driver instance) -> `MSB3021 … locked by:
  "Microsoft Visual Studio (…), CoinMonsterMaui.Net (…)"`. To only check that it compiles, build elsewhere (gitignored):
  `dotnet build CoinMonsterMaui.Net.csproj -f net10.0-windows10.0.22621.0 -p:OutDir=bin/verify/`. To launch the fresh
  build, the user has to stop their instance - don't kill it.
- **Smart App Control blocks fresh builds**: on 2026-10-25 Windows (Smart App Control = On) refused to start a newly
  built, unsigned `CoinMonsterMaui.Net.exe` - earlier builds the same morning ran. Node only says `spawn UNKNOWN`,
  `Start-Process` says "An Application Control policy has blocked this file"; the Code Integrity log
  (`Microsoft-Windows-CodeIntegrity/Operational`, IDs 3033/3077) names the file. It's a security control: don't
  disable, sign around or copy around it - tell the user and continue with what doesn't need the running app.
- **`#if DEBUG` code** disappears in Release - check it compiles there too:
  `dotnet build CoinMonsterMaui.Net.csproj -c Release -f net10.0-windows10.0.22621.0 -p:OutDir=bin/verify-release/`.
- **Server down = empty app, not a crash**: watchlist "Alle Börsen" with no rows, "Kein Symbol ausgewählt", blank chart.
  `launch` therefore checks the server before starting anything.
- **Canvas, not DOM**: price-line titles, axis labels, marker texts are drawn on canvas. Use `ss` or `state`;
  `eval` only sees the Blazor/MudBlazor DOM (toolbar, watchlist, side panels).
- **Getting at lightweight-charts**: `window.lightweightChartsBlazor.storedReferencesMap` holds the time scale and pane
  objects; series are reached via `pane.getSeries()` (`addSeries` results are not in the map). The map is never
  cleaned up: after navigating Home → `/bots` it still holds the disposed Home chart (seen live: `state` reported
  Home's 15m candles on the 4h bot chart). `state`/`trace` therefore take the time scale stored LAST and only panes
  whose element is still in the DOM.
- **Blazor caches JS interop functions**: wrapping `lightweightChartsBlazor.lightweightChartsInvoke` captures nothing.
  `trace` patches the time-scale and candle-series instances instead.
- **Pixels**: screenshots are device pixels (DPR 1.5 -> 2859x1479 for a 1906x986 CSS viewport); `drag` takes CSS
  pixels. The candle pane is roughly y 100-440 CSS.
- **Crosshair stays** at the last `drag` position and shows up in later screenshots.
- **Symbol names**: the watchlist/toolbar show `ETHUSDT`; the chart's symbol id (SymbolChanged, AppSettings) is
  `Bitget-ETH-USDT`.
- **Server history limit**: a kline request starting 30 days back on 15m returns only the newest 1000 bars - an
  `RevealRangeAsync` that far back correctly returns false.
- **TradingView pane** (bottom) is filled in the background: it can be empty (`n=0` in `state`) for a while after a
  switch, with "Lade TradingView-Indikator Wellenanker…" in the status bar (`Features.TradingViewIndicators`). That is
  not part of chart readiness - `wait-idle` doesn't wait for it.
- **`settings backup/restore` covers AppSettings.json only.** Saved configurations and backtest runs go to
  `%APPDATA%\CoinMonsterMaui.Net\bots.db` (user data), market data to `backtest.db` (cache). Test runs/configs stay
  there - name them recognizably ("P7 Test …") and tell the user; don't delete the files. An export writes into the
  user's Downloads folder - remove a test export afterwards.
- **Not drivable**: the config import opens the native Windows file dialog - CDP can't reach it.
- **Never submit orders**: the TRADE panel talks to real exchange accounts (`ConnectionMode`, `ServerApiKeyId` in
  AppSettings). Driving charts/panels is fine; don't press an order button.
- **Close with `quit`**, not a kill: TradingChartPage persists pane heights while disposing.
- **Typed value lost once**: on a freshly opened assumptions card, `type` + an immediate `press Tab` left the field
  empty (not reproducible afterwards). Wait ~1 s (debounce) before `press Tab` and read the field back.
- **"Candles far apart" / stretched time axis** after an interval switch = some series still holds the old
  interval's time points. Switch quickly (`interval` several times, ~600 ms apart), wait, then `state`: every
  `foreign=` line is such a series (seen live before the fix: TradingView pane orphans, 5m DEMA/MACD/RSI on 1h).
- **Pane proportions**: measure the rendered panes (rows of the chart's `table`, every second row; the last odd row
  is the time axis) and compare with `settings show BotsChartSettings.Settings.PaneHeightFractions`. Stress tests
  change them (they are persisted) - `settings restore` afterwards.
- **Window size is the user's**: the app opens at its last size (seen 1067×631, 946×506 and 1906×986 CSS px). Check
  `innerWidth`/`innerHeight` via `eval` before judging a layout; low windows are where the panel's footer gets tight.
- **Narrow window: no "DCA-Bots" text to click** - the nav menu is collapsed. Navigate with
  `eval "document.querySelector('a[href=\"/bots\"]').click(), 'ok'"`. `launch` may also report "no symbol/watchlist
  after 15 s" although the app is fine (slow first load) - check with `eval` before relaunching.
- **Panel exchange select** ("Exchange", entries "Binance Futures", …) opens reliably only with a mousedown on its
  slot plus a click: `eval "(() => { const c = [...document.querySelectorAll('.dca-panel .mud-input-control')].find(x => x.querySelector('label')?.innerText.trim() === 'Exchange'); c.querySelector('.mud-input-slot, input, .mud-select-input')?.dispatchEvent(new MouseEvent('mousedown', {bubbles:true})); c.querySelector('.mud-input')?.click(); return 'opened'; })()"`,
  then pick from `.mud-popover-open .mud-list-item`. The bot page itself restores the chart's last pair (often Bitget).
- **Every backtest reads Binance's zip archive** (D1/D2), whatever exchange the panel shows: the footer says
  "Kerzen: Binance BTCUSDT (Archiv) bis <yesterday>" or why not (e.g. Bitget PEPEUSDT → only 1000PEPEUSDT on Binance,
  "Backtest" disabled). After a run of a non-Binance pair the chart shows Binance candles (strip "Chart: Kerzen von
  Binance … – wie im Backtest" above it) while the chart symbol stays e.g. `Bybit-BTC-USDT`; `state` and the
  `Coverage` rows of backtest.db (exchange "Binance" vs. "Bybit") tell which candles are loaded. Since D3 a run also
  loads the mark price files ("Lade Binance-Mark-Preis … n/61", stored as "Binance-Archiv-Mark"); the result notice
  "Mark-Preis fehlte für n Kerzen" names minutes Binance's files don't have. The app has no last-price mode any more -
  to compare last vs. mark, run `BacktestRunner` from a scratch console app on the same archive data. Every
  request to data.binance.vision waits ~0.7 s for its first byte; a fresh 3-year symbol takes ~40 s (6 files in
  parallel), a repeat comes "aus Speicher". Archive rows are stored as exchange "Binance-Archiv" in backtest.db.
- **Is the UI blocked during a run?** Don't judge by a slow `eval` - measure in the page: a `PerformanceObserver`
  for `longtask` plus a 250 ms `setInterval` that records gaps and the footer status (`.dca-footer-status`), read
  back after the run. D1 runs showed no long task and no gap > 1 s.
- **Backtest list rows**: the row's first button (`tbody tr button`) is "Ergebnis anzeigen"; the selection checkbox
  for "VERGLEICHEN (n)" is `td input` in the first cell. Switch list tabs via `.botlist-tab` buttons (`click
  "Backtests"` can hit another element).
- **Optimizer (O3)**:
  - Open the dialog with `eval "document.querySelector('.dca-optimize').click()"`. It is the button next to "Speichern"
    in the footer.
  - Inside `.mud-dialog`, buttons are matched by text: period chips "1J", effort "Gründlich" (`.opt-effort`), then
    "OPTIMIERUNG STARTEN".
  - Progress text is in `.opt-progress`: "Optimiere … | 412 / 1’000 Läufe …", then "Fertig". Cancel with the toolbar
    button "OPTIMIERUNG ABBRECHEN".
  - Ranking rows are `.opt-body tbody tr`. Last cell buttons: [0] "Ins Panel übernehmen", [1] "Als Backtest speichern",
    or "Ergebnis anzeigen" once saved. The checkbox for "VERGLEICHEN" is `td input`.
  - Export: the toolbar's `.mud-menu` → "Diesen Job exportieren". The snackbar action "CSV ÖFFNEN" opens Excel.
  - 1 year "Gründlich" took ~3 min on 31 threads. Jobs stay in `bots.db`; delete test jobs via the bin icon only if
    the user agrees.
  - Delete test exports from Downloads afterwards.
  - O4: the dialog's walk-forward switch is `.mud-dialog .opt-switch input` (checked by default; `.click()` it).
    While the checks run, `.opt-progress` reads "Prüfe die Finalisten …" and the runs exceed the budget.
  - The job select in the tab is the first `.opt-toolbar .mud-input-control`; open it like the exchange select (see
    below) and pick `.mud-popover-open .mud-list-item` starting with "#6 ". After a backtest the list switches to
    "Ergebnis", so click `.botlist-tab` "Optimierung" first.
  - Scatter points are `.opt-scatter circle` with a `<title>` ("… Rang 1 …"). A Blazor `@onclick` on SVG needs
    `circle.dispatchEvent(new MouseEvent('click', {bubbles: true}))`. The pick shows in `.opt-focused`, its ranking
    row gets `.opt-row-focused`.
  - The export menu is the toolbar's second button (`.opt-toolbar button`[1]). Its entries are `<p>` elements in
    `.mud-popover-open`.
  - Dragging the list handle far up lets the DCA panel's header show over the list (existing layout, not a bug of
    the tab).
- **Entry conditions (I2)**:
  - Open the section with
    `eval "[...document.querySelectorAll('.dca-panel button')].find(b => b.innerText.includes('Manuelle Anpassung')).click()"`,
    then click the `.dca-section` whose text *includes* "Einstiegsbedingungen". The header text starts with a space, so
    `startsWith` misses.
  - The add button's text is "BEDINGUNG"; it adds `rsi(14)@1h < 35`.
  - A card is the `.dca-card` around `.dca-condition-title`. Read its fields via its `.mud-input-control`s
    (Indikator, Intervall, Periode, Vergleich, Wert); its first icon button removes it.
  - In a 506 px window the panel shows only a strip of a card - read the DOM instead of screenshotting.
- **Averaging condition (I3)**:
  - The card is the `.dca-card` in Bot-Einstellungen whose text starts with "Nachkauf-Bedingung". Its switch is
    `input[type=checkbox]` (`.click()` it), the mode buttons are "Im Buch, solange erfüllt" / "Markt nach Level", and
    the kind buttons are "Schwelle" / "Kurs" / "Kreuzung". The "Intervall" select opens like the exchange select (see
    above).
  - Leverage: the "10.00x" button opens a card with the field "Hebel, x". Focus it, `type 3`, wait, `press Tab`.
  - Price lines are canvas-only, but LWC 5 lists them: per series `s.priceLines().map(l => l.options())` (series via
    the live panes, as in the driver's `LIVE_CHART`). `lineStyle` 0 = solid, 1 = dotted, 2 = dashed. Conditional MOs
    are 1 with the title suffix "· bedingt".
- **Documentation screenshots (`ss-at`)** - used for the help page (`Pages/Help.razor`, images in `wwwroot/help/`,
  footer link "Help"):
  - The emulated size lives only in the CDP session of that one command; the page snaps back afterwards.
  - Panel cut: `ss-at 1600 1500 file.png .dca-panel`. List: `.botlist`. Dialogs: `.mud-dialog`. Price pane:
    `"[id^=tcp-chart-] table tr:first-child"`.
  - A resize resets the chart's zoom (more width = more bars). For a zoomed chart use `ss-at 0 0 …`.
  - The panel sections are an accordion: click only the wanted `.dca-section`, or the formerly open one opens again.
  - With the assumptions card open, its buttons come first in `.dca-footer button`. Use `.dca-footer-card button`
    for [calendar, assumptions, Backtest].
  - A literal `@` in Razor text (e.g. `rsi(14)@1h`) must be written `@@`.
- **Hidden/locked window**: timers throttle to 1/s and then 1/min, and `ss` hangs (CDP waits for a frame). Seen when
  the screen locked during a long job. Measure responsiveness only while `document.visibilityState` is "visible".
- **Excel and CSV**: Excel splits a double-clicked CSV by the system list separator (en-US here: ","). Close a test
  workbook with `CloseMainWindow()`; Excel's "convert large numbers" prompt blocks that until it gets an Escape.

## Troubleshooting

- **`server https://localhost:7300 not reachable`** from `launch`: the server is down (an earlier driver version
  instead ran into `timeout after 120000 ms waiting for chart ready` with an empty watchlist). Ask the user to start it.
- **`error MSB3021: Unable to copy file … being used by another process`**: see the first Gotcha.
- **`spawn UNKNOWN - most likely Windows Application Control …`** from `launch`: Smart App Control blocked the exe
  (see Gotchas). Not something to fix from here.
- **A hand-written trace stays `[]`**: it wrapped `lightweightChartsBlazor.lightweightChartsInvoke`, which Blazor has
  already cached. Use the driver's `trace start` (patches the instances).
- **`already running (pid …)` on `launch`**: an instance from Visual Studio or an earlier `launch`; `quit` only closes
  the latter - ask the user about the former.
