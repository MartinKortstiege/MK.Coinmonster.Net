# CryptoManager.Net — Technical Architecture

> **Doc version: 2026.8.10.1559** (matches the app's own `<Version>`/`<AssemblyVersion>` at the time this was
> written — see `ReleaseBuild.Runtime.ps1`). Update this line whenever this document is revised for a new
> release, so it stays traceable to the code state it describes. This file exists so the app's architecture
> can be handed to an AI assistant (e.g. for planning a new feature) without uploading the whole solution.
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
| `CryptoManager.Net.Charts.Tests` | NUnit tests for the pure calculation pieces (`OrderCalculatorTests` today) - no Blazor component test rig (no bUnit) exists yet. |
| `CryptoManager.Net.Indicators` | Pure, UI-free indicator math: `IndicatorMath` (EMA/DEMA/RSI/MACD/Heikin-Ashi/three VWAP variants), `IndicatorChecks` (pass/fail rules over that math), `IndicatorCachePayload` (the in-memory result shape for one symbol/interval's full computed set - despite the name, nothing persists it to disk, see below). Used by `CoinMonsterMaui.Net` only today. |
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

`TradingChartPage` builds its "Indikatoren" menu **dynamically** from whatever `IndicatorSeries`/`CheckSeries`
the provider actually returns (`RegisterIndicatorEntry`, once per series key first seen) - grouped by a label
derived from the key's own naming prefix (`GroupLabelFor`: `dema*`→"DEMA", `vwap*`→"VWAP", `macd*`→"MACD",
`rsi*`→"RSI", anything else→"Weitere"). **A new indicator's key should start with a matching prefix to land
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
7. No dedicated indicator-math test project exists yet - `CryptoManager.Net.Charts.Tests` only covers
   `OrderCalculator` so far. A new pure `IndicatorMath` function with non-obvious warm-up/edge behavior is a
   good candidate to add one.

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

- **Local SQLite cache, 1-minute candles only**: `CandleCache` stores only 1m candles with a retention window
  (`AppConfiguration.CandleCacheRetentionDays`, per interval, pruned once per session); every coarser interval
  (5m/15m/.../1d) is aggregated from 1m rows on the fly in `AppChartDataProvider`, never stored separately -
  deliberately different from the server (which persists no candles at all) and from CryptoSeeker.Net's old
  one-JSON-file-per-interval approach (which grew unbounded - the actual reason this app exists as a fresh
  start rather than a CryptoSeeker.Net patch). `CoinMetadataCache` is another small SQLite-backed cache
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
  `OrderPanelFieldVisibility`), and the Standalone/ServerAccount connection config - every
  `IChartSettingsStore`/`IOrderPanelSettingsStore` call is really just a typed read/write into this one file
  (see `AppChartSettingsStore`/`AppOrderPanelSettingsStore`).
- **Auth**: only needed for ServerAccount trading mode (`SecureStorageAuthStore` holds the JWT in MAUI
  `SecureStorage`, never in `AppSettings.json`) - candle/symbol data (`SymbolsController`/`KlinesController`)
  is `[AllowAnonymous]` and needs no login at all, matching the server side.

## Deployment / versioning

- Version scheme: `Year.Month.Day.HourMinute` (e.g. `2026.8.10.1559`), stamped into the `Server`, `UI`, and
  `Database` `.csproj` files together by `ReleaseBuild.Runtime.ps1`.
- `ReleaseBuild.Runtime.ps1`: bumps version (unless `-NoNewVersion`, which reuses whatever's already in the
  Server `.csproj`) → Release-builds Server+UI as a fail-fast sanity gate → runs
  `UpdateDatabase.Runtime.ps1` (unless `-SkipDatabase`) → `DeployServer.Runtime.ps1` →
  `DeployUi.Runtime.ps1` → commits the version bump (`git commit -m "Release: <version>"`, skipped under
  `-NoNewVersion`). Never pushes.
- Migrations also auto-apply on server startup via `MigrationManager` (a hosted service), independent of the
  release script.
- Two known deployment targets: this machine's own local **Runtime** instance (safe to redeploy/inspect
  freely) and a separate real-money **LaptopMK** Runtime instance (never touched directly — the user always
  performs those deploys themselves).
