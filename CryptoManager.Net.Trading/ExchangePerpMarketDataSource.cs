using System.Collections.Concurrent;
using System.Globalization;
using Bitget.Net.Enums;
using Bybit.Net.Enums;
using CryptoClients.Net;
using CryptoClients.Net.Interfaces;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Trading;

/// <summary>Maker/taker fee as FRACTIONS (0.0002 = 0.02 %).</summary>
public readonly record struct FeeSchedule(decimal Maker, decimal Taker);

/// <summary>
/// Public USDT-perpetual market data of every exchange CryptoClients.Net offers (ARCHITEKTUR §7.1, decided
/// 2026-10-23: all exchanges, not only Bybit) - candles, symbols with trading rules, funding history. No API key and
/// no CryptoManager.Net server involved.
/// </summary>
/// <remarks>
/// <para>Findings from probing the live public APIs (2026-10-23) that shape this class:</para>
/// <list type="bullet">
/// <item>Page limits differ widely (Bybit 1000, OKX 100, Kucoin 200, GateIo/Mexc 2000 candles) - always taken from
/// the SDK's endpoint options, never hard-coded.</item>
/// <item>Bybit treats a kline request's end time as exclusive (start..start+999 min returned 999 candles) - the
/// caller's window rule (≤ page size − 1 intervals) works for inclusive and exclusive ends alike; results are
/// filtered to [from, to) here.</item>
/// <item>Bitget needs ProductType, GateIo SettleAsset as exchange parameters (same quirks as
/// <see cref="DirectExchangeTradingClient"/>).</item>
/// <item>Some exchanges quote quantities in CONTRACTS (OKX BTC-USDT-SWAP: contract size 0.01 BTC) - converted to base
/// asset via ContractSize. UNVERIFIED for exchanges other than Bybit/OKX.</item>
/// <item>Bitget reports PriceStep = 1 with PriceDecimals = 1 for BTCUSDT (its "priceEndStep") - the real tick is
/// step × 10^-decimals = 0.1.</item>
/// <item>Bitget's kline endpoint behind SharedApis has only ~31 days of 1m and an exclusive start (2026-10-25) - the
/// missing head of a window comes from its history endpoint, see <see cref="GetBitgetHistoryAsync"/>.</item>
/// <item>Maintenance margin rate is not part of SharedApis; for Bybit it comes from the native risk-limit endpoint
/// (lowest tier - BTCUSDT 0.33 %), everywhere else it stays unknown (→ 1 % default in the planner).</item>
/// </list>
/// </remarks>
public sealed class ExchangePerpMarketDataSource : IPerpMarketDataSource
{
    /// <summary>Standard (VIP 0) perpetual fees, as of 2026 - starting values without guarantee, overridable.</summary>
    public static readonly IReadOnlyDictionary<string, FeeSchedule> DefaultFees = new Dictionary<string, FeeSchedule>(StringComparer.OrdinalIgnoreCase)
    {
        ["Bybit"] = new(0.0002m, 0.00055m),
        ["Binance"] = new(0.0002m, 0.0005m),
        ["OKX"] = new(0.0002m, 0.0005m),
        ["Bitget"] = new(0.0002m, 0.0006m)
    };

    /// <summary>For exchanges not in the fee table - flagged as an assumption.</summary>
    public static readonly FeeSchedule GenericFees = new(0.0002m, 0.0006m);

    private const string QuoteAsset = "USDT";

    /// <summary>Limit of Bitget's "history-candles" endpoint (it rejects more).</summary>
    private const int BitgetHistoryPageSize = 200;

    /// <summary>Both Bitget kline endpoints reject a request spanning more than 90 days ("startTime and endTime interval
    /// cannot be greater than 90 days", error 40017, probed 2026-10-25) - hit by the bot chart's 4h/1D history, whose
    /// windows of 999 bars span months.</summary>
    private static readonly TimeSpan BitgetMaxSpan = TimeSpan.FromDays(89);

    /// <summary>Safety stop for paging funding history back (Bitget: 100 settlements a page ≈ 33 days at 8 h, so a
    /// year back needs ~12 pages).</summary>
    private const int MaxFundingPages = 20;
    private static readonly TimeSpan SymbolCacheDuration = TimeSpan.FromHours(1);

