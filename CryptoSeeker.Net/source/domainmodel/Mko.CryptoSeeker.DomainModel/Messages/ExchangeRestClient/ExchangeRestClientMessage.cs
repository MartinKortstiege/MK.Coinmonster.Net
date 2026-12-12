using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel.Messages.ExchangeRestClient
{
    /// <summary>
    /// Represents a generic message for encapsulating data and instructions for repository operations.
    /// This class facilitates communication between different layers when performing CRUD-like operations on data.
    /// </summary>
    /// <typeparam name="T">The type of the data payload contained within the message.</typeparam>
    public class ExchangeRestClientResponse<T> : MessageBase
    {
       
        /// <summary>
        /// Gets or sets the actual data payload that is being saved, loaded, or processed by the repository.
        /// The type of this data is determined by the generic type parameter <typeparamref name="T"/>.
        /// </summary>
        public T Data { get; set; }
        
        public bool Success { get; set; }

        public string ErrorMessage { get; set; }



	}
}

