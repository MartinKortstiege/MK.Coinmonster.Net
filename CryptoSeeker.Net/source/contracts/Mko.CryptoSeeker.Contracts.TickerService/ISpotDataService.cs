using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;

/// <summary>
/// Defines a contract for retrieving real-time and historical spot market data from various exchanges.
/// </summary>
namespace Mko.CryptoSeeker.Contracts
{
    public interface ISpotDataService
    {
        /// <summary>
        /// Asynchronously retrieves a single balance for the current account.
        /// </summary>
        /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation, which upon completion returns a <see cref="Balance"/> object.</returns>
        Task<Balance> GetBalancecAsync();

        /// <summary>
        /// Asynchronously retrieves a collection of balances for the current account across various assets.
        /// </summary>
        /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation, which upon completion returns an <see cref="IEnumerable{T}"/> of <see cref="DomainModel.Balance"/> objects.</returns>
        Task<IEnumerable<DomainModel.Balance>> GetBalancecsAsync();
                
        /// <summary>
        /// Asynchronously retrieves a collection of historical trades for a specified trading symbol.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTC/USDT").</param>
        /// <param name="startTime">Optional. The starting time from which to retrieve trades. If null, a default recent period or open trades might be retrieved.</param>
        /// <param name="exchange">Optional. The exchange from which to retrieve the trades. If <see cref="ExchangeEnum.None"/>, a default or all configured exchanges may be used.</param>
        /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation, which upon completion returns an <see cref="IEnumerable{T}"/> of <see cref="DomainModel.Trade"/> objects.</returns>
        Task<IEnumerable<DomainModel.Trade>> GetTradesAsync(string symbol, DateTime? startTime = null, ExchangeEnum exchange = ExchangeEnum.None );

        /// <summary>
        /// Asynchronously retrieves the current spot price for a specified trading symbol on a given exchange.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTC/USDT").</param>
        /// <param name="exchange">The exchange from which to retrieve the price.</param>
        /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation, which upon completion returns the current price as a <see cref="decimal"/>.</returns>
        Task<decimal> GetPriceAsync(string symbol, ExchangeEnum exchange);

        /// <summary>
        /// Asynchronously retrieves a collection of historical or open orders for a specified trading symbol.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTC/USDT").</param>
        /// <param name="startTime">Optional. The starting time from which to retrieve orders. If null, recent or open orders might be retrieved.</param>
        /// <param name="exchange">Optional. The exchange from which to retrieve the orders. If <see cref="ExchangeEnum.None"/>, a default or all configured exchanges may be used.</param>
        /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation, which upon completion returns an <see cref="IEnumerable{T}"/> of <see cref="Order"/> objects.</returns>
        Task<IEnumerable<Order>> GetOrdersAsync(string symbol, DateTime? startTime = null, ExchangeEnum exchange = ExchangeEnum.None);

        /// <summary>
        /// Subscribes to real-time ticker updates for a specified trading symbol.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTC/USDT").</param>
        /// <param name="callback">An <see cref="Action{T}"/> to be invoked with each new <see cref="IMiniTick"/> update.</param>
        /// <param name="exchange">Optional. The exchange for which to subscribe to updates. If <see cref="ExchangeEnum.None"/>, a default exchange may be used.</param>
        /// <returns>A <see cref="Task{TResult}"/> representing the asynchronous operation, which upon successful subscription returns an <see cref="IDisposable"/> handle - dispose it to unsubscribe (e.g. when the caller switches symbols or is torn down).</returns>
        Task<IDisposable> SubscribeTickerUpdates(string symbol, Action<IMiniTick> callback, ExchangeEnum exchange = ExchangeEnum.None);

        
    }
}
