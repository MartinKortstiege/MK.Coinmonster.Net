using CryptoManager.Net.Charts.Abstractions;

namespace CryptoManager.Net.Charts.Overlays;

/// <summary>
/// One point of an <see cref="OverlayLane"/>. lightweight-charts draws the stretch between two points of a
/// line series in the STARTING point's colour, and does not break a line at whitespace data (it only skips
/// those rows and connects the neighbours) - so every segment's end point is <see cref="Visible"/> = false
/// and the chart draws it transparent, which hides the connection to the lane's next segment.
/// </summary>
public readonly record struct OverlayLanePoint(DateTime Time, decimal Price, string ColorHex, bool Visible);

/// <summary>
/// One line series' worth of segments: all of the same <see cref="Style"/> (a series-level option) and never
/// overlapping in time (a series holds one value per bar). <see cref="Index"/> counts per style, so the
/// chart can keep reusing "the n-th dashed series" across updates instead of recreating series.
/// </summary>
public sealed record OverlayLane(OverlayLineStyle Style, int Index, IReadOnlyList<OverlayLanePoint> Points);

/// <summary>A marker snapped onto a loaded bar. <see cref="TextOnly"/> = a segment's label, drawn as text
/// without a shape.</summary>
public sealed record OverlayMarkerPlacement(DateTime Time, decimal Price, OverlayMarkerShape Shape, string ColorHex, string Text, bool TextOnly);

public sealed record OverlayLayoutResult(IReadOnlyList<OverlayLane> Lanes, IReadOnlyList<OverlayMarkerPlacement> Markers)
{
    public static OverlayLayoutResult Empty { get; } = new([], []);
}

/// <summary>
/// Turns an overlay's segments and markers into what lightweight-charts can draw on the bars currently
/// loaded - pure, so it's unit-testable without a chart:
/// <list type="bullet">
/// <item>Times snap down to the bar they fall into (a time between two bars would otherwise add a time
/// point of its own and shift every bar after it).</item>
/// <item>Anything before the first loaded bar or more than one bar past the last one is clipped or
/// dropped - one bar of slack covers the still-open live bar, which isn't part of the loaded set.</item>
/// <item>A segment spans at least two bars, a line needs two points.</item>
/// <item>Segments of one style that overlap in time go into separate lanes (see <see cref="OverlayLane"/>).</item>
/// </list>
/// </summary>
public static class OverlayLayout
{
    /// <param name="barTimes">Open times of the loaded bars, ascending.</param>
    public static OverlayLayoutResult Build(ChartOverlay overlay, IReadOnlyList<DateTime> barTimes, TimeSpan barInterval)
    {
        if (barTimes.Count < 2)
        {
            return OverlayLayoutResult.Empty;
        }

        var placed = PlaceSegments(ChartOverlayDiff.DistinctByKey(overlay.Segments, x => x.Key), barTimes, barInterval);
        var lanes = BuildLanes(placed, barTimes);

        var markers = new List<OverlayMarkerPlacement>(overlay.Markers.Count + placed.Count);
        foreach (var marker in overlay.Markers)
        {
            var index = SnapIndex(marker.Time, barTimes, barInterval);
            if (index >= 0)
            {
                markers.Add(new OverlayMarkerPlacement(barTimes[index], marker.Price, marker.Shape, marker.ColorHex, marker.Text ?? string.Empty, TextOnly: false));
            }
        }

        foreach (var segment in placed.Where(x => !string.IsNullOrEmpty(x.Segment.Label)))
        {
            // Marker text is always centred on its anchor (no alignment option), so the middle of the segment
            // is the one anchor whose text never sticks out past either end of it.
            var middle = (segment.FromIndex + segment.ToIndex) / 2;
            markers.Add(new OverlayMarkerPlacement(barTimes[middle], segment.Segment.Price, OverlayMarkerShape.Circle, segment.Segment.ColorHex, segment.Segment.Label!, TextOnly: true));
        }

        // The markers plugin needs ascending time order - an unsorted set makes it silently drop markers.
        var sorted = markers.OrderBy(x => x.Time).ToArray();
        return new OverlayLayoutResult(lanes, sorted);
    }

