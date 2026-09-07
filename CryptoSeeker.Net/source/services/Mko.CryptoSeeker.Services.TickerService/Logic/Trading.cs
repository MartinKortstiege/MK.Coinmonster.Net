using Mko.CryptoSeeker.DomainModel;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.Services.TickerService.Logic
{
    /// <summary>
    /// Provides static utility methods for performing trading calculations and managing asset states.
    /// This class encapsulates core business logic related to processing trades and calculating financial metrics.
    /// </summary>
    public static class Trading
    {
        /// <summary>
        /// Creates a new asset state based on a previous asset state and a specific trade.
        /// This method updates the asset's amount, current price, average buy price, and realized profit/loss
        /// based on the nature of the trade (buy or sell).
        /// </summary>
        /// <param name="lastAsset">The previous state of the asset before the current trade.</param>
        /// <param name="t">The trade to apply. Can be null, in which case the behavior is undefined for a real trade application.</param>
        /// <returns>A new <see cref="Asset"/> object representing the asset's state after the trade.</returns>
        public static Asset CreateAsset(Asset lastAsset, DomainModel.Trade? t)
        {
            var actAsset = new Asset { Symbol = lastAsset.Symbol, Timestamp = t.TradeTime };
            var baseChangeAmount = t.BaseChangeAmount * (t.IsBuyer ? 1 : -1);
            var exchangeChangeAmount = t.ExchangeChangeAmount * (t.IsBuyer ? 1 : -1);
            var newAmount = lastAsset.Amount + baseChangeAmount;
            actAsset.Amount = newAmount;

            actAsset.CurrentPrice = t.Price;
            if (!t.IsBuyer)
            {
                actAsset.AvgPriceBuy = lastAsset.AvgPriceBuy;
                actAsset.ExchangeBuyAmount = actAsset.Amount * actAsset.AvgPriceBuy;
                actAsset.ExchangeProfitTrade = (Math.Abs(exchangeChangeAmount) - t.ExchangeFee) - (Math.Abs(baseChangeAmount) * lastAsset.AvgPriceBuy);
                actAsset.ExchangeProfitRealizedSum = lastAsset.ExchangeProfitRealizedSum + actAsset.ExchangeProfitTrade;
            }
            else
            {
                actAsset.ExchangeBuyAmount = (lastAsset.ExchangeBuyAmount + exchangeChangeAmount);
                actAsset.AvgPriceBuy = actAsset.ExchangeBuyAmount / newAmount;
                actAsset.ExchangeProfitRealizedSum = lastAsset.ExchangeProfitRealizedSum;
            }

            return actAsset;
        }

        /// <summary>
        /// Calculates the sequence of asset states over a collection of trades, starting from an initial asset state.
        /// The trades are processed in chronological order to accurately reflect the balance evolution.
        /// </summary>
        /// <param name="asset">The initial state of the asset before any trades in the collection are processed.</param>
        /// <param name="trades">A collection of trades to apply to the asset, ordered by trade time internally.</param>
        /// <param name="currentPrice">The current market price of the asset, applied to the final asset state in the sequence.</param>
        /// <returns>An enumerable collection of <see cref="Asset"/> objects, representing the asset's state after each trade,
        /// including the initial state and the final state with the current price applied.</returns>
        /// <exception cref="System.Exception">Catches and suppresses any exceptions that occur during the processing of trades.
        /// While exceptions are caught, they are not re-thrown, potentially masking issues.</exception>
        public static IEnumerable<Asset> CalulateBalanceByTrades(Asset asset, IEnumerable<DomainModel.Trade> trades, decimal currentPrice)
        {
            var assets = new List<Asset> { asset };
            if (asset.Amount > 0)
            {
                assets.Add(asset);
            }
            var lastAsset = asset;

            try
            {
                foreach (var t in trades.OrderBy(x => x.TradeTime))
                {
                    Asset actAsset = CreateAsset(lastAsset, t);
                    assets.Add(actAsset);
                    lastAsset = actAsset;

                }
                lastAsset.CurrentPrice = currentPrice;


            }
            catch (Exception ex)
            {

            }
            return assets;
        }

        /// <summary>
        /// Creates a new <see cref="DomainModel.Trade"/> object with specified details.
        /// This method populates a new Trade instance with common fields and calculates
        /// the exchange change amount and a simplified fee based on the provided parameters.
        /// </summary>
        /// <param name="no">An integer used to generate unique IDs for the trade and order.</param>
        /// <param name="symbol">The trading pair symbol (e.g., "BTCUSDT").</param>
        /// <param name="exCurrency">The exchange currency (e.g., "USDT").</param>
        /// <param name="feeAsset">The asset in which the fee was paid (e.g., "BNB", "BTC").</param>
        /// <param name="quantity">The quantity of the base asset traded.</param>
        /// <param name="price">The price at which the trade occurred.</param>
        /// <param name="timestamp">The exact time the trade occurred.</param>
        /// <param name="isBuyer">A boolean indicating if the trade was a buy (true) or a sell (false) from the perspective of the account holder.</param>
        /// <returns>A new instance of <see cref="DomainModel.Trade"/> populated with the provided data and calculated fields.</returns>
        public static Trade CreateTrade(int no, string symbol, string exCurrency, string feeAsset, double quantity, double price, DateTime timestamp, bool isBuyer)
        {
            Debug.WriteLine($"{timestamp}\t{isBuyer}\t{price}\t{quantity}");
            return new DomainModel.Trade
            {
                Exchange = DomainModel.Enums.ExchangeEnum.Binance,
                Id = (no + 1000000).ToString(),
                OrderId = (no + 1000000).ToString(),
                Price = (decimal)price,
                Quantity = (decimal)quantity,
                ExchangeChangeAmount = (decimal)(price * quantity),
                TradeTime = timestamp,
                IsBuyer = isBuyer,
                Symbol = symbol.ToUpper(),
                FeeCurrency = feeAsset.ToUpper(),
                Fee = (decimal)(symbol.ToUpper() == feeAsset.ToUpper() ? quantity * 0.001 : price * quantity * 0.001),
                ExchangeCurrency = exCurrency.ToUpper(),
                BaseCurrency = symbol.ToUpper(),
            };
        }


    }
}

