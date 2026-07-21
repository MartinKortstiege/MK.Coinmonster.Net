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

        public async Task<bool> StartAsync(CancellationToken ct)
        {
            if (TradingMode == TradingMode.Spot)
            {
                _spotTracker = _trackerFactory.CreateUserSpotDataTracker(_exchange, _userIdentifier, _credentials, new SpotUserDataTrackerConfig(), _environment);
                if (_spotTracker == null)
                    return false;

                _spotTracker.Orders.OnUpdate += OnSpotOrdersUpdate;
                _spotTracker.OnConnectedChange += OnTrackerConnectedChange;

                var result = await _spotTracker.StartAsync();
                return result.Success;
            }

            _futuresTracker = _trackerFactory.CreateUserFuturesDataTracker(_exchange, TradingMode, _userIdentifier, _credentials, new FuturesUserDataTrackerConfig(), _environment);
            if (_futuresTracker == null)
                return false;

            _futuresTracker.Orders.OnUpdate += OnFuturesOrdersUpdate;
            _futuresTracker.Positions.OnUpdate += OnPositionsUpdate;
            _futuresTracker.OnConnectedChange += OnTrackerConnectedChange;

            var futuresResult = await _futuresTracker.StartAsync();
            return futuresResult.Success;
        }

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
