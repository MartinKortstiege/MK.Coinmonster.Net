using Xunit;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Test;
using Mko.CryptoSeeker.Services.TickerService;
using Mko.CryptoSeeker.Services.TickerService.SocketClients;
using System.Data;
using System.Diagnostics;

namespace Mko.CryptoSeeker.Services.TickerServiceTests.SocketClients
{
    public class SpotDataSocketServiceBinanceTests
    {
        ExchangeSocketClientCollection clientCollection;
        SpotDataService socketClient;

        public SpotDataSocketServiceBinanceTests()
        {
            clientCollection = TestHelper.GetSpotDataServiceSocketOnlyBinance();
        }

        [Fact()]
        public async void GetPrice()
        {
            var client = clientCollection.GetClient(DomainModel.Enums.ExchangeEnum.Binance);
            Assert.NotNull(client);
            var tasks = client.GetTickerUpdates("BONKUSDT", data => UpdateData(data));
            Thread.Sleep(1000000);
        }

        private void UpdateData(IMiniTick data)
        {
            Debug.WriteLine(data.LastPrice);
        }
    }
}