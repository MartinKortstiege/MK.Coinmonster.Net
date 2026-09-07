using Binance.Net.Clients;
using Binance.Net.Interfaces.Clients;
using Bitget.Net.Clients;
using Bitget.Net.Interfaces.Clients;
using Bybit.Net.Clients;
using Bybit.Net.Interfaces.Clients;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel.Enums;
using OKX.Net.Clients;
using OKX.Net.Interfaces.Clients;

namespace Mko.CryptoSeeker.Services.TickerService.SocketClients
{
/// <summary>
/// Represents a collection of socket clients for various cryptocurrency exchanges, providing a unified way to access exchange-specific real-time data streams.
/// This class aggregates different exchange socket client implementations and makes them accessible through a common interface.
/// </summary>
    public class ExchangeSocketClientCollection : IExchangeSocketClientCollection
    {
    /// <summary>
    /// Gets or sets the dictionary of exchange socket clients, mapped by their respective exchange enumeration.
    /// </summary>
    /// <value>
    /// A <see cref="Dictionary{TKey, TValue}"/> where the key is an <see cref="ExchangeEnum"/>
    /// representing the exchange, and the value is an <see cref="IExchangeSocketClient"/> instance
    /// for that exchange.
    /// </value>
        public Dictionary<ExchangeEnum, IExchangeSocketClient> Clients { get; set; }
        Dictionary<ExchangeEnum, IExchangeSocketClient> IExchangeSocketClientCollection.Clients { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

        public ExchangeSocketClientCollection(IBinanceSocketClient binanceSocketClient,  IOKXSocketClient okxSocketClient, IBybitSocketClient bybitSocketClient, IBitgetSocketClient bitgetSocketClient)
        {            
            Clients = new Dictionary<ExchangeEnum, IExchangeSocketClient>
                {
                        {ExchangeEnum.Binance, (IExchangeSocketClient)(new ExchangeSocketClientBinance((BinanceSocketClient)binanceSocketClient)) },
                        {ExchangeEnum.OKX,     (IExchangeSocketClient)(new ExchangeSocketClientOkx((OKXSocketClient)okxSocketClient)) },
                        {ExchangeEnum.Bybit,   (IExchangeSocketClient)(new ExchangeSocketClientBybit((BybitSocketClient)bybitSocketClient)) },
                        {ExchangeEnum.Bitget,  (IExchangeSocketClient)(new ExchangeSocketClientBitget((BitgetSocketClient)bitgetSocketClient)) },
                };
            
        }

    /// <summary>
    /// Retrieves an <see cref="IExchangeSocketClient"/> for the specified cryptocurrency exchange from the collection.
    /// </summary>
    /// <param name="exchange">The <see cref="ExchangeEnum"/> value representing the desired exchange.</param>
    /// <returns>
    /// An instance of <see cref="IExchangeSocketClient"/> corresponding to the specified <paramref name="exchange"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown if no client is found for the specified <paramref name="exchange"/> in the collection.
    /// </exception>
        public IExchangeSocketClient GetClient(ExchangeEnum exchange)
        {
            return Clients.First(x => x.Key == exchange).Value;
        }

       
    }
}

