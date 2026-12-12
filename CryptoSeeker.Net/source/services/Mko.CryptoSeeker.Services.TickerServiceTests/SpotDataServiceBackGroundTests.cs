using Xunit;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Test;
using Mko.CryptoSeeker.Extensions;


namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    public class SpotDataServiceBackGroundTests
    {
      


        [Fact()]
        public async void RefreshAllWatchlistEntriesTest()
        {
            //var s = TestHelper.GetSpotDataServiceOnlyBinance();
            var r = new RepositoryService(TestHelper.GetAppConfiguration());
            var w = new WatchListService(r);
            var symbolService = TestHelper.GetSymbolDataService();
            var wl = await w.LoadWatchlistAsync();
            var sc = new SignalCheckService();
            symbolService.IsOfflineMode = false;
            foreach (var we in wl.Where(x => x.AvailableOnExchanges.Contains(ExchangeEnum.Binance)))
            {
                try
                {
                    System.Diagnostics.Debug.Write($"{we.Symbol}\t{we.Rank}");
                    var kLines = (await symbolService.GetSymbolPriceAsync(we.Symbol, "4h".GetTimeSpan())).ToArray();
                    var scResults = await sc.CalcChecks(kLines);
                    we.CheckResults = scResults.ToList();
                    we.LastCheckDate = kLines.Max(x => x.OpenTime);
                    we.CheckValue = we.CheckResults.Sum(x => x.Bull) - we.CheckResults.Sum(x => x.Bear);
                    System.Diagnostics.Debug.WriteLine($"\t finished!");
                }
                catch (Exception ex)
                {
                    var scErrors = new List<DomainModel.CheckResult> {
                        new DomainModel.CheckResult
                        {
                            CheckName = ex.Message,
                            IndicatorType =  "Error"
                        }
                    };
                    we.CheckResults = scErrors;

                }
                w.SaveWatchlistAsync(wl);
                if (!symbolService.IsOfflineMode)
                {
                    Thread.Sleep(2);
                }

            }
            w.SaveWatchlistAsync(wl);


        }

        [Fact()]
        public async void CheckSymbolIsAvailableOnExchangeTest()
        {
            var apiClient = TestHelper.GetApiClient();
            var r = new RepositoryService(TestHelper.GetAppConfiguration());
            var w = new WatchListService(r);
            var y = TestHelper.GetSymbolDataService();
            var wl = await w.LoadWatchlistAsync();
            var symbolsResult = await apiClient.GetSymbolsAsync("Binance");
            var symbols = symbolsResult.Data?.Select(x => $"{x.BaseAsset}{x.QuoteAsset}").ToList() ?? new List<string>();
            var i = 0;
            foreach (var we in wl.Where(x => symbols.Contains(x.Symbol)))
            {
                i++;
                we.AvailableOnExchanges = new List<ExchangeEnum> { ExchangeEnum.Binance };

            }
            w.SaveWatchlistAsync(wl);


        }
    }
}