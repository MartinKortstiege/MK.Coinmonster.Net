using Binance.Net.Clients;
using Binance.Net.Objects.Models.Spot;
using CryptoExchange.Net.Interfaces.CommonClients;
using CryptoExchange.Net.Objects;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Messages.ExchangeRestClient;
using Mko.CryptoSeeker.Services.TickerService.Mapper;
using OKX.Net.Clients;
using OKX.Net.Enums;
using OKX.Net.Interfaces.Clients;
using OKX.Net.Objects.Market;
using OKX.Net.Objects.Trade;
using System.Reflection.Metadata.Ecma335;

/// <summary>
/// Provides an implementation of <see cref="IExchangeRestClient"/> for interacting with the OKX exchange's REST API.
/// This client facilitates fetching account balances, trading pair prices, user trades, and orders.
/// </summary>
namespace Mko.CryptoSeeker.Services.TickerService.Clients
{
    public class ExchangeRestClientOkx : IExchangeRestClient
    {


        private OKXRestClient spotClient;
        /// <summary>
        /// Gets the underlying OKX REST client instance used for API interactions.
        /// </summary>
        /// <value>An object representing the <see cref="OKXRestClient"/>.</value>
        public object RestClient { get => (object)spotClient; }

        /// <summary>
        /// Gets the exchange type associated with this client.
        /// </summary>
        /// <value>An <see cref="ExchangeEnum"/> indicating the OKX exchange.</value>
        public ExchangeEnum Exchange => ExchangeEnum.OKX;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExchangeRestClientOkx"/> class.
        /// </summary>
        /// <param name="spotClient">The <see cref="OKXRestClient"/> instance used for making API requests to OKX.</param>
        public ExchangeRestClientOkx(OKXRestClient spotClient)
        {
            this.spotClient = spotClient;
        }

