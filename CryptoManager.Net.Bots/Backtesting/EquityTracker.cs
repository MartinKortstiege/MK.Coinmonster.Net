using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>
/// Follows the equity (realized + unrealized) over a run: maximum drawdown (§5.6: max over t of (Peak_t − E_t) /
/// Peak_t) and the condensed curve - close/min/max per sampling bucket, so a 365-day run of 1m candles still renders
/// as ~9 000 points without hiding the drawdowns inside a bucket.
/// </summary>
/// <param name="recordCurve">False: only peak and drawdown, no curve (metrics-only runs of the optimizer).</param>
public sealed class EquityTracker(decimal initialEquity, TimeSpan sampling, bool recordCurve = true)
{
    private readonly List<EquityPoint> _curve = [];
    private DateTime? _bucket;
    private decimal _close;
    private decimal _min;
    private decimal _max;

    public decimal Peak { get; private set; } = initialEquity;

    /// <summary>Largest drawdown relative to its peak, in percent.</summary>
    public decimal MaxDrawdownPct { get; private set; }

    /// <summary>Largest absolute drawdown (not necessarily at the same time as the largest relative one).</summary>
    public decimal MaxDrawdownUsdt { get; private set; }

    public decimal Last { get; private set; } = initialEquity;

    public void Add(DateTime time, decimal equity)
    {
        Last = equity;
        if (equity > Peak)
        {
            Peak = equity;
        }

        var drawdown = Peak - equity;
        if (drawdown > MaxDrawdownUsdt)
        {
            MaxDrawdownUsdt = drawdown;
        }

        if (Peak > 0 && drawdown / Peak * 100 > MaxDrawdownPct)
        {
            MaxDrawdownPct = drawdown / Peak * 100;
        }

        if (!recordCurve)
        {
            return;
        }

        var bucket = CoverageCalculator.Floor(time, sampling);
        if (_bucket != bucket)
        {
            Flush();
            _bucket = bucket;
            _min = equity;
            _max = equity;
        }

        _close = equity;
        if (equity < _min)
        {
            _min = equity;
        }

        if (equity > _max)
        {
            _max = equity;
        }
    }

    /// <summary>The curve including the last, possibly incomplete bucket.</summary>
    public IReadOnlyList<EquityPoint> Complete()
    {
        Flush();
        _bucket = null;
        return _curve;
    }

    private void Flush()
    {
        if (_bucket is { } bucket)
        {
            _curve.Add(new EquityPoint(bucket, _close, _min, _max));
        }
    }
}
