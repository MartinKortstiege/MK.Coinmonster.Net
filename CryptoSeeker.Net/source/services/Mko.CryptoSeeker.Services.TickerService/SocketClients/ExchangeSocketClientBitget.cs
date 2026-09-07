using Bitget.Net.Clients;
using Bitget.Net.Interfaces.Clients;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.Objects.Sockets;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;

/// <summary>
/// Provides a client implementation for interacting with Bitget's real-time market data via WebSockets,
/// acting as an adapter for the <see cref="IExchangeSocketClient"/> interface.
/// This class enables subscribing to ticker updates for cryptocurrency trading pairs.
/// </summary>
namespace Mko.CryptoSeeker.Services.TickerService.SocketClients
{
    public class ExchangeSocketClientBitget : IExchangeSocketClient
    {
        private BitgetSocketClient client;
        /// <summary>
        /// Gets the underlying raw Bitget socket client instance.
        /// </summary>
        /// <value>An object representing the <see cref="BitgetSocketClient"/> instance.</value>
        public object SocketClient { get => (object)client; }

        /// <summary>
        /// Gets the identifier for the cryptocurrency exchange this client interacts with.
        /// </summary>
        /// <value>An <see cref="ExchangeEnum"/> value representing the exchange.</value>
        public ExchangeEnum Exchange => ExchangeEnum.Binance;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExchangeSocketClientBitget"/> class with a specified Bitget socket client.
        /// </summary>
        /// <param name="socketClient">The <see cref="BitgetSocketClient"/> instance to be wrapped by this adapter.</param>
        public ExchangeSocketClientBitget(BitgetSocketClient socketClient)
        {
            this.client = socketClient;
        }

        /// <summary>
        /// Subscribes to real-time mini-ticker updates for a specified trading pair.
        /// Each received update is processed by the provided callback action.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTCUSDT") for which to receive ticker updates.</param>
        /// <param name="callback">An <see cref="Action{T}"/> to be invoked with each new <see cref="IMiniTick"/> update received from the socket.</param>
        /// <returns>
        /// A <see cref="Task{TResult}"/> that, upon completion, provides a reference to a <see cref="List{T}"/> of <see cref="IMiniTick"/>.
        /// This list will be continuously populated with received ticker information as long as the socket connection remains active.
        /// The primary mechanism for receiving ongoing updates is the <paramref name="callback"/> action.
        /// </returns>
        /// <remarks>
        /// The <see cref="List{T}"/> returned by this method will be modified asynchronously as new data arrives.
        /// Ensure proper synchronization if accessing the list from multiple threads.
        /// No specific exceptions are thrown by this method; instead, the success of the subscription
        /// is indicated internally, which would typically require checking the underlying socket result.
        /// </remarks>
        public async Task<List<IMiniTick>> GetTickerUpdates(string symbol, Action<IMiniTick> callback)
        {
            List<IMiniTick> tickerUpdates = new List<IMiniTick>();

            var socketResult = await client.SpotApi.SubscribeToTickerUpdatesAsync(symbol, (data) =>
            {
                var miniTick = new MiniTick
                {
                    Symbol = data.Data.Symbol,
                    LastPrice = data.Data.LastPrice,
                    OpenPrice = data.Data.LowPrice24h,
                    HighPrice = data.Data.HighPrice24h,
                    LowPrice = data.Data.LowPrice24h,
                    Volume = data.Data.BaseVolume,
                    QuoteVolume = data.Data.QuoteVolume
                };

                tickerUpdates.Add(miniTick);
                callback(miniTick);
            });

            if (!socketResult.Success)
            {
                // Handle error
            }

            return tickerUpdates;
        }

        
    }
}

