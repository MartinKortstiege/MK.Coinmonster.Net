using Azure.Monitor.OpenTelemetry.AspNetCore;
using CryptoManager.Net;
using CryptoManager.Net.Analyzers;
using CryptoManager.Net.Auth;
using CryptoManager.Net.Caching;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Signals;
using CryptoManager.Net.Copytrading.Bitunix;
using CryptoManager.Net.Copytrading.Simulator;
using CryptoManager.Net.Futures;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Email;
using CryptoManager.Net.Models;
using CryptoManager.Net.Processor.FiatPrices;
using CryptoManager.Net.Processor.Symbols;
using CryptoManager.Net.Processor.Tickers;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Publisher.FiatPrices;
using CryptoManager.Net.Publisher.Symbols;
using CryptoManager.Net.Publisher.Tickers;
using CryptoManager.Net.Safety;
using CryptoManager.Net.Services;
using CryptoManager.Net.Subscriptions.OrderBook;
using CryptoManager.Net.Subscriptions.Tickers;
using CryptoManager.Net.Subscriptions.Trades;
using CryptoManager.Net.Subscriptions.User;
using CryptoManager.Net.TradingView;
using CryptoManager.Net.Websockets;
using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;
using Serilog;
using System.Text.Json.Serialization;

// Confirmed live (2026-08-07, LaptopMK real-money Copytrading): CopyEngineService's single-reader
// Channel<MasterEvent> consumer loop stopped waking up on new items for 90+ minutes with zero exception/log
// trace anywhere, while the writer side (PositionReconciliationService) kept publishing successfully the
// whole time - i.e. items were queued, but the reader's continuation never got scheduled to pick them up.
// The .NET ThreadPool's default minimum thread count (based on Environment.ProcessorCount, often just a
// handful) combined with this app's large number of concurrent per-group/per-symbol background loops
// (MasterTrackerService sessions, ticker/symbol/fiat-price publishers, websocket connections, ...) is a
// well-known trigger for exactly this class of symptom: under sustained load the pool can take a long time
// to inject new worker threads (throttled to ~1-2/sec once exhausted), so a queued continuation (channel
// reads use AllowSynchronousContinuations=false, so they're always queued, never run inline) can sit
// unscheduled far longer than anyone would expect. Raising the floor costs a small amount of memory per
// thread and nothing else - cheap insurance against this specific failure mode recurring. Not proven to be
// the actual root cause yet (see doc/Feature Reliability Monitoring/IMPROVEMENTS.md), but a safe, standard
// mitigation regardless of what turns out to be the deeper explanation.
ThreadPool.GetMinThreads(out var minWorkerThreads, out var minCompletionPortThreads);
ThreadPool.SetMinThreads(Math.Max(minWorkerThreads, 64), Math.Max(minCompletionPortThreads, 64));

// Microsoft.Data.Sqlite (used by TradingViewCache) needs the native provider registered once before first
// use - SQLitePCLRaw.bundle_e_sqlite3 supplies it. Same call CoinMonsterMaui.Net's MauiProgram makes for
// its own SQLite caches.
SQLitePCL.Batteries_V2.Init();

var builder = WebApplication.CreateBuilder(args);

// Config-driven (see appsettings.json's "Serilog" section) - writes to both console (unchanged
// behavior) and a rolling daily file under logs/, so a live debugging session's output survives after
// the process/IDE closes instead of only existing in a console window nobody captured.
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services));

// Add services to the container.

