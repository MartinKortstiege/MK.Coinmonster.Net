using CryptoClients.Net.Interfaces;
using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoExchange.Net.Trackers.UserData.Interfaces;
using CryptoExchange.Net.Trackers.UserData.Objects;

namespace CryptoManager.Net.Copytrading
{
    public class SdkMasterEventSourceFactory : IMasterEventSourceFactory
    {
        private readonly IExchangeTrackerFactory _trackerFactory;

        public SdkMasterEventSourceFactory(IExchangeTrackerFactory trackerFactory)
        {
            _trackerFactory = trackerFactory;
        }

        public IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
            => new SdkMasterEventSource(_trackerFactory, exchange, tradingMode, userIdentifier, credentials, environment);
    }

    public class SdkMasterEventSource : IMasterEventSource
    {
        private readonly IExchangeTrackerFactory _trackerFactory;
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

        public SdkMasterEventSource(IExchangeTrackerFactory trackerFactory, string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
        {
            _trackerFactory = trackerFactory;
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

            _futuresTracker = _trackerFactory.CreateUserFuturesDataTracker(_exchange, TradingMode, _userIdentifier, _credentials, BuildFuturesTrackerConfig(), _environment, BuildFuturesExchangeParameters(_exchange));
            if (_futuresTracker == null)
                return (false, $"CreateUserFuturesDataTracker returned null for exchange '{_exchange}' trading mode '{TradingMode}' — the exchange may not support this futures trading mode, or the shared client isn't registered for it");

            _futuresTracker.Orders.OnUpdate += OnFuturesOrdersUpdate;
            _futuresTracker.Positions.OnUpdate += OnPositionsUpdate;
            _futuresTracker.OnConnectedChange += OnTrackerConnectedChange;

            var futuresResult = await _futuresTracker.StartAsync();
            return (futuresResult.Success, futuresResult.Success ? null : FormatError(futuresResult.Error));
        }

        private static string FormatError(CryptoExchange.Net.Objects.Error? error)
            => error == null ? "Unknown error" : $"{error.ErrorType} ({error.ErrorCode}): {error.Message}";

        /// <summary>
        /// CryptoExchange.Net's default FuturesUserDataTrackerConfig.PositionConfig sets
        /// PollIntervalConnected to TimeSpan.Zero, which UserDataItemTracker.GetNextPollDelay() treats as
        /// "no backup polling while the websocket stays connected" - confirmed by decompiling
        /// UserDataItemTracker: it returns null (no further poll, ever) once connected if that interval is
        /// zero. Verified against a real Bybit testnet position: Bybit's websocket position stream does not
        /// push a dedicated update for a TP/SL-only amendment (SetTradingStopAsync) - only the tracker's
        /// own initial poll-at-start sees it, and after that TP/SL changes go undetected until some
        /// unrelated event (e.g. a position-size change) happens to trigger a fresh websocket push carrying
        /// the by-then-stale TP/SL values, which was measured taking 2-3+ minutes in practice. Explicitly
        /// setting a real PollIntervalConnected restores periodic reconciliation regardless of connection
        /// state, matching PollIntervalDisconnected's own 30s default.
        /// </summary>
        private static FuturesUserDataTrackerConfig BuildFuturesTrackerConfig()
            => new FuturesUserDataTrackerConfig
            {
                PositionConfig = new TrackerItemConfig(pollAtStart: true, pollIntervalConnected: TimeSpan.FromSeconds(30), pollIntervalDisconnected: TimeSpan.FromSeconds(30))
            };

        /// <summary>
        /// Some exchanges (confirmed: Bybit) require either a Symbol or a SettleAsset exchange parameter
        /// when listing futures orders/positions without a specific symbol filter, which is exactly what the
        /// tracker does on start. There's no per-group settle-asset selection in the UI/schema (v1 only
        /// exposes "Futures" as PerpetualLinear), so this defaults to USDT — the most common linear-perpetual
        /// settle asset — which will be wrong for a Master trading USDC-margined contracts on an exchange
        /// that separates them. Harmless no-op for exchanges that don't use this parameter.
        /// </summary>
        private static ExchangeParameters BuildFuturesExchangeParameters(string exchange)
            => new ExchangeParameters(new ExchangeParameter(exchange, "SettleAsset", "USDT"));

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

        private void OnTrackerConnectedChange(UserDataType type, bool connected) => ConnectedChanged?.Invoke(connected);

        private Task OnSpotOrdersUpdate(UserDataUpdate<SharedSpotOrder[]> update) => SpotOrdersUpdated?.Invoke(update.Data) ?? Task.CompletedTask;

        private Task OnFuturesOrdersUpdate(UserDataUpdate<SharedFuturesOrder[]> update) => FuturesOrdersUpdated?.Invoke(update.Data) ?? Task.CompletedTask;

        private Task OnPositionsUpdate(UserDataUpdate<SharedPosition[]> update) => PositionsUpdated?.Invoke(update.Data) ?? Task.CompletedTask;
    }
}