    private static readonly Dictionary<TimeSpan, SharedKlineInterval> Intervals = new()
    {
        [TimeSpan.FromMinutes(1)] = SharedKlineInterval.OneMinute,
        [TimeSpan.FromMinutes(3)] = SharedKlineInterval.ThreeMinutes,
        [TimeSpan.FromMinutes(5)] = SharedKlineInterval.FiveMinutes,
        [TimeSpan.FromMinutes(15)] = SharedKlineInterval.FifteenMinutes,
        [TimeSpan.FromMinutes(30)] = SharedKlineInterval.ThirtyMinutes,
        [TimeSpan.FromHours(1)] = SharedKlineInterval.OneHour,
        [TimeSpan.FromHours(2)] = SharedKlineInterval.TwoHours,
        [TimeSpan.FromHours(4)] = SharedKlineInterval.FourHours,
        [TimeSpan.FromHours(6)] = SharedKlineInterval.SixHours,
        [TimeSpan.FromHours(8)] = SharedKlineInterval.EightHours,
        [TimeSpan.FromHours(12)] = SharedKlineInterval.TwelveHours,
        [TimeSpan.FromDays(1)] = SharedKlineInterval.OneDay,
        [TimeSpan.FromDays(7)] = SharedKlineInterval.OneWeek
    };

    // Constructing an ExchangeRestClient loads every exchange SDK CryptoClients.Net bundles (see
    // DirectExchangeTradingClient's client cache) - so only once, and only when market data is first needed.
    private readonly Lazy<IExchangeRestClient> _client;
    private readonly IReadOnlyDictionary<string, FeeSchedule> _fees;
    private readonly ConcurrentDictionary<string, (DateTime FetchedAt, IReadOnlyList<SharedFuturesSymbol> Symbols)> _symbolCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<IReadOnlyList<string>> _supportedExchanges;

    /// <param name="client">Null = a new public (credential-less) CryptoClients.Net client.</param>
    /// <param name="feeOverrides">Replaces/extends <see cref="DefaultFees"/> per exchange.</param>
    public ExchangePerpMarketDataSource(IExchangeRestClient? client = null, IReadOnlyDictionary<string, FeeSchedule>? feeOverrides = null)
    {
        _client = new Lazy<IExchangeRestClient>(() => client ?? new ExchangeRestClient());
        var fees = new Dictionary<string, FeeSchedule>(DefaultFees, StringComparer.OrdinalIgnoreCase);
        foreach (var (exchange, fee) in feeOverrides ?? new Dictionary<string, FeeSchedule>())
        {
            fees[exchange] = fee;
        }

        _fees = fees;
        _supportedExchanges = new Lazy<IReadOnlyList<string>>(() =>
        {
            var symbolExchanges = Client.GetFuturesSymbolClients(TradingMode.PerpetualLinear).Select(c => c.Exchange).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Client.GetKlineClients(TradingMode.PerpetualLinear)
                .Select(c => c.Exchange)
                .Where(symbolExchanges.Contains)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        });
    }

    private IExchangeRestClient Client => _client.Value;

    public IReadOnlyList<string> SupportedExchanges => _supportedExchanges.Value;

    public async Task<IReadOnlyList<PerpSymbolInfo>> GetSymbolsAsync(string exchange, CancellationToken ct = default)
        => (await GetSharedSymbolsAsync(exchange, ct)).Select(s => ToInfo(exchange, s, maintenanceMarginRate: null)).ToList();

    public async Task<PerpSymbolInfo> GetSymbolAsync(string exchange, string symbol, CancellationToken ct = default)
    {
        var shared = await FindSharedSymbolAsync(exchange, symbol, ct);
        var maintenanceMarginRate = string.Equals(exchange, "Bybit", StringComparison.OrdinalIgnoreCase)
            ? await GetBybitMaintenanceMarginRateAsync(shared.Name, ct)
            : null;
        return ToInfo(exchange, shared, maintenanceMarginRate);
    }

