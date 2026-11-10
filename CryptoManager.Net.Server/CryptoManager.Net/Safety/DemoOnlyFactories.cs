using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Safety
{
    /// <summary>Registered only while <see cref="DemoOnlyGuard"/> is enabled - refuses to build a trading client for a live key.</summary>
    public class DemoOnlyChildTradingClientFactory : IChildTradingClientFactory
    {
        private readonly IChildTradingClientFactory _inner;
        private readonly DemoOnlyGuard _guard;

        public DemoOnlyChildTradingClientFactory(IChildTradingClientFactory inner, DemoOnlyGuard guard)
        {
            _inner = inner;
            _guard = guard;
        }

        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode, bool applySymbolMapping = false)
        {
            _guard.EnsureAllowed(childAccount.Exchange, childAccount.Environment);
            return _inner.Create(childAccount, tradingMode, applySymbolMapping);
        }
    }

    /// <summary>Registered only while <see cref="DemoOnlyGuard"/> is enabled - refuses to track a live Master account.</summary>
    public class DemoOnlyMasterEventSourceFactory : IMasterEventSourceFactory
    {
        private readonly IMasterEventSourceFactory _inner;
        private readonly DemoOnlyGuard _guard;

        public DemoOnlyMasterEventSourceFactory(IMasterEventSourceFactory inner, DemoOnlyGuard guard)
        {
            _inner = inner;
            _guard = guard;
        }

        public IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
        {
            _guard.EnsureAllowed(exchange, environment);
            return _inner.Create(exchange, tradingMode, userIdentifier, credentials, environment);
        }
    }
}
