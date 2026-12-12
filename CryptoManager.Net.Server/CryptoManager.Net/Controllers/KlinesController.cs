using CryptoClients.Net.Interfaces;
using CryptoExchange.Net.Objects.Errors;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Models.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Controllers;

[Route("[controller]")]
[AllowAnonymous]
[ResponseCache(Duration = 10, VaryByQueryKeys = ["*"])]
public class KlinesController : ApiController
{
    private const int _defaultLimit = 500;
    private const int _maxLimit = 5000;

    private static readonly Dictionary<string, SharedKlineInterval> _intervals = new()
    {
        ["1m"] = SharedKlineInterval.OneMinute,
        ["5m"] = SharedKlineInterval.FiveMinutes,
        ["15m"] = SharedKlineInterval.FifteenMinutes,
        ["30m"] = SharedKlineInterval.ThirtyMinutes,
        ["1h"] = SharedKlineInterval.OneHour,
        ["4h"] = SharedKlineInterval.FourHours,
        ["1d"] = SharedKlineInterval.OneDay,
    };

    private readonly ILogger _logger;
    private readonly IExchangeRestClient _restClient;

    public KlinesController(ILogger<KlinesController> logger, TrackerContext dbContext, IExchangeRestClient restClient) : base(dbContext)
    {
        _logger = logger;
        _restClient = restClient;
    }

    [HttpGet]
    public async Task<ApiResult<IEnumerable<ApiKline>>> GetKlinesAsync(
        string symbolId,
        string interval,
        DateTime? startTime = null,
        DateTime? endTime = null,
        int limit = _defaultLimit)
    {
        var symbol = await _dbContext.Symbols.AsNoTracking().SingleOrDefaultAsync(x => x.Id == symbolId);
        if (symbol == null)
        {
            _logger.LogDebug("Symbol with id {SymbolId} not found", symbolId);
            return ApiResult<IEnumerable<ApiKline>>.Error(ErrorType.UnknownSymbol, null, "Symbol not found");
        }

        if (!_intervals.TryGetValue(interval, out var sharedInterval))
            return ApiResult<IEnumerable<ApiKline>>.Error(ApiErrors.InvalidKlineInterval(interval));

        if (limit < 1 || limit > _maxLimit)
            return ApiResult<IEnumerable<ApiKline>>.Error(ApiErrors.InvalidKlineLimit(_maxLimit));

        var klineClient = _restClient.GetKlineClient(TradingMode.Spot, symbol.Exchange);
        if (klineClient == null)
        {
            _logger.LogDebug("No kline client available for exchange {Exchange}", symbol.Exchange);
            return ApiResult<IEnumerable<ApiKline>>.Error(ErrorType.InvalidOperation, null, $"Klines are not supported for exchange '{symbol.Exchange}'");
        }

        var sharedSymbol = new SharedSymbol(TradingMode.Spot, symbol.BaseAsset, symbol.QuoteAsset);
        var request = new GetKlinesRequest(sharedSymbol, sharedInterval, startTime, endTime, limit);

        // Klines is paged by the SDK's own Shared API pagination (`NextPageRequest`), which some exchanges
        // use to span multiple upstream requests for a single time range beyond their own per-call limit.
        // Results are keyed by OpenTime to dedupe any overlap between pages before sorting ascending.
        var candles = new Dictionary<DateTime, SharedKline>();
        PageRequest? nextPage = null;
        var maxIterations = Math.Max(20, limit / 50 + 10);
        for (var i = 0; i < maxIterations; i++)
        {
            var result = await klineClient.GetKlinesAsync(request, nextPage);
            if (!result.Success)
            {
                _logger.LogDebug("Failed to get klines for {SymbolId}: {Error}", symbolId, result.Error?.Message);
                return ApiResult<IEnumerable<ApiKline>>.Error(ErrorType.Unknown, null, result.Error?.Message ?? "Failed to retrieve klines from exchange");
            }

            foreach (var candle in result.Data)
                candles[candle.OpenTime] = candle;

            nextPage = result.NextPageRequest;
            if (nextPage == null || candles.Count >= limit)
                break;
        }

        var data = candles.Values
            .OrderBy(x => x.OpenTime)
            .Take(limit)
            .Select(x => new ApiKline
            {
                OpenTime = x.OpenTime,
                OpenPrice = x.OpenPrice,
                HighPrice = x.HighPrice,
                LowPrice = x.LowPrice,
                ClosePrice = x.ClosePrice,
                Volume = x.Volume
            });

        return ApiResult<IEnumerable<ApiKline>>.Ok(data);
    }
}