builder.Services.AddControllers().AddJsonOptions(x =>
{
    x.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddOpenApi();
builder.Services.AddResponseCaching();

builder.Services.AddCryptoClients(
    globalOptions: options =>
    {
        options.CachingEnabled = false;
    },
    // AutoTimestamp defaults to false in the underlying SDK - every signed Bybit request includes a
    // timestamp that must be within a tight window of Bybit's own server clock (recv_window governs how
    // far BEHIND is tolerated, but the allowed drift AHEAD is fixed at ~1000ms regardless of recv_window).
    // Reported live: every single Bybit REST call (balances, positions, across multiple otherwise-unrelated
    // API keys) failed with "10002 invalid request, please check your server timestamp or recv_window
    // param" - confirmed via the logged req_timestamp/server_timestamp values that this machine's clock
    // was running ~1.6s ahead of Bybit's server time, comfortably past that ~1000ms tolerance. AutoTimestamp
    // makes Bybit.Net measure and cache that offset (via a preliminary server-time call, re-measured every
    // TimestampRecalculationInterval - 1h default) and compensate every signed request's timestamp with it,
    // instead of trusting the local clock outright.
    bybitOptions: options =>
    {
        options.Rest.AutoTimestamp = true;
    },
    // Bitget.Net's BitgetFuturesBalance model mistypes the "assetList" field (List<string> instead of a
    // list of asset objects), so GetBalancesAsync throws a JSON conversion error on any account where
    // that field is populated (confirmed live against a real Bitget Demo account, 2026-08-07 - still
    // broken as of the latest available Bitget.Net v4.3.2). OutputOriginalData lets
    // SdkChildTradingClient.GetAccountBalanceSummaryAsync fall back to parsing the raw JSON directly for
    // the 3 fields it actually needs instead of losing the whole balance summary to this one bad field -
    // see that method's own comment for the fallback itself.
    bitgetOptions: options =>
    {
        options.Rest.OutputOriginalData = true;
    });

// Bybit's V5 API requires either a Symbol or a SettleAsset filter when listing futures orders/
// positions/symbols without a specific symbol (which is exactly what MasterTrackerService's futures
// tracker and VolumeCalculator's symbol-rules fetch do). CryptoClients.Net's Bybit tracker factory
// doesn't forward a per-call ExchangeParameters for this, so it must be set as a process-wide static
// default instead (ExchangeParameters.HasValue/GetValue always fall back to this regardless of
// whether a per-call value was supplied). Defaults to USDT-margined linear perpetuals — would need to
// become configurable per group/account if USDC-margined support is ever needed.
ExchangeParameters.SetStaticParameter("Bybit", "SettleAsset", "USDT");

builder.Services.AddSingleton<IPublishOutput<Symbol>, ChannelSymbolPublishOutput>(x => new ChannelSymbolPublishOutput(ChannelRegistrations.SymbolChannel.Writer));
builder.Services.AddSingleton<IPublishOutput<Ticker>, ChannelTickerPublishOutput>(x => new ChannelTickerPublishOutput(ChannelRegistrations.TickerChannel.Writer));
builder.Services.AddSingleton<IPublishOutput<FiatPrice>, ChannelFiatPricePublishOutput>(x => new ChannelFiatPricePublishOutput(ChannelRegistrations.FiatPriceChannel.Writer));
builder.Services.AddSingleton<IPublishOutput<PendingAssetCalculation>, ChannelAssetCalculationPublishOutput>(x => new ChannelAssetCalculationPublishOutput(ChannelRegistrations.AssetCalculationChannel.Writer));
builder.Services.AddSingleton<IProcessInput<Symbol>, ChannelSymbolProcessInput>(x => new ChannelSymbolProcessInput(ChannelRegistrations.SymbolChannel.Reader));
builder.Services.AddSingleton<IProcessInput<Ticker>, ChannelTickerProcessInput>(x => new ChannelTickerProcessInput(ChannelRegistrations.TickerChannel.Reader));
builder.Services.AddSingleton<IProcessInput<FiatPrice>, ChannelFiatPriceProcessInput>(x => new ChannelFiatPriceProcessInput(ChannelRegistrations.FiatPriceChannel.Reader));
builder.Services.AddSingleton<IProcessInput<PendingAssetCalculation>, ChannelAssetCalculationProcessInput>(x => new ChannelAssetCalculationProcessInput(ChannelRegistrations.AssetCalculationChannel.Reader));
builder.Services.AddSingleton<IPublishOutput<MasterEvent>, ChannelMasterEventPublishOutput>(x => new ChannelMasterEventPublishOutput(ChannelRegistrations.MasterEventChannel.Writer));
builder.Services.AddSingleton<IProcessInput<MasterEvent>, ChannelMasterEventProcessInput>(x => new ChannelMasterEventProcessInput(ChannelRegistrations.MasterEventChannel.Reader, x.GetRequiredService<ILogger<ChannelMasterEventProcessInput>>()));
builder.Services.AddSingleton<SdkMasterEventSourceFactory>();
builder.Services.AddSingleton<SimulatorMasterEventSourceFactory>();
builder.Services.AddSingleton<BitunixMasterEventSourceFactory>();
// Testing:DemoOnly is only set by the E2E instance - Runtime/Production keep the undecorated registrations.
var demoOnlyGuard = new DemoOnlyGuard(builder.Configuration);
builder.Services.AddSingleton(demoOnlyGuard);
builder.Services.AddSingleton<DispatchingMasterEventSourceFactory>();
builder.Services.AddSingleton<IMasterEventSourceFactory>(x => demoOnlyGuard.Enabled
    ? new DemoOnlyMasterEventSourceFactory(x.GetRequiredService<DispatchingMasterEventSourceFactory>(), demoOnlyGuard)
    : x.GetRequiredService<DispatchingMasterEventSourceFactory>());
builder.Services.AddAsSingletonAndBackgroundService<SymbolsProcessService>();
builder.Services.AddAsSingletonAndBackgroundService<SymbolPublishService>();
builder.Services.AddAsSingletonAndBackgroundService<TickerProcessService>();
builder.Services.AddAsSingletonAndBackgroundService<TickerPublishService>();
builder.Services.AddAsSingletonAndBackgroundService<FiatPricesProcessService>();
builder.Services.AddAsSingletonAndBackgroundService<FiatPricePublishService>();
builder.Services.AddAsSingletonAndBackgroundService<AssetCalculationProcessService>();
builder.Services.AddAsSingletonAndBackgroundService<SymbolUsdVolumeService>();
builder.Services.AddAsSingletonAndBackgroundService<UserPortfolioSnapshotService>();
builder.Services.AddAsSingletonAndBackgroundService<AssetStatsAnalyzerService>();
builder.Services.AddSingleton<IServiceHeartbeatTracker, ServiceHeartbeatTracker>();
builder.Services.AddSingleton<ReliabilityMonitoringOptions>();
builder.Services.AddAsSingletonAndBackgroundService<PositionReconciliationService>();
builder.Services.AddSingleton<IReconciliationTrigger>(x => x.GetRequiredService<PositionReconciliationService>());
builder.Services.AddAsSingletonAndBackgroundService<MasterTrackerService>();
builder.Services.AddAsSingletonAndBackgroundService<CopyEngineService>();
builder.Services.AddAsSingletonAndBackgroundService<EquityGuardService>();
builder.Services.AddAsSingletonAndBackgroundService<ReliabilityWatchdogService>();
builder.Services.AddSingleton<SdkChildTradingClientFactory>();
builder.Services.AddSingleton<SimulatorChildTradingClientFactory>();
builder.Services.AddSingleton<BitunixChildTradingClientFactory>();
builder.Services.AddSingleton<DispatchingChildTradingClientFactory>();
// MappingAwareChildTradingClientFactory is the actual registered IChildTradingClientFactory - wraps
// DispatchingChildTradingClientFactory's result in a CopySymbolMapping-translating decorator whenever a
// caller passes applySymbolMapping: true (Child-role resolutions only - see IChildTradingClientFactory.
// Create's own doc comment for why Master-role resolutions must never opt in). Resolved via an explicit
// factory lambda (not AddSingleton<IChildTradingClientFactory, MappingAwareChildTradingClientFactory>()) so
// its own IChildTradingClientFactory constructor dependency binds to the concrete, un-decorated
// DispatchingChildTradingClientFactory singleton instead of recursively resolving itself - same pattern as
// CopyJournalTelegramDecorator's own registration below.
builder.Services.AddSingleton<IChildTradingClientFactory>(x => new MappingAwareChildTradingClientFactory(
    demoOnlyGuard.Enabled
        ? new DemoOnlyChildTradingClientFactory(x.GetRequiredService<DispatchingChildTradingClientFactory>(), demoOnlyGuard)
        : x.GetRequiredService<DispatchingChildTradingClientFactory>(),
    x.GetRequiredService<IDbContextFactory<TrackerContext>>()));
builder.Services.AddSingleton<ICopyFeeHistoryClient, SdkCopyFeeHistoryClient>();
builder.Services.AddSingleton<VolumeCalculator>();
builder.Services.AddScoped<PositionCloseNotifier>();
builder.Services.AddScoped<CopyTradeExecutor>();
builder.Services.AddScoped<FuturesTradeSyncService>();
builder.Services.AddAsSingletonAndBackgroundService<FuturesTrailingTpService>();
builder.Services.AddSingleton<TickerSubscriptionService>();
builder.Services.AddSingleton<TradeSubscriptionService>();
builder.Services.AddSingleton<OrderBookSubscriptionService>();
builder.Services.AddSingleton<UserSubscriptionService>();

builder.Services.AddScoped<IAccountResolver, AccountResolver>();
builder.Services.AddScoped<CopyJournal>();
builder.Services.AddHttpClient<ITelegramNotifier, TelegramNotifier>();
// Decorator, not a plain registration: every journal write at Warning/Error level is best-effort mirrored
// to Telegram (see doc/Production-Readiness.md, "no alerting exists today"). No-ops safely if
// Telegram:BotToken/ChatId aren't configured.
builder.Services.AddScoped<ICopyJournal>(x => new CopyJournalTelegramDecorator(x.GetRequiredService<CopyJournal>(), x.GetRequiredService<ITelegramNotifier>()));

builder.Services.AddTransient<JwtService>();
builder.Services.AddTransient<AuthService>();
builder.Services.AddTransient<AuthMiddleware>();
builder.Services.AddSingleton<IEmailSender, SendGridEmailSender>();

builder.Services.AddTransient<CachingMiddleware>();
builder.Services.AddSingleton<ITrackerCache, TrackerCache>();
builder.Services.AddTransient<ExceptionHandlingMiddleware>();

// Signal-Trading (ST-1): registry of per-SourceType descriptors, resolved via IEnumerable<ISignalSourceDescriptor>
// - same "concrete implementations registered individually, one small class does the lookup" shape as
// DispatchingChildTradingClientFactory above, see SignalSourceDescriptorRegistry's doc comment.
builder.Services.AddDataProtection();
// TG-1: Telegram Bot API seam (getMe/getChat/getChatMember/getUpdates) - used by TelegramSignalSourceDescriptor
// and SignalSourcesController's discover-chats endpoint. AddHttpClient (not AddSingleton) for proper
// HttpClient lifecycle/socket reuse, same convention as ITelegramNotifier's own registration below.
builder.Services.AddHttpClient<ITelegramBotApiClient, TelegramBotApiClient>();
// TG-2: one shared getUpdates loop per bot token, fan-out to every registered SignalSource/chat - see
// ITelegramPollingCoordinator's own doc comment. Singleton (not a background service itself) - loops start/
// stop reactively as TelegramSignalSource instances register/unregister via SignalSourceHostService.
builder.Services.AddSingleton<ITelegramPollingCoordinator, TelegramPollingCoordinator>();
builder.Services.AddSingleton<ISignalSourceDescriptor, ManualSignalSourceDescriptor>();
builder.Services.AddSingleton<ISignalSourceDescriptor, TelegramSignalSourceDescriptor>();
builder.Services.AddSingleton<ISignalSourceDescriptor, TradingViewSignalSourceDescriptor>();
builder.Services.AddSingleton<ISignalSourceDescriptorRegistry, SignalSourceDescriptorRegistry>();
builder.Services.AddSingleton<SignalSourceConfigProtector>();

// Signal-Trading (ST-2): ingest pipeline - mirrors the MasterEvent channel/journal wiring above one-to-one
// (ChannelSignalPublishOutput/SignalJournal/SignalJournalTelegramDecorator), plus the per-source lifecycle
// host service. The consumer side (ST-4) is SignalEngineService, reading via ChannelSignalProcessInput below.
builder.Services.AddSingleton<IPublishOutput<Signal>, ChannelSignalPublishOutput>(x => new ChannelSignalPublishOutput(ChannelRegistrations.SignalChannel.Writer));
builder.Services.AddSingleton<IProcessInput<Signal>, ChannelSignalProcessInput>(x => new ChannelSignalProcessInput(ChannelRegistrations.SignalChannel.Reader, x.GetRequiredService<ILogger<ChannelSignalProcessInput>>()));
builder.Services.AddScoped<SignalJournal>();
builder.Services.AddScoped<ISignalJournal>(x => new SignalJournalTelegramDecorator(x.GetRequiredService<SignalJournal>(), x.GetRequiredService<ITelegramNotifier>()));
builder.Services.AddScoped<SignalIngestGate>();
builder.Services.AddAsSingletonAndBackgroundService<SignalSourceHostService>();

// Signal-Trading (ST-4): execution engine - mirrors the CopyTradeExecutor/CopyEngineService registrations
// above one-to-one (SignalTradeExecutor reuses VolumeCalculator/IAccountResolver/IChildTradingClientFactory/
// PositionCloseNotifier already registered there).
builder.Services.AddScoped<SignalTradeExecutor>();
builder.Services.AddAsSingletonAndBackgroundService<SignalEngineService>();

// Signal-Trading (ST-5): protection layer - mirrors EquityGuardService's own registration above one-to-one.
builder.Services.AddAsSingletonAndBackgroundService<SignalGuardService>();
builder.Services.AddAsSingletonAndBackgroundService<SignalApprovalTimeoutService>();

// Signal-Trading (TG-4): ambiguous-correlation candidate-selection approval, resolved by SignalController's
// correlation-approvals endpoints.
builder.Services.AddScoped<SignalCorrelationApprovalService>();

// Signal-Trading (ST-6): reconciliation safety net - mirrors PositionReconciliationService's own registration
// above, minus IReconciliationTrigger (Signal-Trading has no Master session-reconnect event to hook it to).
builder.Services.AddAsSingletonAndBackgroundService<SignalReconciliationService>();

builder.Services.AddHostedService<MigrationManager>();
builder.Services.AddHostedService<BackgroundServiceManager>();
builder.Services.AddAsSingletonAndHostedService<WebsocketManager>();

// TradingView indicator bridge - serves Pine indicators (including invite-only ones) to every client from
// one place, so the account credentials live in exactly this process and the Blazor UI, the MAUI app and
// the CryptoSeeker POC all see identical data. See doc/TradingView-Indikatoren-POC-Plan.md.
builder.Services.Configure<TradingViewOptions>(builder.Configuration.GetSection(TradingViewOptions.SectionName));
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient(PineFacadeClient.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddHttpClient(TradingViewAuthTokenProvider.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});
// SQLite-backed cache for compiled scripts and study results - survives a restart, unlike the HTTP
// [ResponseCache] on the "study" endpoint. See TradingViewCache's own doc comment for why SQLite rather
// than TrackerContext/SQL Server.
builder.Services.AddSingleton<TradingViewCache>();
builder.Services.AddSingleton<PineFacadeClient>();
// Singleton so the four-hour auth token is minted once and shared, not per request.
builder.Services.AddSingleton<TradingViewAuthTokenProvider>();
builder.Services.AddSingleton<ITradingViewStudyService, TradingViewStudyService>();

builder.Services.AddDbContextFactory<TrackerContext>(efOptions =>
{
    efOptions.UseSqlServer(builder.Configuration.GetConnectionString("Tracker"), sqlServerOptions =>
    {
        sqlServerOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery);
        sqlServerOptions.EnableRetryOnFailure();
    });
});

builder.Services.Configure<HostOptions>(options =>
{
    options.ServicesStartConcurrently = false;
});

builder.Services.AddCors(x =>
{
    x.AddPolicy("Default", x =>
    {
        var corsOrigins = builder.Configuration.GetValue<string>("CorsOrigins")!;
        if (corsOrigins == "SAME_HOST_ANY")
        {
            // Runtime deployment only (appsettings.Runtime.json) - the UI can be reached via localhost, a LAN
            // hostname, or a LAN IP, all resolved dynamically by CryptoManager.Net.UI/Program.cs's own
            // SAME_HOST sentinel - a fixed origin list can't cover "any device on the LAN", and
            // AllowAnyOrigin() is incompatible with AllowCredentials() (this app uses cookie/bearer auth with
            // credentialed fetches). SetIsOriginAllowed makes ASP.NET Core echo back the specific validated
            // origin instead of a wildcard, which browsers do permit alongside credentials. Confirmed live: a
            // fixed "https://localhost:7301" origin here silently CORS-blocked every API call from any other
            // origin (127.0.0.1, a LAN hostname, a LAN IP) with an empty Dashboard/server version and no
            // obvious error outside the browser console - this is what the earlier SAME_HOST UI fix alone
            // didn't cover. Scoped to port 7301 (the Runtime UI's own fixed port), not literally any origin.
            x.SetIsOriginAllowed(origin => Uri.TryCreate(origin, UriKind.Absolute, out var originUri) && originUri.Port == 7301);
        }
        else
        {
            x.WithOrigins(corsOrigins.Split(';', StringSplitOptions.RemoveEmptyEntries));
        }
        x.AllowAnyMethod();
        x.AllowAnyHeader();
        x.AllowCredentials();
    });
});

// Config-gated, not just #if !DEBUG-gated: a Release build with no connection string configured (e.g. the
// local "CryptoManager-Runtime" setup, doc/Local-Runtime.md) would otherwise crash on startup -
// AzureMonitorTransmitter throws in its constructor when none is found, before the host even starts.
#if !DEBUG
if (!string.IsNullOrEmpty(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
{
    builder.Services.AddOpenTelemetry().UseAzureMonitor(x =>
    {
        x.SamplingRatio = 0.02f;
    });
}
#endif
var app = builder.Build();

// Confirms (a) this build actually contains the ThreadPool change above, and (b) SetMinThreads really took
// effect - both otherwise unverifiable from the outside. Logged via the real pipeline (not Console.WriteLine)
// specifically so it lands in the rolling file sink the user copies over for diagnosis.
ThreadPool.GetMinThreads(out var confirmedMinWorker, out var confirmedMinCompletionPort);
app.Services.GetRequiredService<ILogger<Program>>().LogInformation(
    "Startup: ThreadPool min threads = {Worker} worker / {CompletionPort} completion-port (build {BuildMarker})",
    confirmedMinWorker, confirmedMinCompletionPort, "2026-08-07-copyengine-diag-2");

// tools/e2e/Run-E2E.ps1 refuses to start any test unless this exact line is in the log.
if (demoOnlyGuard.Enabled)
    app.Services.GetRequiredService<ILogger<Program>>().LogWarning("{Message} ({ConfigKey} aktiv)", DemoOnlyGuard.StartupLogMessage, DemoOnlyGuard.ConfigKey);

app.UseCors("Default");

// First in the pipeline (right after CORS, so an error response still carries CORS headers) so it wraps
// every other middleware/controller action below.
app.UseMiddleware<ExceptionHandlingMiddleware>();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseMiddleware<AuthMiddleware>();
app.UseMiddleware<CachingMiddleware>();

app.UseResponseCaching();
app.UseAuthentication();

app.UseHttpsRedirection();

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(30),
    KeepAliveTimeout = TimeSpan.FromSeconds(10)
});

app.UseAuthorization();

app.MapControllers();

// Closes the "was the app down and nobody noticed" blind spot (the same failure mode behind the MASK/NEAR/
// SUSHIUSDT incidents - see doc/Production-Readiness.md) - a restart is otherwise silent unless someone is
// watching the dashboard or logs. Fire-and-forget: NotifyAsync itself is a safe no-op/never-throws.
app.Lifetime.ApplicationStarted.Register(() =>
{
    var notifier = app.Services.GetRequiredService<ITelegramNotifier>();
    _ = notifier.NotifyAsync($"✅ CoinMonster.Net auf {Environment.MachineName} gestartet ({app.Environment.EnvironmentName})");
});

app.Run();