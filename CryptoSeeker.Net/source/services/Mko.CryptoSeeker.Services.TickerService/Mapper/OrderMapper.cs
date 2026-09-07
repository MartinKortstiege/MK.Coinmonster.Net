using Binance.Net.Objects.Models.Spot;
using Bitget.Net.Objects.Models.V2;
using Bybit.Net.Objects.Models.V5;
using Mko.CryptoSeeker.DomainModel.Enums;
using OKX.Net.Objects.Trade;

namespace Mko.CryptoSeeker.Services.TickerService
{
    /// <summary>
    /// Provides static methods for mapping exchange-specific order objects to the generic
    /// <see cref="DomainModel.Order"/> domain model object.
    /// This class acts as a central mapper to standardize order data across various cryptocurrency exchanges.
    /// </summary>
	public static class OrderMapper
    {
        /// <summary>
        /// Maps a Binance order object to the generic CryptoSeeker <see cref="DomainModel.Order"/> object.
        /// This extension method converts Binance-specific order details into a standardized format.
        /// </summary>
        /// <param name="binanceOrder">The BinanceOrder object to be mapped.</param>
        /// <returns>A <see cref="DomainModel.Order"/> object containing the standardized order information.</returns>
        public static DomainModel.Order MapToCryptoSeekerOrder(this BinanceOrder binanceOrder)
        {
            return new DomainModel.Order
            {
                SourceObject = binanceOrder,
                Exchange = DomainModel.Enums.ExchangeEnum.Binance,
                Id = binanceOrder.Id.ToString(),
                Price = binanceOrder.Price,
                Quantity = binanceOrder.Quantity,
                QuantityFilled = binanceOrder.QuantityFilled,
                Side = binanceOrder.Side == Binance.Net.Enums.OrderSide.Buy ? OrderSideEnum.Buy : OrderSideEnum.Sell,
                Status = binanceOrder.Status == Binance.Net.Enums.OrderStatus.New ? OrderStatusEnum.Active : binanceOrder.Status == Binance.Net.Enums.OrderStatus.Filled ? OrderStatusEnum.Filled : OrderStatusEnum.Canceled,
                Symbol = binanceOrder.Symbol,
                Timestamp = (DateTime)(binanceOrder.UpdateTime != null ? binanceOrder.CreateTime : binanceOrder.UpdateTime),
                Type = binanceOrder.Type == Binance.Net.Enums.SpotOrderType.Limit ? OrderTypeEnum.Limit : binanceOrder.Type == Binance.Net.Enums.SpotOrderType.Limit ? OrderTypeEnum.Market : OrderTypeEnum.Other,
            };

        }

        /// <summary>
        /// Maps a Bitget order object to the generic CryptoSeeker <see cref="DomainModel.Order"/> object.
        /// This extension method converts Bitget-specific order details into a standardized format.
        /// </summary>
        /// <param name="bitgetOrder">The BitgetOrder object to be mapped.</param>
        /// <returns>A <see cref="DomainModel.Order"/> object containing the standardized order information.</returns>
        public static DomainModel.Order MapToCryptoSeekerOrder(this BitgetOrder bitgetOrder)
        {
            return new DomainModel.Order
            {
                SourceObject = bitgetOrder,
                Exchange = DomainModel.Enums.ExchangeEnum.Bitget,
                Id = bitgetOrder.OrderId,
                Price = bitgetOrder.AveragePrice,
                Quantity = bitgetOrder.Quantity,
                QuantityFilled = bitgetOrder.QuantityFilled,
                Side = bitgetOrder.Side == Bitget.Net.Enums.V2.OrderSide.Buy ? OrderSideEnum.Buy : OrderSideEnum.Sell,
                Status = bitgetOrder.Status == Bitget.Net.Enums.V2.OrderStatus.New || bitgetOrder.Status == Bitget.Net.Enums.V2.OrderStatus.Live || bitgetOrder.Status == Bitget.Net.Enums.V2.OrderStatus.PartiallyFilled? OrderStatusEnum.Active: bitgetOrder.Status == Bitget.Net.Enums.V2.OrderStatus.Filled ? OrderStatusEnum.Filled : OrderStatusEnum.Canceled,
                Symbol = bitgetOrder.Symbol,
                Timestamp = (DateTime)(bitgetOrder.UpdateTime != null ? bitgetOrder.CreateTime : bitgetOrder.UpdateTime),
                Type = bitgetOrder.OrderType == Bitget.Net.Enums.V2.OrderType.Limit ? OrderTypeEnum.Limit : bitgetOrder.OrderType == Bitget.Net.Enums.V2.OrderType.Market ? OrderTypeEnum.Market : OrderTypeEnum.Other,
            };
        }

