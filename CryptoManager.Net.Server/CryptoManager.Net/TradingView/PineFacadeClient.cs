using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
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
    private readonly IMemoryCache _cache;
    private readonly IOptions<TradingViewOptions> _options;
    private readonly ILogger<PineFacadeClient> _logger;

    public PineFacadeClient(
        IHttpClientFactory httpClientFactory,
        IMemoryCache cache,
        IOptions<TradingViewOptions> options,
        ILogger<PineFacadeClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Fetches a script's compiled code and metadata, cached for
    /// <see cref="TradingViewOptions.MetadataCacheMinutes"/>.
    /// </summary>
    /// <exception cref="TradingViewAccessDeniedException">
    /// The script does not exist, this account has no access to it, or the session has expired.
    /// </exception>
    public async Task<PineScriptMetadata> GetScriptAsync(string pineId, string? version, CancellationToken ct)
    {
        var resolvedVersion = string.IsNullOrWhiteSpace(version) ? "last" : version;
        var cacheKey = $"tv-pine:{pineId}:{resolvedVersion}";

        if (_cache.TryGetValue<PineScriptMetadata>(cacheKey, out var cached) && cached is not null)
            return cached;

        var metadata = await FetchAsync(pineId, resolvedVersion, ct);

        _cache.Set(cacheKey, metadata, TimeSpan.FromMinutes(_options.Value.MetadataCacheMinutes));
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

        return new PineScriptMetadata(
            PineId: ReadString(meta, "scriptIdPart") ?? pineId,
            Version: ReadVersion(meta) ?? version,
            Description: ReadString(meta, "description") ?? pineId,
            CompiledCode: compiledCode,
            Inputs: ReadInputs(meta),
            PlotNames: ReadPlotNames(meta));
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
    /// Builds the positional plot names. A study row is [time, plot_0, plot_1, ...], so the name of column
    /// i has to be looked up as "plot_{i}". The styles map only names a subset - colorers and fills have no
    /// title of their own - so gaps are filled with the raw plot id rather than shifting everything.
    /// </summary>
    private static IReadOnlyList<string> ReadPlotNames(JsonElement meta)
    {
        if (!meta.TryGetProperty("plots", out var plots) || plots.ValueKind != JsonValueKind.Array)
            return [];

        meta.TryGetProperty("styles", out var styles);

        var names = new List<string>();
        for (var i = 0; i < plots.GetArrayLength(); i++)
        {
            var plotId = $"plot_{i}";
            var title = styles.ValueKind == JsonValueKind.Object
                        && styles.TryGetProperty(plotId, out var style)
                ? ReadString(style, "title")
                : null;

            names.Add(string.IsNullOrWhiteSpace(title) ? plotId : title);
        }

        return names;
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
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
