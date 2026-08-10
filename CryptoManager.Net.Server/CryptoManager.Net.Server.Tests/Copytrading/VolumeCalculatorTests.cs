using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class VolumeCalculatorTests
    {
        private static VolumeCalculator CreateCalculator(int? ttlMinutes = null)
        {
            var settings = new Dictionary<string, string?>();
            if (ttlMinutes != null)
                settings["Copytrading:SymbolRulesCacheTtlMinutes"] = ttlMinutes.ToString();

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            return new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
        }

        private static FakeExchangeState CreateState(params SymbolRules[] rules)
        {
            var state = new FakeExchangeState();
            state.Rules.AddRange(rules);
            return state;
        }

        [Test]
        public async Task CalculateAsync_Factor1x_ReturnsRoundedQty()
        {
            var state = CreateState(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator();

            var result = await calculator.CalculateAsync(client, "key", "BTC", "USDT", 1.0m, 1.0m, 50000m, CancellationToken.None);

            Assert.That(result.RejectCode, Is.Null);
            Assert.That(result.ChildQty, Is.EqualTo(1.0m));
        }

        [Test]
        public async Task CalculateAsync_Factor2x_ReturnsDoubledQty()
        {
            var state = CreateState(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator();

            var result = await calculator.CalculateAsync(client, "key", "BTC", "USDT", 1.0m, 2.0m, 50000m, CancellationToken.None);

            Assert.That(result.ChildQty, Is.EqualTo(2.0m));
        }

        [Test]
        public async Task CalculateAsync_BelowMinTradeQuantity_RejectsMinOrderSize()
        {
            var state = CreateState(new SymbolRules("BTC", "USDT", true, MinTradeQuantity: 1.0m, MinNotionalValue: null, QuantityStep: 0.0001m, QuantityDecimals: 4));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator();

            var result = await calculator.CalculateAsync(client, "key", "BTC", "USDT", 0.5m, 1.0m, 50000m, CancellationToken.None);

            Assert.That(result.RejectCode, Is.EqualTo(VolumeRejectCode.MinOrderSize));
            Assert.That(result.ChildQty, Is.Null);
        }

        [Test]
        public async Task CalculateAsync_ExactlyAtMinTradeQuantity_Passes()
        {
            var state = CreateState(new SymbolRules("BTC", "USDT", true, MinTradeQuantity: 1.0m, MinNotionalValue: null, QuantityStep: null, QuantityDecimals: null));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator();

            var result = await calculator.CalculateAsync(client, "key", "BTC", "USDT", 1.0m, 1.0m, 50000m, CancellationToken.None);

            Assert.That(result.RejectCode, Is.Null);
        }

        [Test]
        public async Task CalculateAsync_BelowMinNotional_RejectsMinOrderSize()
        {
            var state = CreateState(new SymbolRules("BTC", "USDT", true, MinTradeQuantity: null, MinNotionalValue: 100m, QuantityStep: null, QuantityDecimals: null));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator();

            // qty 0.001 * price 50 = 0.05 notional, below 100 minimum
            var result = await calculator.CalculateAsync(client, "key", "BTC", "USDT", 0.001m, 1.0m, 50m, CancellationToken.None);

            Assert.That(result.RejectCode, Is.EqualTo(VolumeRejectCode.MinOrderSize));
        }

        [Test]
        public async Task CalculateAsync_RoundsDownToZero_RejectsMinOrderSize_EvenWithNoMinFieldsPopulated()
        {
            // Regression: confirmed live against Bitget - MinTradeQuantity/MinNotionalValue rejects only
            // fire when populated (HasValue). An exchange whose rules fetch is incomplete (Bitunix never
            // provides MinNotionalValue at all) previously let a quantity that rounds down to exactly 0
            // slip through as a "successful" VolumeResult, silently placing a zero-quantity order.
            var state = CreateState(new SymbolRules("BTC", "USDT", true, MinTradeQuantity: null, MinNotionalValue: null, QuantityStep: 1m, QuantityDecimals: 0));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator();

            // 0.4 rounded to 0 decimals with step 1 -> 0
            var result = await calculator.CalculateAsync(client, "key", "BTC", "USDT", 0.4m, 1.0m, 50000m, CancellationToken.None);

            Assert.That(result.RejectCode, Is.EqualTo(VolumeRejectCode.MinOrderSize));
            Assert.That(result.ChildQty, Is.Null);
        }

        [Test]
        public async Task CalculateAsync_BaseListedUnderDifferentQuote_RejectsQuoteMismatch()
        {
            var state = CreateState(new SymbolRules("BTC", "EUR", true, null, null, null, null));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator();

            var result = await calculator.CalculateAsync(client, "key", "BTC", "USDT", 1.0m, 1.0m, 50000m, CancellationToken.None);

            Assert.That(result.RejectCode, Is.EqualTo(VolumeRejectCode.QuoteMismatch));
        }

        [Test]
        public async Task CalculateAsync_BaseAssetNotListedAtAll_RejectsSymbolNotTradable()
        {
            var state = CreateState(new SymbolRules("ETH", "USDT", true, null, null, null, null));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator();

            var result = await calculator.CalculateAsync(client, "key", "BTC", "USDT", 1.0m, 1.0m, 50000m, CancellationToken.None);

            Assert.That(result.RejectCode, Is.EqualTo(VolumeRejectCode.SymbolNotTradable));
        }

        [Test]
        public async Task CalculateAsync_SymbolNotCurrentlyTrading_RejectsSymbolNotTradable()
        {
            var state = CreateState(new SymbolRules("BTC", "USDT", false, null, null, null, null));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator();

            var result = await calculator.CalculateAsync(client, "key", "BTC", "USDT", 1.0m, 1.0m, 50000m, CancellationToken.None);

            Assert.That(result.RejectCode, Is.EqualTo(VolumeRejectCode.SymbolNotTradable));
        }

        [Test]
        public async Task CalculateAsync_SecondCallWithinTtl_DoesNotRefetch()
        {
            var state = CreateState(new SymbolRules("BTC", "USDT", true, null, null, null, null));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator(ttlMinutes: 10);

            await calculator.CalculateAsync(client, "key", "BTC", "USDT", 1.0m, 1.0m, 50000m, CancellationToken.None);
            await calculator.CalculateAsync(client, "key", "BTC", "USDT", 1.0m, 1.0m, 50000m, CancellationToken.None);

            Assert.That(state.GetAllSymbolRulesCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task CalculateAsync_DifferentCacheKeys_FetchIndependently()
        {
            var state = CreateState(new SymbolRules("BTC", "USDT", true, null, null, null, null));
            var client = new FakeChildTradingClient(state);
            var calculator = CreateCalculator();

            await calculator.CalculateAsync(client, "exchangeA:Spot", "BTC", "USDT", 1.0m, 1.0m, 50000m, CancellationToken.None);
            await calculator.CalculateAsync(client, "exchangeB:Spot", "BTC", "USDT", 1.0m, 1.0m, 50000m, CancellationToken.None);

            Assert.That(state.GetAllSymbolRulesCallCount, Is.EqualTo(2));
        }
    }
}
