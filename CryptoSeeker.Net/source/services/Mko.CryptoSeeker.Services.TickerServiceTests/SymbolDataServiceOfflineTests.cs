using Xunit;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.Services.TickerService;
using Mko.CryptoSeeker.Services.CryptoManagerClient;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;
using System.Net;

namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    // SI-6: automated coverage for the two "must never hit the server" invariants called out in the
    // E2E checklist (full local cache, and IsOfflineMode) - both used to be impossible to verify without a
    // live exchange account; now they're a plain HttpMessageHandler call count.
    public class SymbolDataServiceOfflineTests
    {
        private class CountingHandler : HttpMessageHandler
        {
            public int RequestCount;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                RequestCount++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
            }
        }

        private class FakeRepositoryService(Candle[] candles) : IRepositoryService
        {
            public Task<T> Execute<T>(RepostitoryMessage<T> message) => Task.FromResult((T)(object)candles);
        }

        private static SymbolDataService CreateService(Candle[] cachedCandles, bool isOfflineMode, out CountingHandler handler)
        {
            handler = new CountingHandler();
            var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://localhost/") };
            var apiClient = new CryptoManagerRestClient(httpClient, new EnvironmentVariableAuthStore());
            var appConfig = new AppConfiguration { DataPath = "unused", IsOfflineMode = isOfflineMode };
            return new SymbolDataService(apiClient, new FakeRepositoryService(cachedCandles), appConfig);
        }

        private static Candle[] BuildFullCache(DateTime lastOpenTime, int count)
        {
            var candles = new Candle[count];
            for (var i = 0; i < count; i++)
            {
                var openTime = lastOpenTime.AddHours(-(count - 1 - i));
                candles[i] = new Candle
                {
                    OpenTime = openTime,
                    OpenPrice = 100m + i,
                    HighPrice = 101m + i,
                    LowPrice = 99m + i,
                    ClosePrice = 100.5m + i,
                    Volume = 10m
                };
            }
            return candles;
        }

        [Fact]
        public async Task GetSymbolPriceAsync_FullLocalCache_MakesNoServerCall()
        {
            // Last candle well within one interval of "now" - the cache fully covers the requested range,
            // so FillDataFromExchange's paging loop should never execute its body.
            var candles = BuildFullCache(DateTime.UtcNow.AddMinutes(-5), 60);
            var service = CreateService(candles, isOfflineMode: false, out var handler);

            var result = await service.GetSymbolPriceAsync("BTCUSDT", TimeSpan.FromHours(1), candles[0].OpenTime);

            Assert.NotEmpty(result);
            Assert.Equal(0, handler.RequestCount);
        }

        [Fact]
        public async Task GetSymbolPriceAsync_OfflineMode_NeverCallsServerEvenWithGap()
        {
            // A stale cache (last candle is days old, well outside the interval) would normally trigger a
            // backfill call - IsOfflineMode must suppress that entirely.
            var candles = BuildFullCache(DateTime.UtcNow.AddDays(-5), 60);
            var service = CreateService(candles, isOfflineMode: true, out var handler);

            var result = await service.GetSymbolPriceAsync("BTCUSDT", TimeSpan.FromHours(1), candles[0].OpenTime);

            Assert.NotEmpty(result);
            Assert.Equal(0, handler.RequestCount);
        }
    }
}
