using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Messages.ExchangeRestClient;

/// <summary>
/// Defines the contract for a REST client interacting with a cryptocurrency exchange.
/// This interface provides methods for retrieving various account and market data,
/// such as balances, prices, user trades, and orders.
/// </summary>
namespace Mko.CryptoSeeker.Contracts
{
    public interface IExchangeRestClient
    {
        /// <summary>
        /// Gets the enumeration value representing the specific cryptocurrency exchange
        /// that this client interacts with.
        /// </summary>
        ExchangeEnum Exchange { get; }

        /// <summary>
        /// Gets the underlying REST client object, which might be an instance of a third-party
        /// library's client or a custom implementation. This allows access to specific
        /// client functionalities not covered by this interface.
        /// </summary>
        object RestClient { get; }

        /// <summary>
        /// Asynchronously retrieves the current balance for all assets held by the user on the exchange.
        /// </summary>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result contains
        /// an enumerable collection of <see cref="BalanceAsset"/> objects, each representing
        /// an asset and its current balance.
        /// </returns>
        Task<ExchangeRestClientResponse<IEnumerable<BalanceAsset>>> GetBalancecAsync();

        /// <summary>
        /// Asynchronously retrieves the current market price for a specified trading symbol.
        /// </summary>
        /// <param name="symbol">The trading pair symbol for which to retrieve the price (e.g., "BTCUSDT").</param>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result contains
        /// the current decimal price of the specified symbol.
        /// </returns>
        Task<decimal> GetPriceAsync(string symbol);
        
        /// <summary>
        /// Asynchronously retrieves a list of the user's executed trades for a given symbol.
        /// </summary>
        /// <param name="symbol">The trading pair symbol for which to retrieve trades (e.g., "BTCUSDT").</param>
        /// <param name="startTime">
        /// Optional. The start time from which to retrieve trades. If null, trades from a default
        /// or earliest available time will be fetched.
        /// </param>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result contains
        /// an enumerable collection of <see cref="Trade"/> objects, each representing
        /// a user's executed trade.
        /// </returns>
        Task<IEnumerable<Trade>> GetUserTradesAsync(string symbol, DateTime? startTime = null);


        /// <summary>
        /// Get current open orders
        /// <para><a href="https://www.bitget.com/api-doc/spot/trade/Get-Unfilled-Orders" /></para>
        /// </summary>
        /// <param name="symbol">Filter by symbol</param>
        /// <param name="status">Filter by orderstatus</param>
        /// <param name="orderId">Filter by order id</param>
        /// <param name="startTime">Filter by start time</param>
        /// <param name="endTime">Filter by end time</param>
        /// <param name="idLessThan">Return results before this id</param>
        /// <param name="tpslType">Tpsl type</param>
        /// <param name="limit">Max number of results</param>
        /// <param name="ct">Cancellation token</param>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result contains
        /// an enumerable collection of <see cref="Order"/> objects, each representing
        /// an open order matching the specified criteria.
        /// </returns>
        Task<IEnumerable<Order>> GetOrdersAsync(
            string? symbol = null,
            OrderStatusEnum? status = null,
            string? orderId = null,
            DateTime? startTime = null,
            DateTime? endTime = null,
            string? idLessThan = null,
            OrderTakeProfitType? tpslType = null,
            int? limit = null,
            CancellationToken ct = default);


    }
}
