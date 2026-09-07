using Mko.CryptoSeeker.DomainModel.Enums;
using System.Text.Json.Serialization;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Information about a trades for a balanceAsset.
    /// </summary>
    public class BalanceTradeInfo
    {
        /// <summary>
        /// Gets or sets the timestamp of the first recorded trade for the balance asset.
        /// </summary>
        public DateTime FirstTradeTime { get; set; }

        /// <summary>
        /// Gets or sets the timestamp of the most recent recorded trade for the balance asset.
        /// </summary>
        public DateTime LastTradeTime { get; set; }

        /// <summary>
        /// Gets or sets the average price of all buy trades associated with the balance asset.
        /// </summary>
        public double AVGPriceBuy { get; set; }

        /// <summary>
        /// Gets or sets the total sum of realized profits from exchange operations for the balance asset.
        /// </summary>
        public double ExchangeProfitRealizedSum { get; set; }
    }
}

