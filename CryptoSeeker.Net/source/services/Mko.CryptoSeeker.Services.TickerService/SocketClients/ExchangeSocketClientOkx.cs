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
using OKX.Net.Clients;
using System.Globalization;

namespace Mko.CryptoSeeker.Services.TickerService.SocketClients
{
    /// <summary>
    /// Represents a socket client for connecting to the OKX exchange to receive real-time ticker updates.
    /// This class implements the <see cref="IExchangeSocketClient"/> interface, providing a standardized way
    /// to interact with exchange socket streams for ticker data.
    /// </summary>
    public class ExchangeSocketClientOkx: IExchangeSocketClient
    {
        private OKXSocketClient client;
        /// <summary>
        /// Gets the underlying socket client instance specific to OKX.
        /// </summary>
        /// <value>An object representing the OKXSocketClient instance.</value>
        public object SocketClient { get => (object)client; }

        /// <summary>
        /// Gets the enumeration value representing the exchange type.
        /// </summary>
        /// <value>The <see cref="ExchangeEnum"/> value indicating Binance, even though this class is for OKX.
        /// This might be a placeholder or an indication of an intended future change if it should be OKX.</value>
        public ExchangeEnum Exchange => ExchangeEnum.Binance;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExchangeSocketClientOkx"/> class with a specified OKX socket client.
        /// </summary>
        /// <param name="socketClient">The OKXSocketClient instance to be used for connecting to the exchange.</param>
        public ExchangeSocketClientOkx(OKXSocketClient socketClient)
        {
            this.client = socketClient;
        }

        /// <summary>
        /// Subscribes to real-time ticker updates for a specified symbol from the OKX exchange.
        /// Each update received will invoke the provided callback action.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTC-USDT") for which to receive ticker updates.</param>
        /// <param name="callback">An action to be invoked with each new <see cref="IMiniTick"/> received from the socket stream.</param>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result contains a list of <see cref="IMiniTick"/>
        /// objects that have been accumulated so far during the subscription.
        /// </returns>
        public async Task<List<IMiniTick>> GetTickerUpdates(string symbol, Action<IMiniTick> callback)
        {
            List<IMiniTick> tickerUpdates = new List<IMiniTick>();

            var socketResult = await client.UnifiedApi.ExchangeData.SubscribeToTickerUpdatesAsync(symbol, (data) =>
            {
                var miniTick = new MiniTick
                {
                    Symbol = data.Data.Symbol,
                    LastPrice = (decimal)data.Data.LastPrice,
                    OpenPrice = (decimal)data.Data.OpenPrice,
                    HighPrice = (decimal)data.Data.HighPrice,
                    LowPrice = (decimal)data.Data.LowPrice,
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

       
    }
}

