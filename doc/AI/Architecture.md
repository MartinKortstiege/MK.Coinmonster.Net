# CryptoManager.Net — Technical Architecture

> **Doc version: 2026.10.28.1146** (matches the app's own `<Version>`/`<AssemblyVersion>` at the time this was
> written — see `ReleaseBuild.Runtime.ps1`). Update this line whenever this document is revised for a new
> release, so it stays traceable to the code state it describes. The server/UI sections were last revised in
> detail at 2026.8.10.1559; later releases mainly added the Charts, Order-Panel and DCA-bot sections. This file exists so the app's architecture
> can be handed to an AI assistant (e.g. for planning a new feature) without uploading the whole solution.
>
> **Operating status:** beta live since 2026-09-01 on the user's laptop **LaptopMK** (mainly Copytrading),
> not on Azure - see `doc/Production-Readiness.md`.
>
> **Branding note**: the solution/namespace/repo are still `CryptoManager.Net` everywhere in code, but
> user-facing UI text was renamed to **"CoinMonster.Net"** (page titles, app-bar label, footer, email
> subjects) — don't be thrown by the mismatch when grepping for one name and finding the other.

## What this app is

A personal crypto trading / portfolio-management platform: tracks balances, orders, trades, symbols and
prices across multiple exchanges, plus two purpose-built trading subsystems layered on top — **Copytrading**
(mirror one account's trades onto others) and a **Futures Dashboard** (per-account performance analytics
synced on demand from the exchange). Blazor WebAssembly frontend, ASP.NET Core backend, SQL Server, all
self-hosted (no cloud message broker — see "Backend data flow" below).

## Solution layout

Two top-level roots: `CryptoManager.Net.Server/` (all backend projects) and `CryptoManager.Net.UI/` /
`CryptoManager.Net.UI.LocalHost/` (Blazor WASM frontend + its local dev host).

| Project | Purpose |
|---|---|
| `CryptoManager.Net` | Main ASP.NET Core Web API host — controllers, auth, DI composition root, all background services registered here. |
| `CryptoManager.Net.Database` | EF Core `TrackerContext`, entity models, migrations. |
| `CryptoManager.Net.Models` | Small shared POCOs passed through the internal channel pipeline (`Symbol`, `Ticker`, `FiatPrice`, `PendingAssetCalculation`). |
| `CryptoManager.Net.Publish` (csproj `CryptoManager.Net.Data`) | Shared plumbing used by every Publisher/Processor: `IPublishOutput<T>`, `IProcessInput<T>`, `IBackgroundService`, `DataBatcher<T>`. |
| `CryptoManager.Net.Publisher.{Symbols,Tickers,FiatPrices}` | Poll/subscribe exchanges via CryptoClients.Net, push updates onto an in-process channel. |
| `CryptoManager.Net.Processor.{Symbols,Tickers,FiatPrices,AssetCalculation}` | Consume a channel, bulk-write to SQL Server, often re-publish a derived event onto another channel. |
| `CryptoManager.Net.Subscriptions.{Tickers,Trades,OrderBook,User}` | Per-WebSocket-connection live subscription fan-out/ref-counting for the browser-facing streaming API — a separate concern from the Publisher/Processor pipeline. |
| `CryptoManager.Net.Analyzers` | Three interval-polling background services recomputing derived DB stats (asset stats, symbol USD volume, per-user portfolio snapshots) — not channel-driven. |
| `CryptoManager.Net.Server.Tests` | NUnit unit/integration tests — see "Testing conventions" below. |
| `CryptoManager.Net.Bybit.LiveTests` | `[Explicit]`-only NUnit tests hitting the real Bybit REST/WS API directly, a regression net for the exchange SDK integration itself. |
| `CryptoManager.Net.Copytrading.LiveTests` | `[Explicit]`-only end-to-end Copytrading test against two real Bybit **testnet** accounts. |
| `CryptoManager.Net.Copytrading.MasterSimulator` | Standalone console tool: places randomized trades on a real Master testnet account (reads credentials straight from the SQL DB) to exercise Copytrading continuously. Refuses to run against a Live account without `--confirm-live`. |
| `CryptoManager.Net.Process` | **Dead code** — not referenced by any project or the solution file. Ignore. |
| `CryptoManager.Net.UI` | Blazor WebAssembly frontend. |
| `CryptoManager.Net.UI.LocalHost` | Thin Kestrel host that serves the WASM UI's static files for local dev/Runtime (mirrors what IIS/nginx would do in a real deployment). |

## Backend data flow (Publisher → Channel → Processor)

No external message broker (no Kafka/RabbitMQ/Redis). Everything is **in-process** using
`System.Threading.Channels`, wired once in `ChannelRegistrations.cs`. Each Publisher/Processor is an
`IBackgroundService` (custom interface, not `IHostedService`) registered via
`AddAsSingletonAndBackgroundService<T>()` and driven by one `BackgroundServiceManager` hosted service.

Typical flow: **Publisher.X** polls/subscribes an exchange via `CryptoClients.Net`'s
`IExchangeRestClient`/`IExchangeSocketClient` → writes to a bounded channel → **Processor.X** reads the
channel, bulk-writes to SQL Server (`EFCore.BulkExtensions`), and sometimes re-publishes a derived event
(e.g. a Ticker update → `PendingAssetCalculation`).

The **Subscriptions.\*** family is unrelated to this pipeline — it's per-browser-WebSocket-connection fan-out
(`WebsocketManager`) for pushing live ticker/trade/order-book/user-data updates to the frontend's
`StreamService`, with reference counting so an exchange subscription is only held open while at least one
browser cares about it.

## Main API project (`CryptoManager.Net.Server/CryptoManager.Net/`)

**Folders**: `Controllers/`, `Copytrading/`, `Futures/`, `Auth/`, `Email/`, `Caching/`, `Websockets/`,
`Services/`, `Models/`.

**Controllers**: `ApiKeysController`, `AssetsController`, `BalancesController`, `CopyController`,
`ExchangesController`, `FuturesController`, `OrdersController`, `QuickViewController`, `SymbolsController`,
`SystemController`, `TradesController`, `UsersController`, `WebsocketController` — all inherit `ApiController`
(base class exposing `UserId` from `HttpContext.Items`, set by the auth middleware).

**Auth**: custom JWT bearer, hand-rolled (not `AddAuthentication().AddJwtBearer()`). `AuthMiddleware`
(`Auth/AuthMiddleware.cs`) is an `IMiddleware` that reads the `Authorization: Bearer` header, validates via
`JwtService`, and stashes `userId` into `HttpContext.Items`; `[AllowAnonymous]` bypasses it. Refresh tokens
are a separate DB-backed flow (`RefreshTokens` table, `users/refresh` endpoint).

**Background services registered in `Program.cs`** (`AddAsSingletonAndBackgroundService`):
`SymbolsProcessService`, `SymbolPublishService`, `TickerProcessService`, `TickerPublishService`,
`FiatPricesProcessService`, `FiatPricePublishService`, `AssetCalculationProcessService`,
`SymbolUsdVolumeService`, `UserPortfolioSnapshotService`, `AssetStatsAnalyzerService`,
`PositionReconciliationService`, `MasterTrackerService`, `CopyEngineService`, `EquityGuardService`. Plus
`AddHostedService`: `MigrationManager` (auto-applies pending EF migrations at startup — confirmed live, see
Deployment section), `BackgroundServiceManager`; `AddAsSingletonAndHostedService`: `WebsocketManager`.

**Notable DI registrations**: `IChildTradingClientFactory`→`SdkChildTradingClientFactory`;
`ICopyFeeHistoryClient`→`SdkCopyFeeHistoryClient`; `IMasterEventSourceFactory`→`SdkMasterEventSourceFactory`;
`IReconciliationTrigger`→`PositionReconciliationService`; `IAccountResolver`→`AccountResolver`;
`ICopyJournal`→`CopyJournalTelegramDecorator` (decorator over `CopyJournal`, mirrors Warning/Error entries to
Telegram); `FuturesTradeSyncService` (scoped); `CopyTradeExecutor` (scoped); `IEmailSender`→
`SendGridEmailSender`. DbContext via `AddDbContextFactory<TrackerContext>` on SQL Server.

## Database (`CryptoManager.Net.Database`)

73 migrations, `20250423072244_Initial` → `20260810134940_AddUserNotifyCloseFields` (~15.5 months of
history; a dense early cluster April–Sep 2025 = core tracker, then a second dense cluster from late July
2026 onward = Copytrading + Futures Dashboard + their ongoing hardening, both recent additions on top of an
older core app).

`TrackerContext` `DbSet<T>` inventory:

| DbSet | Purpose |
|---|---|
| `Symbols` (`ExchangeSymbol`) | Per-exchange tradable symbol + live ticker stats. |
| `FiatPrices` | Fiat conversion rates. |
| `ExchangeAssets` | Per-exchange, per-asset aggregate stats. |
| `Assets` | Canonical asset metadata. |
| `Users`, `RefreshTokens`, `UserTokens` | Accounts, JWT refresh tokens, email-confirm/password-reset tokens. |
| `UserQuickViewConfigurations` | Saved QuickView dashboard layouts. |
| `UserApiKeys` | Stored exchange API key/secret credentials (`Environment`: `live`/`demo`/`testnet`). |
| `UserUpdates` | Audit/notification log of account changes. |
| `UserBalances`, `UserExternalBalances` | Synced + manually-entered balances. |
| `UserOrders`, `UserTrades` | Synced exchange order/trade history (Spot). |
| `UserValuations` | Historical portfolio value snapshots. |
| `CopyGroups`, `CopyLinks`, `CopyLinkSymbolBlocks` | Copytrading Master groups, Master→Child links, per-link symbol blocklist. |
| `CopyTrades`, `MasterTrades` | Copytrading Child-side and Master-side trade lifecycle. |
| `CopyJournalEntries` | Copytrading event/audit journal. |
| `ProcessedMasterEvents` | Idempotency ledger for Master trading events. |
| `FuturesTrades` | Futures Dashboard's own closed-trade history (see below). |

