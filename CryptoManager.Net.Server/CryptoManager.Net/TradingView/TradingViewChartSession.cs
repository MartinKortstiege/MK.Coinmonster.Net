using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace CryptoManager.Net.TradingView;

/// <summary>
/// One request against TradingView's chart socket: connect, resolve a symbol, load a price series, run an
/// indicator on it, collect the result, disconnect.
/// </summary>
/// <remarks>
/// A session is deliberately short lived and handles exactly one indicator. Holding sessions open would be
/// cheaper on the wire, but each one occupies a study slot of the account, and the slots are the scarce
/// resource here - see <see cref="TradingViewOptions.MaxStudiesPerChartSession"/>.
/// </remarks>
internal sealed class TradingViewChartSession : IAsyncDisposable
{
    private const string SocketUrl = "wss://data.tradingview.com/socket.io/websocket?from=chart&type=chart";
    private const string PineStudyType = "Script@tv-scripting-101!";

    private const string SeriesId = "sds_1";
    private const string SymbolId = "sds_sym_1";
    private const string StudyId = "st_1";

    /// <summary>
    /// The most bars asked for in a single <c>request_more_data</c> call. A real recorded session got back
    /// 3854 bars from one call with no sign of a smaller server-side cap, but paging in bounded chunks
    /// keeps any single WebSocket message (and the completion wait) bounded too, rather than gambling on
    /// however large a history request turns out to be. Internal rather than private so
    /// <see cref="TradingViewStudyService"/> can size its timeout off the same number of pages this actually
    /// takes.
    /// </summary>
    internal const int HistoryPageSize = 5000;

    private readonly ClientWebSocket _socket = new();
    private readonly string _chartSession = "cs_" + Guid.NewGuid().ToString("N")[..12];
    private readonly ILogger _logger;

