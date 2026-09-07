using Binance.Net.Objects.Models.Spot;
using Bitget.Net.Objects.Models.V2;
using Bybit.Net.Objects.Models.V5;
using OKX.Net.Enums;
using OKX.Net.Objects.Trade;

namespace Mko.CryptoSeeker.Services.TickerService.Mapper
{
    /// <summary>
    /// Provides static methods for mapping various exchange-specific trade data models to the common
    /// DomainModel.Trade format used by CryptoSeeker.
    /// </summary>
	public static class TradeMapper
    {
        /// <summary>
        /// Maps a Binance trade object to the CryptoSeeker DomainModel.Trade format.
        /// </summary>
        /// <param name="trade">The BinanceTrade object representing a trade from Binance.</param>
        /// <param name="baseCurrency">The base currency symbol of the trading pair (e.g., BTC in BTC/USDT).</param>
        /// <param name="exchangeCurrency">The quote or exchange currency symbol of the trading pair (e.g., USDT in BTC/USDT).</param>
        /// <returns>A DomainModel.Trade object populated with data from the BinanceTrade.</returns>
        public static DomainModel.Trade MapToCryptoSeekerTrade(this BinanceTrade trade, string baseCurrency, string exchangeCurrency)
        {
            return new DomainModel.Trade
            {
                Exchange = DomainModel.Enums.ExchangeEnum.Binance,
                Id = trade.Id.ToString(),
                OrderId = trade.OrderId.ToString(),
                Price = trade.Price,
                Quantity = trade.Quantity,
                ExchangeChangeAmount = trade.Price * trade.Quantity,
                TradeTime = trade.Timestamp,
                IsBuyer = trade.IsBuyer,
                //IsMaker = trade.IsMaker,
                Symbol = trade.Symbol.ToUpper(),
                FeeCurrency = trade.FeeAsset.ToUpper(),
                Fee = Math.Abs(trade.Fee),
                ExchangeCurrency = exchangeCurrency.ToUpper(),
                BaseCurrency = baseCurrency.ToUpper(),
            };
        }

        /// <summary>
        /// Maps an OKX transaction object to the CryptoSeeker DomainModel.Trade format.
        /// </summary>
        /// <param name="trade">The OKXTransaction object representing a transaction from OKX.</param>
        /// <param name="baseCurrency">The base currency symbol of the trading pair (e.g., BTC in BTC/USDT).</param>
        /// <param name="exchangeCurrency">The quote or exchange currency symbol of the trading pair (e.g., USDT in BTC/USDT).</param>
        /// <returns>A DomainModel.Trade object populated with data from the OKXTransaction.</returns>
        public static DomainModel.Trade MapToCryptoSeekerTrade(this OKXTransaction trade, string baseCurrency, string exchangeCurrency)
        {
            return new DomainModel.Trade
            {
                Exchange = DomainModel.Enums.ExchangeEnum.OKX,
                Id = trade.TradeId.ToString(),
                OrderId = trade.OrderId.ToString(),
                Price = (decimal)trade.FillPrice,
                Quantity = (decimal)trade.QuantityFilled,
                ExchangeChangeAmount = (decimal)(trade.FillPrice * trade.QuantityFilled),
                TradeTime = trade.Time,
                IsBuyer = trade.OrderSide == OrderSide.Buy,
                //IsMaker = trade.ma,
                Symbol = trade.Symbol.Replace("-", "").ToUpper(),
                FeeCurrency = trade.FeeAsset,
                Fee = Math.Abs((decimal)trade.Fee),
                ExchangeCurrency = exchangeCurrency.ToUpper(),
                BaseCurrency = baseCurrency.ToUpper(),
            };
        }

        /// <summary>
        /// Maps a Bybit user trade object to the CryptoSeeker DomainModel.Trade format.
        /// </summary>
        /// <param name="trade">The BybitUserTrade object representing a user trade from Bybit.</param>
        /// <param name="baseCurrency">The base currency symbol of the trading pair (e.g., BTC in BTC/USDT).</param>
        /// <param name="exchangeCurrency">The quote or exchange currency symbol of the trading pair (e.g., USDT in BTC/USDT).</param>
        /// <returns>A DomainModel.Trade object populated with data from the BybitUserTrade.</returns>
        public static DomainModel.Trade MapToCryptoSeekerTrade(this BybitUserTrade trade, string baseCurrency, string exchangeCurrency)
        {
            return new DomainModel.Trade
            {
                Exchange = DomainModel.Enums.ExchangeEnum.Bybit,
                Id = trade.TradeId.ToString(),
                OrderId = trade.OrderId.ToString(),
                Price = trade.Price,
                Quantity = trade.Quantity,
                ExchangeChangeAmount = (decimal)trade.Value,
                TradeTime = trade.Timestamp,
                IsBuyer = trade.Side == Bybit.Net.Enums.OrderSide.Buy,
                Symbol = trade.Symbol.ToUpper(),
                FeeCurrency = trade.FeeAsset,
                Fee = Math.Abs((decimal)trade.Fee),
                ExchangeCurrency = exchangeCurrency.ToUpper(),
                BaseCurrency = baseCurrency.ToUpper(),
            };
        }

        /// <summary>
        /// Maps a Bitget user trade object to the CryptoSeeker DomainModel.Trade format.
        /// </summary>
        /// <param name="trade">The BitgetUserTrade object representing a user trade from Bitget.</param>
        /// <param name="baseCurrency">The base currency symbol of the trading pair (e.g., BTC in BTC/USDT).</param>
        /// <param name="exchangeCurrency">The quote or exchange currency symbol of the trading pair (e.g., USDT in BTC/USDT).</param>
        /// <returns>A DomainModel.Trade object populated with data from the BitgetUserTrade.</returns>
        public static DomainModel.Trade MapToCryptoSeekerTrade(this BitgetUserTrade trade, string baseCurrency, string exchangeCurrency)
        {
            return new DomainModel.Trade
            {
                Exchange = DomainModel.Enums.ExchangeEnum.Bybit,
                Id = trade.TradeId.ToString(),
                OrderId = trade.OrderId.ToString(),
                Price = trade.Price,
                Quantity = trade.Quantity,
                ExchangeChangeAmount = trade.Price * trade.Quantity,
                TradeTime = trade.CreateTime,
                IsBuyer = trade.Side == Bitget.Net.Enums.V2.OrderSide.Buy,
                Symbol = trade.Symbol.ToUpper(),
                FeeCurrency = trade.Fees.FeeAsset,
                Fee = Math.Abs(trade.Fees.TotalFee),
                ExchangeCurrency = exchangeCurrency.ToUpper(),
                BaseCurrency = baseCurrency.ToUpper(),
            };
        }
    }
}