    private sealed record PlacedSegment(OverlaySegment Segment, int FromIndex, int ToIndex);

    private static List<PlacedSegment> PlaceSegments(IReadOnlyList<OverlaySegment> segments, IReadOnlyList<DateTime> barTimes, TimeSpan barInterval)
    {
        var first = barTimes[0];
        var end = barTimes[^1] + barInterval + barInterval;
        var placed = new List<PlacedSegment>(segments.Count);

        foreach (var segment in segments)
        {
            var (from, to) = segment.From <= segment.To ? (segment.From, segment.To) : (segment.To, segment.From);
            if (to < first || from >= end)
            {
                continue;
            }

            var fromIndex = Math.Max(FloorIndex(from, barTimes), 0);
            var toIndex = FloorIndex(to, barTimes);
            if (toIndex <= fromIndex)
            {
                if (fromIndex + 1 < barTimes.Count)
                {
                    toIndex = fromIndex + 1;
                }
                else
                {
                    fromIndex = barTimes.Count - 2;
                    toIndex = barTimes.Count - 1;
                }
            }

            placed.Add(new PlacedSegment(segment, fromIndex, toIndex));
        }

        return placed;
    }

    /// <summary>Greedy interval partitioning: in start order, each segment goes into the first lane of its
    /// style that is already free again - which needs the fewest lanes possible.</summary>
    private static IReadOnlyList<OverlayLane> BuildLanes(IReadOnlyList<PlacedSegment> placed, IReadOnlyList<DateTime> barTimes)
    {
        var lanes = new List<OverlayLane>();

        foreach (var style in placed.Select(x => x.Segment.Style).Distinct().Order())
        {
            var laneEnds = new List<int>();
            var lanePoints = new List<List<OverlayLanePoint>>();

            var ordered = placed
                .Where(x => x.Segment.Style == style)
                .OrderBy(x => x.FromIndex)
                .ThenBy(x => x.ToIndex)
                .ThenBy(x => x.Segment.Key, StringComparer.Ordinal);

            foreach (var segment in ordered)
            {
                var lane = laneEnds.FindIndex(lastTo => lastTo < segment.FromIndex);
                if (lane < 0)
                {
                    lane = laneEnds.Count;
                    laneEnds.Add(0);
                    lanePoints.Add([]);
                }

                laneEnds[lane] = segment.ToIndex;
                lanePoints[lane].Add(new OverlayLanePoint(barTimes[segment.FromIndex], segment.Segment.Price, segment.Segment.ColorHex, Visible: true));
                lanePoints[lane].Add(new OverlayLanePoint(barTimes[segment.ToIndex], segment.Segment.Price, segment.Segment.ColorHex, Visible: false));
            }

            lanes.AddRange(lanePoints.Select((points, index) => new OverlayLane(style, index, points)));
        }

        return lanes;
    }

    /// <summary>The bar <paramref name="time"/> falls into, or -1 if it lies outside the loaded bars (plus the
    /// one bar of slack for the live bar).</summary>
    private static int SnapIndex(DateTime time, IReadOnlyList<DateTime> barTimes, TimeSpan barInterval)
    {
        if (time < barTimes[0] || time >= barTimes[^1] + barInterval + barInterval)
        {
            return -1;
        }

        return FloorIndex(time, barTimes);
    }

    /// <summary>Index of the last bar opening at or before <paramref name="time"/>; -1 before the first.</summary>
    private static int FloorIndex(DateTime time, IReadOnlyList<DateTime> barTimes)
    {
        int lo = 0, hi = barTimes.Count - 1, result = -1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (barTimes[mid] <= time)
            {
                result = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return result;
    }
}
