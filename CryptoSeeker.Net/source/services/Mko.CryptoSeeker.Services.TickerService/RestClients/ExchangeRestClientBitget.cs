using Binance.Net.Objects.Models.Spot;
using Bitget.Net.Clients;
using Bitget.Net.Objects.Models.V2;
using CryptoExchange.Net.Objects;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Messages.ExchangeRestClient;
using Mko.CryptoSeeker.Services.TickerService.Mapper;
using System.Diagnostics;

/// <summary>
/// Provides an implementation of <see cref="IExchangeRestClient"/> specifically for interacting with the Bitget exchange's REST API.
/// This class facilitates fetching account balances, current prices, user trades, and orders from Bitget.
/// </summary>
namespace Mko.CryptoSeeker.Services.TickerService.Clients
{
    public class ExchangeRestClientBitget : IExchangeRestClient
    {


        private BitgetRestClient client;
        /// <summary>
        /// Gets the underlying Bitget REST client instance used for API interactions.
        /// </summary>
        public object RestClient { get => (object)client; }

        /// <summary>
        /// Gets the enumeration value representing the Bitget exchange.
        /// </summary>
        public ExchangeEnum Exchange => ExchangeEnum.Bitget;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExchangeRestClientBitget"/> class.
        /// </summary>
        /// <param name="restClient">The BitgetRestClient instance to be used for API calls.</param>
        public ExchangeRestClientBitget(BitgetRestClient restClient)
        {
            this.client = restClient;
        }

        /// <summary>
        /// Retrieves the current balance of all assets in the user's spot account on Bitget,
        /// including total, free, and locked amounts, along with an estimated current price in USDT.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation. The task result contains
        /// an enumerable collection of <see cref="DomainModel.BalanceAsset"/> objects, each representing
        /// a specific asset's balance and estimated value.</returns>
        public async Task<ExchangeRestClientResponse<IEnumerable<DomainModel.BalanceAsset>>> GetBalancecAsync()
        {
            var response = await client.SpotApi.Account.GetBalancesLiteAsync();
			if (!response.Success)
			{
                return new ExchangeRestClientResponse<IEnumerable<DomainModel.BalanceAsset>>
                {
					Data = null,
					ErrorMessage = response.Error?.Message,
					Success = false
				};
			}
			var priceresponse = await client.SpotApi.ExchangeData.GetTickersAsync();
            var prices = priceresponse.Data;

            var mkoBalances = new List<DomainModel.BalanceAsset>();

            foreach (var balance in response.Data)
            {
                var mkoBalance = new DomainModel.BalanceAsset
                {
                    Symbol = balance.AssetName.Replace("COIN", ""),
                    Exchange = ExchangeEnum.Bitget,
                    Total = (double)balance.Available + (double)balance.Frozen + +(double)balance.Locked,
                    Free = (double)balance.Available,
                    Locked = (double)balance.Frozen,
                    Timestamp = DateTime.UtcNow,
                    //CurrentPrice = (double)(balance.UsdEquity / balance.CashBalance),
                };
                var symbolPair = $"{balance.AssetName.Replace("COIN","")}USDT";
                if (symbolPair == "USDTUSDT")
                {
                    mkoBalance.CurrentPrice = (double)1;
                }
                else if (prices != null && prices.Any(x => x.Symbol == symbolPair || x.Symbol == $"{balance.AssetName}USDT"))
                {
                    mkoBalance.CurrentPrice = (double)prices.Where(x => x.Symbol == symbolPair || x.Symbol == $"{balance.AssetName}USDT").First().ClosePrice;
                }
                mkoBalances.Add(mkoBalance);
            }

            return new ExchangeRestClientResponse<IEnumerable<DomainModel.BalanceAsset>>
			{
				Data = mkoBalances,
				Success = true,
				ErrorMessage = null
			};

		}

        /// <summary>
        /// Retrieves the current last price for a specified trading symbol from Bitget.
        /// </summary>
        /// <param name="symbol">The trading symbol (e.g., "BTCUSDT") for which to get the price.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains
        /// the current last price as a decimal. Returns 0 if no price is found for the symbol.</returns>
        public async Task<decimal> GetPriceAsync(string symbol)
        {
            var response = await client.SpotApiV2.ExchangeData.GetTickersAsync(symbol, default);
            if (response.Data == null)
            {
                Debug.WriteLine($"No price found for {symbol} on exchange {Exchange}");
                return 0;
            }
            return response.Data.First().LastPrice;
        }
        
        /// <summary>
        /// Retrieves historical user trades for a specified trading pair symbol from Bitget.
        /// This method handles pagination to fetch all available trades.
        /// </summary>
        /// <param name="pairSymbol">The trading pair symbol (e.g., "BTCUSDT") for which to retrieve trades.</param>
        /// <param name="startTime">Optional. The start time to filter trades. Trades older than this will not be returned.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains
        /// an enumerable collection of <see cref="DomainModel.Trade"/> objects representing the user's trades.</returns>
        public async Task<IEnumerable<DomainModel.Trade>> GetUserTradesAsync(string pairSymbol, DateTime? startTime = null)
        {
            var trades = new List<DomainModel.Trade>();
            var symbol = pairSymbol.Replace("USDT", "");
            WebCallResult<IEnumerable<BitgetUserTrade>> tradesResult;
            string? idlessThan = default;
            do
            {
                tradesResult = await client.SpotApiV2.Trading.GetUserTradesAsync(pairSymbol, default, default, default,idlessThan, default, default);
                if ( tradesResult?.Data?.Count() == 0) { break; }
                
                trades.AddRange(tradesResult.Data.Select(x => x.MapToCryptoSeekerTrade(symbol, "USDT")));
                idlessThan = tradesResult.Data.Last().TradeId.ToString();
                
            } while (tradesResult.Data.Count() > 0);
            
       

            
            return trades ;
        }

        /// <summary>
        /// Retrieves open orders for the user from Bitget.
        /// Currently, this method fetches all open spot orders without applying the provided filters.
        /// </summary>
        /// <param name="symbol">Optional. The symbol of the orders to retrieve.</param>
        /// <param name="status">Optional. The status of the orders to retrieve (e.g., Open, Filled).</param>
        /// <param name="orderId">Optional. The specific order ID to retrieve.</param>
        /// <param name="startTime">Optional. The start time to filter orders.</param>
        /// <param name="endTime">Optional. The end time to filter orders.</param>
        /// <param name="idLessThan">Optional. Retrieve orders with ID less than this value (for pagination).</param>
        /// <param name="tpslType">Optional. The take profit/stop loss type of the order.</param>
        /// <param name="limit">Optional. The maximum number of orders to retrieve.</param>
        /// <param name="ct">Optional. A cancellation token to observe while waiting for the task to complete.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains
        /// an enumerable collection of <see cref="Mko.CryptoSeeker.DomainModel.Order"/> objects representing the user's orders.</returns>
        public async Task<IEnumerable<Order>> GetOrdersAsync(string? symbol = null, OrderStatusEnum? status = null, string? orderId = null, DateTime? startTime = null, DateTime? endTime = null, string? idLessThan = null, OrderTakeProfitType? tpslType = null, int? limit = null, CancellationToken ct = default)
        {
            IEnumerable<BitgetOrder> bitgetOrders = new List<BitgetOrder>();
            var ordersResult = await client.SpotApiV2.Trading.GetOpenOrdersAsync(default, default, default, default, default, default, default, default);

            if (ordersResult.Data != null)
            {
                bitgetOrders = ordersResult.Data;
            }

            return bitgetOrders.Select(x => x.MapToCryptoSeekerOrder());

            
        }
    }
}