    public int GetKlinePageSize(string exchange)
    {
        var options = KlineClient(exchange).GetKlinesOptions;
        if (!options.TimePeriodFilterSupport)
        {
            throw new MarketDataException($"{exchange} unterstützt keine Kerzenabfrage nach Zeitraum.");
        }

        return options.MaxLimit;
    }

    public async Task<IReadOnlyList<Candle>> GetKlinesAsync(string exchange, string symbol, TimeSpan interval, DateTime from, DateTime to,
        CancellationToken ct = default)
    {
        if (!Intervals.TryGetValue(interval, out var sharedInterval))
        {
            throw new MarketDataException($"Kerzen-Intervall {interval} wird nicht unterstützt.");
        }

        var bitget = string.Equals(exchange, "Bitget", StringComparison.OrdinalIgnoreCase);
        if (bitget && to - from > BitgetMaxSpan)
        {
            var parts = new List<Candle>();
            for (var start = from; start < to; start += BitgetMaxSpan)
            {
                parts.AddRange(await GetKlinesAsync(exchange, symbol, interval, start, start + BitgetMaxSpan < to ? start + BitgetMaxSpan : to, ct));
            }

            return parts;
        }

        var shared = await FindSharedSymbolAsync(exchange, symbol, ct);
        if (bitget && BitgetCandlesHorizon(interval) is { } horizon && to <= DateTime.UtcNow - horizon)
        {
            // Beyond what "candles" keeps it always answers empty - one request saved per window.
            return await GetBitgetHistoryAsync(shared.Name, interval, from, to, ct);
        }

        List<Candle> candles;
        if (bitget && BitgetUtcInterval(interval) is { } utcInterval)
        {
            candles = await GetBitgetUtcCandlesAsync(shared.Name, utcInterval, from, to, GetKlinePageSize(exchange), ct);
        }
        else
        {
            var request = new GetKlinesRequest(shared.SharedSymbol, sharedInterval, from, to, GetKlinePageSize(exchange), exchangeParameters: Parameters(exchange));
            var result = await KlineClient(exchange).GetKlinesAsync(request, null, ct);
            if (!result.Success)
            {
                // CryptoExchange.Net reports a cancelled request as a failed result, not as an exception - without this a
                // cancelled backtest download surfaced as "Kerzen … konnten nicht geladen werden:" (seen live).
                ct.ThrowIfCancellationRequested();
                throw new MarketDataException($"Kerzen von {exchange} {symbol} konnten nicht geladen werden: {result.Error?.Message}");
            }

            candles = result.Data
                .Where(k => k.OpenTime >= from && k.OpenTime < to)
                .OrderBy(k => k.OpenTime)
                .Select(k => ToCandle(k.OpenTime, k.OpenPrice, k.HighPrice, k.LowPrice, k.ClosePrice, k.Volume))
                .ToList();
        }

        if (bitget && (candles.Count == 0 || candles[0].OpenTime > from))
        {
            candles.InsertRange(0, await GetBitgetHistoryAsync(shared.Name, interval, from, candles.Count == 0 ? to : candles[0].OpenTime, ct));
        }

        return candles;
    }

    /// <summary>How far back Bitget's "candles" endpoint reaches, a little below what was measured 2026-10-25 (1m-15m
    /// ~30-45 days, 1h ~52-59 days, 4h ~180-240 days); null = not measured, always ask it.</summary>
    private static TimeSpan? BitgetCandlesHorizon(TimeSpan interval)
        => interval <= TimeSpan.FromMinutes(15) ? TimeSpan.FromDays(30)
            : interval <= TimeSpan.FromHours(1) ? TimeSpan.FromDays(50)
            : interval <= TimeSpan.FromHours(4) ? TimeSpan.FromDays(180)
            : null;

