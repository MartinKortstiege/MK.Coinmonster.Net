using CryptoManager.Net.Charts.Abstractions;

namespace CryptoManager.Net.Charts.Overlays;

/// <summary>
/// What changed between two <see cref="ChartOverlay"/> snapshots - pure, so it's unit-testable without a
/// chart. Price lines and segments are matched by their Key (a changed price/colour/title is an update of
/// the same key, not a remove plus an add); markers have no identity and only report "the set differs", the
/// chart then replaces all of them. A key that occurs more than once in one snapshot counts once, with its
/// last occurrence winning - the same thing the chart would end up showing.
/// </summary>
public sealed class ChartOverlayDiff
{
    public IReadOnlyList<OverlayPriceLine> AddedPriceLines { get; private init; } = [];
    public IReadOnlyList<OverlayPriceLine> UpdatedPriceLines { get; private init; } = [];
    public IReadOnlyList<string> RemovedPriceLineKeys { get; private init; } = [];

    public IReadOnlyList<OverlaySegment> AddedSegments { get; private init; } = [];
    public IReadOnlyList<OverlaySegment> UpdatedSegments { get; private init; } = [];
    public IReadOnlyList<string> RemovedSegmentKeys { get; private init; } = [];

    public bool MarkersChanged { get; private init; }

    public bool PriceLinesChanged => AddedPriceLines.Count > 0 || UpdatedPriceLines.Count > 0 || RemovedPriceLineKeys.Count > 0;

    public bool SegmentsChanged => AddedSegments.Count > 0 || UpdatedSegments.Count > 0 || RemovedSegmentKeys.Count > 0;

    public bool IsEmpty => !PriceLinesChanged && !SegmentsChanged && !MarkersChanged;

    public static ChartOverlayDiff Compute(ChartOverlay previous, ChartOverlay next)
    {
        var (addedLines, updatedLines, removedLines) = DiffByKey(previous.PriceLines, next.PriceLines, x => x.Key);
        var (addedSegments, updatedSegments, removedSegments) = DiffByKey(previous.Segments, next.Segments, x => x.Key);

        return new ChartOverlayDiff
        {
            AddedPriceLines = addedLines,
            UpdatedPriceLines = updatedLines,
            RemovedPriceLineKeys = removedLines,
            AddedSegments = addedSegments,
            UpdatedSegments = updatedSegments,
            RemovedSegmentKeys = removedSegments,
            MarkersChanged = !previous.Markers.SequenceEqual(next.Markers)
        };
    }

    /// <summary>Last occurrence per key, in the order the keys first appear.</summary>
    public static IReadOnlyList<T> DistinctByKey<T>(IReadOnlyList<T> items, Func<T, string> key)
    {
        var order = new List<string>(items.Count);
        var byKey = new Dictionary<string, T>(items.Count, StringComparer.Ordinal);
        foreach (var item in items)
        {
            var k = key(item);
            if (!byKey.ContainsKey(k))
            {
                order.Add(k);
            }

            byKey[k] = item;
        }

        return order.Select(k => byKey[k]).ToArray();
    }

    private static (T[] Added, T[] Updated, string[] Removed) DiffByKey<T>(IReadOnlyList<T> previous, IReadOnlyList<T> next, Func<T, string> key)
        where T : IEquatable<T>
    {
        var oldItems = DistinctByKey(previous, key);
        var old = oldItems.ToDictionary(key, StringComparer.Ordinal);
        var current = DistinctByKey(next, key);

        var added = new List<T>();
        var updated = new List<T>();
        foreach (var item in current)
        {
            if (!old.TryGetValue(key(item), out var before))
            {
                added.Add(item);
            }
            else if (!before.Equals(item))
            {
                updated.Add(item);
            }
        }

        var currentKeys = current.Select(key).ToHashSet(StringComparer.Ordinal);
        var removed = oldItems.Select(key).Where(k => !currentKeys.Contains(k)).ToArray();

        return (added.ToArray(), updated.ToArray(), removed);
    }
}
