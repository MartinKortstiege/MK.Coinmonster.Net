using Binance.Net.Clients;
using Binance.Net.Interfaces;
using Binance.Net.Interfaces.Clients;
using Binance.Net.Objects.Models;
using Binance.Net.Objects.Models.Spot;
using Binance.Net.Objects.Models.Spot.Socket;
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
    /// Represents a socket client for interacting with the Binance exchange to retrieve real-time ticker updates.
    /// This class implements the <see cref="IExchangeSocketClient"/> interface for Binance.
    /// </summary>
    public class ExchangeSocketClientBinance: IExchangeSocketClient
    {
        private BinanceSocketClient client;
        /// <summary>
        /// Gets the underlying Binance socket client instance.
        /// </summary>
        public object SocketClient { get => (object)client; }

        /// <summary>
        /// Gets the enumeration value representing the exchange this client interacts with.
        /// </summary>
        public ExchangeEnum Exchange => ExchangeEnum.Binance;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExchangeSocketClientBinance"/> class with a specified Binance socket client.
        /// </summary>
        /// <param name="socketClient">The BinanceSocketClient instance to be used for socket communication.</param>
        public ExchangeSocketClientBinance(BinanceSocketClient socketClient)
        {
            this.client = socketClient;
        }

        /// <summary>
        /// Subscribes to real-time ticker updates for a single specified symbol on Binance.
        /// Each update received from the socket will be transformed into an <see cref="IMiniTick"/> and passed to the provided callback.
        /// </summary>
        /// <param name="symbol">The trading pair symbol for which to receive ticker updates (e.g., "BTCUSDT").</param>
        /// <param name="callback">An action to be invoked with each new <see cref="IMiniTick"/> received.</param>
        /// <returns>
        /// A task that represents the asynchronous operation, returning a list of initial <see cref="IMiniTick"/> objects
        /// captured during the subscription setup. Subsequent updates are delivered via the callback.
        /// </returns>
        public async Task<List<IMiniTick>> GetTickerUpdates(string symbol, Action<IMiniTick> callback)
        {
            List<IMiniTick> tickerUpdates = new List<IMiniTick>();

            var socketResult = await client.SpotApi.ExchangeData.SubscribeToTickerUpdatesAsync(symbol, (data) =>
            {
                var miniTick = new MiniTick
                {
                    Symbol = data.Data.Symbol,
                    LastPrice = data.Data.LastPrice,
                    OpenPrice = data.Data.OpenPrice,
                    HighPrice = data.Data.HighPrice,
                    LowPrice = data.Data.LowPrice,
                    Volume = data.Data.Volume,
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

        /// <summary>
        /// Subscribes to real-time ticker updates for a collection of symbols on Binance.
        /// This method is currently not implemented and will throw a <see cref="NotImplementedException"/>.
        /// </summary>
        /// <param name="symbols">A collection of trading pair symbols for which to receive ticker updates.</param>
        /// <param name="onMessage">An action to be invoked with each new <see cref="IMiniTick"/> received.</param>
        /// <param name="ct">A cancellation token to observe while waiting for the task to complete.</param>
        /// <returns>
        /// A task that represents the asynchronous subscription operation, returning a <see cref="CallResult{T}"/>
        /// containing the <see cref="UpdateSubscription"/> if successful.
        /// </returns>
        /// <exception cref="NotImplementedException">Thrown when this method is called, as it is not yet implemented.</exception>
        public Task<CallResult<UpdateSubscription>> SubscribeToTickerUpdatesAsync(IEnumerable<string> symbols, Action<IMiniTick> onMessage, CancellationToken ct = default)
        {
            throw new NotImplementedException();
        }
    }
}

