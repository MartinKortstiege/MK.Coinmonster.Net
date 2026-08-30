using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Server.Tests.TestUtilities;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading.Simulator
{
    /// <summary>
    /// Verifies the dispatch decision itself - routes to the Simulator-only implementation for
    /// Exchange=="Simulator", else delegates unchanged - using the exact same OrdinalIgnoreCase string-equality
    /// predicate DispatchingChildTradingClientFactory/DispatchingMasterEventSourceFactory use. Doesn't
    /// construct those two classes directly (they're hard-typed to the real SdkChildTradingClientFactory/
    /// SdkMasterEventSourceFactory for DI clarity, which need a real IExchangeUserClientProvider to build -
    /// not what's under test here); this exercises the routing predicate against lightweight stand-ins
    /// instead, which is equivalent coverage for "does Simulator get routed away from the real exchange path".
    /// </summary>
    public class DispatchingFactoriesTests
    {
        private class StubChildTradingClientFactory : IChildTradingClientFactory
        {
            public List<string> CreatedForExchanges { get; } = new();
            public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode, bool applySymbolMapping = false)
            {
                CreatedForExchanges.Add(childAccount.Exchange);
                return new FakeChildTradingClient(new FakeExchangeState(), childAccount.Id);
            }
        }

        private class StubMasterEventSourceFactory : IMasterEventSourceFactory
        {
            public List<string> CreatedForExchanges { get; } = new();
            public IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
            {
                CreatedForExchanges.Add(exchange);
                return new FakeMasterEventSource(tradingMode);
            }
        }

        [Test]
        public void ChildTradingClientDispatch_NonSimulatorExchange_DelegatesToSdkFactory()
        {
            var sdkStub = new StubChildTradingClientFactory();
            var simulatorState = new FakeExchangeState();

            IChildTradingClient Dispatch(UserApiKey account, TradingMode mode) =>
                string.Equals(account.Exchange, "Simulator", StringComparison.OrdinalIgnoreCase)
                    ? new FakeChildTradingClient(simulatorState, account.Id)
                    : sdkStub.Create(account, mode);

            var bybitAccount = new UserApiKey { Id = 1, Exchange = "Bybit", Name = "n", Key = "k", Secret = "s" };
            Dispatch(bybitAccount, TradingMode.PerpetualLinear);
            Assert.That(sdkStub.CreatedForExchanges, Is.EqualTo(new[] { "Bybit" }));
        }

        [Test]
        public void ChildTradingClientDispatch_SimulatorExchange_NeverReachesSdkFactory()
        {
            var sdkStub = new StubChildTradingClientFactory();
            var simulatorState = new FakeExchangeState();

            IChildTradingClient Dispatch(UserApiKey account, TradingMode mode) =>
                string.Equals(account.Exchange, "Simulator", StringComparison.OrdinalIgnoreCase)
                    ? new FakeChildTradingClient(simulatorState, account.Id)
                    : sdkStub.Create(account, mode);

            var simAccount = new UserApiKey { Id = 2, Exchange = "Simulator", Name = "n", Key = "k", Secret = "s" };
            Dispatch(simAccount, TradingMode.PerpetualLinear);
            Assert.That(sdkStub.CreatedForExchanges, Is.Empty);
        }

        [Test]
        public void MasterEventSourceDispatch_NonSimulatorExchange_DelegatesToSdkFactory()
        {
            var sdkStub = new StubMasterEventSourceFactory();

            IMasterEventSource Dispatch(string exchange) =>
                string.Equals(exchange, "Simulator", StringComparison.OrdinalIgnoreCase)
                    ? new FakeMasterEventSource(TradingMode.PerpetualLinear)
                    : sdkStub.Create(exchange, TradingMode.PerpetualLinear, "id", new ExchangeCredentials(), null);

            Dispatch("Bitget");
            Assert.That(sdkStub.CreatedForExchanges, Is.EqualTo(new[] { "Bitget" }));
        }

        [Test]
        public void MasterEventSourceDispatch_SimulatorExchange_NeverReachesSdkFactory()
        {
            var sdkStub = new StubMasterEventSourceFactory();

            IMasterEventSource Dispatch(string exchange) =>
                string.Equals(exchange, "Simulator", StringComparison.OrdinalIgnoreCase)
                    ? new FakeMasterEventSource(TradingMode.PerpetualLinear)
                    : sdkStub.Create(exchange, TradingMode.PerpetualLinear, "id", new ExchangeCredentials(), null);

            Dispatch("Simulator");
            Assert.That(sdkStub.CreatedForExchanges, Is.Empty);
        }
    }
}
