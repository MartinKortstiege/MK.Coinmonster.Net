using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel.Messages.Repository
{
    /// <summary>
    /// Defines the type of action to be performed when interacting with a data repository.
    /// </summary>
    public enum ActionTypeEnum
    {
        /// <summary>
        /// Indicates that data should be saved or persisted to the repository.
        /// </summary>
        Save,
        /// <summary>
        /// Indicates that data should be loaded or retrieved from the repository.
        /// </summary>
        Load,
    }
    /// <summary>
    /// Specifies the various types of data entities that can be handled by repository messages.
    /// </summary>
    public enum DataTypeEnum
    {
        /// <summary>
        /// Represents application configuration settings.
        /// </summary>
        AppConfiguration,
        /// <summary>
        /// Represents financial candle data (e.g., OHLCV).
        /// </summary>
        Candle,
        /// <summary>
        /// Represents a trading order.
        /// </summary>
        Order,
        /// <summary>
        /// Represents a completed trade.
        /// </summary>
        Trade,
        /// <summary>
        /// Represents a list of monitored items or instruments.
        /// </summary>
        WatchList, 
        /// <summary>
        /// Represents financial balance information.
        /// </summary>
        Balance,
    }

    /// <summary>
    /// Represents a generic message for encapsulating data and instructions for repository operations.
    /// This class facilitates communication between different layers when performing CRUD-like operations on data.
    /// </summary>
    /// <typeparam name="T">The type of the data payload contained within the message.</typeparam>
    public class RepostitoryMessage<T> : MessageBase
    {
       
        /// <summary>
        /// Gets or sets the actual data payload that is being saved, loaded, or processed by the repository.
        /// The type of this data is determined by the generic type parameter <typeparamref name="T"/>.
        /// </summary>
        public T Data { get; set; }
        /// <summary>
        /// Gets or sets the type of action to be performed on the <see cref="Data"/> payload within the repository.
        /// </summary>
        public ActionTypeEnum ActionType { get; set; }
        /// <summary>
        /// Gets or sets the specific type of data that the message is carrying,
        /// allowing for categorization and specialized handling of the <see cref="Data"/> payload.
        /// </summary>
        public DataTypeEnum DataType { get; set; }
        /// <summary>
        /// Gets or sets a dictionary of additional parameters that might be required
        /// for the repository operation (e.g., query filters, sorting options, pagination details).
        /// Keys are string identifiers, and values are objects representing the parameter values.
        /// </summary>
        public Dictionary<string, object> Params { get; set; }
    }
}

