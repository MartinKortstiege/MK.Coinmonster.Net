using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace CryptoManager.Net.TradingView;

/// <summary>
/// Reads compiled Pine scripts and their metadata from TradingView's Pine Facade.
/// </summary>
/// <remarks>
/// Public and built-in scripts are readable without any credentials; invite-only ones need the session
/// cookies of an account that has been granted access. The response carries the compiled code that
/// create_study expects, the declared inputs and the plot titles - which together are everything needed to
/// run an indicator without a browser.
/// </remarks>
public class PineFacadeClient
{
    private const string BaseUrl = "https://pine-facade.tradingview.com/pine-facade";

    /// <summary>The named client this type uses, so handler rotation stays with the factory.</summary>
    public const string HttpClientName = "tradingview-pine-facade";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TradingViewCache _cache;
    private readonly IOptions<TradingViewOptions> _options;
    private readonly ILogger<PineFacadeClient> _logger;

    public PineFacadeClient(
        IHttpClientFactory httpClientFactory,
        TradingViewCache cache,
        IOptions<TradingViewOptions> options,
        ILogger<PineFacadeClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Fetches a script's compiled code and metadata, cached in SQLite for
    /// <see cref="TradingViewOptions.MetadataCacheMinutes"/> so it survives a server restart.
    /// </summary>
    /// <exception cref="TradingViewAccessDeniedException">
    /// The script does not exist, this account has no access to it, or the session has expired.
    /// </exception>
    public async Task<PineScriptMetadata> GetScriptAsync(string pineId, string? version, CancellationToken ct)
    {
        var resolvedVersion = string.IsNullOrWhiteSpace(version) ? "last" : version;

        var cached = await _cache.GetScriptAsync(pineId, resolvedVersion);
        if (cached is not null)
            return cached;

        var metadata = await FetchAsync(pineId, resolvedVersion, ct);

        await _cache.SetScriptAsync(pineId, resolvedVersion, metadata, TimeSpan.FromMinutes(_options.Value.MetadataCacheMinutes));
        return metadata;
    }

    private async Task<PineScriptMetadata> FetchAsync(string pineId, string version, CancellationToken ct)
    {
        var url = $"{BaseUrl}/translate/{Uri.EscapeDataString(pineId)}/{Uri.EscapeDataString(version)}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Origin", "https://www.tradingview.com");
        request.Headers.TryAddWithoutValidation("Referer", "https://www.tradingview.com/");

        var cookieHeader = _options.Value.CookieHeader;
        if (!string.IsNullOrWhiteSpace(cookieHeader))
            request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);

        using var httpClient = _httpClientFactory.CreateClient(HttpClientName);
        using var response = await httpClient.SendAsync(request, ct);

