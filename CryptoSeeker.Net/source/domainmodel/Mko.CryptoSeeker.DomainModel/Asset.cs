using System.Text.Json.Serialization;

/// <summary>
/// Represents a crypto asset with various financial metrics and trading-related properties.
/// This class holds data pertinent to the asset's current state, acquisition, sale, and profitability calculations.
/// </summary>
namespace Mko.CryptoSeeker.DomainModel
{
    public class Asset
    {
        /// <summary>
        /// Gets or sets the unique symbol of the asset (e.g., "BTC", "ETH").
        /// </summary>
        public string Symbol { get; set; }
        /// <summary>
        /// Gets or sets the current quantity or amount of the asset held.
        /// </summary>
        public decimal Amount { get; set; }
        /// <summary>
        /// Gets or sets the average price at which the asset was acquired (bought).
        /// </summary>
        public decimal AvgPriceBuy { get; set; }
        /// <summary>
        /// Gets the calculated Break-Even Point (BEP) sell price for the asset.
        /// This represents the price at which the asset needs to be sold to cover all acquisition costs and fees,
        /// including a small buffer for potential exchange fees (0.1% assumed in the calculation).
        /// </summary>
        public decimal SellPriceBep { get => (ExchangeBuyAmount - ExchangeProfitRealizedSum) * (decimal).999 / Amount; }

        /// <summary>
        /// Gets or sets the total quantity or amount of the asset that has been sold.
        /// </summary>
        public decimal AmountSold { get; set; }
        /// <summary>
        /// Gets or sets the total quantity or amount of the asset that has been bought.
        /// </summary>
        public decimal AmountBuy { get; set; }
        /// <summary>
        /// Gets or sets the average price at which the asset was sold.
        /// </summary>
        public decimal AvgPriceSold { get; set; }

        /// <summary>
        /// Gets or sets the total exchange fees incurred for transactions related to this asset.
        /// </summary>
        public decimal ExchangeFee { get; set; }

        /// <summary>
        /// Gets or sets the timestamp associated with the last update or relevant event for this asset's data.
        /// </summary>
        public DateTime Timestamp { get; set; }

        /// <summary>
        /// Gets or sets the current market price of the asset.
        /// </summary>
        public decimal CurrentPrice { get; set; }

        /// <summary>
        /// Gets the total current value of the asset in the exchange's base currency (e.g., USDT).
        /// This is calculated as the product of the <see cref="Amount"/> and <see cref="CurrentPrice"/>.
        /// </summary>
        [JsonIgnore]
        public decimal ExchangeAmount { get => Amount * CurrentPrice; }

        /// <summary>
        /// Gets or sets the total amount spent to acquire the asset, denominated in the exchange's base currency.
        /// </summary>
        [JsonIgnore]
        public decimal ExchangeBuyAmount { get; set; }

        /// <summary>
        /// Gets the unrealized profit or loss (open profit) for the current holdings of the asset.
        /// This is calculated based on the <see cref="Amount"/> held and the difference between <see cref="CurrentPrice"/> and <see cref="AvgPriceBuy"/>.
        /// </summary>
        [JsonIgnore]
        public decimal ExchangeProfitOpen { get => Amount * (CurrentPrice - AvgPriceBuy); }
        /// <summary>
        /// Gets the total combined realized and unrealized profit or loss (Gewinn und Verlust / Profit and Loss) for the asset.
        /// This includes both the <see cref="ExchangeProfitRealizedSum"/> and the <see cref="ExchangeProfitOpen"/>.
        /// </summary>
        [JsonIgnore]
        public decimal ExchangeGuV { get => ExchangeProfitRealizedSum + ExchangeProfitOpen; }

        /// <summary>
        /// Gets or sets the sum of all realized profits or losses from past trades of this asset.
        /// </summary>
        public decimal ExchangeProfitRealizedSum { get; set; }

        /// <summary>
        /// Gets or sets the profit or loss from a specific trade involving this asset.
        /// </summary>
        public decimal ExchangeProfitTrade { get; set; }


        /// <summary>
        /// Gets a composite string representing the trading pair for the asset, typically with USDT as the quote currency.
        /// For example, if <see cref="Symbol"/> is "BTC", this property would return "BTCUSDT".
        /// </summary>
        [JsonIgnore]
        public string PriceSymbol { get => $"{this.Symbol}USDT"; }



    }
}

