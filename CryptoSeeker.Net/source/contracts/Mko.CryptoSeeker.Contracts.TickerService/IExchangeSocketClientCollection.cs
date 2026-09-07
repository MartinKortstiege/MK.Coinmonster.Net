using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.Contracts
{
    /// <summary>
    /// Represents a contract for a collection of exchange socket clients.
    /// This interface defines the operations for managing and accessing different socket clients
    /// that facilitate communication with various cryptocurrency exchanges.
    /// </summary>
    public interface IExchangeSocketClientCollection
    {
        Dictionary<ExchangeEnum, IExchangeSocketClient> Clients { get; set; }

        IExchangeSocketClient GetClient(ExchangeEnum exchange);
    }
}
