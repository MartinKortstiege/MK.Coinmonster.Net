using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Optimization;

/// <summary>
/// Market features of one part of an optimization period (PLAN_Bot-Optimierer.md §8, "OptimizationSegments") - stored
/// with the job, so an analysis across jobs can see in which market a setting worked. Every evaluation on that part
/// refers to it; the "hold" comparison is the same for all candidates of a job (direction, leverage, margin mode and
/// margin are fixed), so it lives here, not with each evaluation.
/// </summary>
/// <param name="TrendPct">Last close against the first open, in %.</param>
/// <param name="VolatilityPct">Standard deviation of the hourly log returns, annualized (× √8760), in %.</param>
/// <param name="RangePct">Highest high minus lowest low, in % of the first open.</param>
/// <param name="FundingSumPct">Sum of the funding rates of the part in % (positive = longs pay); null without funding
/// data (funding off).</param>
/// <param name="Hold">"Everything at the start and hold" with the job's template on this part; null if not computed.</param>
public sealed record MarketSegment(
    PeriodPart Part,
    DateTime From,
    DateTime To,
    int Candles,
    decimal TrendPct,
    decimal VolatilityPct,
    decimal RangePct,
    decimal? FundingSumPct,
    BacktestMetrics? Hold)
{
    private const double HoursPerYear = 8760;

    /// <summary>The features of <paramref name="part"/> of the job's period, the hold benchmark included.</summary>
    public static MarketSegment Of(OptimizationJob job, PeriodPart part, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        var candles = part.Of(job.Candles);
        if (candles.Count == 0)
        {
            throw new ArgumentException("No candles in this part of the period.", nameof(job));
        }

        var end = candles.LastOpenTime!.Value + candles.Interval;
        var funding = PeriodPart.FundingUntil(job.Funding, end);
        var marks = job.MarkPrices is { } allMarks ? PeriodPart.Until(allMarks, end) : null;
        var hold = HoldBenchmark.Run(job.Template, candles, funding, job.Rules, job.Settings, ct, marks);
        return Of(part, candles, funding, hold.Metrics);
    }

    /// <summary>The features of a part's candles (already cut to it).</summary>
    public static MarketSegment Of(PeriodPart part, CandleSeries candles, IReadOnlyList<FundingPoint>? funding, BacktestMetrics? hold)
    {
        ArgumentNullException.ThrowIfNull(candles);
        if (candles.Count == 0)
        {
            throw new ArgumentException("No candles.", nameof(candles));
        }

        var first = candles.Open(0);
        var high = decimal.MinValue;
        var low = decimal.MaxValue;
        for (var i = 0; i < candles.Count; i++)
        {
            high = Math.Max(high, candles.High(i));
            low = Math.Min(low, candles.Low(i));
        }

        return new MarketSegment(
            part,
            candles.FirstOpenTime!.Value,
            candles.LastOpenTime!.Value + candles.Interval,
            candles.Count,
            Round2((candles.Close(candles.Count - 1) / first - 1) * 100),
            Round2((decimal)HourlyVolatility(candles) * 100),
            Round2((high - low) / first * 100),
            funding == null ? null : funding.Sum(f => f.Rate) * 100,
            hold);
    }

    /// <summary>Annualized standard deviation of log returns between the closes at whole hours (by time, so gaps
    /// don't shift the grid); 0 for less than two hours.</summary>
    private static double HourlyVolatility(CandleSeries candles)
    {
        var closes = new List<double>();
        long? hour = null;
        decimal lastClose = 0;
        for (var i = 0; i < candles.Count; i++)
        {
            var current = candles.OpenTimeUnix(i) / 3600;
            if (hour != null && current != hour)
            {
                closes.Add((double)lastClose);
            }

            hour = current;
            lastClose = candles.Close(i);
        }

        closes.Add((double)lastClose);
        if (closes.Count < 3)
        {
            return 0;
        }

        var returns = new double[closes.Count - 1];
        for (var i = 1; i < closes.Count; i++)
        {
            returns[i - 1] = Math.Log(closes[i] / closes[i - 1]);
        }

        var mean = returns.Average();
        var variance = returns.Sum(r => (r - mean) * (r - mean)) / (returns.Length - 1);
        return Math.Sqrt(variance) * Math.Sqrt(HoursPerYear);
    }

    private static decimal Round2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
