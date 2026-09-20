using CryptoManager.Net.Database;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.TradingView;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CryptoManager.Net.Controllers;

/// <summary>
/// Serves indicator data pulled from TradingView.
/// </summary>
/// <remarks>
/// The whole point of putting this on the server rather than into a client is that every consumer - the
/// Blazor web UI, the MAUI app and the CryptoSeeker POC - gets the same data from one place, and the
/// account credentials live in exactly one process. See doc/TradingView-Indikatoren-POC-Plan.md.
///
/// Responses are cached briefly: an indicator's values only change when a new candle closes, and each miss
/// costs a full chart session against TradingView.
/// </remarks>
[Route("[controller]")]
[AllowAnonymous]
[ResponseCache(Duration = 30, VaryByQueryKeys = ["*"])]
public class TradingViewController : ApiController
{
    private const int _defaultBars = 300;
    private const int _maxBars = 5000;

    private readonly ILogger _logger;
    private readonly ITradingViewStudyService _studyService;

    public TradingViewController(
        ILogger<TradingViewController> logger,
        TrackerContext dbContext,
        ITradingViewStudyService studyService) : base(dbContext)
    {
        _logger = logger;
        _studyService = studyService;
    }

    /// <summary>
    /// Runs one indicator and returns its time series and drawn price levels.
    /// </summary>
    /// <param name="symbol">Fully qualified TradingView symbol, e.g. "BINANCE:BTCUSDT".</param>
    /// <param name="interval">"1h", "4h", "1d" - or a TradingView resolution such as "60".</param>
    /// <param name="pineId">Script id, e.g. "STD;RSI" or "PUB;&lt;hash&gt;".</param>
    /// <param name="pineVersion">Script version, or omitted for the latest one.</param>
    /// <param name="bars">How many candles to load.</param>
    [HttpGet("study")]
    public async Task<ApiResult<ApiTradingViewStudy>> GetStudyAsync(
        string symbol,
        string interval,
        string pineId,
        string? pineVersion = null,
        int bars = _defaultBars,
        CancellationToken ct = default)
    {
        if (bars < 1 || bars > _maxBars)
            return ApiResult<ApiTradingViewStudy>.Error(ApiErrors.InvalidTradingViewBarCount(_maxBars));

        if (!_studyService.IsConfigured)
            return ApiResult<ApiTradingViewStudy>.Error(ApiErrors.TradingViewNotConfigured);

        try
        {
            var result = await _studyService.GetStudyAsync(
                new TvStudyRequest(symbol, interval, bars, pineId, pineVersion), ct);

            return ApiResult<ApiTradingViewStudy>.Ok(Map(result));
        }
        catch (TradingViewAccessDeniedException)
        {
            return ApiResult<ApiTradingViewStudy>.Error(ApiErrors.TradingViewAccessDenied(pineId));
        }
        catch (TradingViewException ex)
        {
            _logger.LogWarning(ex, "TradingView study {PineId} on {Symbol} failed", pineId, symbol);
            return ApiResult<ApiTradingViewStudy>.Error(ApiErrors.TradingViewRequestFailed(ex.Message));
        }
    }

    /// <summary>
    /// Returns a script's declared inputs and plot names without running it. Useful to find out what an
    /// indicator can be configured with before asking for its data.
    /// </summary>
    [HttpGet("script")]
    public async Task<ApiResult<ApiTradingViewScript>> GetScriptAsync(
        string pineId,
        string? pineVersion = null,
        CancellationToken ct = default)
    {
        try
        {
            var script = await _studyService.GetScriptAsync(pineId, pineVersion, ct);

            return ApiResult<ApiTradingViewScript>.Ok(new ApiTradingViewScript
            {
                PineId = script.PineId,
                Version = script.Version,
                Description = script.Description,
                PlotNames = script.PlotNames,
                Inputs = script.Inputs.Select(input => new ApiTradingViewScriptInput
                {
                    Id = input.Id,
                    Name = input.Name,
                    Type = input.Type,
                    DefaultValue = input.DefaultValue?.ToString()
                }).ToList()
            });
        }
        catch (TradingViewAccessDeniedException)
        {
            return ApiResult<ApiTradingViewScript>.Error(ApiErrors.TradingViewAccessDenied(pineId));
        }
        catch (TradingViewException ex)
        {
            _logger.LogWarning(ex, "Reading TradingView script {PineId} failed", pineId);
            return ApiResult<ApiTradingViewScript>.Error(ApiErrors.TradingViewRequestFailed(ex.Message));
        }
    }

    private static ApiTradingViewStudy Map(TvStudyResult result) => new()
    {
        PineId = result.PineId,
        PineVersion = result.PineVersion,
        Description = result.Description,
        PlotNames = result.PlotNames,
        Bars = result.Bars.Select(bar => new ApiTradingViewStudyBar
        {
            Time = bar.TimeUtc,
            Values = bar.Values
        }).ToList(),
        Levels = result.Levels.Select(level => new ApiTradingViewLevel
        {
            Kind = level.Kind.ToString(),
            Price = level.Price,
            PriceTo = level.PriceTo,
            From = level.FromUtc,
            To = level.ToUtc,
            Text = level.Text,
            Color = level.Color
        }).ToList()
    };
}
