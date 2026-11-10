using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.ApiModels.Requests;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Safety;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Safety
{
    public class DemoOnlyGuardTests
    {
        [TestCase("Bybit", "demo")]
        [TestCase("Bybit", "testnet")]
        [TestCase("Bitget", "Demo")]
        [TestCase("Binance", "demo_trading")]
        [TestCase("Simulator", "Simulator")]
        [TestCase("Simulator", null)]
        public void Enabled_AllowsDemoTestnetAndSimulator(string exchange, string? environment)
            => Assert.That(new DemoOnlyGuard(true).Allows(exchange, environment), Is.True);

        [TestCase("Bybit", "live")]
        [TestCase("Bybit", "Live")]
        [TestCase("Bybit", null)]
        [TestCase("Bybit", "")]
        [TestCase("Bybit", "eu")]
        [TestCase("Binance", "us")]
        [TestCase("Bitunix", "Live")]
        public void Enabled_RefusesLiveAndRegionalLiveEnvironments(string exchange, string? environment)
            => Assert.That(new DemoOnlyGuard(true).Allows(exchange, environment), Is.False);

        [Test]
        public void Disabled_AllowsEverything()
            => Assert.That(new DemoOnlyGuard(false).Allows("Bybit", "live"), Is.True);

        [Test]
        public void NotConfigured_IsDisabled()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection([]).Build();

            Assert.That(new DemoOnlyGuard(configuration).Enabled, Is.False, "Runtime/Production don't set Testing:DemoOnly and must keep today's behavior");
        }

        [Test]
        public void Configured_IsEnabled()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection([new(DemoOnlyGuard.ConfigKey, "true")]).Build();

            Assert.That(new DemoOnlyGuard(configuration).Enabled, Is.True);
        }

        [Test]
        public void ChildFactory_RefusesLiveKey_AndPassesDemoKeyThrough()
        {
            var factory = new DemoOnlyChildTradingClientFactory(new FakeChildTradingClientFactory(new FakeExchangeState()), new DemoOnlyGuard(true));
            var live = new UserApiKey { Id = 1, UserId = 1, Exchange = "Bybit", Environment = "live", Name = "L", Key = "k", Secret = "s" };
            var demo = new UserApiKey { Id = 2, UserId = 1, Exchange = "Bybit", Environment = "demo", Name = "D", Key = "k", Secret = "s" };

            Assert.Throws<InvalidOperationException>(() => factory.Create(live, TradingMode.PerpetualLinear));
            Assert.That(factory.Create(demo, TradingMode.PerpetualLinear), Is.Not.Null);
        }

        [Test]
        public void MasterFactory_RefusesLiveEnvironment()
        {
            var factory = new DemoOnlyMasterEventSourceFactory(new ThrowingMasterEventSourceFactory(), new DemoOnlyGuard(true));

            var ex = Assert.Throws<InvalidOperationException>(() => factory.Create("Bybit", TradingMode.PerpetualLinear, "u", new CryptoClients.Net.Models.ExchangeCredentials(), "live"));
            Assert.That(ex!.Message, Does.Contain(DemoOnlyGuard.ConfigKey), "the guard must refuse before the inner factory is reached");
        }

        [Test]
        public async Task ApiKeysController_Add_RefusesLiveKey_WhenEnabled()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var controller = new ApiKeysController(NullLogger<ApiKeysController>.Instance, db, null!, null!, new DemoOnlyGuard(true))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = 1;

            var result = await controller.AddAsync(new AddApiKeyRequest { Exchange = "Bybit", Environment = "live", Name = "L", Key = "k", Secret = "s" });

            Assert.That(result.Success, Is.False);
            Assert.That(db.UserApiKeys.Count(), Is.EqualTo(0));
        }

        private sealed class ThrowingMasterEventSourceFactory : CryptoManager.Net.Copytrading.IMasterEventSourceFactory
        {
            public CryptoManager.Net.Copytrading.IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, CryptoClients.Net.Models.ExchangeCredentials credentials, string? environment)
                => throw new AssertionException("inner factory must not be reached");
        }
    }
}
