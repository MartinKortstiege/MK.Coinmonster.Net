using Xunit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Bybit.Net.Objects.Models.V5;
using OKX.Net.Objects.Market;
using OKX.Net.Objects.Trade;
using Binance.Net.Objects.Models.Spot;
using Mko.CryptoSeeker.Services.TickerService.Mapper;

namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    public class MapperTests
    {
        [Fact()]
        public void MapToCryptoSeekerTradeTest()
        {
            var bt = new BinanceTrade
            {
                Id = 123456,
                OrderId = 23456,
                Price = 2.679M,
                Quantity = 28.261M,
                Timestamp = new DateTime(2024, 1, 2, 10, 0, 0),
                IsBuyer = true,
                Symbol = "SOLUSDT",
                FeeAsset = "USDT",
                Fee = 0.028261M,
            };

            var trade = bt.MapToCryptoSeekerTrade("SOL", "USDT");
            Assert.Equal(bt.Id.ToString(), trade.Id);
            Assert.Equal(bt.OrderId.ToString(), trade.OrderId);
            Assert.Equal(bt.Price, trade.Price);
            Assert.Equal(bt.Quantity, trade.Quantity);
            Assert.Equal(bt.Quantity * bt.Price, trade.ExchangeChangeAmount);
            Assert.Equal(bt.Timestamp, trade.TradeTime);
            Assert.True(trade.IsBuyer);
            Assert.Equal(bt.Symbol, trade.Symbol);
            Assert.Equal(bt.Fee, trade.Fee);
            Assert.Equal(bt.FeeAsset, trade.FeeCurrency);
            Assert.Equal("SOL", trade.BaseCurrency);
            Assert.Equal("USDT", trade.ExchangeCurrency);
        }

        [Fact()]
        public void MapToCryptoSeekerTradeOkxTest()
        {
            var bt = new OKXTransaction
            {
                TradeId = 123456,
                OrderId = 23456,
                FillPrice = 2.679M,
                QuantityFilled = 28.261M,
                FillTime = new DateTime(2024, 1, 2, 10, 1, 0),
                Time = new DateTime(2024, 1, 2, 10, 0, 0),
                OrderSide = OKX.Net.Enums.OrderSide.Buy,
                Symbol = "SOLUSDT",
                FeeAsset = "USDT",
                Fee = 0.028261M,
            };

            var trade = bt.MapToCryptoSeekerTrade( "SOL", "USDT");
            Assert.Equal(bt.TradeId.ToString(), trade.Id);
            Assert.Equal(bt.OrderId.ToString(), trade.OrderId);
            Assert.Equal(bt.FillPrice, trade.Price);
            Assert.Equal(bt.QuantityFilled, trade.Quantity);
            Assert.Equal(bt.QuantityFilled * bt.FillPrice, trade.ExchangeChangeAmount);
            Assert.Equal(bt.Time, trade.TradeTime);
            Assert.True(trade.IsBuyer);
            Assert.Equal(bt.Symbol, trade.Symbol);
            Assert.Equal(bt.Fee, trade.Fee);
            Assert.Equal(bt.FeeAsset, trade.FeeCurrency);
            Assert.Equal("SOL", trade.BaseCurrency);
            Assert.Equal("USDT", trade.ExchangeCurrency);
        }

        [Fact()]
        public void MapToCryptoSeekerTradeBybitTest()
        {
            var bt = new BybitUserTrade
            {
                TradeId = "123456",
                OrderId = "23456",
                Price = 2.679M,
                Quantity = 28.261M,
                Value = 75.711219M,
                Timestamp = new DateTime(2024, 1, 2, 10, 0, 0),
                Side = Bybit.Net.Enums.OrderSide.Buy,
                Symbol = "SOLUSDT",
                FeeAsset = "USDT",
                Fee = 0.028261M,
            };

            var trade = bt.MapToCryptoSeekerTrade( "SOL", "USDT");
            Assert.Equal(bt.TradeId, trade.Id);
            Assert.Equal(bt.OrderId, trade.OrderId);
            Assert.Equal(bt.Price, trade.Price);
            Assert.Equal(bt.Quantity, trade.Quantity);
            Assert.Equal(bt.Value, trade.ExchangeChangeAmount);
            Assert.Equal(bt.Timestamp, trade.TradeTime);
            Assert.True(trade.IsBuyer);
            Assert.Equal(bt.Symbol, trade.Symbol);
            Assert.Equal(bt.Fee, trade.Fee);
            Assert.Equal(bt.FeeAsset, trade.FeeCurrency);
            Assert.Equal("SOL", trade.BaseCurrency);
            Assert.Equal("USDT", trade.ExchangeCurrency);
        }
    }
}