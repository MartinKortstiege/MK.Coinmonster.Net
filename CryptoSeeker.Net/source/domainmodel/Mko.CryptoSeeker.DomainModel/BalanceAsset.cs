using Mko.CryptoSeeker.DomainModel.Enums;
using System.Text.Json.Serialization;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents the value and status of an asset position on a stock exchange at a specific point in time.
    /// This class provides details on the total, free, and locked balances,
    /// along with pricing information and calculated profit metrics.
    /// </summary>
    public class BalanceAsset
    {
        /// <summary>
        /// Gets or sets the timestamp when this balance information was recorded.
        /// </summary>
        public DateTime Timestamp { get; set; }

        /// <summary>
        /// Exchange the balance belongs to. 
        /// </summary>
        public ExchangeEnum Exchange { get; set; }

        /// <summary>
        /// The symbol the balance is for.
        /// </summary>
        public string Symbol { get; set; }

        /// <summary>
        /// The total balance (asset currency) of the asset.
        /// </summary>
        public double Total { get; set; }

        /// <summary>
        /// The free balance (asset currency) of the asset.
        /// </summary>
        public double Free { get; set; }

        /// <summary>
        /// The locked balance (asset currency) of the asset.
        /// </summary>
        public double Locked { get; set; }

        /// <summary>
        /// Current price (exchange currency) of the asset.
        /// </summary>
        public double CurrentPrice { get; set; }

        /// <summary>
        /// Average buy price (exchange currency) of the asset.
        /// </summary>
        public double AvgBuyPrice { get; set; }

        /// <summary>
        /// Information about a trades for a balanceAsset.
        /// </summary>
        public BalanceTradeInfo TradeInfo { get; set; }

        /// <summary>
        /// The free balance (exchange currency) of the asset. Available for trading.
        /// This is a calculated property based on <see cref="Free"/> and <see cref="CurrentPrice"/>.
        /// </summary>
        [JsonIgnore]
        public double ExchangeFree { get => Free * CurrentPrice; }

        /// <summary>
        /// The locked balance (exchange currency) of the asset. Reserved for open orders.
        /// This is a calculated property based on <see cref="Locked"/> and <see cref="CurrentPrice"/>.
        /// </summary>
        [JsonIgnore]
        public double ExchangeLocked { get => Locked * CurrentPrice; }

        /// <summary>
        /// The total balance (exchange currency) of the asset.
        /// This is a calculated property based on <see cref="Total"/> and <see cref="CurrentPrice"/>.
        /// </summary>
        [JsonIgnore]
        public double ExchangeTotal { get => Total * CurrentPrice; }

        /// <summary>
        /// The unrealized profit in percent based on the current price and average buy price.
        /// Returns 0 if <see cref="AvgBuyPrice"/> is zero or negative to avoid division by zero.
        /// </summary>
        [JsonIgnore]
        public double Profit { get => AvgBuyPrice > 0 ? (CurrentPrice - AvgBuyPrice) / AvgBuyPrice * 100 : 0; }

        /// <summary>
        /// The realized profit in exchange currency.
        /// This value is derived from the <see cref="TradeInfo"/> object.
        /// Returns 0 if <see cref="TradeInfo"/> is null.
        /// </summary>
        [JsonIgnore]
        public double RealizedProfit { get => TradeInfo == null ? 0 : TradeInfo.ExchangeProfitRealizedSum; }

        /// <summary>
        /// The unrealized profit in exchange currency.
        /// Returns 0 if <see cref="AvgBuyPrice"/> is zero.
        /// </summary>
        [JsonIgnore]
        public double ExchangeProfit { get => AvgBuyPrice != 0 ? (CurrentPrice - AvgBuyPrice) * Total : 0; }

        /// <summary>
        /// Gets the trading pair symbol for the asset, typically combined with USDT.
        /// </summary>
        [JsonIgnore]
        public string PriceSymbol { get => $"{this.Symbol}USDT"; }
    }
}