    public TradingViewChartSession(ILogger logger)
    {
        _logger = logger;

        _socket.Options.SetRequestHeader("Origin", "https://www.tradingview.com");
        _socket.Options.SetRequestHeader("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
    }

    /// <summary>
    /// Runs one indicator and returns its series, its drawn objects and the underlying candles.
    /// </summary>
    public async Task<TvStudyResult> LoadStudyAsync(
        TvStudyRequest request,
        PineScriptMetadata script,
        string authToken,
        CancellationToken ct)
    {
        await _socket.ConnectAsync(new Uri(SocketUrl), ct);

        await SendAsync("set_auth_token", ct, authToken);
        await SendAsync("chart_create_session", ct, _chartSession, "");
        await SendAsync("switch_timezone", ct, _chartSession, "Etc/UTC");
        await SendAsync("resolve_symbol", ct, _chartSession, SymbolId, BuildSymbolSpec(request.Symbol));
        await SendAsync("create_series", ct,
            _chartSession, SeriesId, "s1", SymbolId,
            TradingViewProtocol.ToResolution(request.Interval), request.BarCount, "");
        await SendAsync("create_study", ct,
            _chartSession, StudyId, "st1", SeriesId, PineStudyType, BuildInputs(request, script));

        return await CollectAsync(request, script, ct);
    }

    /// <summary>
    /// TradingView expects the symbol as a JSON object prefixed with "=".
    /// </summary>
    private static string BuildSymbolSpec(string symbol) =>
        "=" + JsonSerializer.Serialize(new { symbol, adjustment = "splits" });

    /// <summary>
    /// Assembles the create_study input object: the compiled code, the script's identity, and one entry per
    /// declared input. Callers can override individual values; everything else keeps the script's default.
    /// </summary>
    private static Dictionary<string, object?> BuildInputs(TvStudyRequest request, PineScriptMetadata script)
    {
        var inputs = new Dictionary<string, object?>
        {
            ["text"] = script.CompiledCode,
            ["pineId"] = script.PineId,
            ["pineVersion"] = script.Version
        };

        foreach (var input in script.Inputs)
        {
            var value = request.InputOverrides is not null
                        && request.InputOverrides.TryGetValue(input.Id, out var overridden)
                ? overridden
                : input.DefaultValue;

            // Colours are declared as CSS text but only accepted as a packed ARGB number - sending the text
            // makes the study fail server side with a NumberFormatException.
            if (input.Type == "color")
                value = PineColor.ToArgb(value?.ToString()) ?? value;

            // "f" marks the value as coming from the script's own defaults rather than from a user edit;
            // "t" repeats the declared type, which TradingView validates against.
            inputs[input.Id] = new { v = value, f = true, t = input.Type };
        }

        return inputs;
    }

    /// <summary>
    /// Reads frames until the indicator (and, if history was requested, every history page after it) is
    /// done, mirroring heartbeats along the way.
    /// </summary>
    /// <remarks>
    /// Confirmed from a real recorded session (artifacts/tv-protocol): "study_completed" is not a one-shot
    /// terminal event - it fires again after every "request_more_data" call too, once that page's rows have
    /// arrived (the series gets its own "series_completed" first, then the study replays
    /// study_loading -> du -> study_completed for the newly extended range). So paging back further is just
    /// sending another "request_more_data" and waiting for the next "study_completed", not a separate
    /// protocol.
    /// </remarks>
    private async Task<TvStudyResult> CollectAsync(
        TvStudyRequest request,
        PineScriptMetadata script,
        CancellationToken ct)
    {
        var candles = new SortedDictionary<int, TvCandle>();
        var barTimes = new Dictionary<int, DateTime>();
        var studyRows = new SortedDictionary<DateTime, decimal?[]>();
        var levels = new List<TvPriceLevel>();

        var remainingHistory = Math.Max(0, request.HistoryBars);
        var barsBeforeThisPage = 0;
        var barsRequestedThisPage = request.BarCount;

        var buffer = new byte[64 * 1024];
        var message = new StringBuilder();

        while (!ct.IsCancellationRequested)
        {
            message.Clear();

            WebSocketReceiveResult received;
            do
            {
                received = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);

                if (received.MessageType == WebSocketMessageType.Close)
                    throw new TradingViewException("TradingView closed the connection before the study finished.");

                message.Append(Encoding.UTF8.GetString(buffer, 0, received.Count));
            }
            while (!received.EndOfMessage);

            var raw = message.ToString();

            if (TradingViewProtocol.IsHeartbeat(raw))
            {
                await SendRawAsync(raw, ct);
                continue;
            }

            foreach (var (method, payload) in TradingViewProtocol.Decode(raw))
            {
                switch (method)
                {
                    case "timescale_update":
                    case "du":
                        ReadUpdate(payload, candles, barTimes, studyRows, levels, script);
                        break;

                    case "study_completed":
                        // How many NEW candles this page actually added. Fewer than asked for means this
                        // page ran into the beginning of the symbol's available history - asking again
                        // would just repeat the same "study_completed" forever with nothing new, so that
                        // ends paging even if the caller asked for more than exists.
                        var gained = candles.Count - barsBeforeThisPage;
                        var exhausted = gained < barsRequestedThisPage;

                        if (remainingHistory <= 0 || exhausted)
                            return Build(script, candles, studyRows, levels);

                        barsBeforeThisPage = candles.Count;
                        barsRequestedThisPage = Math.Min(remainingHistory, HistoryPageSize);
                        remainingHistory -= barsRequestedThisPage;

                        await SendAsync("request_more_data", ct, _chartSession, SeriesId, barsRequestedThisPage);
                        break;

                    case "study_error":
                    case "series_error":
                    case "symbol_error":
                    case "critical_error":
                    case "protocol_error":
                        throw new TradingViewException(
                            $"TradingView reported {method} for '{request.PineId}' on {request.Symbol}: {payload}");
                }
            }
        }

        throw new OperationCanceledException(ct);
    }

    private void ReadUpdate(
        JsonElement payload,
        SortedDictionary<int, TvCandle> candles,
        Dictionary<int, DateTime> barTimes,
        SortedDictionary<DateTime, decimal?[]> studyRows,
        List<TvPriceLevel> levels,
        PineScriptMetadata script)
    {
        if (payload.ValueKind != JsonValueKind.Array || payload.GetArrayLength() < 2)
            return;

        var body = payload[1];
        if (body.ValueKind != JsonValueKind.Object)
            return;

        if (body.TryGetProperty(SeriesId, out var series))
            ReadSeries(series, candles, barTimes);

        if (!body.TryGetProperty(StudyId, out var study))
            return;

        ReadStudyRows(study, studyRows, script);

        // Graphics have to be read after the series, so that the bar index to time map is already filled.
        levels.AddRange(StudyGraphicsParser.Parse(study, barTimes));
    }

