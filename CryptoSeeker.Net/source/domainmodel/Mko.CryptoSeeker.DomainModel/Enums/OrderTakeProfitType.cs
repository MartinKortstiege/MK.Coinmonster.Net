 /// <summary>
/// Defines the types of take-profit strategies or order configurations.
/// </summary>
/// <remarks>
/// This enumeration categorizes how a take-profit action is structured,
/// distinguishing between a standalone take-profit order and a combined
/// take-profit/stop-loss order.
/// </remarks>
using CryptoExchange.Net.Attributes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel.Enums
{
    public enum OrderTakeProfitType
    {
        /// <summary>
        /// Represents a standard, standalone take-profit order.
        /// This type typically specifies a price at which to close a position for profit.
        /// </summary>
        Normal = 1,
        /// <summary>
        /// Represents a combined take-profit and stop-loss order.
        /// This type allows defining both a profit target and a loss limit within a single order.
        /// </summary>
        TakeProfitStopLoss = 2
    }
}