    /// <summary>
    /// The part of [<paramref name="from"/>, <paramref name="to"/>) Bitget's "candles" endpoint left out, from its
    /// "history-candles" endpoint. "candles" - the only one SharedApis uses, up to Bitget.Net 4.10 - reaches back only
    /// ~31 days for 1m and treats the start time as EXCLUSIVE, so every download window lost its first candle (seen
    /// live: a backtest over July found no data, a 30-day run one missing minute every 999 minutes). "history-candles"
    /// has the full history (1m: > 400 days, probed 2026-10-25) with an inclusive start, but at most 200 candles a call.
    /// </summary>
    private async Task<List<Candle>> GetBitgetHistoryAsync(string symbol, TimeSpan interval, DateTime from, DateTime to, CancellationToken ct)
    {
        var bitgetInterval = BitgetUtcInterval(interval) ?? (BitgetFuturesKlineInterval)(int)interval.TotalSeconds;
        var page = interval * BitgetHistoryPageSize < BitgetMaxSpan ? interval * BitgetHistoryPageSize : BitgetMaxSpan;
        var candles = new List<Candle>();
        for (var start = from; start < to; start += page)
        {
            var end = start + page < to ? start + page : to;
            var result = await Client.Bitget.FuturesApiV2.ExchangeData.GetHistoricalKlinesAsync(BitgetProductTypeV2.UsdtFutures, symbol, bitgetInterval,
                start, end, BitgetHistoryPageSize, ct);
            if (!result.Success)
            {
                ct.ThrowIfCancellationRequested(); // see GetKlinesAsync
                throw new MarketDataException($"Kerzen von Bitget {symbol} konnten nicht geladen werden: {result.Error?.Message}");
            }

            candles.AddRange(result.Data
                .Where(k => k.OpenTime >= start && k.OpenTime < end)
                .OrderBy(k => k.OpenTime)
                .Select(k => ToCandle(k.OpenTime, k.OpenPrice, k.HighPrice, k.LowPrice, k.ClosePrice, k.Volume)));
        }

        return candles;
    }

    /// <summary>
    /// Bitget's plain 6h/12h/1D candles - the only ones SharedApis asks for - open at midnight UTC+8, i.e. 16:00 UTC, off
    /// the UTC grid the store and CandleSeries require (seen live 2026-10-27: the bot chart's 1D stayed empty, every daily
    /// candle was rejected as "not aligned"). Its "…utc" variants open at midnight UTC. Shorter intervals divide 16:00.
    /// </summary>
    private static BitgetFuturesKlineInterval? BitgetUtcInterval(TimeSpan interval)
        => interval == TimeSpan.FromHours(6) ? BitgetFuturesKlineInterval.SixHourUtc
            : interval == TimeSpan.FromHours(12) ? BitgetFuturesKlineInterval.TwelfHourUtc
            : interval == TimeSpan.FromDays(1) ? BitgetFuturesKlineInterval.OneDayUtc
            : null;

    /// <summary>Bitget's "candles" endpoint with a UTC interval (<see cref="BitgetUtcInterval"/>) - natively, SharedApis has
    /// no way to ask for those. Same exclusive start as through SharedApis; the caller fills the head from history.</summary>
    private async Task<List<Candle>> GetBitgetUtcCandlesAsync(string symbol, BitgetFuturesKlineInterval interval, DateTime from, DateTime to,
        int limit, CancellationToken ct)
    {
        var result = await Client.Bitget.FuturesApiV2.ExchangeData.GetKlinesAsync(BitgetProductTypeV2.UsdtFutures, symbol, interval,
            startTime: from, endTime: to, limit: limit, ct: ct);
        if (!result.Success)
        {
            ct.ThrowIfCancellationRequested(); // see GetKlinesAsync
            throw new MarketDataException($"Kerzen von Bitget {symbol} konnten nicht geladen werden: {result.Error?.Message}");
        }

        return result.Data
            .Where(k => k.OpenTime >= from && k.OpenTime < to)
            .OrderBy(k => k.OpenTime)
            .Select(k => ToCandle(k.OpenTime, k.OpenPrice, k.HighPrice, k.LowPrice, k.ClosePrice, k.Volume))
            .ToList();
    }

    private static Candle ToCandle(DateTime openTime, decimal open, decimal high, decimal low, decimal close, decimal volume)
        => new(DateTime.SpecifyKind(openTime, DateTimeKind.Utc), open, high, low, close, volume);

