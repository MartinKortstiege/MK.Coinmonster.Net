using CryptoExchange.Net.Objects.Sockets;
using CryptoExchange.Net.Objects;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;

/// <summary>
/// Represents a standardized interface for interacting with real-time market data (sockets) from a cryptocurrency exchange.
/// This interface abstracts common socket operations across different exchanges, providing a unified way to
/// subscribe to and receive market updates.
/// </summary>
namespace Mko.CryptoSeeker.Contracts
{
    public interface IExchangeSocketClient
    {
        /// <summary>
        /// Gets the specific cryptocurrency exchange this client connects to.
        /// </summary>
        /// <value>
        /// An <see cref="ExchangeEnum"/> value indicating the exchange.
        /// </value>
        ExchangeEnum Exchange { get; }

        /// <summary>
        /// Gets the underlying, exchange-specific socket client instance.
        /// This property provides access to the concrete socket client object from the specific exchange's library,
        /// allowing for more advanced or specific operations not covered by this interface.
        /// </summary>
        /// <value>
        /// An object representing the actual socket client provided by the third-party exchange library.
        /// </value>
        object SocketClient { get; }
                    
        /// <summary>
        /// Subscribes to real-time mini-ticker updates for a specified trading symbol.
        /// This method establishes a WebSocket connection (if not already open) and starts receiving
        /// periodic updates for the ticker, which are then processed by the provided callback.
        /// </summary>
        /// <param name="symbol">
        /// The trading pair symbol for which to receive updates (e.g., "BTCUSDT", "ETHBTC").
        /// </param>
        /// <param name="callback">
        /// An <see cref="Action{IMiniTick}"/> delegate that will be invoked each time a new
        /// mini-tick update is received for the specified symbol.
        /// </param>
        /// <returns>
        /// A <see cref="Task{TResult}"/> representing the asynchronous subscription operation.
        /// The task completes when the subscription is successfully established, and its result
        /// is a <see cref="List{IMiniTick}"/> that may contain an initial snapshot of the tickers
        /// or existing ticker data upon successful subscription. Subsequent updates are delivered via the callback.
        /// </returns>
        Task<List<IMiniTick>> GetTickerUpdates(string symbol, Action<IMiniTick> callback);
    }
}
