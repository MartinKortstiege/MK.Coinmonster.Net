using Mko.CryptoSeeker.DomainModel.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel
{
/// <summary>
/// Provides static definitions and descriptions for various crypto asset analysis checks.
/// This class acts as a central repository for predefined rules and conditions used in
/// evaluating market indicators for trading strategies, ensuring consistent and
/// well-described analytical criteria across the application.
/// </summary>
    public static class CheckDefinitions
    {
        private static Dictionary<CheckEnum, CheckDefinition> checks;

    /// <summary>
    /// Gets a read-only dictionary of predefined check definitions.
    /// The dictionary is lazily initialized on first access and contains common
    /// analysis rules for crypto indicators such as RSI and MACD. Each definition
    /// includes a name, associated indicator type, and a detailed description
    /// of the check's criteria.
    /// </summary>
    /// <value>
    /// A <see cref="Dictionary{TKey, TValue}"/> where the key is a <see cref="CheckEnum"/>
    /// value representing a specific check, and the value is a <see cref="CheckDefinition"/>
    /// object containing the details of that check.
    /// </value>
        public static Dictionary<CheckEnum, CheckDefinition> Checks
        {
            get 
            {
                if (checks == null || checks.Count == 0)
                {
                    checks = new Dictionary<CheckEnum, CheckDefinition>() {
                        { CheckEnum.RsiValueInRange, new CheckDefinition(CheckEnum.RsiValueInRange, "RSI Range", IndicatorTypeEnum.RSI_14, "Value is between 55 and 65 = bull or between 35 and 45 = bear or \nValue is under 30 = bull or above 70 = bear") },
                        { CheckEnum.MacdTrendLast10Candles, new CheckDefinition(CheckEnum.MacdTrendLast10Candles, "MACD Line Trend (blue)", IndicatorTypeEnum.MACD_12_26_9, "Trend of blue MACD line of the last ten candles up = bull or  down = bear") },
                        { CheckEnum.MacdTrendChangeDirection, new CheckDefinition(CheckEnum.MacdTrendChangeDirection, "MACD Line Trend (blue) Direction Change", IndicatorTypeEnum.MACD_12_26_9, "Trend of blue MACD line changes the direction to up = bull or  to down = bear") },
                        { CheckEnum.MacdHistTrendLast10Candles, new CheckDefinition(CheckEnum.MacdHistTrendLast10Candles, "MACD Line Histogram Trend", IndicatorTypeEnum.MACD_12_26_9, "Trend of MACD Histogram the last (ten) candles up = bull or  down = bear") },
                };
            }
                return checks; 
            }
            
        }

        //private static KeyValuePair<CheckEnum, CheckDefinition> CreateCheck(CheckEnum Key, string Name, IndicatorTypeEnum IndicatorType, string Description)
        //{
        //    return new KeyValuePair<CheckEnum, CheckDefinition>(Key, new CheckDefinition(Key, Name, IndicatorType, Description));
        //}
            
}
}

