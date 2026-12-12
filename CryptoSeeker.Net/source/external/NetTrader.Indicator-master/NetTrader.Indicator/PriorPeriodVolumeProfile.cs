using System;
using System.Collections.Generic;

namespace NetTrader.Indicator
{
    public enum VolumeProfilePeriod
    {
        Day,
        Week
    }

    /// <summary>
    /// Fixed Range Volume Profile Point of Control (the price bucket with the most traded volume), computed
    /// per UTC calendar day or ISO week (Monday-Sunday), then applied as a flat reference level onto every
    /// candle of the FOLLOWING period - e.g. the POC computed from 2026-09-08's candles is stored on every
    /// candle dated 2026-09-09, not on 2026-09-08 itself. Candles in the first period seen (no prior period
    /// available in the loaded window) get null.
    /// </summary>
    /// <remarks>
    /// Volume is bucketed by each candle's typical price ((High+Low+Close)/3) into a fixed number of
    /// equal-width price bins spanning that period's [low, high] - a candle's whole volume goes into the one
    /// bin its typical price falls in, rather than being split proportionally across every bin its
    /// high/low range touches. This is a simplification (true tick-level or proportional distribution would
    /// be more precise) but is standard practice for a candle-resolution fixed range volume profile.
    /// </remarks>
    public class PriorPeriodVolumeProfile : IndicatorCalculatorBase<SingleDoubleSerie>
    {
        protected override List<Ohlc> OhlcList { get; set; }
        private readonly VolumeProfilePeriod _period;
        private readonly int _bucketCount;

        public PriorPeriodVolumeProfile(VolumeProfilePeriod period, int bucketCount = 24)
        {
            _period = period;
            _bucketCount = bucketCount;
        }

        public override SingleDoubleSerie Calculate()
        {
            var serie = new SingleDoubleSerie();
            for (int i = 0; i < OhlcList.Count; i++)
            {
                serie.Values.Add(null);
            }

            var periods = GroupByPeriod();
            for (int p = 0; p + 1 < periods.Count; p++)
            {
                var poc = ComputePoc(periods[p]);
                if (poc == null)
                {
                    continue;
                }

                foreach (var index in periods[p + 1])
                {
                    serie.Values[index] = poc;
                }
            }

            return serie;
        }

        private List<List<int>> GroupByPeriod()
        {
            var periods = new List<List<int>>();
            DateTime? currentKey = null;

            for (int i = 0; i < OhlcList.Count; i++)
            {
                var key = PeriodKey(OhlcList[i].Date);
                if (currentKey == null || key != currentKey.Value)
                {
                    periods.Add(new List<int>());
                    currentKey = key;
                }
                periods[periods.Count - 1].Add(i);
            }

            return periods;
        }

        private DateTime PeriodKey(DateTime date)
        {
            return _period == VolumeProfilePeriod.Week ? VwapPeriods.StartOfIsoWeek(date) : date.Date;
        }

        private double? ComputePoc(List<int> indices)
        {
            if (indices.Count == 0)
            {
                return null;
            }

            var periodLow = double.MaxValue;
            var periodHigh = double.MinValue;
            foreach (var i in indices)
            {
                if (OhlcList[i].Low < periodLow) periodLow = OhlcList[i].Low;
                if (OhlcList[i].High > periodHigh) periodHigh = OhlcList[i].High;
            }

            if (periodHigh <= periodLow)
            {
                return periodHigh;
            }

            var bucketWidth = (periodHigh - periodLow) / _bucketCount;
            var volumePerBucket = new double[_bucketCount];
            foreach (var i in indices)
            {
                var typicalPrice = (OhlcList[i].High + OhlcList[i].Low + OhlcList[i].Close) / 3;
                var bucketIndex = (int)((typicalPrice - periodLow) / bucketWidth);
                if (bucketIndex < 0) bucketIndex = 0;
                if (bucketIndex >= _bucketCount) bucketIndex = _bucketCount - 1;
                volumePerBucket[bucketIndex] += OhlcList[i].Volume;
            }

            var pocBucket = 0;
            for (int b = 1; b < _bucketCount; b++)
            {
                if (volumePerBucket[b] > volumePerBucket[pocBucket])
                {
                    pocBucket = b;
                }
            }

            return periodLow + (pocBucket + 0.5) * bucketWidth;
        }
    }
}
