using System.Text.Json;

namespace CryptoManager.Net.TradingView;

/// <summary>
/// Turns an indicator's drawn objects into price levels.
/// </summary>
/// <remarks>
/// Drawing indicators put their result into a nested JSON string under <c>ns.d</c> rather than into the
/// <c>st</c> time series. "Liquidation Levels" has no plots at all and is invisible without this; "Anker
/// Indikator" and "Wellenanker" use both channels.
///
/// The shapes below were taken from a real recording (artifacts/tv-protocol), not from documentation:
/// <code>
/// graphicsCmds.create.dwglines     [{ data: [{ id, x1, y1, x2, y2, ci, w, st }], styleId }]
/// graphicsCmds.create.dwgboxes     [{ data: [{ id, x1, x2, y1, y2, c, bc, t }], styleId }]
/// graphicsCmds.create.dwglabels    [{ data: [{ id, x, y, t, ci, tci }], styleId }]
/// graphicsCmds.create.dwgpolylines [{ data: [{ id, points: [{ x, y }] }], styleId }]
/// </code>
/// The x values are bar indexes, not timestamps - they are resolved through the index-to-time map of the
/// price series.
/// </remarks>
internal static class StudyGraphicsParser
{
    /// <summary>
    /// Extracts every drawn object of one study update.
    /// </summary>
    /// <param name="studyNode">The study's node from a "du" or "timescale_update" payload.</param>
    /// <param name="barTimes">Bar index to candle open time, built from the price series.</param>
    public static IEnumerable<TvPriceLevel> Parse(JsonElement studyNode, IReadOnlyDictionary<int, DateTime> barTimes)
    {
        if (studyNode.ValueKind != JsonValueKind.Object
            || !studyNode.TryGetProperty("ns", out var ns)
            || ns.ValueKind != JsonValueKind.Object
            || !ns.TryGetProperty("d", out var payload)
            || payload.ValueKind != JsonValueKind.String)
            yield break;

        var raw = payload.GetString();
        if (string.IsNullOrWhiteSpace(raw))
            yield break;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(raw);
        }
        catch (JsonException)
        {
            yield break;
        }

        using (document)
        {
            if (!document.RootElement.TryGetProperty("graphicsCmds", out var commands)
                || commands.ValueKind != JsonValueKind.Object
                || !commands.TryGetProperty("create", out var create)
                || create.ValueKind != JsonValueKind.Object)
                yield break;

            foreach (var group in create.EnumerateObject())
            {
                foreach (var level in ParseGroup(group.Name, group.Value, barTimes))
                    yield return level;
            }
        }
    }

    private static IEnumerable<TvPriceLevel> ParseGroup(
        string kind,
        JsonElement groups,
        IReadOnlyDictionary<int, DateTime> barTimes)
    {
        if (groups.ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object
                || !group.TryGetProperty("data", out var items)
                || items.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var item in items.EnumerateArray())
            {
                var level = kind switch
                {
                    "dwglines" => ParseLine(item, barTimes),
                    "dwgboxes" => ParseBox(item, barTimes),
                    "dwglabels" => ParseLabel(item, barTimes),
                    "dwgpolylines" => ParsePolyline(item, barTimes),

                    // Tables (the Wellenanker panel) carry no price information - they are a display
                    // overlay, not a level, so there is nothing useful to map here.
                    _ => null
                };

                if (level is not null)
                    yield return level;
            }
        }
    }

    private static TvPriceLevel? ParseLine(JsonElement item, IReadOnlyDictionary<int, DateTime> barTimes)
    {
        var price = ReadDecimal(item, "y1");
        if (price is null)
            return null;

        return new TvPriceLevel(
            TvGraphicKind.Line,
            price.Value,
            ReadDecimal(item, "y2") is { } y2 && y2 != price.Value ? y2 : null,
            ResolveTime(item, "x1", barTimes),
            ResolveTime(item, "x2", barTimes),
            Text: null,
            Color: ReadLong(item, "ci"),
            Points: []);
    }

    private static TvPriceLevel? ParseBox(JsonElement item, IReadOnlyDictionary<int, DateTime> barTimes)
    {
        var price = ReadDecimal(item, "y1");
        if (price is null)
            return null;

        return new TvPriceLevel(
            TvGraphicKind.Box,
            price.Value,
            ReadDecimal(item, "y2"),
            ResolveTime(item, "x1", barTimes),
            ResolveTime(item, "x2", barTimes),
            ReadString(item, "t"),
            ReadLong(item, "bc") ?? ReadLong(item, "c"),
            Points: []);
    }

    private static TvPriceLevel? ParseLabel(JsonElement item, IReadOnlyDictionary<int, DateTime> barTimes)
    {
        var price = ReadDecimal(item, "y");
        if (price is null)
            return null;

        var time = ResolveTime(item, "x", barTimes);

        return new TvPriceLevel(
            TvGraphicKind.Label,
            price.Value,
            PriceTo: null,
            time,
            time,
            ReadString(item, "t"),
            ReadLong(item, "tci") ?? ReadLong(item, "ci"),
            Points: []);
    }

    private static TvPriceLevel? ParsePolyline(JsonElement item, IReadOnlyDictionary<int, DateTime> barTimes)
    {
        if (!item.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array)
            return null;

        var parsed = new List<TvPricePoint>();
        foreach (var point in points.EnumerateArray())
        {
            var price = ReadDecimal(point, "y");
            if (price is null)
                continue;

            parsed.Add(new TvPricePoint(ResolveTime(point, "x", barTimes), price.Value));
        }

        if (parsed.Count == 0)
            return null;

        return new TvPriceLevel(
            TvGraphicKind.Polyline,
            parsed[0].Price,
            parsed[^1].Price,
            parsed[0].TimeUtc,
            parsed[^1].TimeUtc,
            Text: null,
            Color: ReadLong(item, "ci"),
            parsed);
    }

    /// <summary>
    /// Maps a bar index to a candle time. Objects can point past the last loaded candle (indicators like to
    /// extend lines to the right), in which case there is no time to give.
    /// </summary>
    private static DateTime? ResolveTime(
        JsonElement item,
        string property,
        IReadOnlyDictionary<int, DateTime> barTimes)
    {
        if (!item.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Number)
            return null;

        return barTimes.TryGetValue((int)value.GetDouble(), out var time) ? time : null;
    }

    private static decimal? ReadDecimal(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out var value)
            || value.ValueKind != JsonValueKind.Number)
            return null;

        // Same sentinel handling as the time series: NaN and out-of-range magnitudes mean "no value".
        return TradingViewChartSession.ToDecimal(value.GetDouble());
    }

    /// <summary>
    /// TradingView reports colours (e.g. "ci") as a whole number written in floating-point form
    /// ("4286047744.0", not "4286047744") - <see cref="JsonElement.TryGetInt64"/> only accepts an integer
    /// token and silently fails on that trailing ".0", which made every drawn object's own colour come back
    /// null (verified live: Wellenanker's divergence lines all reported one packed colour, always dropped).
    /// <see cref="JsonElement.GetDouble"/> reads it fine; round-tripping through that recovers the exact
    /// value for anything in the ARGB range, far below where a double loses integer precision.
    /// </summary>
    private static long? ReadLong(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out var value)
            || value.ValueKind != JsonValueKind.Number)
            return null;

        if (value.TryGetInt64(out var result))
            return result;

        return value.TryGetDouble(out var asDouble) ? (long)asDouble : null;
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrEmpty(value.GetString())
            ? value.GetString()
            : null;
}
