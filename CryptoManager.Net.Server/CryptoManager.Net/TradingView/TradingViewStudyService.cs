using Microsoft.Extensions.Options;

namespace CryptoManager.Net.TradingView;

/// <summary>
/// Runs TradingView indicators on behalf of the UI.
/// </summary>
public interface ITradingViewStudyService
{
    /// <summary>Whether the bridge is configured well enough to be used.</summary>
    bool IsConfigured { get; }

    /// <summary>Runs one indicator and returns its series, drawn objects and the underlying candles.</summary>
    Task<TvStudyResult> GetStudyAsync(TvStudyRequest request, CancellationToken ct);

    /// <summary>Reads a script's metadata without running it - useful to list its inputs and plots.</summary>
    Task<PineScriptMetadata> GetScriptAsync(string pineId, string? version, CancellationToken ct);
}

/// <inheritdoc />
public class TradingViewStudyService : ITradingViewStudyService, IDisposable
{
    private readonly PineFacadeClient _pineFacade;
    private readonly TradingViewAuthTokenProvider _authTokenProvider;
    private readonly TradingViewCache _cache;
    private readonly IOptions<TradingViewOptions> _options;
    private readonly ILogger<TradingViewStudyService> _logger;

    /// <summary>
    /// Caps how many chart sessions talk to TradingView at once. The account's own limit is higher; staying
    /// below it on purpose keeps room for using TradingView in a browser at the same time.
    /// </summary>
    private readonly SemaphoreSlim _sessionLimit;

    public TradingViewStudyService(
        PineFacadeClient pineFacade,
        TradingViewAuthTokenProvider authTokenProvider,
        TradingViewCache cache,
        IOptions<TradingViewOptions> options,
        ILogger<TradingViewStudyService> logger)
    {
        _pineFacade = pineFacade;
        _authTokenProvider = authTokenProvider;
        _cache = cache;
        _options = options;
        _logger = logger;
        _sessionLimit = new SemaphoreSlim(Math.Max(1, options.Value.MaxParallelChartSessions));
    }

    public bool IsConfigured => _options.Value.Enabled && _authTokenProvider.IsConfigured;

    public Task<PineScriptMetadata> GetScriptAsync(string pineId, string? version, CancellationToken ct) =>
        _pineFacade.GetScriptAsync(pineId, version, ct);

    public async Task<TvStudyResult> GetStudyAsync(TvStudyRequest request, CancellationToken ct)
    {
        if (!IsConfigured)
            throw new TradingViewException(
                "The TradingView bridge is not configured. Without credentials only the legacy "
                + "tv-basicstudies indicators work - run tools/Update-TradingViewSession.ps1 to record a "
                + "session.");

        // Persisted in SQLite rather than only the "study" endpoint's 30s HTTP response cache, so a server
        // restart does not force every consumer (Blazor UI, MAUI app, CryptoSeeker) to re-run a chart
        // session for a result that is still fresh enough to reuse.
        var cached = await _cache.GetStudyAsync(request);
        if (cached is not null)
            return cached;

        var script = await _pineFacade.GetScriptAsync(request.PineId, request.PineVersion, ct);

        // Minted per request rather than stored: the token lives four hours, the cookies behind it live far
        // longer - see TradingViewAuthTokenProvider.
        var authToken = await _authTokenProvider.GetTokenAsync(ct);

        // A history request pages back in TradingViewChartSession.HistoryPageSize chunks, each its own
        // round trip - the single RequestTimeoutSeconds budget that's enough for one page would starve a
        // multi-page backtesting pull, so it's multiplied by how many pages this request actually needs.
        var pageCount = 1 + (int)Math.Ceiling(Math.Max(0, request.HistoryBars) / (double)TradingViewChartSession.HistoryPageSize);
        var timeoutSeconds = _options.Value.RequestTimeoutSeconds * pageCount;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        await _sessionLimit.WaitAsync(timeout.Token);
        try
        {
            await using var session = new TradingViewChartSession(_logger);
            var result = await session.LoadStudyAsync(request, script, authToken, timeout.Token);

            _logger.LogInformation(
                "TradingView study {PineId} on {Symbol}/{Interval}: {Bars} bars, {Levels} drawn objects",
                script.PineId, request.Symbol, request.Interval, result.Bars.Count, result.Levels.Count);

            await _cache.SetStudyAsync(request, result, TimeSpan.FromSeconds(_options.Value.StudyCacheSeconds));
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TradingViewException(
                $"TradingView did not answer within {timeoutSeconds}s for "
                + $"'{request.PineId}' on {request.Symbol}.");
        }
        finally
        {
            _sessionLimit.Release();
        }
    }

    public void Dispose() => _sessionLimit.Dispose();
}
