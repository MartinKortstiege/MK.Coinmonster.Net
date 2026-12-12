using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.Charts.Overlays;

namespace CryptoManager.Net.Charts.Tests;

/// <summary>P5 (doc/Architeture/Feature DCA-Futures-Bot): add/update/remove per category, keyed by Key for
/// price lines and segments, markers replaced as a whole.</summary>
public class ChartOverlayDiffTests
{
    private static readonly DateTime T0 = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);

    private static OverlayPriceLine Line(string key, decimal price, string color = "#00FF00", string title = "") =>
        new(key, price, color, OverlayLineStyle.Dashed, title, AxisLabel: true);

    private static OverlaySegment Segment(string key, decimal price, int fromHour = 0, int toHour = 4) =>
        new(key, T0.AddHours(fromHour), T0.AddHours(toHour), price, "#FF0000", OverlayLineStyle.Solid, null);

    private static OverlayMarker Marker(int hour, decimal price, string? text = null) =>
        new(T0.AddHours(hour), price, OverlayMarkerShape.ArrowUp, "#FFFFFF", text);

    private static ChartOverlay Overlay(IReadOnlyList<OverlayPriceLine>? lines = null, IReadOnlyList<OverlaySegment>? segments = null, IReadOnlyList<OverlayMarker>? markers = null) =>
        new(lines ?? [], segments ?? [], markers ?? []);

    [Test]
    public void EmptyToEmpty_IsEmpty()
    {
        var diff = ChartOverlayDiff.Compute(ChartOverlay.Empty, ChartOverlay.Empty);

        Assert.That(diff.IsEmpty, Is.True);
    }

    [Test]
    public void SameContentInNewInstances_IsEmpty()
    {
        var previous = Overlay([Line("tp", 100m)], [Segment("c1", 90m)], [Marker(1, 95m, "B")]);
        var next = Overlay([Line("tp", 100m)], [Segment("c1", 90m)], [Marker(1, 95m, "B")]);

        var diff = ChartOverlayDiff.Compute(previous, next);

        Assert.That(diff.IsEmpty, Is.True);
    }

    [Test]
    public void DecimalScale_DoesNotCountAsChange()
    {
        var diff = ChartOverlayDiff.Compute(Overlay([Line("tp", 80800m)]), Overlay([Line("tp", 80800.00m)]));

        Assert.That(diff.PriceLinesChanged, Is.False);
    }

    [Test]
    public void PriceLines_AddUpdateRemove_ByKey()
    {
        var previous = Overlay([Line("base", 100m), Line("mo1", 95m), Line("sl", 80m)]);
        var next = Overlay([Line("base", 100m), Line("mo1", 94m), Line("tp", 110m)]);

        var diff = ChartOverlayDiff.Compute(previous, next);

        Assert.Multiple(() =>
        {
            Assert.That(diff.AddedPriceLines.Select(x => x.Key), Is.EqualTo(new[] { "tp" }));
            Assert.That(diff.UpdatedPriceLines.Select(x => x.Key), Is.EqualTo(new[] { "mo1" }));
            Assert.That(diff.UpdatedPriceLines[0].Price, Is.EqualTo(94m));
            Assert.That(diff.RemovedPriceLineKeys, Is.EqualTo(new[] { "sl" }));
            Assert.That(diff.SegmentsChanged, Is.False);
            Assert.That(diff.MarkersChanged, Is.False);
        });
    }

    [Test]
    public void PriceLine_ColorTitleOrStyleChange_IsUpdate()
    {
        var previous = Overlay([Line("a", 1m), Line("b", 2m), Line("c", 3m)]);
        var next = Overlay([Line("a", 1m, color: "#123456"), Line("b", 2m, title: "TP"), Line("c", 3m) with { Style = OverlayLineStyle.Dotted }]);

        var diff = ChartOverlayDiff.Compute(previous, next);

        Assert.That(diff.UpdatedPriceLines.Select(x => x.Key), Is.EqualTo(new[] { "a", "b", "c" }));
        Assert.That(diff.AddedPriceLines, Is.Empty);
        Assert.That(diff.RemovedPriceLineKeys, Is.Empty);
    }

    [Test]
    public void Segments_AddUpdateRemove_ByKey()
    {
        var previous = Overlay(segments: [Segment("c1", 90m), Segment("c2", 91m)]);
        var next = Overlay(segments: [Segment("c1", 90m, toHour: 8), Segment("c3", 92m)]);

        var diff = ChartOverlayDiff.Compute(previous, next);

        Assert.Multiple(() =>
        {
            Assert.That(diff.AddedSegments.Select(x => x.Key), Is.EqualTo(new[] { "c3" }));
            Assert.That(diff.UpdatedSegments.Select(x => x.Key), Is.EqualTo(new[] { "c1" }));
            Assert.That(diff.RemovedSegmentKeys, Is.EqualTo(new[] { "c2" }));
            Assert.That(diff.PriceLinesChanged, Is.False);
        });
    }

    [Test]
    public void Markers_AnyDifference_ReplacesWholeSet()
    {
        var previous = Overlay(markers: [Marker(1, 95m), Marker(2, 96m)]);

        Assert.Multiple(() =>
        {
            Assert.That(ChartOverlayDiff.Compute(previous, Overlay(markers: [Marker(1, 95m), Marker(2, 96m, "TP")])).MarkersChanged, Is.True);
            Assert.That(ChartOverlayDiff.Compute(previous, Overlay(markers: [Marker(1, 95m)])).MarkersChanged, Is.True);
            Assert.That(ChartOverlayDiff.Compute(previous, Overlay()).MarkersChanged, Is.True);
            Assert.That(ChartOverlayDiff.Compute(previous, Overlay(markers: [Marker(1, 95m), Marker(2, 96m)])).MarkersChanged, Is.False);
        });
    }

    [Test]
    public void ToEmpty_RemovesEverything()
    {
        var previous = Overlay([Line("a", 1m), Line("b", 2m)], [Segment("s", 3m)], [Marker(1, 4m)]);

        var diff = ChartOverlayDiff.Compute(previous, ChartOverlay.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(diff.RemovedPriceLineKeys, Is.EqualTo(new[] { "a", "b" }));
            Assert.That(diff.RemovedSegmentKeys, Is.EqualTo(new[] { "s" }));
            Assert.That(diff.MarkersChanged, Is.True);
            Assert.That(diff.AddedPriceLines, Is.Empty);
        });
    }

    [Test]
    public void DuplicateKey_LastOccurrenceWins()
    {
        var previous = Overlay([Line("tp", 100m)]);
        var next = Overlay([Line("tp", 100m), Line("tp", 105m)]);

        var diff = ChartOverlayDiff.Compute(previous, next);

        Assert.That(diff.UpdatedPriceLines, Has.Count.EqualTo(1));
        Assert.That(diff.UpdatedPriceLines[0].Price, Is.EqualTo(105m));
        Assert.That(diff.AddedPriceLines, Is.Empty);
    }

    [Test]
    public void DistinctByKey_KeepsFirstAppearanceOrder()
    {
        var items = new[] { Line("b", 1m), Line("a", 2m), Line("b", 3m) };

        var distinct = ChartOverlayDiff.DistinctByKey(items, x => x.Key);

        Assert.That(distinct.Select(x => (x.Key, x.Price)), Is.EqualTo(new[] { ("b", 3m), ("a", 2m) }));
    }
}
