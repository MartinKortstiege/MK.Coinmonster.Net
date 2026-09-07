using Binance.Net.Clients;
using Binance.Net.Interfaces;
using Binance.Net.Interfaces.Clients;
using Binance.Net.Objects.Models;
using Binance.Net.Objects.Models.Spot;
using Binance.Net.Objects.Models.Spot.Socket;
using Bybit.Net.Clients;
using CryptoExchange.Net;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.Objects.Sockets;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Services.TickerService.Mapper;
using System.Globalization;

namespace Mko.CryptoSeeker.Services.TickerService.SocketClients
{
    /// <summary>
    /// Implements the <see cref="IExchangeSocketClient"/> interface for interacting with the Bybit exchange's real-time data streams.
    /// This client provides functionality to subscribe to and receive ticker updates for various trading pairs.
    /// </summary>
    public class ExchangeSocketClientBybit: IExchangeSocketClient
    {
        private BybitSocketClient client;
        /// <summary>
        /// Gets the underlying Bybit socket client instance.
        /// </summary>
        public object SocketClient { get => (object)client; }

        /// <summary>
        /// Gets the enumeration value representing the exchange this client interacts with.
        /// </summary>
        /// <remarks>
        /// Note: The current implementation returns <see cref="ExchangeEnum.Binance"/>.
        /// </remarks>
        public ExchangeEnum Exchange => ExchangeEnum.Binance;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExchangeSocketClientBybit"/> class with a specified Bybit socket client.
        /// </summary>
        /// <param name="socketClient">The <see cref="BybitSocketClient"/> instance to be used for socket communication.</param>
        public ExchangeSocketClientBybit(BybitSocketClient socketClient)
        {
            this.client = socketClient;
        }

        /// <summary>
        /// Subscribes to real-time ticker updates for a specific trading symbol on Bybit.
        /// Updates received will be added to an internal list and passed to the provided callback.
        /// </summary>
        /// <param name="symbol">The trading symbol (e.g., "BTCUSDT") for which to receive ticker updates.</param>
        /// <param name="callback">An action to be invoked with each new <see cref="IMiniTick"/> received from the socket.</param>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result is a <see cref="List{T}"/> of <see cref="IMiniTick"/>
        /// containing any updates received immediately after subscription is confirmed, up to the point the method returns.
        /// Subsequent updates are delivered via the <paramref name="callback"/>.
        /// </returns>
        public async Task<List<IMiniTick>> GetTickerUpdates(string symbol, Action<IMiniTick> callback)
        {
            List<IMiniTick> tickerUpdates = new List<IMiniTick>();

            var socketResult = await client.V5SpotApi.SubscribeToTickerUpdatesAsync(symbol, (data) =>
            {
                var miniTick = new MiniTick
                {
                    Symbol = data.Data.Symbol,
                    LastPrice = data.Data.LastPrice,
                    OpenPrice = data.Data.PreviousPrice24h,
                    HighPrice = data.Data.HighPrice24h,
                    LowPrice = data.Data.LowPrice24h,
                    Volume = data.Data.Volume24h,
                    QuoteVolume = data.Data.Volume24h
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

        /// <summary>
        /// Subscribes to real-time ticker updates for a collection of trading symbols on Bybit.
        /// </summary>
        /// <param name="symbols">A collection of trading symbols (e.g., "BTCUSDT", "ETHUSDT") for which to receive ticker updates.</param>
        /// <param name="onMessage">An action to be invoked with each new <see cref="IMiniTick"/> received from the socket.</param>
        /// <param name="ct">A <see cref="CancellationToken"/> to observe while waiting for the task to complete.</param>
        /// <returns>
        /// A <see cref="Task{TResult}"/> representing the asynchronous operation, with a <see cref="CallResult{T}"/> containing the <see cref="UpdateSubscription"/>.
        /// </returns>
        /// <exception cref="NotImplementedException">This method is not yet implemented and will always throw this exception.</exception>
        public Task<CallResult<UpdateSubscription>> SubscribeToTickerUpdatesAsync(IEnumerable<string> symbols, Action<IMiniTick> onMessage, CancellationToken ct = default)
        {
            throw new NotImplementedException();
        }
    }
}

