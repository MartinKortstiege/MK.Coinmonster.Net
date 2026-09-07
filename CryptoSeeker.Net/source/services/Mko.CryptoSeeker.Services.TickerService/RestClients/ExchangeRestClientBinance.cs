using Binance.Net.Clients;
using Binance.Net.Interfaces.Clients;
using Binance.Net.Objects.Models.Spot;
using CryptoExchange.Net.Objects;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Messages.ExchangeRestClient;
using Mko.CryptoSeeker.Services.TickerService.Mapper;

namespace Mko.CryptoSeeker.Services.TickerService.Clients
{
    /// <summary>
    /// Implements the <see cref="IExchangeRestClient"/> interface for interacting with the Binance exchange's REST API.
    /// This class provides functionality to retrieve market data, account balances, trade history, and order information.
    /// </summary>
    public class ExchangeRestClientBinance : IExchangeRestClient
    {
        private BinanceRestClient client;
        /// <summary>
        /// Gets the underlying Binance REST client instance.
        /// </summary>
        /// <returns>The BinanceRestClient instance, cast as an object.</returns>
        public object RestClient { get => (object)client; }

        /// <summary>
        /// Gets the exchange type represented by this client.
        /// </summary>
        /// <returns>The <see cref="ExchangeEnum"/> value indicating Binance.</returns>
        public ExchangeEnum Exchange  => ExchangeEnum.Binance;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExchangeRestClientBinance"/> class.
        /// </summary>
        /// <param name="restClient">The BinanceRestClient instance to use for API interactions.</param>
        public ExchangeRestClientBinance(BinanceRestClient restClient)
        {
            this.client = restClient;
        }

        /// <summary>
        /// Retrieves the current price for a specified trading symbol.
        /// </summary>
        /// <param name="symbol">The trading symbol (e.g., "BTCUSDT") for which to retrieve the price.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains the current price of the symbol.</returns>
        public async Task<decimal> GetPriceAsync(string symbol)
        {
            using var client = new BinanceRestClient();
            var result = await this.client.SpotApi.ExchangeData.GetPriceAsync(symbol);
            return result.Data.Price;
        }

        /// <summary>
        /// Retrieves the user's asset balances from the Binance exchange.
        /// Balances with a total amount greater than zero will be included.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation. The task result contains an enumerable collection of <see cref="BalanceAsset"/> objects.</returns>
        public async Task<ExchangeRestClientResponse<IEnumerable<BalanceAsset>>> GetBalancecAsync()
        {
            var spotAccountInfo = (await ((IBinanceRestClient)client).SpotApi.Account.GetAccountInfoAsync());
			if (spotAccountInfo == null || spotAccountInfo.Success == false)
			{
				return new ExchangeRestClientResponse<IEnumerable<BalanceAsset>>
				{
					Data = null,
					Success = false,
					ErrorMessage = spotAccountInfo.Error?.Message
				};
			}
			var balances = spotAccountInfo.Data.Balances.Where(x => x.Total > 1); //.Select(x => new Asset { Amount = x.Total, Symbol = x.Asset }).ToList();

            var symbols = balances.Select(x => $"{x.Asset}USDT").Where(x => x != "USDTUSDT");
            
            var pricesResponse = await client.SpotApi.ExchangeData.GetPricesAsync(symbols);
            var prices = pricesResponse?.Data;
            
            var mkoBalances = new List<DomainModel.BalanceAsset>();
            foreach (BinanceBalance balance in balances.Where(x => x.Total > 0))
            {
                var mkoBalance = new DomainModel.BalanceAsset
                {
                    Symbol = balance.Asset,
                    Exchange = ExchangeEnum.Binance,
                    Total = (double)balance.Total,
                    Free = (double)balance.Available,
                    Locked = (double)balance.Locked,
                    Timestamp = DateTime.UtcNow
                };
                var symbolPair = $"{balance.Asset}USDT";
                if (symbolPair == "USDTUSDT")
                {
                    mkoBalance.CurrentPrice = (double)1;
                }
                else if (prices != null && prices.Any(x => x.Symbol == symbolPair))
                {
                    mkoBalance.CurrentPrice = (double)prices.Where(x => x.Symbol == symbolPair).First().Price;
                }
                mkoBalances.Add(mkoBalance);

            }
           
            return new ExchangeRestClientResponse<IEnumerable<BalanceAsset>>
			{
				Data = mkoBalances,
				Success = true,
				ErrorMessage = string.Empty
			};
		}


        /// <summary>
        /// Retrieves a user's trade history for a specific trading pair from the Binance exchange.
        /// </summary>
        /// <param name="pairSymbol">The trading pair symbol (e.g., "BTCUSDT") for which to retrieve trades.</param>
        /// <param name="startTime">Optional. The start time to fetch trades from. If not specified, recent trades will be returned.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains an enumerable collection of <see cref="Trade"/> objects.</returns>
        public async Task<IEnumerable<Trade>> GetUserTradesAsync(string pairSymbol, DateTime? startTime = null)
        {
            
            var symbol = pairSymbol.Replace("USDT", "");
            WebCallResult<IEnumerable<BinanceTrade>> tradesResult = null;
            tradesResult = await client.SpotApi.Trading.GetUserTradesAsync(pairSymbol, startTime: startTime);
            if (tradesResult.Data != null)
            {
                return tradesResult.Data.Select(x => x.MapToCryptoSeekerTrade(symbol, "USDT"));
            }
            return new List<DomainModel.Trade>() ;
        }

       
        /// <summary>
        /// Retrieves a list of user orders from the Binance exchange, with optional filtering.
        /// </summary>
        /// <param name="symbol">Optional. The trading symbol (e.g., "BTCUSDT") to filter orders by.</param>
        /// <param name="status">Optional. The order status to filter orders by.</param>
        /// <param name="orderId">Optional. A specific order ID to retrieve.</param>
        /// <param name="startTime">Optional. The start time to fetch orders from.</param>
        /// <param name="endTime">Optional. The end time to fetch orders up to.</param>
        /// <param name="idLessThan">Optional. Retrieve orders with ID less than this value.</param>
        /// <param name="tpslType">Optional. The take profit/stop loss type to filter by.</param>
        /// <param name="limit">Optional. The maximum number of orders to retrieve.</param>
        /// <param name="ct">Optional. A cancellation token to observe while waiting for the task to complete.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains an enumerable collection of <see cref="Order"/> objects.</returns>
        public async Task<IEnumerable<Order>> GetOrdersAsync(string? symbol = null, OrderStatusEnum? status = null, string? orderId = null, DateTime? startTime = null, DateTime? endTime = null, string? idLessThan = null, OrderTakeProfitType? tpslType = null, int? limit = null, CancellationToken ct = default)
        {
            IEnumerable<BinanceOrder> binanceOrders = new List<BinanceOrder>();
            var ordersResult = await client.SpotApi.Trading.GetOrdersAsync(symbol: symbol, startTime:startTime);
            if (ordersResult.Data != null)
            {
                binanceOrders = ordersResult.Data;
            }
            
            return binanceOrders.Select(x => x.MapToCryptoSeekerOrder());
        }
    }
}

