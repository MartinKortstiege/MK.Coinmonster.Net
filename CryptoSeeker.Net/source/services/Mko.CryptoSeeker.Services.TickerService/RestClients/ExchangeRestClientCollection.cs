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

namespace Mko.CryptoSeeker.Services.TickerService.Clients
{
    /// <summary>
    /// Provides a centralized collection of REST API clients for various cryptocurrency exchanges.
    /// This class acts as an adapter, wrapping specific exchange client implementations (e.g., Binance.Net, OKX.Net)
    /// into a common <see cref="IExchangeRestClient"/> interface for unified access.
    /// </summary>
    public class ExchangeRestClientCollection : IExchangeRestClientCollection
    {
        /// <summary>
        /// Gets or sets the dictionary containing the exchange REST clients, mapped by their respective exchange enumeration.
        /// </summary>
        /// <value>A dictionary where the key is an <see cref="ExchangeEnum"/> and the value is an <see cref="IExchangeRestClient"/>.</value>
        public Dictionary<ExchangeEnum, IExchangeRestClient> Clients { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="ExchangeRestClientCollection"/> class with specific exchange REST client instances.
        /// The constructor populates the internal collection by wrapping the provided clients into a common interface.
        /// </summary>
        /// <param name="binanceRestClient">The Binance REST client instance to be wrapped and included in the collection.</param>
        /// <param name="okxRestClient">The OKX REST client instance to be wrapped and included in the collection.</param>
        /// <param name="bybitRestClient">The Bybit REST client instance to be wrapped and included in the collection.</param>
        /// <param name="bitgetRestClient">The Bitget REST client instance to be wrapped and included in the collection.</param>
        public ExchangeRestClientCollection(IBinanceRestClient binanceRestClient, IOKXRestClient okxRestClient, IBybitRestClient bybitRestClient, IBitgetRestClient bitgetRestClient)
        {
            Clients = new Dictionary<ExchangeEnum, IExchangeRestClient>
                {
                        {ExchangeEnum.Binance, (IExchangeRestClient)(new ExchangeRestClientBinance((BinanceRestClient)binanceRestClient)) },
                        {ExchangeEnum.OKX, (IExchangeRestClient)(new ExchangeRestClientOkx((OKXRestClient)okxRestClient)) },
                        {ExchangeEnum.Bybit, (IExchangeRestClient)(new ExchangeRestClientByBit((BybitRestClient)bybitRestClient)) },
                        {ExchangeEnum.Bitget, (IExchangeRestClient)(new ExchangeRestClientBitget((BitgetRestClient)bitgetRestClient)) },
                };
            
        }

        /// <summary>
        /// Retrieves an <see cref="IExchangeRestClient"/> instance for the specified cryptocurrency exchange from the collection.
        /// </summary>
        /// <param name="exchange">The <see cref="ExchangeEnum"/> value representing the desired exchange.</param>
        /// <returns>An <see cref="IExchangeRestClient"/> instance corresponding to the specified exchange.</returns>
        /// <exception cref="InvalidOperationException">Thrown if no client for the specified <paramref name="exchange"/> is found in the collection.
        /// This typically indicates an <see cref="ExchangeEnum"/> value that is not initialized in the collection.</exception>
        public IExchangeRestClient GetClient(ExchangeEnum exchange)
        {
            return Clients.First(x => x.Key == exchange).Value;
        }
    }
}

