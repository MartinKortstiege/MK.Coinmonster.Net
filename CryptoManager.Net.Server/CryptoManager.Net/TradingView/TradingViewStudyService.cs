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
        IOptions<TradingViewOptions> options,
        ILogger<TradingViewStudyService> logger)
    {
        _pineFacade = pineFacade;
        _authTokenProvider = authTokenProvider;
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

        var script = await _pineFacade.GetScriptAsync(request.PineId, request.PineVersion, ct);

        // Minted per request rather than stored: the token lives four hours, the cookies behind it live far
        // longer - see TradingViewAuthTokenProvider.
        var authToken = await _authTokenProvider.GetTokenAsync(ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.Value.RequestTimeoutSeconds));

        await _sessionLimit.WaitAsync(timeout.Token);
        try
        {
            await using var session = new TradingViewChartSession(_logger);
            var result = await session.LoadStudyAsync(request, script, authToken, timeout.Token);

            _logger.LogInformation(
                "TradingView study {PineId} on {Symbol}/{Interval}: {Bars} bars, {Levels} drawn objects",
                script.PineId, request.Symbol, request.Interval, result.Bars.Count, result.Levels.Count);

            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TradingViewException(
                $"TradingView did not answer within {_options.Value.RequestTimeoutSeconds}s for "
                + $"'{request.PineId}' on {request.Symbol}.");
        }
        finally
        {
            _sessionLimit.Release();
        }
    }

    public void Dispose() => _sessionLimit.Dispose();
}
