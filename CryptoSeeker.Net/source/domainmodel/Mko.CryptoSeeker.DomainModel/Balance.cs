namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents the overall value of all asset positions across all exchanges, denominated in the exchange currency.
    /// This class provides a snapshot of an account's financial standing at a specific point in time.
    /// </summary>
    public class Balance
    {
        /// <summary>
        /// Gets or sets the specific point in time when this balance snapshot was recorded.
        /// </summary>
        public DateTime Timestamp { get; set; }

        /// <summary>
        /// Gets a list of individual asset balances that comprise this total balance.
        /// Each <see cref="BalanceAsset"/> represents a position on a specific exchange.
        /// </summary>
        public List<BalanceAsset> BalanceAssets { get; private set; }

        /// <summary>
        /// Gets the total amount of free (available) balance across all positions and exchanges, denominated in the exchange currency.
        /// </summary>
        public double ExchangeFree { get; private set; }

        /// <summary>
        /// Gets the total amount of locked (unavailable, e.g., in orders) balance across all positions and exchanges, denominated in the exchange currency.
        /// </summary>
        public double ExchangeLocked { get; private set; }

        /// <summary>
        /// Gets the total aggregated balance (free + locked) across all positions and exchanges, denominated in the exchange currency.
        /// </summary>
        public double ExchangeTotal { get; private set; }

        /// <summary>
        /// Gets the primary currency used for aggregation and denomination of this balance (e.g., "USD", "BTC").
        /// </summary>
        public string ExchangeCurrency { get; private set; }

        /// <summary>
        /// Gets the calculated profit or loss as a percentage of the total exchange balance.
        /// This is derived from <see cref="ExchangeProfit"/> relative to <see cref="ExchangeTotal"/>.
        /// </summary>
        /// <value>The profit or loss expressed as a percentage. Returns 0 if <see cref="ExchangeTotal"/> is 0.</value>
        public double Profit { get => ExchangeTotal !=0? ExchangeProfit / ExchangeTotal * 100:0; }

        /// <summary>
        /// Gets the total aggregated profit or loss across all individual <see cref="BalanceAsset"/> entries, denominated in the exchange currency.
        /// </summary>
        /// <value>The sum of <see cref="BalanceAsset.ExchangeProfit"/> for all assets.</value>
        public double ExchangeProfit { get => BalanceAssets.Sum(x => x.ExchangeProfit); }


        /// <summary>
        /// Initializes a new instance of the <see cref="Balance"/> class with the specified details.
        /// This constructor calculates aggregated free, locked, and total balances based on the provided asset list.
        /// </summary>
        /// <param name="timestamp">The exact date and time when this balance snapshot was taken.</param>
        /// <param name="exchangeCurrency">The primary currency in which this balance is denominated (e.g., "USD", "EUR").</param>
        /// <param name="balanceAssets">A collection of individual <see cref="BalanceAsset"/> objects representing positions on various exchanges at the given timestamp.</param>
        public Balance(DateTime timestamp, string exchangeCurrency, List<BalanceAsset> balanceAssets)
        {
            Timestamp = timestamp;
            ExchangeCurrency = exchangeCurrency;
            BalanceAssets = balanceAssets;
            ExchangeFree = balanceAssets.Sum(x => x.ExchangeFree);
            ExchangeLocked = balanceAssets.Sum(x => x.ExchangeLocked);
            ExchangeTotal = balanceAssets.Sum(x => x.ExchangeTotal);
        }

        /// <summary>
        /// Gets the total aggregated balance excluding specific, predefined symbols from the calculation.
        /// This provides a view of the balance without the influence of certain assets.
        /// </summary>
        /// <value>The sum of <see cref="BalanceAsset.ExchangeTotal"/> for all assets, excluding those with symbols in the predefined exclusion list.</value>
        public double CleanedExchangeTotal
        {
            get
            {
                List<string> excludeSymbols = new List<string> { "AUCTION", "BEAMX", "BTC", "SUI", "THETA", "RNDR" };
                return BalanceAssets.Where(x => !excludeSymbols.Contains(x.Symbol)).Sum(x => x.ExchangeTotal);
            }
        }
    }
}