    private static void ReadSeries(
        JsonElement series,
        SortedDictionary<int, TvCandle> candles,
        Dictionary<int, DateTime> barTimes)
    {
        if (!series.TryGetProperty("s", out var bars) || bars.ValueKind != JsonValueKind.Array)
            return;

        foreach (var bar in bars.EnumerateArray())
        {
            if (!bar.TryGetProperty("i", out var index)
                || !bar.TryGetProperty("v", out var values)
                || values.ValueKind != JsonValueKind.Array
                || values.GetArrayLength() < 6)
                continue;

            var time = FromUnixSeconds(values[0]);
            if (time is null)
                continue;

            var barIndex = index.GetInt32();
            barTimes[barIndex] = time.Value;

            candles[barIndex] = new TvCandle(
                time.Value,
                ReadDecimal(values[1]) ?? 0m,
                ReadDecimal(values[2]) ?? 0m,
                ReadDecimal(values[3]) ?? 0m,
                ReadDecimal(values[4]) ?? 0m,
                ReadDecimal(values[5]) ?? 0m);
        }
    }

    /// <summary>
    /// Reads the indicator's time series. Every row is [time, plot_0, plot_1, ...], so the values line up
    /// positionally with the plot names taken from the script metadata.
    /// </summary>
    private static void ReadStudyRows(
        JsonElement study,
        SortedDictionary<DateTime, decimal?[]> studyRows,
        PineScriptMetadata script)
    {
        if (!study.TryGetProperty("st", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return;

        foreach (var row in rows.EnumerateArray())
        {
            if (!row.TryGetProperty("v", out var values)
                || values.ValueKind != JsonValueKind.Array
                || values.GetArrayLength() < 1)
                continue;

            var time = FromUnixSeconds(values[0]);
            if (time is null)
                continue;

            var count = Math.Max(values.GetArrayLength() - 1, script.PlotNames.Count);
            var parsed = new decimal?[count];

            for (var i = 1; i < values.GetArrayLength(); i++)
                parsed[i - 1] = ReadDecimal(values[i]);

            // Later updates for the same bar replace the earlier ones - the in-progress candle is corrected
            // continuously while the session is open.
            studyRows[time.Value] = parsed;
        }
    }

    private static TvStudyResult Build(
        PineScriptMetadata script,
        SortedDictionary<int, TvCandle> candles,
        SortedDictionary<DateTime, decimal?[]> studyRows,
        List<TvPriceLevel> levels) =>
        new(
            script.PineId,
            script.Version,
            script.Description,
            script.PlotNames,
            studyRows.Select(row => new TvStudyBar(row.Key, row.Value)).ToList(),
            levels,
            candles.Values.ToList(),
            script.Plots);

    private static DateTime? FromUnixSeconds(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number)
            return null;

        var seconds = element.GetDouble();
        return double.IsFinite(seconds)
            ? DateTimeOffset.FromUnixTimeSeconds((long)seconds).UtcDateTime
            : null;
    }

    /// <summary>
    /// Indicators mark "no value at this bar" in two ways: NaN, and enormous sentinel numbers such as 1e100
    /// on plots that only fire on some candles. Both are finite-looking to a naive check but neither fits
    /// into a decimal, so both become null - which carries the meaning better anyway.
    /// </summary>
    private static decimal? ReadDecimal(JsonElement element) =>
        element.ValueKind == JsonValueKind.Number ? ToDecimal(element.GetDouble()) : null;

    internal static decimal? ToDecimal(double raw) =>
        double.IsFinite(raw) && raw > (double)decimal.MinValue && raw < (double)decimal.MaxValue
            ? (decimal)raw
            : null;

    private Task SendAsync(string method, CancellationToken ct, params object?[] arguments) =>
        SendRawAsync(TradingViewProtocol.Encode(method, arguments), ct);

    private Task SendRawAsync(string frame, CancellationToken ct) =>
        _socket.SendAsync(
            Encoding.UTF8.GetBytes(frame),
            WebSocketMessageType.Text,
            endOfMessage: true,
            ct);

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, closing.Token);
            }
        }
        catch (Exception ex)
        {
            // Closing is best effort - the session is being torn down either way.
            _logger.LogDebug(ex, "Closing the TradingView socket failed");
        }
        finally
        {
            _socket.Dispose();
        }
    }
}
