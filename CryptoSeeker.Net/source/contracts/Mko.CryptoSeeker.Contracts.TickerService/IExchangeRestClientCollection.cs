using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel.Enums;

/// <summary>
/// Defines a contract for a collection or registry of REST clients for various cryptocurrency exchanges.
/// This interface provides mechanisms to manage and retrieve exchange-specific client instances.
/// </summary>
namespace Mko.CryptoSeeker.Contracts
{
    public interface IExchangeRestClientCollection
    {
        /// <summary>
        /// Gets or sets a dictionary containing all registered exchange REST clients.
        /// Each client is mapped to its corresponding <see cref="ExchangeEnum"/> identifier.
        /// </summary>
        /// <value>A dictionary where the key is an <see cref="ExchangeEnum"/> and the value is the associated <see cref="IExchangeRestClient"/>.</value>
        Dictionary<ExchangeEnum, IExchangeRestClient> Clients { get; set; }

        /// <summary>
        /// Retrieves a specific REST client for the specified cryptocurrency exchange.
        /// </summary>
        /// <param name="exchange">The <see cref="ExchangeEnum"/> identifier of the exchange for which to retrieve the client.</param>
        /// <returns>An instance of <see cref="IExchangeRestClient"/> corresponding to the specified exchange.</returns>
        /// <exception cref="KeyNotFoundException">Thrown if no client is registered for the specified <paramref name="exchange"/>.</exception>
        IExchangeRestClient GetClient(ExchangeEnum exchange);
    }
}