        // A 404 is what the Pine Facade returns both for "no such script" and for "you have no access to
        // this invite-only script" - the two are indistinguishable from outside.
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            _logger.LogWarning("Pine Facade returned 404 for script {PineId}@{Version}", pineId, version);
            throw new TradingViewAccessDeniedException(pineId);
        }

        if (!response.IsSuccessStatusCode)
            throw new TradingViewException(
                $"Pine Facade returned {(int)response.StatusCode} for script '{pineId}@{version}'.");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

        if (!document.RootElement.TryGetProperty("result", out var result)
            || !result.TryGetProperty("metaInfo", out var meta))
            throw new TradingViewException($"Pine Facade response for '{pineId}' had no metaInfo.");

        var compiledCode = result.TryGetProperty("ilTemplate", out var il) && il.ValueKind == JsonValueKind.String
            ? il.GetString()!
            : throw new TradingViewException($"Pine Facade response for '{pineId}' had no compiled code.");

        var plots = ReadPlots(meta);

        return new PineScriptMetadata(
            PineId: ReadString(meta, "scriptIdPart") ?? pineId,
            Version: ReadVersion(meta) ?? version,
            Description: ReadString(meta, "description") ?? pineId,
            CompiledCode: compiledCode,
            Inputs: ReadInputs(meta),
            PlotNames: plots.Select(p => p.Title).ToArray(),
            Plots: plots);
    }

    private static string? ReadVersion(JsonElement meta) =>
        meta.TryGetProperty("pine", out var pine) ? ReadString(pine, "version") : null;

    private static IReadOnlyList<PineInput> ReadInputs(JsonElement meta)
    {
        if (!meta.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array)
            return [];

        var result = new List<PineInput>();
        foreach (var input in inputs.EnumerateArray())
        {
            var id = ReadString(input, "id");

            // "text", "pineId" and "pineVersion" are not user inputs - they are the slots the compiled code
            // and its identity go into, and the session fills them itself.
            if (id is null or "text" or "pineId" or "pineVersion")
                continue;

            result.Add(new PineInput(
                id,
                ReadString(input, "name") ?? id,
                ReadString(input, "type") ?? "text",
                input.TryGetProperty("defval", out var defval) ? ToClrValue(defval) : null));
        }

        return result;
    }

    /// <summary>
    /// Builds the positional plot list. A study row is [time, plot_0, plot_1, ...], so column i's style has
    /// to be looked up as "plot_{i}" - <c>meta.plots[i].id</c> is trusted for this rather than assumed, in
    /// case a script ever isn't laid out contiguously from plot_0. Three separate places are joined per
    /// plot: <c>meta.plots</c> (the kind: line/shapes/colorer/alertcondition, and a colorer's target),
    /// <c>meta.styles</c> (title, and a shape's size) and <c>meta.defaults.styles</c> (colour, line width,
    /// and the actual Pine plot/shape style - a numeric "plottype" for lines, a "shape_*" string for
    /// shapes). None of the three alone has enough to render a plot the way TradingView itself does.
    /// </summary>
    private static IReadOnlyList<PinePlot> ReadPlots(JsonElement meta)
    {
        if (!meta.TryGetProperty("plots", out var plots) || plots.ValueKind != JsonValueKind.Array)
            return [];

        meta.TryGetProperty("styles", out var styles);
        var defaultStyles = meta.TryGetProperty("defaults", out var defaults) && defaults.TryGetProperty("styles", out var ds0)
            ? ds0
            : default;

        var result = new List<PinePlot>(plots.GetArrayLength());
        for (var i = 0; i < plots.GetArrayLength(); i++)
        {
            var plot = plots[i];
            var id = ReadString(plot, "id") ?? $"plot_{i}";
            var kind = ReadString(plot, "type") ?? "line";
            var colorerTargetId = kind == "colorer" ? ReadString(plot, "target") : null;

            var style = styles.ValueKind == JsonValueKind.Object && styles.TryGetProperty(id, out var s)
                ? s
                : default;
            var title = ReadString(style, "title");
            var size = ReadString(style, "size");

            var defaultStyle = defaultStyles.ValueKind == JsonValueKind.Object && defaultStyles.TryGetProperty(id, out var ds)
                ? ds
                : default;
            var color = PineColor.ToArgb(ReadString(defaultStyle, "color"));
            var lineWidth = ReadInt(defaultStyle, "linewidth");

            int? lineStyle = null;
            string? shapeStyle = null;
            if (defaultStyle.ValueKind == JsonValueKind.Object && defaultStyle.TryGetProperty("plottype", out var plotType))
            {
                if (plotType.ValueKind == JsonValueKind.Number && plotType.TryGetInt32(out var numeric))
                    lineStyle = numeric;
                else if (plotType.ValueKind == JsonValueKind.String)
                    shapeStyle = plotType.GetString();
            }

            result.Add(new PinePlot(
                id,
                kind,
                string.IsNullOrWhiteSpace(title) ? id : title,
                colorerTargetId,
                lineStyle,
                shapeStyle,
                size,
                color,
                lineWidth));
        }

        return result;
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var result)
            ? result
            : null;

    private static object? ToClrValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
        _ => null
    };
}
