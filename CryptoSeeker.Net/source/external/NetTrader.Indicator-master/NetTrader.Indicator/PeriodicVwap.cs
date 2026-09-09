using System;
using System.Collections.Generic;

namespace NetTrader.Indicator
{
    /// <summary>
    /// The period a <see cref="PeriodicVwap"/> resets its cumulative sums at.
    /// </summary>
    public enum VwapResetPeriod
    {
        Day,
        Week,
        Month
    }

    /// <summary>
    /// Volume-weighted average price, restarting its cumulative sum at the first candle of each UTC calendar
    /// day / ISO week (Monday start) / calendar month - not a rolling window, a true session VWAP.
    /// </summary>
    public class PeriodicVwap : IndicatorCalculatorBase<SingleDoubleSerie>
    {
        protected override List<Ohlc> OhlcList { get; set; }
        private readonly VwapResetPeriod _period;

        public PeriodicVwap(VwapResetPeriod period)
        {
            _period = period;
        }

        public override SingleDoubleSerie Calculate()
        {
            var serie = new SingleDoubleSerie();
            double cumulativePriceVolume = 0;
            double cumulativeVolume = 0;

            for (int i = 0; i < OhlcList.Count; i++)
            {
                if (i > 0 && IsNewPeriod(OhlcList[i - 1].Date, OhlcList[i].Date))
                {
                    cumulativePriceVolume = 0;
                    cumulativeVolume = 0;
                }

                var typicalPrice = (OhlcList[i].High + OhlcList[i].Low + OhlcList[i].Close) / 3;
                cumulativePriceVolume += typicalPrice * OhlcList[i].Volume;
                cumulativeVolume += OhlcList[i].Volume;

                serie.Values.Add(cumulativeVolume > 0 ? cumulativePriceVolume / cumulativeVolume : (double?)null);
            }

            return serie;
        }

        private bool IsNewPeriod(DateTime previous, DateTime current)
        {
            switch (_period)
            {
                case VwapResetPeriod.Day:
                    return previous.Date != current.Date;
                case VwapResetPeriod.Week:
                    return VwapPeriods.StartOfIsoWeek(previous) != VwapPeriods.StartOfIsoWeek(current);
                case VwapResetPeriod.Month:
                    return previous.Year != current.Year || previous.Month != current.Month;
                default:
                    throw new ArgumentOutOfRangeException(nameof(_period));
            }
        }
    }

    /// <summary>
    /// Shared UTC calendar-boundary helpers for the VWAP/volume-profile indicators - Monday-start weeks, to
    /// match the Monday-Sunday week the fixed-range volume profile POC uses.
    /// </summary>
    internal static class VwapPeriods
    {
        public static DateTime StartOfIsoWeek(DateTime date)
        {
            var diff = ((int)date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
            return date.Date.AddDays(-diff);
        }
    }
}