    public int GetFundingPageSize(string exchange) => FundingClient(exchange).GetFundingRateHistoryOptions.MaxLimit;

    public async Task<IReadOnlyList<FundingPoint>> GetFundingHistoryAsync(string exchange, string symbol, DateTime from, DateTime to,
        CancellationToken ct = default)
    {
        var shared = await FindSharedSymbolAsync(exchange, symbol, ct);
        var request = new GetFundingRateHistoryRequest(shared.SharedSymbol, from, to, GetFundingPageSize(exchange), exchangeParameters: Parameters(exchange));
        var points = new List<SharedFundingRate>();
        PageRequest? page = null;
        for (var pages = 0; pages < MaxFundingPages; pages++)
        {
            var result = await FundingClient(exchange).GetFundingRateHistoryAsync(request, page, ct);
            if (!result.Success)
            {
                ct.ThrowIfCancellationRequested(); // see GetKlinesAsync
                throw new MarketDataException($"Funding-Historie von {exchange} {symbol} konnte nicht geladen werden: {result.Error?.Message}");
            }

            points.AddRange(result.Data);

            // Exchanges without a time filter (Bitget: page number only, newest first) answer with the newest page
            // whatever the range - follow their pages back until the range is reached (seen live: no funding for July).
            if (result.NextPageRequest is not { } next)
            {
                break;
            }

            page = next;
        }

        return points
            .Where(f => f.Timestamp >= from && f.Timestamp < to)
            .DistinctBy(f => f.Timestamp)
            .OrderBy(f => f.Timestamp)
            .Select(f => new FundingPoint(DateTime.SpecifyKind(f.Timestamp, DateTimeKind.Utc), f.FundingRate))
            .ToList();
    }

    private IKlineRestClient KlineClient(string exchange)
        => Client.GetKlineClient(TradingMode.PerpetualLinear, exchange)
           ?? throw new MarketDataException($"{exchange} bietet keine Perpetual-Kerzen an.");

    private IFundingRateRestClient FundingClient(string exchange)
        => Client.GetFundingRateClient(TradingMode.PerpetualLinear, exchange)
           ?? throw new MarketDataException($"{exchange} bietet keine Funding-Historie an.");

