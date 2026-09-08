using CryptoClients.Net.Interfaces;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests
{
    public class KlinesControllerTests
    {
        private static KlinesController CreateController(TrackerContext db, IExchangeRestClient? restClient = null, int userId = 1)
        {
            var controller = new KlinesController(NullLogger<KlinesController>.Instance, db, restClient!)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return controller;
        }

        [Test]
        public async Task GetKlinesAsync_UnknownSymbol_ReturnsUnknownSymbolError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var result = await controller.GetKlinesAsync("Binance-ETH-USDT", "1h");

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.Single().Type, Is.EqualTo(CryptoExchange.Net.Objects.Errors.ErrorType.UnknownSymbol));
        }

        [Test]
        public async Task GetKlinesAsync_UnknownInterval_ReturnsInvalidParameterError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            db.Symbols.Add(new ExchangeSymbol { Id = "Binance-ETH-USDT", Exchange = "Binance", BaseAsset = "ETH", QuoteAsset = "USDT", Name = "ETH/USDT" });
            await db.SaveChangesAsync();
            var controller = CreateController(db);

            var result = await controller.GetKlinesAsync("Binance-ETH-USDT", "3m");

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.Single().Type, Is.EqualTo(CryptoExchange.Net.Objects.Errors.ErrorType.InvalidParameter));
        }

        [TestCase(0)]
        [TestCase(5001)]
        public async Task GetKlinesAsync_LimitOutOfRange_ReturnsInvalidParameterError(int limit)
        {
            using var db = InMemoryTrackerContextFactory.Create();
            db.Symbols.Add(new ExchangeSymbol { Id = "Binance-ETH-USDT", Exchange = "Binance", BaseAsset = "ETH", QuoteAsset = "USDT", Name = "ETH/USDT" });
            await db.SaveChangesAsync();
            var controller = CreateController(db);

            var result = await controller.GetKlinesAsync("Binance-ETH-USDT", "1h", limit: limit);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.Single().Type, Is.EqualTo(CryptoExchange.Net.Objects.Errors.ErrorType.InvalidParameter));
        }
    }
}