        /// <summary>
        /// Maps a Bybit order object to the generic CryptoSeeker <see cref="DomainModel.Order"/> object.
        /// This extension method converts Bybit-specific order details into a standardized format.
        /// </summary>
        /// <param name="bybitOrder">The BybitOrder object to be mapped.</param>
        /// <returns>A <see cref="DomainModel.Order"/> object containing the standardized order information.</returns>
        public static DomainModel.Order MapToCryptoSeekerOrder(this BybitOrder bybitOrder)
        {
            return new DomainModel.Order
            {
                SourceObject = bybitOrder,
                Exchange = DomainModel.Enums.ExchangeEnum.Bybit,
                Id = bybitOrder.OrderId,
                Price = bybitOrder.Price,
                Quantity = bybitOrder.Quantity,
                QuantityFilled = bybitOrder.QuantityFilled,
                Side = bybitOrder.Side == Bybit.Net.Enums.OrderSide.Buy ? OrderSideEnum.Buy : OrderSideEnum.Sell,
                Status = bybitOrder.Status == Bybit.Net.Enums.OrderStatus.New ? OrderStatusEnum.Active : bybitOrder.Status == Bybit.Net.Enums.OrderStatus.Filled ? OrderStatusEnum.Filled : OrderStatusEnum.Canceled,
                Symbol = bybitOrder.Symbol,
                Timestamp = (DateTime)(bybitOrder.UpdateTime != null ? bybitOrder.CreateTime : bybitOrder.UpdateTime),
                Type = bybitOrder.OrderType == Bybit.Net.Enums.OrderType.Limit ? OrderTypeEnum.Limit : bybitOrder.OrderType == Bybit.Net.Enums.OrderType.Market ? OrderTypeEnum.Market : OrderTypeEnum.Other,
            };
        }


        /// <summary>
        /// Maps an OKX order object to the generic CryptoSeeker <see cref="DomainModel.Order"/> object.
        /// This extension method converts OKX-specific order details into a standardized format.
        /// </summary>
        /// <param name="okxOrder">The OKXOrder object to be mapped.</param>
        /// <returns>A <see cref="DomainModel.Order"/> object containing the standardized order information.</returns>
        public static DomainModel.Order MapToCryptoSeekerOrder(this OKXOrder okxOrder)
        {
            return new DomainModel.Order
            {
                SourceObject = okxOrder,
                Exchange = DomainModel.Enums.ExchangeEnum.OKX,
                Id = okxOrder.OrderId.ToString(),
                Price = okxOrder.Price,
                Quantity = okxOrder.Quantity,
                QuantityFilled = okxOrder.QuantityFilled,
                Side = okxOrder.OrderSide == OKX.Net.Enums.OrderSide.Buy ? OrderSideEnum.Buy : OrderSideEnum.Sell,
                Status = okxOrder.OrderState == OKX.Net.Enums.OrderStatus.Live ? OrderStatusEnum.Active : okxOrder.OrderState == OKX.Net.Enums.OrderStatus.Filled ? OrderStatusEnum.Filled : OrderStatusEnum.Canceled,
                Symbol = okxOrder.Symbol,
                Timestamp = (DateTime)(okxOrder.UpdateTime != null ? okxOrder.CreateTime : okxOrder.UpdateTime),
                Type = okxOrder.OrderType == OKX.Net.Enums.OrderType.Limit ? OrderTypeEnum.Limit : okxOrder.OrderType == OKX.Net.Enums.OrderType.Market ? OrderTypeEnum.Market : OrderTypeEnum.Other,
            };
        }

    }
}