        /// <summary>
        /// Retrieves the user's account balances from the OKX exchange.
        /// This method queries the Unified API to get detailed account balances and filters for assets with a positive cash balance.
        /// </summary>
        /// <returns>
        /// A <see cref="Task"/> that represents the asynchronous operation. The task result contains
        /// an enumerable collection of <see cref="DomainModel.BalanceAsset"/> objects,
        /// representing the user's balances on OKX.
        /// </returns>
        /// <exception cref="CryptoExchange.Net.Objects.WebCallException">Thrown if the API call encounters an error.</exception>
        public async Task<ExchangeRestClientResponse<IEnumerable<DomainModel.BalanceAsset>>> GetBalancecAsync()
        {
            var response = (await spotClient.UnifiedApi.Account.GetAccountBalanceAsync());
			if (!response.Success)
			{
				return new ExchangeRestClientResponse<IEnumerable<DomainModel.BalanceAsset>>
				{
					Data = null,
					ErrorMessage = response.Error?.Message,
					Success = false
				};
			}
			var balances = response.Data.Details.Where(x => x != null && x.CashBalance > 0);
            var mkoBalances = new List<DomainModel.BalanceAsset>();


            foreach (var balance in balances)
            {
                var mkoBalance = new DomainModel.BalanceAsset
                {
                    Symbol = balance.Asset,
                    Exchange = ExchangeEnum.OKX,
                    Total = (double)balance.CashBalance,
                    Free = (double)balance.AvailableBalance,
                    Locked = (double)balance.FrozenBalance,
                    Timestamp = DateTime.UtcNow,
                    CurrentPrice = (double)(balance.UsdEquity/balance.CashBalance),
                };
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
        /// Retrieves the current price of a specified trading pair from the OKX exchange.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTCUSDT"). The method converts "USDT" suffix to "-USDT" for OKX compatibility.</param>
        /// <returns>
        /// A <see cref="Task"/> that represents the asynchronous operation. The task result contains
        /// the current price of the specified symbol as a <see cref="decimal"/>.
        /// </returns>
        /// <exception cref="CryptoExchange.Net.Objects.WebCallException">Thrown if the API call encounters an error.</exception>
        public async Task<decimal> GetPriceAsync(string symbol)
        {
            var okxSymbol = symbol.Replace("USDT", "-USDT");
            var response = await spotClient.UnifiedApi.ExchangeData.GetTickerAsync(okxSymbol);
            return (decimal)response.Data.LastPrice;
        }

        /// <summary>
        /// Retrieves the user's historical trades for a specified trading pair from the OKX exchange.
        /// This method uses the archived trades API for retrieving historical data.
        /// </summary>
        /// <param name="pairSymbol">The trading pair symbol (e.g., "BTCUSDT"). The method converts "USDT" suffix to "-USDT" for OKX compatibility.</param>
        /// <param name="startTime">Optional. The start time for retrieving trades. Trades executed after this time will be returned.</param>
        /// <returns>
        /// A <see cref="Task"/> that represents the asynchronous operation. The task result contains
        /// an enumerable collection of <see cref="DomainModel.Trade"/> objects,
        /// representing the user's trades for the specified pair. Returns an empty list if no trades are found or an error occurs.
        /// </returns>
        /// <exception cref="CryptoExchange.Net.Objects.WebCallException">Thrown if the API call encounters an error.</exception>
        public async Task<IEnumerable<DomainModel.Trade>> GetUserTradesAsync(string pairSymbol, DateTime? startTime = null)
        {
            var okxSymbol = pairSymbol.Replace("USDT", "-USDT");
            var symbol = pairSymbol.Replace("USDT", "");
            WebCallResult<IEnumerable<OKXTransaction>> tradesResult = null;
            //tradesResult = (await spotClient.UnifiedApi.Trading.GetUserTradesAsync(symbol: okxSymbol, startTime: startTime));
            tradesResult = (await spotClient.UnifiedApi.Trading.GetUserTradesArchiveAsync(InstrumentType.Spot, symbol: okxSymbol, startTime: startTime));
            if (tradesResult.Data != null)
            {
                return tradesResult.Data.Select(x => x.MapToCryptoSeekerTrade(symbol, "USDT"));
            }
            return new List<DomainModel.Trade>() ;
        }

        /// <summary>
        /// Retrieves the user's orders from the OKX exchange.
        /// This method queries orders for a specific symbol and/or from a specific start time.
        /// Note: While the method signature includes various parameters, the current implementation primarily
        /// utilizes <paramref name="symbol"/> and <paramref name="startTime"/> for filtering API calls.
        /// Other parameters (<paramref name="status"/>, <paramref name="orderId"/>, <paramref name="endTime"/>,
        /// <paramref name="idLessThan"/>, <paramref name="tpslType"/>, <paramref name="limit"/>, <paramref name="ct"/>)
        /// are not used in the current API call to OKX.
        /// </summary>
        /// <param name="symbol">Optional. The trading pair symbol (e.g., "BTCUSDT"). If provided, the method converts "USDT" suffix to "" for OKX compatibility.</param>
        /// <param name="status">Optional. The status of the orders to retrieve. (Not used in current implementation).</param>
        /// <param name="orderId">Optional. The specific order ID to retrieve. (Not used in current implementation).</param>
        /// <param name="startTime">Optional. The start time for retrieving orders. Orders executed after this time will be returned.</param>
        /// <param name="endTime">Optional. The end time for retrieving orders. (Not used in current implementation).</param>
        /// <param name="idLessThan">Optional. Retrieve orders with IDs less than this value. (Not used in current implementation).</param>
        /// <param name="tpslType">Optional. Take profit/stop loss type. (Not used in current implementation).</param>
        /// <param name="limit">Optional. The maximum number of orders to retrieve. (Not used in current implementation).</param>
        /// <param name="ct">Optional. A cancellation token to observe while waiting for the task to complete. (Not used in current implementation).</param>
        /// <returns>
        /// A <see cref="Task"/> that represents the asynchronous operation. The task result contains
        /// an enumerable collection of <see cref="DomainModel.Order"/> objects,
        /// representing the user's orders. Returns an empty list if no orders are found or an error occurs.
        /// </returns>
        /// <exception cref="CryptoExchange.Net.Objects.WebCallException">Thrown if the API call encounters an error.</exception>
        public async Task<IEnumerable<Order>> GetOrdersAsync(string? symbol = null, OrderStatusEnum? status = null, string? orderId = null, DateTime? startTime = null, DateTime? endTime = null, string? idLessThan = null, OrderTakeProfitType? tpslType = null, int? limit = null, CancellationToken ct = default)
        {
            string? okxSymbol = null;
            okxSymbol = symbol == null?null: symbol.Replace("USDT", "");
            WebCallResult<IEnumerable<OKXOrder>> orderResult = null;
           
            orderResult = (await spotClient.UnifiedApi.Trading.GetOrdersAsync(InstrumentType.Spot, symbol: okxSymbol, startTime: startTime));
            if (orderResult.Data != null)
            {
                return orderResult.Data.Select(x => x.MapToCryptoSeekerOrder());
            }
            return new List<DomainModel.Order>();
        }
    }
}