    private async Task<IReadOnlyList<SharedFuturesSymbol>> GetSharedSymbolsAsync(string exchange, CancellationToken ct)
    {
        if (_symbolCache.TryGetValue(exchange, out var cached) && DateTime.UtcNow - cached.FetchedAt < SymbolCacheDuration)
        {
            return cached.Symbols;
        }

        var client = Client.GetFuturesSymbolClient(TradingMode.PerpetualLinear, exchange)
                     ?? throw new MarketDataException($"{exchange} bietet keine Perpetual-Symbole an.");
        var result = await client.GetFuturesSymbolsAsync(new GetSymbolsRequest(TradingMode.PerpetualLinear, Parameters(exchange)), ct);
        if (!result.Success)
        {
            ct.ThrowIfCancellationRequested(); // see GetKlinesAsync
            throw new MarketDataException($"Symbole von {exchange} konnten nicht geladen werden: {result.Error?.Message}");
        }

        IReadOnlyList<SharedFuturesSymbol> symbols = result.Data
            .Where(s => s.TradingMode == TradingMode.PerpetualLinear && s.DeliveryTime == null && s.Trading
                        && string.Equals(s.QuoteAsset, QuoteAsset, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _symbolCache[exchange] = (DateTime.UtcNow, symbols);
        return symbols;
    }

    private async Task<SharedFuturesSymbol> FindSharedSymbolAsync(string exchange, string symbol, CancellationToken ct)
        => (await GetSharedSymbolsAsync(exchange, ct)).FirstOrDefault(s => string.Equals(s.Name, symbol, StringComparison.OrdinalIgnoreCase))
           ?? throw new MarketDataException($"{symbol} ist auf {exchange} kein handelbares USDT-Perpetual.");

    private async Task<decimal?> GetBybitMaintenanceMarginRateAsync(string symbol, CancellationToken ct)
    {
        try
        {
            var result = await Client.Bybit.V5Api.ExchangeData.GetRiskLimitAsync(Category.Linear, symbol, ct: ct);
            if (!result.Success)
            {
                ct.ThrowIfCancellationRequested();
                return null;
            }

            // Lowest risk tier = the tier a bot-sized position sits in.
            var tier = result.Data.List.FirstOrDefault(t => t.IsLowestRisk) ?? result.Data.List.OrderBy(t => t.RiskLimitValue).FirstOrDefault();
            return tier?.MaintenanceMargin;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private PerpSymbolInfo ToInfo(string exchange, SharedFuturesSymbol symbol, decimal? maintenanceMarginRate)
    {
        var assumptions = new List<string>();
        var contractSize = symbol.ContractSize is > 0 ? symbol.ContractSize.Value : 1m;
        if (contractSize != 1m)
        {
            assumptions.Add(string.Create(CultureInfo.InvariantCulture,
                $"Kontraktgröße {contractSize}: Mengen wurden in die Basiswährung umgerechnet."));
        }

        var fees = _fees.TryGetValue(exchange, out var known) ? known : GenericFees;
        if (!_fees.ContainsKey(exchange))
        {
            assumptions.Add("Gebühren: generischer Standardwert 0,02 % / 0,06 % – die Börse ist nicht in der Gebührentabelle.");
        }

        var maxLeverage = symbol.MaxLongLeverage is { } longLeverage && symbol.MaxShortLeverage is { } shortLeverage
            ? Math.Min(longLeverage, shortLeverage)
            : symbol.MaxLongLeverage ?? symbol.MaxShortLeverage;
        if (maxLeverage == null)
        {
            assumptions.Add("Max. Hebel des Symbols unbekannt – der Hebel kann nicht geprüft werden.");
        }

        if (maintenanceMarginRate == null)
        {
            assumptions.Add("Maintenance-Margin-Rate unbekannt – es wird mit 1 % gerechnet.");
        }

        var rules = new SymbolTradingRules(
            TickSize: TickSize(exchange, symbol),
            QtyStep: (Step(symbol.QuantityStep, symbol.QuantityDecimals) ?? 0m) * contractSize,
            MinQty: (symbol.MinTradeQuantity ?? 0m) * contractSize,
            MinNotional: symbol.MinNotionalValue ?? 0m,
            MaxLeverage: maxLeverage,
            MaintenanceMarginRate: maintenanceMarginRate,
            MakerFeeRate: fees.Maker,
            TakerFeeRate: fees.Taker);

        return new PerpSymbolInfo(exchange, symbol.Name, symbol.BaseAsset, symbol.QuoteAsset, rules, ListingTime: null, assumptions);
    }

    private static decimal TickSize(string exchange, SharedFuturesSymbol symbol)
    {
        // Bitget's "priceEndStep" (PriceStep) is the step of the LAST decimal: tick = step × 10^-decimals.
        if (string.Equals(exchange, "Bitget", StringComparison.OrdinalIgnoreCase) && symbol.PriceStep is { } endStep && symbol.PriceDecimals is { } decimals)
        {
            return endStep * Pow10(-decimals);
        }

        return Step(symbol.PriceStep, symbol.PriceDecimals) ?? 0m;
    }

    private static decimal? Step(decimal? step, int? decimals)
        => step is > 0 ? step : decimals is { } d ? Pow10(-d) : null;

    private static decimal Pow10(int exponent)
    {
        var value = 1m;
        for (var i = 0; i < Math.Abs(exponent); i++)
        {
            value = exponent < 0 ? value / 10 : value * 10;
        }

        return value;
    }

    /// <summary>Same per-exchange required parameters as DirectExchangeTradingClient: Bitget needs the product type,
    /// GateIo (and harmlessly others) the settle asset.</summary>
    private static ExchangeParameters Parameters(string exchange)
        => string.Equals(exchange, "Bitget", StringComparison.OrdinalIgnoreCase)
            ? new ExchangeParameters(new ExchangeParameter(exchange, "ProductType", "UsdtFutures"))
            : new ExchangeParameters(new ExchangeParameter(exchange, "SettleAsset", QuoteAsset));
}
