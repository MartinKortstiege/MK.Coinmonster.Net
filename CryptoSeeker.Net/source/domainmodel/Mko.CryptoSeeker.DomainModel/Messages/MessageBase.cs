using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel.Messages
{
    /// <summary>
    /// Provides a base class for all messages within the Mko.CryptoSeeker domain model.
    /// This class ensures that every message inherently possesses a unique identifier.
    /// </summary>
    public class MessageBase
    {
        Guid Id { get; set; } = Guid.NewGuid();
        
    }
}

