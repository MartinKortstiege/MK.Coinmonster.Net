namespace CryptoManager.Net.Bots.Core;

/// <summary>A run of missing candles: open times From (inclusive) to To (exclusive).</summary>
public readonly record struct CandleGap(DateTime From, DateTime To, int MissingCandles);

/// <summary>
/// An immutable, array-backed series of candles of one interval, oldest first - the backtester's input
/// (ARCHITEKTUR §7.1/§7.2). Thread-safe to read, so many backtests (stage 3) can share one loaded series;
/// <see cref="Slice"/> shares the arrays instead of copying.
/// </summary>
/// <remarks>
/// Validated on creation: open times strictly ascending and aligned to the interval. Missing candles (exchange
/// outages, listing after the start) are allowed but reported in <see cref="Gaps"/> - a backtest must show them, not
/// hide them.
/// </remarks>
public sealed class CandleSeries
{
    private readonly long[] _openTimes;
    private readonly decimal[] _open;
    private readonly decimal[] _high;
    private readonly decimal[] _low;
    private readonly decimal[] _close;
    private readonly decimal[] _volume;
    private readonly int _offset;
    private IReadOnlyList<CandleGap>? _gaps;

    private CandleSeries(TimeSpan interval, long[] openTimes, decimal[] open, decimal[] high, decimal[] low, decimal[] close, decimal[] volume,
        int offset, int count)
    {
        Interval = interval;
        _openTimes = openTimes;
        _open = open;
        _high = high;
        _low = low;
        _close = close;
        _volume = volume;
        _offset = offset;
        Count = count;
    }

    public TimeSpan Interval { get; }

    public int Count { get; }

    public static CandleSeries Empty(TimeSpan interval) => new(interval, [], [], [], [], [], [], 0, 0);

    /// <exception cref="ArgumentException">Not strictly ascending, or an open time not aligned to the interval.</exception>
    public static CandleSeries Create(IReadOnlyList<Candle> candles, TimeSpan interval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        var intervalSeconds = (long)interval.TotalSeconds;
        var count = candles.Count;
        var openTimes = new long[count];
        var open = new decimal[count];
        var high = new decimal[count];
        var low = new decimal[count];
        var close = new decimal[count];
        var volume = new decimal[count];

        for (var i = 0; i < count; i++)
        {
            var candle = candles[i];
            var time = ToUnixSeconds(candle.OpenTime);
            if (time % intervalSeconds != 0)
            {
                throw new ArgumentException($"Candle {i} ({candle.OpenTime:o}) is not aligned to the {interval} interval.", nameof(candles));
            }

            if (i > 0 && time <= openTimes[i - 1])
            {
                throw new ArgumentException($"Candle {i} ({candle.OpenTime:o}) is not after its predecessor - candles must be strictly ascending.", nameof(candles));
            }

            openTimes[i] = time;
            open[i] = candle.Open;
            high[i] = candle.High;
            low[i] = candle.Low;
            close[i] = candle.Close;
            volume[i] = candle.Volume;
        }

        return new CandleSeries(interval, openTimes, open, high, low, close, volume, 0, count);
    }

    public Candle this[int index] => new(OpenTime(index), Open(index), High(index), Low(index), Close(index), Volume(index));

    public DateTime OpenTime(int index) => FromUnixSeconds(_openTimes[Position(index)]);

    /// <summary>Unix seconds - cheaper than <see cref="OpenTime"/> in hot loops.</summary>
    public long OpenTimeUnix(int index) => _openTimes[Position(index)];

    public decimal Open(int index) => _open[Position(index)];

    public decimal High(int index) => _high[Position(index)];

    public decimal Low(int index) => _low[Position(index)];

    public decimal Close(int index) => _close[Position(index)];

    public decimal Volume(int index) => _volume[Position(index)];

    public DateTime? FirstOpenTime => Count == 0 ? null : OpenTime(0);

    public DateTime? LastOpenTime => Count == 0 ? null : OpenTime(Count - 1);

    /// <summary>A view on part of the series - no copy.</summary>
    public CandleSeries Slice(int start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (start + count > Count)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Slice exceeds the series.");
        }

        return new CandleSeries(Interval, _openTimes, _open, _high, _low, _close, _volume, _offset + start, count);
    }

    /// <summary>Index of the candle with exactly this open time, or the bitwise complement of the insertion point
    /// (like <see cref="Array.BinarySearch(Array, object)"/>).</summary>
    public int IndexOf(DateTime openTime)
    {
        var index = Array.BinarySearch(_openTimes, _offset, Count, ToUnixSeconds(openTime));
        return index >= 0 ? index - _offset : ~(~index - _offset);
    }

    /// <summary>Runs of missing candles between the first and the last candle of the series.</summary>
    public IReadOnlyList<CandleGap> Gaps => _gaps ??= FindGaps();

    private IReadOnlyList<CandleGap> FindGaps()
    {
        var gaps = new List<CandleGap>();
        var step = (long)Interval.TotalSeconds;
        for (var i = 1; i < Count; i++)
        {
            var previous = _openTimes[Position(i - 1)];
            var current = _openTimes[Position(i)];
            if (current - previous > step)
            {
                gaps.Add(new CandleGap(FromUnixSeconds(previous + step), FromUnixSeconds(current), (int)((current - previous) / step - 1)));
            }
        }

        return gaps;
    }

    private int Position(int index)
    {
        if ((uint)index >= (uint)Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return _offset + index;
    }

    private static long ToUnixSeconds(DateTime time) => new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)).ToUnixTimeSeconds();

    private static DateTime FromUnixSeconds(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
}