## Exchange integration

Generic multi-exchange access via **CryptoClients.Net** (meta-package bundling Bybit.Net/Binance.Net/etc.)
through `IExchangeRestClient`/`IExchangeSocketClient`/`IExchangeUserClientProvider` and
`CryptoExchange.Net.SharedApis` (exchange-agnostic request/response shapes). **Bitunix** is a sibling
in-house SDK, pulled in as a **project reference** (not NuGet) from `../../../Bitunix.Net/`.

**Bybit and Bitget both have dedicated, exchange-specific code in `SdkChildTradingClient`/
`SdkMasterEventSource`** — native bypasses wherever the generic `SharedApis` surface doesn't expose what's
needed (position margin mode, max order quantity, account balance breakdown, closed-PnL history, order
retry-on-rejection quirks — see `SdkChildTradingClient.cs`'s own doc comments for the exact gaps and why
each bypass exists). Bybit's hardening is the more mature/battle-tested of the two (own `LiveTests` project,
years of production use); **Bitget got real live-account testing in early August 2026** (group 12, "CT03 -
Bitget Demo" — order placement, margin mode, leverage, TP/SL, reconciliation all confirmed live) but several
Bitget-specific branches are still explicitly flagged `UNVERIFIED LIVE` in comments (e.g. the Futures balance
approximation, margin-mode read path) — check the comment above any Bitget branch before trusting it
blindly. **Bitunix** is wired in (`Copytrading/Bitunix/BitunixChildTradingClient.cs`) but explicitly marked
untested (`ef0abab "Add Bitunix not tested"`) — treat it as scaffolding, not proven. Other exchanges are only
generically wired through `SharedApis`. Copytrading and the Futures Dashboard both still assume
`TradingMode.PerpetualLinear` throughout.

## Copytrading subsystem (`Copytrading/` + `CopyController`)

Mirrors one account's ("Master") Futures trades onto one or more other accounts ("Child"), continuously, via
a live event pipeline (not sync-on-demand — contrast with the Futures Dashboard below):

- `MasterTrackerService` classifies the Master's own order fills/position changes into `MasterEvent`s and
  writes `MasterTrade` rows (the Master's own trade lifecycle, independent of any Child).
- `CopyEngineService` consumes the same `MasterEvent` stream and, per enabled `CopyLink`, mirrors the trade
  via `CopyTradeExecutor` → `IChildTradingClient` (the seam over the real exchange client — narrow,
  deliberately not the raw SDK client, so tests can fake it), writing `CopyTrade` rows.
- `PositionReconciliationService` is a periodic safety net: bootstraps `CopyTrade` rows for positions that
  predate tracking, does "both sides flat" stale-trade cleanup, reconciles TP/SL and open orders — never
  auto-corrects by placing an order, only flags `CopyLink.RequiresManualSync`.
- `EquityGuardService`: per-link real-money circuit breaker on a configurable equity-loss threshold.
- **Known DB nuance**: `PositionReconciliationService`'s cleanup paths can produce `CopyTrade` rows with
  `Status = Closed`, `ChildQty = 0`, `RealizedPnl = null` (pure bookkeeping, no real fill) — these are
  filtered out of the P&L/Order-History display (`CopyController.GetReconciliationPageAsync`) since they
  carry no audit value and can vastly outnumber real trades on an account with a long history.
- **Position-closed notification**: on a full close, `CopyTradeExecutor.NotifyPositionClosedAsync` sends
  "SYMBOL wurde geschlossen / Gewinn: X$ / Y%" via Email/Telegram, gated per-user by
  `User.NotifyCloseEmail`/`NotifyCloseTelegram` (Profile page toggle, both default off). ROI% is
  return-on-**notional** (`realizedPnl / (entryPrice * qty) * 100`) — `CopyTrade` has no `Leverage` field, so
  this is NOT the same basis as the Futures Dashboard's return-on-margin `Margin()` helper. Includes the
  coin's icon (free `spothq/cryptocurrency-icons` set via jsdelivr) — inline `<img>` for email,
  `ITelegramNotifier.NotifyWithPhotoAsync` (Telegram `sendPhoto`) for Telegram, both degrading to text-only
  if the icon URL 404s for that symbol. Partial closes and the no-fill-data `AlreadyFlatOnChild` path never
  notify.
- UI: `CopytradingPositionsPage.razor` — three tabs (Positionen/P&L/Orderhistory) + a dashboard sidebar
  (`CopyChildDashboard.razor`: balance tiles, performance chart, trading calendar, P&L-per-coin).

## Futures Dashboard subsystem (`Futures/` + `FuturesController`)

A Copytrading-shaped dashboard for **any plain Futures account** (not just Copytrading Child accounts) — one
tile per configured `UserApiKey`, split into Live/Demo tabs by `Environment`. Deliberately **not** a live
background tracker: `FuturesTradeSyncService.SyncAsync` is called synchronously at the top of every relevant
endpoint ("sync then read"), incrementally catching up from the last-synced watermark
(`MAX(FuturesTrade.CloseTime)` for that account) via Bybit's native Closed-PnL endpoint
(`IChildTradingClient.GetClosedPnlAsync`), which already reports real realized PnL per closed position — no
FIFO fill-matching needed, unlike Copytrading's event-driven `MasterTradeTracker`.

**Confirmed Bybit API quirk** (found live, cost real debugging time — worth knowing before touching this
again): the closed-PnL endpoint's `startTime` is silently ignored unless paired with an `endTime`, and the
queryable interval is capped at 7 days per call — `FuturesTradeSyncService` loops in ≤7-day windows.
**Display values are gross** (Bybit's raw `ClosedPnl`, not netted against fees) — confirmed by exact
side-by-side comparison against the account's real Bybit dashboard; a fee-netting "fix" was tried and
reverted because it made already-correct numbers wrong (the real explanation for any residual mismatch was
Bybit's own dashboard lagging on same-day trades, not a fee-accounting difference).

`FuturesTrade` rows are deliberately kept as a durable table (not a cache) — the data is meant to be reused
for other analysis / bot development later, per explicit product intent, not just for this dashboard.

UI: `FuturesDashboardPage.razor` (tile grid, Live/Demo tabs) → `FuturesAccountPage.razor` (three tabs +
`FuturesAccountDashboard.razor` sidebar — same shape as Copytrading's, reusing the generic
`ChildStatTile.razor`/`CopyPerformanceChartGeometry.cs` components across both features).
`FuturesDashboardPage.razor` also has a manual refresh button plus a smart auto-refresh: a 60s
`System.Threading.Timer` polls positions and only triggers a full tile reload (`RefreshSignal` parameter
threaded down to the child grid/cards) when a position actually closed — not on a fixed interval regardless
of change.

## Frontend (`CryptoManager.Net.UI/`)

**Folders**: `Pages/` (routes), `Components/` (+ `Components/Copytrading/`, `Components/Futures/`,
`Components/Widgets/` for the home-dashboard widgets), `Dialogs/` (MudDialog popups), `Layout/`
(`MainLayout.razor`, `NavMenu.razor`), `Services/Rest/` (HTTP wrappers), `Services/Stream/` (WebSocket),
`Authorization/` (`AuthStateProvider.cs`), `Models/` (+ `Models/ApiModels/Response/` — the 1:1 mirror of
every server response DTO, see "Conventions" below).

**Route map**:
- Core: `/` (Home), `/quick` (QuickView), `/assets`, `/assets/{AssetName}`, `/symbols`, `/symbol/{SymbolId}`,
  `/exchanges`, `/exchanges/{ExchangeName}`, `/balances`, `/orders/open`, `/orders/closed`
- Public/anonymous: `/` doubles as a public landing page when logged out (welcome text + Registrieren/
  Anmelden buttons), `/guide` (renders `wwwroot/guide/Quickstart.md` client-side via Markdig — note the
  Markdown's own images live at `wwwroot/Quickstart-images/` at **site root**, not under `guide/`, because
  Blazor's `<base href="/">` resolves an `<img>` injected via `MarkupString` against the root, not the
  current route), `/impressum` (Swiss-law legal notice, `[AllowAnonymous]`)
- Config/Account (reached via the user-avatar menu, not the sidebar): `/config` (API keys), `/profile`,
  `/about`
- Auth: `/login`, `/Register`, `/logout`, `/forgot-password`, `/reset-password`, `/confirm-email`
- Futures: `/futures/dashboard`, `/futures/{ApiKeyId:int}/dashboard`
- Copytrading: `/copytrading`, `/copytrading/{GroupId:int}`, `/copytrading/{GroupId:int}/positions`

Pages are `[Authorize]`/`[AllowAnonymous]` opt-in **per page**, not globally gated — `Home.razor` checks
`AuthStateProvider.User` itself (via `LoginService.RefreshUserAsync()`) and redirects to `/futures/dashboard`
only if actually logged in, rather than relying on a route-level guard.

**No Admin/Settings nav section exists.** `NavMenu.razor` only has: Dashboard, QuickView, Trading (Assets/
Symbols/Exchanges), Futures (Dashboard), Copytrading (dynamic per-group links).

**`Services/Rest/*.cs`**: `RestService` (base class — `GetAsync`/`GetPageAsync`, auto token-refresh-on-401,
`NotifyError` snackbar convention), `ApiKeyService`, `BalanceService`, `CopyService`, `ExchangeService`,
`FuturesService`, `LoginService`, `OrderService`, `QuickViewService`, `SymbolService`, `SystemService`.

**Auth**: `AuthStateProvider` holds the JWT in-memory + mirrored to `localStorage`. `RestService` retries a
401 by POSTing `users/refresh`, then calls `AuthStateProvider.AccessTokenRefreshedAsync` — which also fires
`OnAccessTokenRefreshed`, consumed by `StreamService` to re-authenticate the open WebSocket.

**Streaming**: `StreamService` uses a raw `System.Net.WebSockets.ClientWebSocket` (no SignalR) to
`{WSAddress}/ws`. Subscribes per-symbol to `Ticker`/`Trade`/`OrderBook` topics, plus account-scoped push
events (`OnBalanceChanged`, `OnOrderChanged`, `OnUserTradeChanged`).

**Theming**: no separate theme file or light/dark toggle — `MudTheme` is defined inline in
`MainLayout.razor` (dark palette only, `MudThemeProvider IsDarkMode="true"` hardcoded).

## Conventions worth knowing before planning new work

- **DTO mirroring**: every server response DTO in `Models/Response/` has an exact 1:1 mirror in
  `CryptoManager.Net.UI/Models/ApiModels/Response/` (same shape, UI namespace) — always add both together.
- **REST service methods**: `Func<T, Task> onSuccess, Func<ApiError, Task>? onError` params, `onError ??
  (x => NotifyError("<Action Name>", x))` fallback, `GetAsync(path, onSuccess, onError, authenticated:
  true, parameters)`.
- **Live-fetch, don't persist, unless explicitly asked**: fee/balance data fetched fresh per-request by
  default (e.g. Copytrading's fee lookups); the Futures Dashboard's `FuturesTrade` table is the deliberate
  exception, because the user explicitly wants that specific data reusable for other analysis later.
- **Narrow exchange seams over raw SDK clients**: `IChildTradingClient` is intentionally narrow so
  `FakeChildTradingClient` can fake order execution/balance/position/closed-PnL calls without wrapping the
  entire multi-exchange SDK surface.
- **Test pattern** (`CryptoManager.Net.Server.Tests`): NUnit, `TestDbContextFactory` (in-memory/local EF Core
  context per test), `FakeChildTradingClientFactory` + `FakeExchangeState` (shared mutable fake-exchange
  state, seed dictionaries keyed by account id), controller tests constructed directly (no `WebApplicationFactory`).
- **Reconciliation/status-dot pattern**: any "compare two sides and flag mismatches" feature (Copytrading's
  P&L tab) follows: exact-key join → merge-sort by whichever side's timestamp is most recent → paginate →
  batch live enrichment (fees) only for the current page → pure, unit-testable status classifier function.
- **Mobile-responsive dashboard pages**: `MudBreakpointProvider` + `Breakpoint.Xs` check, table/dashboard
  side-by-side on desktop, single full-width view + toggle button on mobile (both Copytrading Positions and
  Futures Account pages follow this exact pattern).
- **Per-user notification toggles**: `User` has an Email × Telegram grid of `bool Notify{Category}{Channel}`
  flags (`Info`/`Alert`/`Close` categories so far), edited as one table on `ProfilePage.razor` with a single
  Save button → `UsersController.UpdateNotificationPreferencesAsync`. New flags default `false` unless the
  behavior already fired unconditionally before the toggle existed (e.g. `NotifyAlertTelegram` defaults
  `true` — see its doc comment on `User.cs`) — never silently opt existing users into a brand-new
  notification. The actual send is a small per-caller private helper mirroring
  `EquityGuardService.NotifyAsync`: check the two flags, `IEmailSender.SendAsync`/
  `ITelegramNotifier.NotifyAsync(msg, user.TelegramChatId, ct)` each independently try/caught, fire-and-forget
  (a notification failure must never affect the real state change it's reporting on). Adding both
  `IEmailSender`/`ITelegramNotifier` to a class's constructor (as done for `CopyTradeExecutor`) touches every
  direct `new` call site across the test suite — grep for the type name first, not just the production
  registration in `Program.cs`.
- **API key validation also enforces a security policy**, not just "do these credentials work":
  `ApiKeysController`'s validate endpoints reject (and mark `Invalid`) any Bybit/Bitget key with wallet-level
  withdraw permission enabled (`ApiErrors.ApiKeyHasWithdrawPermission`, code `-10030`) — Bitunix has no
  permissions-query endpoint so this can't be enforced there. Neither exchange has a distinct "deposit"
  permission scope to check.

## Charts / Indicators subsystem (shared library + CoinMonsterMaui.Net)

> Added 2026-09-14 - this is a separate subsystem the rest of this doc never covered (it predates
> `CoinMonsterMaui.Net`'s existence). It shares nothing with the Server/UI system described above except
> talking to the same `SymbolsController`/`KlinesController` endpoints for market data - no shared DB, no
> shared auth beyond that. Not tied to the `Server`/`UI`/`Database` version-bump scheme, so this section's
> freshness isn't reflected in the doc-version line at the top of this file.

### What this is

A candlestick-chart-with-indicators UI (`TradingChartPage` + friends), built ONCE in
`CryptoManager.Net.Charts` and consumed by three different host apps, each supplying its own data:

| Host app | Consumes Charts for | Implements `IIndicatorDataProvider`? |
|---|---|---|
| `CryptoManager.Net.UI` (WASM, described above) | `/symbol/{SymbolId}` chart tab | No - `UiChartDataProvider` only implements `IChartDataProvider` (candles/ticker); indicator panes hide themselves when absent |
| `CoinMonsterMaui.Net` (MAUI Blazor Hybrid, newest, actively developed) | Its entire main screen (`Pages/Home.razor`) | Yes - `AppIndicatorDataProvider` |
| `CryptoSeeker.Net` (`Mko.CryptoSeeker.Controls.Ticker`, older, frozen POC) | Its own chart screen | Yes - `SeekerIndicatorDataProvider` (NetTrader.Indicator-based - separate math from `CryptoManager.Net.Indicators`) |

Because `IIndicatorDataProvider` is optional (`TradingChartPage` hides the MACD/RSI/Checks panes and the
Heikin-Ashi chart-type option entirely when it isn't registered - see the interface's own doc comment), a new
indicator only needs touching in whichever ONE host app is actually meant. **"Add a new indicator to the
chart" without saying which app almost always means `CoinMonsterMaui.Net`** in practice - it's the one under
active development (this whole session's other work landed there too), `CryptoManager.Net.UI` never got
indicator computation built, and `CryptoSeeker.Net` is a frozen proof-of-concept.

### Solution layout (projects this doc didn't cover before)

| Project | Purpose |
|---|---|
| `CryptoManager.Net.Charts` | Host-agnostic Blazor component library: `TradingChartPage`, `ChartToolbar`, `WatchlistPanel`, `SymbolInfoPanel`, `OrderPanel`/`RuleBoard` (see below), plus every `Abstractions/*` interface a host implements. Wraps the `LightweightCharts.Blazor` JS chart component. |
| `CryptoManager.Net.Charts.Tests` | NUnit tests for the pure calculation pieces (`OrderCalculatorTests`, `ChartOverlayDiffTests`, `OverlayLayoutTests`) - no Blazor component test rig (no bUnit) exists yet. |
| `CryptoManager.Net.Charts.Abstractions` | Since I1 (2026-10-27): the chart's non-UI data types - today only `ChartCandle`, moved out of `CryptoManager.Net.Charts` so the indicator math no longer needs a Razor library. Same namespace `CryptoManager.Net.Charts.Abstractions`; Charts references it and type-forwards `ChartCandle` (`Charts/Abstractions/TypeForwards.cs`), so every host and Charts.Tests build unchanged. No references. |
| `CryptoManager.Net.Indicators` | Pure, UI-free indicator math: `IndicatorMath` (EMA/DEMA/RSI/MACD/Heikin-Ashi/three VWAP variants, since I1 also `Sma`, `WaveTrend` (LazyBear's open formula) and a column-based `PeriodicVwap` overload), `IndicatorChecks` (pass/fail rules over that math), `IndicatorCachePayload` (the in-memory result shape for one symbol/interval's full computed set - despite the name, nothing persists it to disk, see below). References only `Charts.Abstractions` (I1). Used by `CoinMonsterMaui.Net`'s chart and, via `CryptoManager.Net.Bots.Indicators`, by the DCA bot. A refactor must keep the chart's values bit-identical - I1 checked that with a hash over all outputs before/after. |
| `CryptoManager.Net.Bots.Indicators` (+ `.Tests`) | I1: bridge between the bot (`CryptoManager.Net.Bots`, which stays reference-free, E2) and `CryptoManager.Net.Indicators` - see "DCA bots" → "Indicator features". |
| `CryptoManager.Net.CoinGecko` | Host-agnostic wrapper over CoinGecko's public API (`ICoinMetadataService`/`CoinGeckoMetadataService`) - name/logo/genesis-date/market-cap-rank lookups, used to build a "real, recognized cryptocurrency" watchlist rather than trusting an exchange's own volume ranking (which can be skewed by non-crypto tokenized products - confirmed live on Bitget). Deliberately pinned to `CoinGecko.Net 6.1.0`, not latest - see the `.csproj`'s own comment (a `CryptoExchange.Net` version-skew `TypeLoadException` incident). |
| `CryptoManager.Net.Trading.Abstractions` | Tiny, dependency-free assembly holding just `ITradingClient` + its request/response models - the seam `OrderPanel` submits orders through. No `CryptoClients.Net`/`CryptoExchange.Net` reference, so `CryptoManager.Net.Charts` (shared with the WASM `CryptoManager.Net.UI`) never pulls exchange-SDK weight into a browser bundle. |
| `CryptoManager.Net.Trading` | The two real `ITradingClient` implementations, referenced only by `CoinMonsterMaui.Net`: `DirectExchangeTradingClient` (Standalone mode - places orders straight against an exchange via `CryptoClients.Net`, using a locally-held API key) and `ServerTradingClient` (ServerAccount mode - calls this same repo's CryptoManager.Net server Spot/Futures endpoints with a JWT). See `doc/Architeture/CoinMonsterMaui-Trading-Modes.md` for the full two-mode rationale. |
| `CoinMonsterMaui.Net` | The MAUI Blazor Hybrid app itself - single project, `net10.0-android;net10.0-ios;net10.0-maccatalyst` + conditional `net10.0-windows10.0.22621.0`, `Microsoft.NET.Sdk.Razor` + `UseMaui`. |

### `CryptoManager.Net.Charts`'s abstraction surface (what a host app implements)

| Interface | Required? | Purpose |
|---|---|---|
| `IChartDataProvider` | **Yes** | Candles (`GetCandlesAsync`) + live last-price stream (`SubscribeLiveTickerAsync`) + an optional cache-invalidating `RefreshAsync` for the toolbar's refresh button. |
| `IWatchlistProvider` | Yes (for the side panel) | `GetWatchlistAsync()` → `WatchlistItem` list (symbol, last price, 24h change, rank, logo). |
| `IIndicatorDataProvider` | No (see above) | `GetIndicatorsAsync`/`GetChecksAsync`/`GetHeikinAshiAsync`, each given the already-loaded candle window. |
| `IIndicatorBackgroundStatus` | No, companion to the above | For indicators needing history beyond the visible candle window (e.g. a calendar-period-anchored VWAP) - `StatusChanged`/`DataReady` events let the provider fill in a value later instead of blocking the fast path or showing something silently wrong. |
| `IChartSettingsStore` / `IOrderPanelSettingsStore` | No | Persist `ChartDisplaySettings` / `RuleSet`+`OrderPanelFieldVisibility` across restarts - null just keeps everything in-memory-only for that session. |
| `ITradingClient` (lives in `Trading.Abstractions`, not `Charts.Abstractions`) | No | See "Order-Panel" below. |
| `IChartOverlaySource` | No | Host-drawn price lines, time-bounded segments and markers (`ChartOverlay`), applied as a diff - see "DCA bots" below. |

`TradingChartPage` builds its "Indikatoren" menu **dynamically** from whatever `IndicatorSeries`/`CheckSeries`
the provider actually returns (`RegisterIndicatorEntry`, once per series key first seen) - grouped by a label
derived from the key's own naming prefix (`GroupLabelFor`: `dema*`→"DEMA", `vwap*`→"VWAP", `macd*`→"MACD",
`rsi*`→"RSI", `poc*`→"Volumenprofil" (Y5: `pocDay`/`pocWeek`, filled in the background from 1h klines), anything else→"Weitere"). **A new indicator's key should start with a matching prefix to land
in an existing group** - otherwise it's not wrong, just dropped into the catch-all "Weitere" group.

### How to add a new indicator (in `CoinMonsterMaui.Net` - the realistic target, see above)

1. **Math**: add a pure function to `CryptoManager.Net.Indicators/IndicatorMath.cs` (signature pattern:
   `IReadOnlyList<double> closes` or `IReadOnlyList<ChartCandle> candles` in, a `double?[]` aligned 1:1 with
   the candle array out - `null` where the indicator has no value yet, e.g. inside its warm-up period). Add
   any pass/fail rule to `IndicatorChecks.cs` the same way (see `MacdChecks`/`RsiValueInRange` for the
   pattern - each returns an `int[]` the same length, not a `bool[]`, so "not yet evaluable" is its own state).
2. **Payload field**: add a `double?[]` (or `int[]` for a check) property to `IndicatorCachePayload` - this is
   the shape `AppIndicatorDataProvider` recomputes and hands back on every call (memoized in-memory per
   instance, not persisted - a SQLite-backed disk cache, `IndicatorCache`, used to sit alongside this but
   was removed since nothing ever read it back).
3. **Compute it**: call the new `IndicatorMath` function inside `AppIndicatorDataProvider.Compute()` and
   assign the result into the new payload field.
4. **Register for display**: add an entry to `AppIndicatorDataProvider`'s private `LineIndicators` array
   (`Key`, `DisplayName`, `ChartPane` - reuse `Overlay`/`Macd`/`Rsi` unless the ask specifically needs a
   fourth pane, which also needs touching `TradingChartPage`'s pane setup -, `ColorHex`, and a
   `Func<IndicatorCachePayload, double?[]>` selector pointing at the field from step 2). `GetIndicatorsAsync`
   builds the actual `IndicatorSeries` list from this array automatically - no other wiring needed. A
   **check** instead goes into the hardcoded construction list inside `GetChecksAsync` (no metadata array for
   checks today, just four `CheckSeries(...)` lines).
5. If the indicator needs history beyond the visible candle window (a calendar-period anchor, like the
   existing Day/Week/Month VWAP variants), follow the already-implemented `IIndicatorBackgroundStatus` pattern
   (`EnsureBackgroundVwapAsync`/`GetVwapBaselineAsync`) instead of blocking the fast path - fetch coarse extra
   candles via the already-injected `KlineService`, patch the payload in place, then fire `DataReady`.
6. Only touch `TradingChartPage.GroupLabelFor` if the new indicator doesn't already share a prefix with an
   existing group and deserves its own menu heading.
7. No dedicated indicator-math test project exists yet - `CryptoManager.Net.Charts.Tests` covers
   `OrderCalculator` and the overlay diff/layout only. A new pure `IndicatorMath` function with non-obvious
   warm-up/edge behavior is a good candidate to add one.

Nothing here touches the server - candles still come from the existing `[AllowAnonymous]`
`SymbolsController`/`KlinesController`, unchanged. All indicator computation is client-side in
`CoinMonsterMaui.Net`; there is no server-side indicator computation for this app (`IIndicatorDataProvider`'s
own doc comment flags this explicitly).

### Order-Panel (SL/TP trading ticket) - `CryptoManager.Net.Charts/Components/OrderPanel.razor` + `RuleBoard.razor`

A leveraged order-entry panel toggled from `ChartToolbar`'s "Trade" button (built this session -
`doc/Feature Orderpanel/README.md`/`PROMPTS.md` are its original spec) - not just display, it places REAL
orders when an `ITradingClient` is supplied:

- **`OrderCalculator`** (`CryptoManager.Net.Charts/OrderPanel/OrderCalculator.cs`) is the pure, UI-free
  calculation core - entry/SL/TP price, position size, margin, R:R, and four pass/fail `OrderCheck`s
  (require-SL, minimum-target, max-leverage, margin-within-balance), each optionally carrying a one-click
  `Fix` delegate. `RuleSet.SizeMode` decides which of SL-price/Lots is the user's direct input and which is
  derived (`Size`: SL drives Lots; `StopLoss`: Lots drives SL) - see `OrderPanel.razor.cs`'s class doc comment
  for the full field-interaction rules ("editing field X always resolves to state Y").
- **State lifetime**: `OrderDraft` (SL/TP/size/leverage/side) is cached per-symbol in a **static**,
  non-persisted dictionary (survives a coin switch, resets on app restart); `RuleSet` +
  `OrderPanelFieldVisibility` are ONE shared, `IOrderPanelSettingsStore`-persisted state for the whole app
  (`AppOrderPanelSettingsStore` → `AppConfiguration.OrderPanelSettings`, same on-disk `AppSettings.json` as
  every other MAUI setting).
- **Two trading modes**, selected by `ITradingClient`'s actual runtime type (see
  `doc/Architeture/CoinMonsterMaui-Trading-Modes.md`): **Standalone** (`DirectExchangeTradingClient` - a
  locally-held exchange API key, `SupportsFuturesOrders = true`) vs. **ServerAccount** (`ServerTradingClient`
  - this repo's own CryptoManager.Net server, JWT-authenticated, `SupportsFuturesOrders = false` since the
  server's `FuturesController` can only manage EXISTING positions, never open new leveraged ones -
  `OrderPanel` disables Submit with an explanatory banner in that case instead of silently misrouting).
- Chart drawing: `OrderPanel` raises `LevelsChanged` (an `OrderPanelLevels` snapshot) only when the computed
  snapshot actually differs from the previous one (a value-equality guard - load-bearing, not just an
  optimization: without it this was a genuine infinite Blazor render loop, see the guard's own doc comment);
  `TradingChartPage.OnOrderPanelLevelsChanged` draws it as a dashed price line via `ISeriesApi.CreatePriceLine`
  (red/green, `AxisLabelColor` for a real colored axis badge - confirmed the one place this chart library
  supports an actual colored background box) plus a floating text label via the same `SeriesMarkers` plugin
  already used for indicator/check labels.

### `CoinMonsterMaui.Net` app specifics

- **Local SQLite chart cache, every interval stored directly**: `CandleCache` (`candles.db`) caches each
  (symbol, interval) pair's own candles as the server delivers them - 1m, 5m, 15m, ... 1d each in their own rows,
  nothing is aggregated from 1m (that was tried first and made a 4h chart page in tens of thousands of 1m candles
  before showing anything). Retention is per interval in days (`AppConfiguration.CandleCacheRetentionDays`, default
  1m: 2, 5m: 7, 15m: 14, 30m: 30, 1h: 60, 4h: 180, 1d: never; 0 = never delete): every upsert trims the pair just
  written, plus a cache-wide sweep every `CandleCacheCleanupIntervalDays` (checked at app start) for symbols no
  longer viewed. Deliberately different from the server (which persists no candles at all) and from
  CryptoSeeker.Net's old one-JSON-file-per-interval approach (which grew unbounded - the actual reason this app
  exists as a fresh start rather than a CryptoSeeker.Net patch). The DCA backtester keeps its 1m history in a
  separate, never-pruned `backtest.db` (see "DCA bots" below). `CoinMetadataCache` is another small SQLite-backed cache
  alongside it (CoinGecko coin metadata). A third, `IndicatorCache`, used to cache computed indicator
  payloads the same way but was removed - `AppIndicatorDataProvider` always recomputes from candles and
  nothing ever read the cached copy back.
- **Watchlist selection**: `AppWatchlistProvider` filters an exchange's full symbol list down to ones
  CoinGecko's own top-ranked-coins list recognizes, THEN sorts by that rank - not by the exchange's own
  reported volume (a real incident: Bitget's tokenized US-stock products report volume in the billions,
  crowding real coins out of a naive "top N by volume" selection entirely).
- **Settings persistence**: one `AppSettings.json` in the platform app-data folder
  (`AppConfiguration.LoadAppConfiguration`/`SaveAsync`), holding `ServerUrl`, per-interval cache retention,
  `ChartSettings` (symbol/interval/`ChartDisplaySettings`), `OrderPanelSettings` (`RuleSet` +
  `OrderPanelFieldVisibility`), the DCA-bot page's own state (`BotsChartSettings`, `BotBacktestCapital`,
  `BotListHeightPx`, `BotBacktestSettings`), and the Standalone/ServerAccount connection config - every
  `IChartSettingsStore`/`IOrderPanelSettingsStore` call is really just a typed read/write into this one file
  (see `AppChartSettingsStore`/`AppOrderPanelSettingsStore`).
- **Auth**: only needed for ServerAccount trading mode (`SecureStorageAuthStore` holds the JWT in MAUI
  `SecureStorage`, never in `AppSettings.json`) - candle/symbol data (`SymbolsController`/`KlinesController`)
  is `[AllowAnonymous]` and needs no login at all, matching the server side.

## DCA bots (CoinMonsterMaui + CryptoManager.Net.Bots)

> Added 2026-10-25 with the acceptance of stage 1 (prompt P8). Like the Charts section, not tied to the
> Server/UI/Database version line at the top. The binding specification is German and lives in
> `doc/Architeture/Feature DCA-Futures-Bot/`: `ARCHITEKTUR_DCA-Futures-Bot.md` (formulas §5, engine rules §6,
> backtest §7, stage-3 provisions §9), `FEATURE_DCA-Futures-Bot_Userstories.md` (stories DCA-1..15, settings table
> §3, validation rules V01-V12), `CLAUDE_CODE_PROMPTS_DCA-Futures-Bot.md` (implementation prompts P0-P15),
> `ABNAHME_Stufe1.md` (stage-1 acceptance incl. a hand-checked backtest).

### What this is

A Bitsgap-style **DCA futures bot** for USDT perpetuals: a base order, N averaging orders ("MOs", German
"mittelwertbildende Orders") at growing distance below (Long) / above (Short) the entry, one take profit on the
average price that moves after every fill, optional stop loss and risk rules (pump/dump protection, price range,
total profit target, max loss, reinvest). Three stages:

| Stage | Where | State |
|---|---|---|
| 1 - configure + backtest locally | `CoinMonsterMaui.Net`, page `/bots` ("DCA-Bots") | done (P0-P8) |
| 2 - live bots | `CryptoManager.Net` server (`DcaBotEngineService`, Bybit first), monitored from the app | not built yet (P9+) |
| 3 - optimizer, market phases, AI analyst | optimizer: `CryptoManager.Net.Bots/Optimization` + `/bots` tab "Optimierung" | optimizer core, app and robustness done (O1-O4); market phases and AI analyst only architectural provisions (see "Extension points") |

The central decision (E1): **one pure, deterministic engine** (`DcaEngine`) makes every trading decision; the
backtester and the future live runner only feed it events and execute the commands it returns. A backtest therefore
exercises exactly the code that will trade live.

### Projects

| Project | Purpose |
|---|---|
| `CryptoManager.Net.Bots` | net10.0 library with **no PackageReference and no ProjectReference** (decision E2, stated in the csproj) - shared by the app, the future server and an optimizer, so it must not drag in an exchange SDK, Blazor or a database. No clock, no randomness, no I/O: time always comes from the event. Folders: `Core` (events `BotEvent`, commands `BotCommand`, `OrderRef`, `SymbolTradingRules`, immutable `CandleSeries`, decimal rounding), `Dca` (`DcaBotConfig` + `DcaConfigSchema` (canonical JSON, SHA-256 `ComputeHash`, schema upgrades), `DcaPlanner` (order ladder, §5), `DcaConfigValidator` (V01-V08 with one-click `ConfigFix`es), `DcaPresetFactory` (presets as embedded JSON), `DcaConfigEditor` (the panel's whole UI state), `DcaEngine`/`DcaEngineStep`/`DcaBotState` (the state machine), `DcaConfigExport` (config file format)), `Gates` (`IEntryGate`, `PumpDumpGate`, `PriceRangeGate`, `GateFactory`), `Backtesting` (`BacktestRunner`, `SimulatedVenue`, `IntrabarPath`, `BacktestSettings` + `BacktestAssumptions`, `BacktestResult`/`BacktestMetrics`, `BacktestRunKey`, `BacktestResultSerializer`, `IBacktestScorer`, `BacktestCycleLevels`, `HoldBenchmark`), `Market` (`IPerpMarketDataSource`, `CoverageCalculator`, `PerpSymbolResolver`, `MarketContext`), `Parameters` (`ParameterDescriptor` with `SearchRange`, `DcaParameterCatalog` incl. `DerivedSearch`), `Optimization` (O2, PLAN_Bot-Optimierer.md §8: `ParameterSpace` (index vector ↔ `DcaBotConfig`, derived base share/coverage, grid repair of validator errors), `IOptimizationStrategy` with `LatinHypercube`, `SuccessiveHalvingStrategy`, `EvolutionaryStrategy`, `DefaultOptimizationStrategy`, `OptimizationObjective` (goals, hard limits, warning penalties), `OptimizationRunner` (`OptimizationJob` → `OptimizationResult`, parallel batches of fixed size 16, cache by `BacktestRunKey`, cancellable; the progress hands over each batch's new evaluations), `ParetoFront`, `DeterministicRandom` (xoshiro256** - the only randomness in the library, always seeded; the runner's stopwatch only feeds progress and duration, never a decision); since O3 also `ParameterSpace.EffectiveValues`/`Changes` (a config's actual value per dimension, null without effect; "Abweichung zur Vorlage"), `MarketSegment` (trend, volatility, range, funding sum and "hold" of a part of the period), `OptimizationExport` (JSONL/CSV/schema from one column list), `OptimizationEfforts` (200/1 000/3 000 runs, duration range calibrated live)). |
| `CryptoManager.Net.Bots.Tests` | NUnit. Hand-computed planner/validator vectors, every engine scenario of ARCHITEKTUR §6.4 (each test is also replayed for determinism and snapshot round-trip), simulator fill rules, bit-identical reproducibility, persistence (run key, serializer), editor, assumptions, export/import, hold benchmark, optimizer (`OptimizationTests.cs`: every candidate valid and round-trip stable, same seed → same ranking with 1 or 8 threads, cache, cancel, Pareto, a budget of 200 on 30 synthetic days beating the default - its runtime is printed; `OptimizationExportTests.cs`: a row's exported configuration re-imports to its config hash from CSV and JSONL, columns/units/schema, market segments, effective values, the estimate). An `[Explicit]` benchmark (30 days of 1m < 0.5 s, 365 days < 5 s). |
| `CryptoManager.Net.Trading` | Gains `ExchangePerpMarketDataSource : IPerpMarketDataSource` - perpetual symbols + trading rules, 1m klines and funding history through CryptoClients.Net's public SharedApis (no API key, no server), for every exchange that offers USDT perpetuals. Fees come from a VIP-0 table (Bybit/Binance/OKX/Bitget) or a generic 0.02 %/0.06 %; missing MMR → 1 %, both reported as assumptions. Two native bypasses where SharedApis fall short: Bybit's maintenance margin rate, and Bitget's `history-candles` (the shared kline call uses `candles`, which keeps only ~31 days of 1m and has an exclusive start). Funding history is paged back for exchanges without a time filter (Bitget, ~90 days public). |
| `CryptoManager.Net.Charts` | Gains a host-agnostic overlay interface (`IChartOverlaySource`, `ChartOverlay`, applied via `ChartOverlayDiff`/`OverlayLayout`) and, on `TradingChartPage`: `SidePanel` (RenderFragment next to the chart), `SymbolChanged` + `SelectSymbolAsync` (two-way pair coupling), `WatchlistCollapsible`, `RevealRangeAsync(from, to)`, `CandleContextMenu` (host-defined right-click menu on a candle; the bot page uses it to set the backtest period's start/end). Hosts without an overlay or menu entries are unaffected. |
| `CoinMonsterMaui.Net` | Page `Pages/Bots.razor(.cs)`, components `Components/Bots/*` (panel `DcaBotPanel`, `BacktestFooter`, `BacktestAssumptionsCard`, `BotListPanel`, `BacktestResultView`, `BacktestCompareDialog`, `OptimizeDialog`, `OptimizationTab`, ...), services `Services/Bots/*` (`PerpChartDataProvider`, `DcaOverlaySource`, `BacktestService`, `OptimizationService`, `BacktestPeriod`), stores `Data/BacktestDataStore.cs`, `Data/BotStore.cs` (+ `BotStore.Optimization.cs`), `Data/AppBotsChartSettingsStore.cs`. |

### Data flows (stage 1)

**Configure (live preview).** Every panel input calls a method on `DcaConfigEditor` (pure, tested): it clamps the
value by the `DcaParameterCatalog`, re-plans the ladder (`DcaPlanner.Plan`) and re-validates
(`DcaConfigValidator.Evaluate`). The page then calls `DcaOverlaySource.ShowPreview(plan)`, which raises
`IChartOverlaySource.Changed`; `TradingChartPage` diffs the new `ChartOverlay` against the drawn one and only
touches what changed (price lines for base order, MOs, TP, SL, estimated liquidation). The chart's pair and the
panel's pair are coupled both ways (`SymbolChanged` → panel; panel → `SelectSymbolAsync`). The chart itself shows
perpetual candles via `PerpChartDataProvider`.

**Backtest.** `Bots.razor.cs` → `BacktestService.RunAsync(config, BacktestAssumptions.ForRun(settings, config), from, to, …)`
(one run at a time, cancellable, progress):
1. `BacktestDataStore.GetSymbolInfoAsync` - trading rules (cached 24 h in `backtest.db`).
2. `EnsureRangeAsync` - downloads only the missing 1m pages (`CoverageCalculator.Missing`), one transaction per
   page, so a cancelled download leaves complete pages only; reports "Daten erst ab …" when the exchange's
   history starts later. `EnsureFundingRangeAsync` likewise for funding.
   **Since D1/D2 (2026-10-26) not used for backtests:** candles of EVERY exchange come only from Binance's zip
   archive (`BacktestService.GetDataSourceAsync`: same base/quote on Binance, prefix contracts refused, newest common
   hourly close within 2 %), trading rules and fees from the configuration's exchange -
   `EnsureArchiveRangeAsync` (`IPerpArchiveSource` = `BinanceArchiveSource` in Trading, planning in the pure
   `ArchivePlanner`, format in `BinanceArchiveFormat`): past months as monthly files, the running month as daily
   files, 6 downloads in parallel, SHA-256 checked; stored under the key `"Binance-Archiv"` (never mixed with the
   chart's REST candles); the period ends with the newest daily file (`GetArchiveEndAsync`). Funding: monthly zip
   files, the running month via REST. `BacktestRunInfo.DataExchange/DataSymbol` record where a run's data came from.
   **D3:** every new run liquidates on the mark price (`BacktestSettings.LiquidationTrigger = MarkPrice`, set by
   `BacktestAssumptions.ForRun`): Binance mark price candles via `EnsureArchiveRangeAsync(…, ArchivePrice.Mark)` under
   `"Binance-Archiv-Mark"`, passed as `markPrices` to `BacktestRunner.Run`/`HoldBenchmark.Run`; the runner walks the
   mark path in parallel to the last path (same order of extremes) and liquidates at the fraction of the segment where
   the mark price reaches the liquidation price; positions are then valued at the mark price, funding settled at it.
3. `LoadSeriesAsync` → immutable `CandleSeries`.
4. `BacktestRunKey` = SHA-256 over engine version, config hash, data fingerprint, assumptions and effective rules.
   An identical stored run is returned "aus Speicher" instead of recomputed.
5. `BacktestRunner.Run` on a worker thread: per candle a gap segment, funding due, then the 3-segment intrabar
   path (O→H→L→C or O→L→H→C, TradingView heuristic or pessimistic); `SimulatedVenue` fills orders on the path
   (limit at its price as maker, market/stop with slippage as taker, liquidation at the bankruptcy price) and
   answers the engine with the same events a real exchange adapter would.
6. `HoldBenchmark.Run` - a second, trivial engine through the same generic runner: the whole initial margin in one
   market order at the start (bot's leverage and margin mode), held to the end - gives the "buy/sell and hold"
   comparison (profit, drawdown, liquidation) as `BacktestResult.Benchmark` (computed for older runs on demand).
7. `BotStore.InsertRunAsync` - metrics as JSON, details (cycles, fills, equity curve, notices, hold benchmark) gzip-compressed;
   `DefaultBacktestScorer` score stored for sorting.
8. The bot list's "Ergebnis" tab (`BacktestResultView`) shows tiles, the hold comparison, assumptions, equity/drawdown
   (bot and hold), cycle and fill lists; `DcaOverlaySource.ShowResult` draws fill markers and per-cycle average/TP segments; a cycle click calls
   `TradingChartPage.RevealRangeAsync`.

**Manage.** `BotListPanel` lists configurations and runs from `BotStore` (load, rename, duplicate, delete,
compare 2-5 runs, JSON export to Downloads / import via `DcaConfigExport`, data management of `backtest.db`).

**Optimize (O3, desktop only).**
1. "Optimieren" in the panel footer opens `OptimizeDialog` (PLAN_Bot-Optimierer.md §2).
2. `OptimizationService` (singleton, one job at a time) loads the data with `BacktestService.LoadRunDataAsync`, the
   same loader as a backtest. A candidate's whole-period `RunKey` therefore equals its backtest's.
3. It stores the job and the `MarketSegment`s of ⅓/⅔/whole, then runs `OptimizationRunner` on its own thread
   (`ProcessorCount − 1` threads).
4. A channel writer stores every batch in one transaction. At the end the ranks and the Pareto membership are stored.
5. The `OptimizationTab` follows `Current`/`Changed`, so the job survives leaving the page. It shows a job's ranking
   from the store (identical results grouped "×n").
6. Actions: "Ins Panel übernehmen", "Als Backtest speichern" and "Vergleichen". The last two are normal
   `BacktestService` runs on the job's data, period and settings, linked to the candidate; a mismatch with the
   ranking's metrics is reported.
7. Export: `OptimizationExport` writes JSONL/CSV/schema to Downloads. The CSV uses the system's list separator,
   because Excel splits by it.

**Robustness (O4, PLAN_Bot-Optimierer.md §6).** `OptimizationJob.Robustness` (`RobustnessSettings`, null = O3's
search alone) turns on the checks:
- `WalkForwardPlan`:
  - With walk-forward (anchored, decided 27.10.2026) the search optimizes on sections 1..N−1 (`Main`, e.g. "3/4").
    Successive halving then runs on 1, 1–2 and 1–3 sections.
  - Section N is the test, never seen by the search.
  - `PeriodPart` is a range [s/b, e/b) since O4. Prefix text stays "1/3", ranges are written "3-4/4".
- After the search the runner checks the best distinct results in waves until `Finalists` (10) pass, at most
  `MaxCandidates` (50):
  - First the excluding checks: single sections, test section, staggered starts (`Main` started k/40 later).
  - Then, only for those that passed, all neighbours (±1 grid step per dimension).
- `CandidateRobustness.Create` is pure:
  - A liquidation anywhere excludes.
  - s₀ = the worst start.
  - S = `RobustScore.Stable` (formula in its doc).
  - The ranking sorts by the test score (walk-forward), else by S.
- Every check is an ordinary `CandidateEvaluation` with stage `WalkForward`/`Test`/`StaggeredStart`/`Neighbor` and
  `From`/`To`.
- The store (schema 3) keeps the finalist figures per candidate. `WholeScore` means the optimization part.
- The tab shows Prüfwert/Optimierungswert and an SVG scatter (`OptimizationScatter`); a click selects a candidate.

**Indicator conditions in the optimizer (I4, PLAN §3).**
- Each entry condition and the averaging condition of the template is a `ConditionSlot` (`Optimization/ConditionSearch.cs`).
  It adds dimensions after the catalog's 17: on/off, interval (`IndicatorCatalog.TimeframeChoices`), periods
  (`IndicatorDescriptor.PeriodChoices`) and threshold (`IndicatorDescriptor.ThresholdSearch`). The structure stays as
  the user set it.
- `ParameterSpace.FeatureUniverse(template)` lists every feature a candidate can read. The app loads the history for
  the longest of them and computes them once (`BacktestService.LoadRunDataAsync(…, features)`).
- `OptimizationJob.MarketContext` (`IFeatureContextSource`, implemented by `IndicatorMarketContextProvider`) hands each
  run a view (`For(features)`) with the source's values and identity. Run keys include that identity.
- "Als Backtest speichern" passes the job's universe, so the saved run reads the same values.
- Without a source, a template with conditions is rejected (`ArgumentException`); the space then validates with
  `indicatorsAvailable`.

### Stores

| File (`%APPDATA%\CoinMonsterMaui.Net\` on Windows) | Class | Content | Character |
|---|---|---|---|
| `backtest.db` | `BacktestDataStore` | `PerpCandles` (1m, never pruned; archive data under `"<Exchange>-Archiv"`), `FundingRates`, `Coverage` (what was asked for, incl. ranges the exchange had no data for; kinds `Candles`, `Funding`, `FundingRest`), `SymbolLists`, `SymbolRules` | cache - can be deleted per symbol ("Daten verwalten") and reloaded; `PRAGMA user_version` 2 (step 2 forgot coverage recorded while data was incomplete) |
| `bots.db` | `BotStore` | `BotConfigs` (config JSON + hash + note), `BacktestRuns` (config snapshot, period, assumptions, rules, engine version, data fingerprint, unique `RunKey`, metrics, score, gzip details); since schema 2 (O3) `OptimizationJobs`, `OptimizationCandidates` (unique per job + config hash), `OptimizationEvaluations` (every evaluation with all metrics, also excluded/invalid), `OptimizationSegments` (market features + hold per part); schema 3 (O4) adds robustness columns (job: `RobustnessJson`, `MainPart`; candidate: `IsFinalist`, `OptimizationScore`, `TestScore`, `TestEvaluationId`, `WorstStartScore`, `NeighborScore`, `Neighbors`, `RobustReason`) | user data; `PRAGMA user_version` 3, migration steps `if (version < n)`; jobs still `Running` at startup become `Interrupted` |
| `candles.db` | `CandleCache` | chart candles | unrelated to backtests (retention!) |
| `AppSettings.json` | `AppConfiguration` | `BotsChartSettings`, `BotBacktestCapital`, `BotListHeightPx`, `BotBacktestSettings` | preferences |

Both SQLite stores do all work inside `Task.Run` with a connection per call - Microsoft.Data.Sqlite's async API is
synchronous and would block the BlazorWebView's UI thread.

### Indicator features (I1) and entry conditions (I2)

Since I2 `FeatureDefinition` (name grammar incl. lag `[k]`, warm-up) and `IndicatorCatalog` (ranges) live in the Bots
library (`Bots/Features`) so gates and V01 can check them; the conditions are in `Bots/Gates/IndicatorGates.cs` (see
"How to add an entry gate"). `CryptoManager.Net.Bots.Indicators` turns `IndicatorMath` into features the engine sees in every `CandleClosed`
(`MarketContext.Features`, keyed by the stable `FeatureDefinition.Name`, e.g. `rsi(14)@1h`,
`macd(12,26,9).hist@4h`, `vwap(day)@1m`, `wavetrend(10,21).wt1@15m`, `close@1d`). ARCHITEKTUR §9.4 has the rules.
- `TimeframeAggregator` builds 5m–1d from 1m, buckets aligned to UTC multiples.
- `IndicatorMarketContextProvider` computes each definition once over the whole series and looks values up per
  close. A value counts only from its candle's end (no look-ahead). Before its warm-up a feature is missing.
- Warm-up per definition (`WarmupCandles`/`Warmup`, e.g. RSI 20·p) makes a live window give the backtest's value
  (< 1e-6, tested). `BacktestService.LoadRunDataAsync(…, features)` loads from `FeatureDefinition.HistoryStart` and
  simulates from the period's start; nothing passes features before I2.
- `IMarketContextProvider.Identity` (`IndicatorFeatures.Version`, names, data fingerprint incl. history) goes into the
  `BacktestRunKey` only when non-null - runs without features keep their key.
- Raise `IndicatorFeatures.Version` whenever a value can change.

### Averaging condition (I3)

`AveragingSettings.Condition` (`AveragingCondition`: `Mode` + `Gate`, an `EntryGateDefinition` of the I2 kinds) lets
averaging orders rest only while an indicator condition holds (`PlaceWhileTrue`), or buys reached levels at market at a
candle close while it holds (`MarketAfterLevel`). ARCHITEKTUR §6.3 rule 12 and §9.6 have the rules.
- Engine: `DcaEngineStep.ApplyAveragingCondition` (every `CandleClosed`), the condition-aware branch in
  `OnBaseCompleted`, and `MaintainAveragingOrders`, which returns the held-back levels and places nothing in market
  mode. A withdrawn order keeps its level until `OrderCanceled` (see `OnOrderCanceled`) - never two orders per level.
- State: `LadderLevel.HeldBack`/`ReachedWhileHeldBack`, `DcaCycleState.AveragingWithheld` - all
  `WhenWritingDefault`, so snapshots and the config hash of bots without a condition are unchanged (hashes pinned in
  `AveragingConditionTests`).
- Counters: `CycleSummary.AveragingHeldBack`/`AveragingMissed`, `BacktestMetrics.HeldBackAveragingOrders`/
  `MissedAveragingLevels` (null without condition; `BacktestRunner.Run(config…)` adds the cycle still open at the end
  from `BacktestSimulation.FinalState`).
- Features come through `IndicatorGates.RequiredFeatures` like entry conditions; V01 `CheckAveragingCondition`.
- UI: card in `BotSettingsSection.razor`, fields shared with the entry conditions (`IndicatorConditionFields.razor`),
  dotted preview MOs (`DcaOverlaySource.BuildPreview(…, condition)`), result section and compare rows. The optimizer
  refuses templates with a condition until I4.

### Extension points

| Point | Today | Meant for |
|---|---|---|
| `IEntryGate` + `DcaBotConfig.EntryGates` (`EntryGateDefinition`: `Kind` + raw JSON settings) | `PumpDumpGate`, `PriceRangeGate` (from `config.Risk`); since I2 the indicator conditions `IndicatorThreshold`/`PriceVsIndicator`/`IndicatorCross` (other kinds: V01 error); `BacktestMetrics.GateBlocks` counts "Start gesperrt durch …" | stage 3 market-phase / volume / AI gates |
| `IMarketContextProvider` → `MarketContext` in every `CandleClosed` → `GateContext.MarketContext` | `NullMarketContextProvider` (null context); since I1 `IndicatorMarketContextProvider` (indicator features, not used by any configuration yet) | features/phases computed per closed candle, replayed identically in backtests; entry conditions from I2 on |
| `IBacktestScorer` | `DefaultBacktestScorer` (score + version stored per run) | multi-objective ranking for the optimizer |
| `DcaParameterCatalog` (`ParameterDescriptor`: min/max/step/unit/optimizable/field class/info text; since O1 `Search` ranges, `SearchVia` + `DerivedSearch` for base share and coverage, PLAN §3) | UI bounds, V01, ⓘ texts | optimizer search space |
| `BacktestRunOptions` (O1: `MetricsOnly`, `MaxDrawdownPct`, `StopAtLiquidation`) | normal backtests use `Full` | optimizer runs: no lists, early abort; never changes a metric, not part of the `RunKey` |
| Field classes + `DcaBotState.PendingConfig` | `ConfigChangeRequested` applies risk fields at once, ladder fields at the next cycle | switching config variants per market phase |
| `IPerpMarketDataSource` | `ExchangePerpMarketDataSource` | another data source (e.g. a server-side cache) |
| `IChartOverlaySource` | `DcaOverlaySource` | stage 2: a running bot's live ladder |
| `DcaConfigSchema.Upgrades`, store migrations | config schema 2 (Y1: `dynamics`), upgrade 1 → 2; `bots.db` 6 (Y4: candidate variant/dynamics/static twin), `backtest.db` 3 | new config fields / tables without breaking stored data |
| `DcaDynamics.Blocks` (DCA-16) | `impulseTrailing` (Y2, DCA-17: TP off the book in an impulse, ride with floor stop, `CloseReason.ImpulseTrailing`), `reentry` (Y3, DCA-18: after a profit the next start waits for pullback and reversal, `DcaBotState.Reentry`); since Y4 (DCA-19) searched by the optimizer via `DynamicsSlot`, dynamic finalists get a `StaticTwin` | the dynamic bot's building blocks (Y5–Y9) - each switchable, see below |
| Level features + `LevelModel` (Y5, DCA-20) | features `poc(day\|week)` (`VolumeProfile`, last *completed* period, from 1m), `avwap(ath)`, `avwap(swinglow\|swinghigh,p)` (1h candles of the whole archive, `ArchiveInterval.OneHour`, loaded only if a feature `NeedsHourlyHistory`; swing value only from the confirming candle); `Bots/Features/LevelModel.cs`: `LevelFamily` (one feature per family), `Level`, `From(MarketContext, families)`, `Cluster(levels, clusterPct)` → `LevelZone.EdgeFacing` | TP/SL at levels (Y6–Y9) |
| `dynamics.levelTakeProfit` (Y6, DCA-21, engine 1.5.0) | pure `Dca/LevelTakeProfit.Select/Throttle`; engine re-chooses at base fill, candle close, fills (`DcaCycleState.TakeProfitLevel/StartLevel`); start check = extra gate decision "RR zu klein" in `EvaluateGates`; RR against the cycle's stop loss (block requires SL + regular TP); metrics `LevelTakeProfits`/`PercentTakeProfitCycles`/`AverageStartRr`; optimizer slot with family toggles (`DcaParameterCatalog.LevelFamilies`) | SL at level / break-even (Y7) |
| `dynamics.levelStopLoss` + `breakEven` (Y7, DCA-22, engine 1.6.0) | pure `Dca/LevelStopLoss.Select/BreakEvenReached/BreakEvenPrice/Trail`; start gate "Kein SL-Level" + RR against the level stop (`StartLevelDecisions`); SL set at base fill, `UpdateLevelStopLoss` at each candle close before the TP update (follows the level only towards profit; at RR 1:1 `SetBreakEven` cancels the MOs, stop to break-even or under the highest usable level, then trails); state `DcaCycleState.StopLossLevel/BreakEvenPrice/TrailLevel`; journal type `BreakEvenSet`; metrics `StopLossLevels`/`BreakEvens`/`BreakEvenExits`/`BreakEvenExitPnl`; optimizer slot `DynamicsSlot.LevelStopLoss`; live: every change is a `SetPositionStop` the server must mirror natively | ladder to the level (Y8) |
| `dynamics.levelStopLoss.ladder = ToLevel` (Y8, DCA-23, engine 1.7.0) | pure `LevelStopLoss.FitLadder` (nearest level zone ≥ `ladderMinPct` behind P₀, coverage = distance − buffer, step via `DcaLadder.StepForCoverage`, stop behind the level, rejects stop beyond `maxPct`/liquidation); start gate "Leiter passt nicht"; refit at base fill with the real anchor (else fixed ladder, journaled); `DcaCycleState`/`CycleSummary.LadderCoveragePct`; metrics `LadderToLevelCycles`/`AverageLadderCoveragePct`; optimizer: ladder as an enum toggle in `DynamicsSlot.LevelStopLoss`; preview plan = fitted plan (`Bots.razor.cs`) | level retest entry (Y9) |
| `dynamics.levelRetest` (Y9, DCA-24, engine 1.8.0) | pure `Dca/LevelRetest.Next` at every 1m close (breakout = previous close ≤ L < close, optional momentum; retest = later low ≤ L·(1+z) with close > L within `validCandles`; failure/expiry forget it; Short mirrored); `DcaBotState.LevelRetest` (watches + signal of the last close); gate decision "Kein Retest" in `EvaluateGates` before the level start checks; signal consumed at the start (`DcaCycleState`/`CycleSummary.RetestLevel`); journal type `LevelRetest`; metrics `LevelRetests`; optimizer slot `DynamicsSlot.LevelRetest` | – |

### How to add an entry gate (stage 3)

Since I2 three kinds exist - `IndicatorThreshold`, `PriceVsIndicator`, `IndicatorCross` (`Bots/Gates/IndicatorGates.cs`,
ARCHITEKTUR §9.5) - follow them for a new one:

1. A typed spec deriving from `IndicatorGateSpec` (or an own record for non-indicator gates): `Kind`,
   `RequiredFeatures` (feature names the host must compute; earlier values via lag, `rsi(14)@1h[1]`), a stable
   `Text` (the gate's name in journal and statistics), `Check()` (German errors against `IndicatorCatalog` ranges),
   `SettingsOf()` (canonical key order - part of the config hash) and `CreateGate()`.
2. The gate implements `IEntryGate` - pure and deterministic: `Evaluate(GateContext)` sees only the event time, the
   last price, the last `RequiredHistoryMinutes` 1m closes and the `MarketContext`. Return a `GateDecision` with a
   **stable** German reason (no values or timestamps - the engine journals only when the set of blocking gates
   changes) and optionally `BlockedUntil` for a cooldown. A missing feature blocks ("nicht verfügbar").
3. `IndicatorGates.TryParse`/`Kinds`: parse its `EntryGateDefinition.Settings` (strict: unknown keys are errors).
   `GateFactory.Create` and V01 (`DcaConfigValidator.CheckEntryGates`) then know it; an unknown kind stays a V01 error,
   and indicator kinds need the host capability `DcaValidationContext.IndicatorsAvailable` (app yes, server not before
   P11).
4. Data beyond closes comes ONLY through `MarketContext` from an `IMarketContextProvider` - for the backtest
   `BacktestService` builds the `IndicatorMarketContextProvider` from `IndicatorGates.RequiredFeatures(config)`. Never
   compute it inside the gate (look-ahead and backtest/live drift).
5. Tests: gate open/blocked/not available on constructed `MarketContext`s, settings round trip (hash stable after
   `DcaConfigSchema.Deserialize`, which normalizes known kinds), V01, an engine scenario through `EngineHarness`, and
   an end-to-end backtest with the real provider (`CryptoManager.Net.Bots.Indicators.Tests`).
6. UI: `IndicatorConditionFields.razor` (the fields of one condition, also used by the averaging condition) inside
   `EntryConditionsSection.razor` (panel section "Einstiegsbedingungen"), `IndicatorFeatureField.razor`; ranges and ⓘ
   texts from `IndicatorCatalog`; the editor's `AddEntryCondition`/`SetEntryCondition`/`RemoveEntryCondition`.
7. Raise `DcaEngine.EngineVersion` when the engine's behavior changes (I2: 1.1.0, I3: 1.2.0, Y2: 1.3.0, Y3: 1.4.0).

### How to add a dynamics block (DCA-16 ff., prompts Y2–Y9)

"Statisch" is the bot as before; "Dynamisch" = at least one block of `DcaBotConfig.Dynamics` acts
(`Bots/Dca/DcaDynamics.cs`, ARCHITEKTUR §4.2, §9.7, §9.8). For a new block:

1. A sub-block record on `DynamicsSettings` with its own `bool Enabled` (optional, `WhenWritingNull`), plus its
   settings. The percent TP/SL of the config stay - static values and fallback.
2. Register a `DynamicsBlock` in `DcaDynamics.Blocks`: key, German display name, `IsActive` (configured AND enabled),
   `Remove` (sub-block null). `Effective` then leaves it out when it's off - engine (`DcaBotState.Create`, config
   change), validator and backtest never see a switched-off block, and `RunHash` (the run key's config hash) equals
   the static one. The stored config keeps the block; its `ConfigHash` includes it.
3. If the block must act at once in a running cycle, add a longer `FieldClassMap` prefix (`dynamics.<key>`) BEFORE
   the `dynamics` entry (which is Ladder).
4. Validator rules only for active blocks (they get the effective config anyway). A condition a block reads goes into
   `IndicatorGates.DynamicsConditions` - then `RequiredFeatures` (host) and `ParameterSpace.FeatureUniverse`
   (optimizer job) include it, and `IndicatorGates.Normalize` must canonicalize it. A rule that collides with a searched
   dimension needs a mapping in `ParameterSpace.Choice.Materialize` (impulse trailing: regular TP above the floor
   buffer), else those candidates are invalid and use up the budget.
5. Catalog: the block's fields go into `DcaParameterCatalog.Dynamics` (not `All`); the searched ones get `Optimizable`
   and a `Search` range (or a choice list). Optimizer (Y4): add the block to `DynamicsSlot.Of` (on/off + its numbers, a
   repair for rules between them) and its fields to `DynamicsSlot.EffectiveValues`/`ValueDimensions` (changes, export);
   the static twin and the UI columns then cover it. Panel card in `DynamicsSection.razor`, editor paths in
   `DcaConfigEditor`.
6. Engine: bump `EngineVersion`; a stop that protects profit (floor, break-even) closes with its own `CloseReason`, never
   `StopLoss` (else "Nach Stop Loss: Bot stoppen" would stop the bot after a gain - decided 2026-10-28). The impulse
   ride maps the venue's `PositionChangedExternally(StopLoss)` while `TakeProfitPhase.Riding` to that reason.
7. Tests: without the block identical events/metrics; switched off = same `RunHash`; `ToStatic` = static behaviour;
   every scenario through `EngineHarness.VerifyDeterminismAndSnapshots` (see `ImpulseTrailingTests`).

### Gotchas

- **Money is `decimal` everywhere** (prices, quantities, fees, funding); quantities are always rounded DOWN to the
  quantity step, prices away from the market (MOs) or so the target is never missed (TP) - `DcaPriceRules`.
- **Changing engine behavior changes results**: bump `DcaEngine.EngineVersion`, otherwise stored runs with the old
  results are served "aus Speicher" for identical inputs.
- **Rolling periods are aligned to the last full UTC hour** (`BacktestPeriod.Resolve`) - otherwise "last 30 days"
  never hits the run cache.
- **CryptoExchange.Net reports a cancelled request as a failed result**, not as an exception - the data source
  calls `ct.ThrowIfCancellationRequested()` before turning a failure into `MarketDataException`.
- **All bot-page times are UTC** (chart axis, periods, lists with "(UTC)" headers) - `BotFormat` never converts to
  local time.
- **The time axis is the union of ALL series' time points**: one series still holding another interval's points
  stretches the axis there. `TradingChartPage` therefore serializes indicator pushes (`_indicatorPushLock`) and only
  pushes when the loaded candles belong to the selected symbol/interval (`_candlesFor`). The run skill's `state`
  command reports such points per series as `foreign=n`.
- **Pane proportions are set as stretch factors** (`chartInterop.js setPaneStretchFactors`), not with
  `IPaneApi.SetHeight` - that rescales every other pane, so sequential calls drift; the 4 s height poll (which saves a
  manual resize) skips interim layouts after a pane was added/removed (`_paneLayoutPending`).
- **lightweight-charts line series don't break at whitespace data** (they connect the neighbours) and draw a
  stretch in its STARTING point's colour - so overlay segments share a line series per "lane" and every segment's
  end point is transparent. `OverlayLayout` (pure, tested) snaps times to loaded bars and puts segments that
  overlap in time into separate lanes.

## Deployment / versioning

- Version scheme: `Year.Month.Day.HourMinute` (e.g. `2026.8.10.1559`), stamped into the `Server`, `UI`, and
  `Database` `.csproj` files together by `ReleaseBuild.Runtime.ps1`. A release covers three apps - web server,
  web UI and the standalone `CoinMonsterMaui.Net` app. The MAUI app gets the same number as
  `<ApplicationDisplayVersion>` (and `<ApplicationVersion>` + 1) via the `release-commit` skill
  (`.claude/skills/release-commit/SKILL.md`); `ReleaseBuild.Runtime.ps1` only builds/deploys Server and UI and
  does not touch the MAUI project.
- `ReleaseBuild.Runtime.ps1`: bumps version (unless `-NoNewVersion`, which reuses whatever's already in the
  Server `.csproj`) → Release-builds Server+UI as a fail-fast sanity gate → runs
  `UpdateDatabase.Runtime.ps1` (unless `-SkipDatabase`) → `DeployServer.Runtime.ps1` →
  `DeployUi.Runtime.ps1` → commits the version bump (`git commit -m "Release: <version>"`, skipped under
  `-NoNewVersion`). Never pushes.
- Migrations also auto-apply on server startup via `MigrationManager` (a hosted service), independent of the
  release script.
- Two known deployment targets: this machine's own local **Runtime** instance (safe to redeploy/inspect
  freely) and a separate real-money **LaptopMK** Runtime instance - the beta live system since 2026-09-01
  (never touched directly — the user always performs those deploys themselves).
