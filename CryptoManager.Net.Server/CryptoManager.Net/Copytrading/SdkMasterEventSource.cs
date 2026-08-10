using CryptoClients.Net.Interfaces;
using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoExchange.Net.Trackers.UserData.Interfaces;
using CryptoExchange.Net.Trackers.UserData.Objects;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Copytrading
{
    public class SdkMasterEventSourceFactory : IMasterEventSourceFactory
    {
        private readonly IExchangeTrackerFactory _trackerFactory;
        private readonly IExchangeUserClientProvider _clientProvider;
        private readonly ILoggerFactory _loggerFactory;

        public SdkMasterEventSourceFactory(IExchangeTrackerFactory trackerFactory, IExchangeUserClientProvider clientProvider, ILoggerFactory loggerFactory)
        {
            _trackerFactory = trackerFactory;
            _clientProvider = clientProvider;
            _loggerFactory = loggerFactory;
        }

        public IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
            => new SdkMasterEventSource(_trackerFactory, _clientProvider, _loggerFactory.CreateLogger<SdkMasterEventSource>(), exchange, tradingMode, userIdentifier, credentials, environment);
    }

    public class SdkMasterEventSource : IMasterEventSource
    {
        private readonly IExchangeTrackerFactory _trackerFactory;
        private readonly IExchangeUserClientProvider _clientProvider;
        private readonly ILogger _logger;
        private readonly string _exchange;
        private readonly string _userIdentifier;
        private readonly ExchangeCredentials _credentials;
        private readonly string? _environment;

        private IUserSpotDataTracker? _spotTracker;
        private IUserFuturesDataTracker? _futuresTracker;

        public TradingMode TradingMode { get; }

        public event Action<bool>? ConnectedChanged;
        public event Func<SharedSpotOrder[], Task>? SpotOrdersUpdated;
        public event Func<SharedFuturesOrder[], Task>? FuturesOrdersUpdated;
        public event Func<SharedPosition[], Task>? PositionsUpdated;

        public SdkMasterEventSource(IExchangeTrackerFactory trackerFactory, IExchangeUserClientProvider clientProvider, ILogger logger, string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
        {
            _trackerFactory = trackerFactory;
            _clientProvider = clientProvider;
            _logger = logger;
            _exchange = exchange;
            TradingMode = tradingMode;
            _userIdentifier = userIdentifier;
            _credentials = credentials;
            _environment = environment;
        }

        public async Task<(bool Success, string? Error)> StartAsync(CancellationToken ct)
        {
            if (TradingMode == TradingMode.Spot)
            {
                _spotTracker = _trackerFactory.CreateUserSpotDataTracker(_exchange, _userIdentifier, _credentials, new SpotUserDataTrackerConfig(), _environment);
                if (_spotTracker == null)
                    return (false, $"CreateUserSpotDataTracker returned null for exchange '{_exchange}' — the exchange may not support Spot user data tracking, or the shared client isn't registered for it");

                _spotTracker.Orders.OnUpdate += OnSpotOrdersUpdate;
                _spotTracker.OnConnectedChange += OnTrackerConnectedChange;

                var result = await _spotTracker.StartAsync();
                return (result.Success, result.Success ? null : FormatError(result.Error));
            }

            // Must happen before the tracker starts polling positions - see WarmSymbolCacheAsync's doc
            // comment. A failure here is treated the same as a tracker-start failure (retried on the next
            // config-watch pass by MasterTrackerService), since without it TP/SL Set/Moved/Cancelled events
            // never fire at all, not just late.
            var (warmed, warmError) = await WarmSymbolCacheAsync(ct);
            if (!warmed)
                return (false, warmError);

            _futuresTracker = _trackerFactory.CreateUserFuturesDataTracker(_exchange, TradingMode, _userIdentifier, _credentials, BuildFuturesTrackerConfig(), _environment, BuildFuturesExchangeParameters(_exchange));
            if (_futuresTracker == null)
                return (false, $"CreateUserFuturesDataTracker returned null for exchange '{_exchange}' trading mode '{TradingMode}' — the exchange may not support this futures trading mode, or the shared client isn't registered for it");

            _futuresTracker.Orders.OnUpdate += OnFuturesOrdersUpdate;
            _futuresTracker.Positions.OnUpdate += OnPositionsUpdate;
            _futuresTracker.OnConnectedChange += OnTrackerConnectedChange;

            var futuresResult = await _futuresTracker.StartAsync();
            return (futuresResult.Success, futuresResult.Success ? null : FormatError(futuresResult.Error));
        }

        /// <summary>
        /// Root cause of "TP/SL Set/Moved/Cancelled never detected" (confirmed by decompiling
        /// CryptoExchange.Net): CryptoExchange.Net.Trackers.UserData.ItemTrackers.PositionTracker.
        /// HandleUpdateAsync silently drops every polled/pushed position whose SharedSymbol is null before it
        /// ever reaches its diff/store logic (it needs SharedSymbol just to compute GetKey) - unlike
        /// FuturesOrderTracker, which keys purely by OrderId and has no such requirement, which is why
        /// order-driven Entry/Exit copying was never affected. Bybit.Net's shared-API adapter builds
        /// SharedPosition/SharedFuturesOrder via ExchangeSymbolCache.ParseSymbol("BybitFutures", symbol) - a
        /// static, process-wide, per-exchange cache that returns null until something has actually called
        /// GetFuturesSymbolsAsync for that exchange at least once (that's the only place
        /// ExchangeSymbolCache.UpdateSymbolInfo("BybitFutures", ...) is ever populated). Nothing on the
        /// Master side ever did that - only VolumeCalculator.GetAllSymbolRulesAsync did, lazily, per Child,
        /// the first time a trade needed volume-rounding - so a Master tracker starting from a genuinely
        /// clean process (or before any Child trade happened) polled positions that got silently discarded
        /// forever, with no error, no retry, nothing - explains "polls successfully (HTTP 200) but never
        /// detects/publishes the change" exactly. A one-time, unauthenticated GetFuturesSymbolsAsync call
        /// warms this same static cache for every subsequent ParseSymbol call process-wide, so this only
        /// needs to run once per (exchange, tradingMode) pair, not per group - but it's cheap and safe to
        /// call redundantly per session (ExchangeSymbolCache.UpdateSymbolInfo is a no-op within its own 60
        /// minute refresh window), so no separate startup hook/dedup is needed here.
        /// </summary>
        private async Task<(bool Success, string? Error)> WarmSymbolCacheAsync(CancellationToken ct)
        {
            try
            {
                var environments = new Dictionary<string, string?> { { _exchange, _environment } };
                var client = _clientProvider.GetRestClient($"mastersymbolwarmup-{_exchange}-{TradingMode}", _credentials, environments);
                var result = await client.GetFuturesSymbolsAsync(_exchange, new GetSymbolsRequest(TradingMode, BuildFuturesExchangeParameters(_exchange)), ct);
                if (!result.Success)
                    return (false, $"Failed to warm symbol cache for exchange '{_exchange}' trading mode '{TradingMode}': {FormatError(result.Error)}");

                return (true, null);
            }
            catch (Exception ex)
            {
                return (false, $"Failed to warm symbol cache for exchange '{_exchange}' trading mode '{TradingMode}': {ex.Message}");
            }
        }

        private static string FormatError(CryptoExchange.Net.Objects.Error? error)
            => error == null ? "Unknown error" : $"{error.ErrorType} ({error.ErrorCode}): {error.Message}";

        /// <summary>
        /// CryptoExchange.Net's default FuturesUserDataTrackerConfig sets PollIntervalConnected to
        /// TimeSpan.Zero on every item config (Position, Orders, ...), which UserDataItemTracker.
        /// GetNextPollDelay() treats as "no backup polling while the websocket stays connected" - confirmed
        /// by decompiling UserDataItemTracker: it returns null (no further poll, ever) once connected if
        /// that interval is zero. First found for PositionConfig (a TP/SL-only amendment went undetected
        /// for 2-3+ minutes - Bybit's websocket doesn't push a dedicated update for that). The exact same
        /// gap exists for OrdersConfig: confirmed against real Bybit testnet order history that when the
        /// Master fills two orders in rapid succession (observed as close as ~0.3s apart), the websocket
        /// "order" push for the second fill can simply go missing, and with no backup poll running there is
        /// nothing to catch it - FuturesOrderTracker.DoPollAsync's GetClosedFuturesOrdersAsync call (which
        /// would have picked it up) never fires. Explicitly setting a real PollIntervalConnected on both
        /// configs restores periodic reconciliation regardless of connection state, matching
        /// PollIntervalDisconnected's own 30s default.
        /// </summary>
        private static FuturesUserDataTrackerConfig BuildFuturesTrackerConfig()
            => new FuturesUserDataTrackerConfig
            {
                PositionConfig = new TrackerItemConfig(pollAtStart: true, pollIntervalConnected: TimeSpan.FromSeconds(30), pollIntervalDisconnected: TimeSpan.FromSeconds(30)),
                OrdersConfig = new TrackerTimedItemConfig(pollAtStart: true, pollIntervalConnected: TimeSpan.FromSeconds(30), pollIntervalDisconnected: TimeSpan.FromSeconds(30), retentionTime: TimeSpan.MaxValue)
            };

        /// <summary>
        /// Some exchanges (confirmed: Bybit) require either a Symbol or a SettleAsset exchange parameter
        /// when listing futures orders/positions without a specific symbol filter, which is exactly what the
        /// tracker does on start; Bitget instead requires its own ProductType parameter for symbol rules and
        /// ADDITIONALLY a MarginAsset parameter for GetPositionsAsync - see SdkChildTradingClient's identical
        /// helper for the live-confirmed failure mode and why both are sent unconditionally on every Bitget
        /// call. There's no per-group settle-asset selection in the UI/schema (v1 only exposes "Futures" as
        /// PerpetualLinear), so this still defaults to USDT for every parameter kind — the most common
        /// linear-perpetual settle asset — which will be wrong for a Master trading USDC-margined contracts
        /// on an exchange that separates them, a pre-existing limitation this doesn't attempt to fix.
        /// </summary>
        private static ExchangeParameters BuildFuturesExchangeParameters(string exchange)
            => string.Equals(exchange, "Bitget", StringComparison.OrdinalIgnoreCase)
                ? new ExchangeParameters(new ExchangeParameter(exchange, "ProductType", "UsdtFutures"), new ExchangeParameter(exchange, "MarginAsset", "USDT"))
                : new ExchangeParameters(new ExchangeParameter(exchange, "SettleAsset", "USDT"));

        public async Task StopAsync()
        {
            if (_spotTracker != null)
                await _spotTracker.StopAsync();
            if (_futuresTracker != null)
                await _futuresTracker.StopAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
        }

        private void OnTrackerConnectedChange(UserDataType type, bool connected)
        {
            _logger.LogInformation("SdkMasterEventSource: {DataType} connection state changed to {Connected}", type, connected);
            ConnectedChanged?.Invoke(connected);
        }

        private Task OnSpotOrdersUpdate(UserDataUpdate<SharedSpotOrder[]> update) => SpotOrdersUpdated?.Invoke(update.Data) ?? Task.CompletedTask;

        private Task OnFuturesOrdersUpdate(UserDataUpdate<SharedFuturesOrder[]> update)
        {
            _logger.LogInformation("SdkMasterEventSource: FuturesOrdersUpdated ({Source}), {Count} order(s)", update.Source, update.Data.Length);
            return FuturesOrdersUpdated?.Invoke(update.Data) ?? Task.CompletedTask;
        }

        // Temporary diagnostic (see doc/Feature Copytrading/IMPROVEMENTS.md - TP/SL detection investigation):
        // confirms whether PositionTracker ever delivers an update at all, and what it actually contains,
        // independent of guessing CryptoExchange.Net's internal logger category (which surfaced nothing
        // useful even at Debug level for either "Bybit" or "CryptoExchange.Net.Trackers").
        private Task OnPositionsUpdate(UserDataUpdate<SharedPosition[]> update)
        {
            _logger.LogInformation("SdkMasterEventSource: PositionsUpdated ({Source}), {Count} position(s)", update.Source, update.Data.Length);
            foreach (var position in update.Data)
            {
                _logger.LogInformation("SdkMasterEventSource: position {Symbol} side={Side} size={Size} tp={Tp} sl={Sl} sharedSymbol={SharedSymbol}",
                    position.Symbol, position.PositionSide, position.PositionSize, position.TakeProfitPrice, position.StopLossPrice, position.SharedSymbol);
            }
            return PositionsUpdated?.Invoke(update.Data) ?? Task.CompletedTask;
        }
    }
}
