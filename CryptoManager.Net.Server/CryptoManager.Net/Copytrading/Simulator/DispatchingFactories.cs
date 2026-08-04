using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Copytrading.Simulator
{
    /// <summary>
    /// Routes to the Simulator-only factory for the "Simulator" pseudo-exchange, else delegates unchanged to
    /// the real Sdk* factory - the first place in this codebase that needs per-exchange dispatch at the
    /// factory level (Bitget's own dispatch lives inside SdkChildTradingClient's method bodies instead,
    /// which only works because Bitget still goes through the same underlying CryptoExchange.Net.SharedApis
    /// surface; Simulator's implementations are entirely separate classes with no real exchange behind them
    /// at all).
    /// </summary>
    public class DispatchingChildTradingClientFactory : IChildTradingClientFactory
    {
        private readonly SdkChildTradingClientFactory _sdkFactory;
        private readonly SimulatorChildTradingClientFactory _simulatorFactory;

        public DispatchingChildTradingClientFactory(SdkChildTradingClientFactory sdkFactory, SimulatorChildTradingClientFactory simulatorFactory)
        {
            _sdkFactory = sdkFactory;
            _simulatorFactory = simulatorFactory;
        }

        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode)
            => string.Equals(childAccount.Exchange, "Simulator", StringComparison.OrdinalIgnoreCase)
                ? _simulatorFactory.Create(childAccount, tradingMode)
                : _sdkFactory.Create(childAccount, tradingMode);
    }

    /// <summary>See DispatchingChildTradingClientFactory's doc comment - same dispatch, Master-event-source side.</summary>
    public class DispatchingMasterEventSourceFactory : IMasterEventSourceFactory
    {
        private readonly SdkMasterEventSourceFactory _sdkFactory;
        private readonly SimulatorMasterEventSourceFactory _simulatorFactory;

        public DispatchingMasterEventSourceFactory(SdkMasterEventSourceFactory sdkFactory, SimulatorMasterEventSourceFactory simulatorFactory)
        {
            _sdkFactory = sdkFactory;
            _simulatorFactory = simulatorFactory;
        }

        public IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
            => string.Equals(exchange, "Simulator", StringComparison.OrdinalIgnoreCase)
                ? _simulatorFactory.Create(exchange, tradingMode, userIdentifier, credentials, environment)
                : _sdkFactory.Create(exchange, tradingMode, userIdentifier, credentials, environment);
    }
}
