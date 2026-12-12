
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Extensions;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents a financial candlestick (Kline) containing price, volume, and associated indicator data.
    /// This class aggregates various data points and calculated values pertinent to a specific time interval.
    /// </summary>
    public class Candle
    {
        //
        // Summary:
        //     Opening time of the kline
        public DateTime OpenTime { get; set; }

        //
        // Summary:
        //     Price at the open time
        public decimal? OpenPrice { get; set; }

        //
        // Summary:
        //     Highest price of the kline
        public decimal? HighPrice { get; set; }

        //
        // Summary:
        //     Lowest price of the kline
        public decimal? LowPrice { get; set; }

        //
        // Summary:
        //     Close price of the kline
        public decimal? ClosePrice { get; set; }

        //
        // Summary:
        //     Volume of the kline
        public decimal? Volume { get; set; }



        /// <summary>
        /// Gets or sets a dictionary storing various calculated indicator values associated with this candle.
        /// The key is the <see cref="IndicatorTypeEnum"/> and the value is the indicator object.
        /// </summary>
        public Dictionary<IndicatorTypeEnum, object> Indicators { get; set; } = new();
        /// <summary>
        /// Gets or sets a dictionary storing various check results or flags associated with this candle.
        /// The key is the <see cref="CheckEnum"/> and the value is an integer representing the check result.
        /// </summary>
        public Dictionary<CheckEnum, int> CheckValues { get; set; } = new();

        /// <summary>
        /// Retrieves the highest price among the candle's Open, High, Low, and Close prices.
        /// </summary>
        /// <returns>The maximum price value found among the primary price points.</returns>
        /// <exception cref="InvalidOperationException">Thrown if all price properties (OpenPrice, HighPrice, LowPrice, ClosePrice) are null.</exception>
        public decimal GetMaxPrice()
        {
            return new[] { OpenPrice, HighPrice, LowPrice, ClosePrice }.Max().Value;
        }

        /// <summary>
        /// Retrieves the lowest price among the candle's Open, High, Low, and Close prices.
        /// </summary>
        /// <returns>The minimum price value found among the primary price points.</returns>
        /// <exception cref="InvalidOperationException">Thrown if all price properties (OpenPrice, HighPrice, LowPrice, ClosePrice) are null.</exception>
        public decimal GetMinPrice()
        {
            return new[] { OpenPrice, HighPrice, LowPrice, ClosePrice }.Min().Value;
        }

        /// <summary>
        /// Determines a 'directional maximum' price for the candle.
        /// If the candle's OpenPrice is greater than its ClosePrice (bearish candle), it returns the minimum price.
        /// Otherwise (bullish or neutral candle), it returns the maximum price.
        /// </summary>
        /// <returns>
        /// The minimum price if <see cref="OpenPrice"/> is greater than <see cref="ClosePrice"/>;
        /// otherwise, the maximum price.
        /// </returns>
        /// <exception cref="InvalidOperationException">Thrown if all price properties (OpenPrice, HighPrice, LowPrice, ClosePrice) are null.</exception>
        public decimal GetDirectionMaxPrice()
        {
            if (OpenPrice > ClosePrice)
            {
                return new[] { OpenPrice, HighPrice, LowPrice, ClosePrice }.Min().Value;
            }
            return new[] { OpenPrice, HighPrice, LowPrice, ClosePrice }.Max().Value;
        }
        /// <summary>
        /// Retrieves a specific price type (Open, Close, High, Low, DirectionMax) for either the raw candle data
        /// or from a specified indicator's computed values.
        /// </summary>
        /// <param name="indicatorType">
        /// The type of indicator whose price data is requested.
        /// Use <see cref="IndicatorTypeEnum.None"/> to retrieve prices from the raw candle data.
        /// </param>
        /// <param name="priceType">The specific type of price to retrieve (e.g., Open, Close, High).</param>
        /// <returns>The requested price value.</returns>
        /// <exception cref="NotImplementedException">
        /// Thrown if <see cref="PriceTypeEnum.DirectionMax"/> is requested for an <paramref name="indicatorType"/>
        /// other than <see cref="IndicatorTypeEnum.None"/>.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown if a price property (e.g., <see cref="OpenPrice"/>) is null when <paramref name="indicatorType"/> is <see cref="IndicatorTypeEnum.None"/>.
        /// </exception>
        /// <exception cref="InvalidCastException">
        /// Thrown if the indicator object cannot be cast to the expected type (<see cref="DomainModel.Indicators.Hama"/>)
        /// or its price properties cannot be cast to <see cref="decimal"/>.
        /// </exception>
        public decimal GetPrice(IndicatorTypeEnum indicatorType, PriceTypeEnum priceType)
        {
            if (indicatorType == IndicatorTypeEnum.None)
            {
                switch (priceType)
                {
                    case PriceTypeEnum.Open:
                        return OpenPrice.Value;
                        break;
                    case PriceTypeEnum.Close:
                        return ClosePrice.Value;
                        break;
                    case PriceTypeEnum.High:
                        return HighPrice.Value;
                        break;
                    case PriceTypeEnum.Low:
                        return LowPrice.Value;
                        break;
                    case PriceTypeEnum.DirectionMax:
                        return GetDirectionMaxPrice();
                        break;
                    default:
                        return ClosePrice.Value;
                        break;
                }
            }
            var indicatorCandle = (Indicators.Hama)GetValue<DomainModel.Indicators.Hama>(indicatorType);
            switch (priceType)
            {
                case PriceTypeEnum.Open:
                    return (decimal)indicatorCandle.Open;
                    break;
                case PriceTypeEnum.Close:
                    return (decimal)indicatorCandle.Close;
                    break;
                case PriceTypeEnum.High:
                    return (decimal)indicatorCandle.High;
                    break;
                case PriceTypeEnum.Low:
                    return (decimal)indicatorCandle.Low;
                    break;
                case PriceTypeEnum.DirectionMax:
                    throw new NotImplementedException();
                    break;
                default:
                    return (decimal)indicatorCandle.Close;
                    break;
            }
            return ClosePrice.Value;

        }

        /// <summary>
        /// Retrieves a specific indicator object associated with the candle from the <see cref="Indicators"/> dictionary,
        /// attempting to cast it to the specified generic type <typeparamref name="T"/>.
        /// </summary>
        /// <typeparam name="T">The expected type of the indicator object.</typeparam>
        /// <param name="indicatorType">The type of indicator to retrieve.</param>
        /// <returns>
        /// The indicator object of type <typeparamref name="T"/> if found and castable;
        /// otherwise, the default value for <typeparamref name="T"/> (e.g., null for reference types).
        /// </returns>
        /// <exception cref="JsonSerializationException">
        /// Thrown if the stored indicator value is a JSON object (<see cref="Newtonsoft.Json.Linq.JObject"/>)
        /// and cannot be deserialized to type <typeparamref name="T"/>.
        /// </exception>
        /// <exception cref="InvalidCastException">
        /// Thrown if the stored indicator value cannot be directly cast to type <typeparamref name="T"/>
        /// and is not a JSON object to be deserialized.
        /// </exception>
        public T? GetValue<T>(IndicatorTypeEnum indicatorType)
        {
            object value;
            try
            {
                if (Indicators.TryGetValue(indicatorType, out value))
                {
                    
                    switch (indicatorType)
                    {
                        case IndicatorTypeEnum.BollingerBand_20_2:
                        case IndicatorTypeEnum.MACD_12_26_9:
                        case IndicatorTypeEnum.HAMA_20:
                        case IndicatorTypeEnum.HAMA_5:
                        case IndicatorTypeEnum.HAMA:
                        case IndicatorTypeEnum.MKO_BOS:
                            if (value is JsonElement jsonElement)
                            {
                                var x = JsonSerializer.Deserialize<T>(jsonElement.GetRawText());
                                return x;
                            }
                            return (T)value;
                        default:
                            var v = (T)value;
                            return v;
                    }
                }
            }
            catch (Exception ex)
            {

                throw;
            }
          
            return default(T);
        }

        /// <summary>
        /// Retrieves a specific check value associated with the candle from the <see cref="CheckValues"/> dictionary.
        /// </summary>
        /// <param name="indicatorType">The type of check value to retrieve.</param>
        /// <returns>
        /// The integer check value if the <paramref name="indicatorType"/> is found;
        /// otherwise, <c>null</c>.
        /// </returns>
        public int? GetValue(CheckEnum indicatorType)
        {
            int value;
            if (CheckValues.TryGetValue(indicatorType, out value)) { return value; }
            return null;
        }

        /// <summary>
        /// Calculates the sum of values from the <see cref="CheckValues"/> dictionary where the value
        /// matches a specified <paramref name="checkResultValue"/>.
        /// </summary>
        /// <param name="checkResultValue">The specific integer value to match against entries in <see cref="CheckValues"/>.</param>
        /// <returns>
        /// The sum of matching values. Returns 0 if <see cref="CheckValues"/> is null or empty,
        /// or if no values match the <paramref name="checkResultValue"/>.
        /// </returns>
        public int GetSumCheckValues(int checkResultValue)
        {
            if (CheckValues != null && CheckValues.Count > 0)
            {
                return CheckValues.Where(x => x.Value == checkResultValue).Sum(x => x.Value);
            }
            return 0;
        }

        

    }
}

