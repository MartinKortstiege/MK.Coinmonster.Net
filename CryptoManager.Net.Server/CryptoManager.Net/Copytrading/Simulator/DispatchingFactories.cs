using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading.Bitunix;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Copytrading.Simulator
{
    /// <summary>
    /// Routes to the Simulator-only or Bitunix-only factory for those two pseudo/native exchanges, else
    /// delegates unchanged to the real Sdk* factory - the first place in this codebase that needs per-exchange
    /// dispatch at the factory level (Bitget's own dispatch lives inside SdkChildTradingClient's method bodies
    /// instead, which only works because Bitget still goes through the same underlying
    /// CryptoExchange.Net.SharedApis surface; Simulator and Bitunix's implementations are both entirely
    /// separate classes - Simulator because there's no real exchange behind it at all, Bitunix because
    /// Bitunix.Net implements none of CryptoExchange.Net.SharedApis).
    /// </summary>
    public class DispatchingChildTradingClientFactory : IChildTradingClientFactory
    {
        private readonly SdkChildTradingClientFactory _sdkFactory;
        private readonly SimulatorChildTradingClientFactory _simulatorFactory;
        private readonly BitunixChildTradingClientFactory _bitunixFactory;

        public DispatchingChildTradingClientFactory(SdkChildTradingClientFactory sdkFactory, SimulatorChildTradingClientFactory simulatorFactory, BitunixChildTradingClientFactory bitunixFactory)
        {
            _sdkFactory = sdkFactory;
            _simulatorFactory = simulatorFactory;
            _bitunixFactory = bitunixFactory;
        }

        // applySymbolMapping is handled by the wrapping MappingAwareChildTradingClientFactory - this dispatcher
        // always returns the unwrapped client, same as before this parameter existed.
        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode, bool applySymbolMapping = false)
            => string.Equals(childAccount.Exchange, "Simulator", StringComparison.OrdinalIgnoreCase) ? _simulatorFactory.Create(childAccount, tradingMode)
                : string.Equals(childAccount.Exchange, "Bitunix", StringComparison.OrdinalIgnoreCase) ? _bitunixFactory.Create(childAccount, tradingMode)
                : _sdkFactory.Create(childAccount, tradingMode);
    }

    /// <summary>See DispatchingChildTradingClientFactory's doc comment - same dispatch, Master-event-source side.</summary>
    public class DispatchingMasterEventSourceFactory : IMasterEventSourceFactory
    {
        private readonly SdkMasterEventSourceFactory _sdkFactory;
        private readonly SimulatorMasterEventSourceFactory _simulatorFactory;
        private readonly BitunixMasterEventSourceFactory _bitunixFactory;

        public DispatchingMasterEventSourceFactory(SdkMasterEventSourceFactory sdkFactory, SimulatorMasterEventSourceFactory simulatorFactory, BitunixMasterEventSourceFactory bitunixFactory)
        {
            _sdkFactory = sdkFactory;
            _simulatorFactory = simulatorFactory;
            _bitunixFactory = bitunixFactory;
        }

        public IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
            => string.Equals(exchange, "Simulator", StringComparison.OrdinalIgnoreCase) ? _simulatorFactory.Create(exchange, tradingMode, userIdentifier, credentials, environment)
                : string.Equals(exchange, "Bitunix", StringComparison.OrdinalIgnoreCase) ? _bitunixFactory.Create(exchange, tradingMode, userIdentifier, credentials, environment)
                : _sdkFactory.Create(exchange, tradingMode, userIdentifier, credentials, environment);
    }
}
