using Mko.CryptoSeeker.DomainModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CoinGecko.Net.Clients;
using CoinGecko.Net.Objects.Models;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel.Enums;
using System.Diagnostics;
using Mko.Cryptoseeker.Contracts;
using CryptoExchange.Net.Testing;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;

namespace Mko.CryptoSeeker.Services.TickerService.Clients
{
    /// <summary>
    /// Implements the <see cref="IMarketDataClient"/> interface to retrieve cryptocurrency market data
    /// from the CoinGecko API. This client handles fetching, processing, and persisting market and asset details.
    /// </summary>
    public class MarketDataClientCoinGecko : IMarketDataClient
    {
        IRepositoryService _repositoryService;
        /// <summary>
        /// Initializes a new instance of the <see cref="MarketDataClientCoinGecko"/> class.
        /// </summary>
        /// <param name="repositoryService">The repository service used for persisting and loading asset details.</param>
        public MarketDataClientCoinGecko(IRepositoryService repositoryService)
        {
            _repositoryService = repositoryService;
        }
        /// <summary>
        /// Asynchronously retrieves market data for a specified number of top cryptocurrencies from the CoinGecko API.
        /// This method fetches general market data and detailed asset information, persisting the asset details to a repository.
        /// It includes pagination and retry logic with delays to handle API rate limits or temporary failures.
        /// </summary>
        /// <param name="topCount">The maximum number of top cryptocurrencies to retrieve, based on market capitalization.</param>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result is an enumerable collection
        /// of <see cref="WatchListEntry"/> objects containing the retrieved cryptocurrency data.
        /// </returns>
        /// <remarks>
        /// Fetched asset details are saved periodically to the configured repository to maintain state
        /// and potentially avoid redundant API calls for known assets.
        /// </remarks>
        public async Task<IEnumerable<WatchListEntry>> GetCoinsData(int topCount)
        {
            List<CoinGeckoAssetDetails> assetDetails = new();// LoadAssetDetails().Result.ToList();
            var s = new CoinGeckoRestClient();
            var w = new List<WatchListEntry>();
            var coinCount = 0;
            for (int i = 1; i <= topCount / 100 + 1; i++)
            {
                var tickerResult = await s.Api.GetMarketsAsync(quoteAsset: "usd", order: "market_cap_desc", page: i, pageSize: 100);
                var coins = tickerResult.Data;
                foreach (var item in coins)
                {
                    var assetsResult = await s.Api.GetAssetDetailsAsync(assetId: item.Id);
                    if (assetsResult.Success == false)
                    {
                        await Task.Delay(30000);
                        assetsResult = await s.Api.GetAssetDetailsAsync(assetId: item.Id);
                        if (assetsResult.Success == false)
                        {
                            await Task.Delay(30000);
                            continue;
                        }
                    }

                    // Check if assetDetails already contains assetResult.data
                    var existingAsset = assetDetails.FirstOrDefault(a => a.Id == assetsResult.Data.Id);
                    if (existingAsset != null)
                    {
                        assetDetails.Remove(existingAsset);
                    }

                    assetDetails.Add(assetsResult.Data);
                    await SaveAssetDetails(assetDetails);
                    List<ExchangeEnum> exchanges = new List<ExchangeEnum>();

                    var exchangeNames = assetsResult.Data.Tickers.Select(x => x.Exchange.Name).Distinct();
                    foreach (ExchangeEnum exchangeEnumValue in Enum.GetValues(typeof(ExchangeEnum)))
                    {
                        string name = exchangeEnumValue.ToString();
                        if (exchangeNames.Contains(name))
                        {
                            exchanges.Add(exchangeEnumValue);
                        }
                    }

                    w.Add(new WatchListEntry
                    {
                        Symbol = item.Symbol,
                        Rank = (int)item.MarketCapRank,
                        Name = item.Name,
                        CoinGeckoId = item.Id,
                        GenesisDate = assetsResult.Data.GenesisDate,
                        Image = new ImageUrls
                        {
                            Large = assetsResult.Data.Image.Large,
                            Small = assetsResult.Data.Image.Small,
                            Thumb = assetsResult.Data.Image.Thumb
                        },
                        AvailableOnExchanges = exchanges,
                        Exchange = exchanges.FirstOrDefault(ExchangeEnum.Binance)
                    });
                    Debug.WriteLine($"{item.MarketCapRank}, {item.Symbol}, {item.Name}, {assetsResult.Data.GenesisDate}");
                    await Task.Delay(30000);
                    coinCount++;
                    if (coinCount >= topCount)
                    {
                        await SaveAssetDetails(assetDetails);
                        return w;
                    }
                }
            }

            return w;
        }

        private async Task SaveAssetDetails(IEnumerable<CoinGeckoAssetDetails> assetDetails)
        {
            var rm = new RepostitoryMessage<IEnumerable<CoinGeckoAssetDetails>> { ActionType = ActionTypeEnum.Save, DataType = DataTypeEnum.WatchList, Data = assetDetails, Params = new Dictionary<string, object> { { "Categorie", "CoingekoAssetDetails" } } };
            _repositoryService.Execute(rm);
        }

        private async Task<List<CoinGeckoAssetDetails>> LoadAssetDetails()
        {
            var rm = new RepostitoryMessage<List<CoinGeckoAssetDetails>> { ActionType = ActionTypeEnum.Load, DataType = DataTypeEnum.WatchList, Params = new Dictionary<string, object> { { "Categorie", "CoingekoAssetDetails" } } };
            var assetDetails = (IEnumerable<CoinGeckoAssetDetails>)_repositoryService.Execute(rm);
            if (assetDetails == null)
            {
                assetDetails = new List<CoinGeckoAssetDetails>();
            }
            return (List < CoinGeckoAssetDetails >) assetDetails;
        }
    }
}
