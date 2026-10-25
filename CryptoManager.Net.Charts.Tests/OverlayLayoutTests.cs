using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.Charts.Overlays;

namespace CryptoManager.Net.Charts.Tests;

/// <summary>P5: segments become lane series (snapped, clipped, at least two bars, overlaps in separate
/// lanes), markers and segment labels snap onto loaded bars.</summary>
public class OverlayLayoutTests
{
    private static readonly DateTime T0 = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>Bars at T0, T0+1h, ... T0+(count-1)h.</summary>
    private static DateTime[] Bars(int count = 10) => Enumerable.Range(0, count).Select(i => T0.AddHours(i)).ToArray();

    private static DateTime H(double hours) => T0.AddHours(hours);

    private static OverlaySegment Segment(string key, double from, double to, decimal price = 100m, OverlayLineStyle style = OverlayLineStyle.Solid, string? label = null, string color = "#FF0000") =>
        new(key, H(from), H(to), price, color, style, label);

    private static OverlayLayoutResult Layout(IReadOnlyList<OverlaySegment>? segments = null, IReadOnlyList<OverlayMarker>? markers = null, DateTime[]? bars = null) =>
        OverlayLayout.Build(new ChartOverlay([], segments ?? [], markers ?? []), bars ?? Bars(), Hour);

    [Test]
    public void Segment_SnapsToBarFloor_AndEndPointIsHidden()
    {
        var result = Layout([Segment("s", from: 2.4, to: 5.9)]);

        Assert.That(result.Lanes, Has.Count.EqualTo(1));
        var points = result.Lanes[0].Points;
        Assert.That(points, Is.EqualTo(new[]
        {
            new OverlayLanePoint(H(2), 100m, "#FF0000", Visible: true),
            new OverlayLanePoint(H(5), 100m, "#FF0000", Visible: false)
        }));
    }

    [Test]
    public void Segment_ClippedToLoadedBars()
    {
        var result = Layout([Segment("s", from: -5, to: 50)]);

        var points = result.Lanes[0].Points;
        Assert.That(points.Select(x => x.Time), Is.EqualTo(new[] { H(0), H(9) }));
    }

    [Test]
    public void Segment_OutsideLoadedBars_IsDropped()
    {
        var result = Layout([Segment("before", from: -10, to: -1), Segment("after", from: 11, to: 20)]);

        Assert.That(result.Lanes, Is.Empty);
    }

    [Test]
    public void Segment_InLiveBarJustPastLoadedBars_IsKeptAtTheEnd()
    {
        // Last loaded bar opens at 9h; 10h-11h is the still-open live bar.
        var result = Layout([Segment("live", from: 10.5, to: 10.7)]);

        Assert.That(result.Lanes[0].Points.Select(x => x.Time), Is.EqualTo(new[] { H(8), H(9) }));
    }

    [Test]
    public void Segment_WithinOneBar_SpansTwoBars()
    {
        var result = Layout([Segment("s", from: 3.1, to: 3.5)]);

        Assert.That(result.Lanes[0].Points.Select(x => x.Time), Is.EqualTo(new[] { H(3), H(4) }));
    }

    [Test]
    public void Segment_WithSwappedEnds_IsNormalized()
    {
        var result = Layout([Segment("s", from: 6, to: 2)]);

        Assert.That(result.Lanes[0].Points.Select(x => x.Time), Is.EqualTo(new[] { H(2), H(6) }));
    }

    [Test]
    public void OverlappingSegments_GoIntoSeparateLanes()
    {
        // A DCA ladder: same time span, different prices - one lane each.
        var result = Layout([Segment("tp", 1, 5, 110m), Segment("mo1", 1, 5, 95m), Segment("mo2", 1, 5, 90m)]);

        Assert.That(result.Lanes, Has.Count.EqualTo(3));
        Assert.That(result.Lanes.Select(x => x.Index), Is.EqualTo(new[] { 0, 1, 2 }));
        Assert.That(result.Lanes.SelectMany(x => x.Points).Select(x => x.Price).Distinct(), Is.EquivalentTo(new[] { 110m, 95m, 90m }));
    }

    [Test]
    public void SequentialSegments_ShareOneLane_WhenTheyDoNotTouch()
    {
        // Cycle 1 ends at 3h, cycle 2 starts at 4h - one lane. Cycle 3 starts AT 6h where cycle 2 ends,
        // which would put two values on the same bar - it needs a second lane.
        var result = Layout([Segment("c1", 0, 3), Segment("c2", 4, 6), Segment("c3", 6, 8)]);

        Assert.That(result.Lanes, Has.Count.EqualTo(2));
        Assert.That(result.Lanes[0].Points.Select(x => x.Time), Is.EqualTo(new[] { H(0), H(3), H(4), H(6) }));
        Assert.That(result.Lanes[0].Points.Select(x => x.Visible), Is.EqualTo(new[] { true, false, true, false }));
        Assert.That(result.Lanes[1].Points.Select(x => x.Time), Is.EqualTo(new[] { H(6), H(8) }));
    }

    [Test]
    public void Lanes_AreSeparatePerStyle()
    {
        var result = Layout([Segment("a", 1, 5, style: OverlayLineStyle.Dashed), Segment("b", 6, 8, style: OverlayLineStyle.Solid), Segment("c", 6, 8, style: OverlayLineStyle.Dashed)]);

        Assert.That(result.Lanes.Select(x => (x.Style, x.Index)), Is.EqualTo(new[]
        {
            (OverlayLineStyle.Solid, 0),
            (OverlayLineStyle.Dashed, 0)
        }));
        Assert.That(result.Lanes[1].Points.Select(x => x.Time), Is.EqualTo(new[] { H(1), H(5), H(6), H(8) }));
    }

    [Test]
    public void Lanes_KeepEachSegmentsOwnColor()
    {
        var result = Layout([Segment("a", 0, 2, color: "#111111"), Segment("b", 3, 5, color: "#222222")]);

        Assert.That(result.Lanes[0].Points.Select(x => x.ColorHex), Is.EqualTo(new[] { "#111111", "#111111", "#222222", "#222222" }));
    }

    [Test]
    public void Layout_IsDeterministic_RegardlessOfInputOrder()
    {
        OverlaySegment[] segments = [Segment("x", 1, 5, 1m), Segment("y", 1, 5, 2m), Segment("z", 2, 7, 3m)];

        var forward = Layout(segments);
        var backward = Layout(segments.Reverse().ToArray());

        Assert.That(backward.Lanes.Select(x => x.Points), Is.EqualTo(forward.Lanes.Select(x => x.Points)));
    }

    [Test]
    public void Markers_SnapToBar_DropOutside_AndSortByTime()
    {
        OverlayMarker[] markers =
        [
            new(H(7.5), 101m, OverlayMarkerShape.ArrowDown, "#FF0000", "TP"),
            new(H(-1), 99m, OverlayMarkerShape.Circle, "#FFFFFF", "too early"),
            new(H(2.2), 98m, OverlayMarkerShape.ArrowUp, "#00FF00", null),
            new(H(12), 99m, OverlayMarkerShape.Circle, "#FFFFFF", "too late")
        ];

        var result = Layout(markers: markers);

        Assert.That(result.Markers, Is.EqualTo(new[]
        {
            new OverlayMarkerPlacement(H(2), 98m, OverlayMarkerShape.ArrowUp, "#00FF00", string.Empty, TextOnly: false),
            new OverlayMarkerPlacement(H(7), 101m, OverlayMarkerShape.ArrowDown, "#FF0000", "TP", TextOnly: false)
        }));
    }

    [Test]
    public void SegmentLabel_BecomesTextOnlyMarkerInTheMiddle()
    {
        var result = Layout([Segment("c1", 2, 8, 105m, label: "TP 105"), Segment("c2", 0, 1)]);

        Assert.That(result.Markers, Is.EqualTo(new[]
        {
            new OverlayMarkerPlacement(H(5), 105m, OverlayMarkerShape.Circle, "#FF0000", "TP 105", TextOnly: true)
        }));
    }

    [Test]
    public void DuplicateSegmentKey_LastOccurrenceWins()
    {
        var result = Layout([Segment("s", 0, 2, 1m), Segment("s", 3, 5, 2m)]);

        Assert.That(result.Lanes.SelectMany(x => x.Points).Select(x => x.Price).Distinct(), Is.EqualTo(new[] { 2m }));
    }

    [Test]
    public void FewerThanTwoBars_DrawsNothing()
    {
        var result = Layout([Segment("s", 0, 2)], [new(H(0), 1m, OverlayMarkerShape.Circle, "#FFFFFF", "x")], Bars(1));

        Assert.That(result.Lanes, Is.Empty);
        Assert.That(result.Markers, Is.Empty);
    }

    [Test]
    public void IrregularBars_SnapToActualBarTimes()
    {
        // A gap in the data (no bars between 2h and 6h) - times inside it snap to the bar before the gap
        // instead of inventing bar times the series doesn't have.
        DateTime[] bars = [H(0), H(1), H(2), H(6), H(7)];

        var result = Layout([Segment("s", 3, 6.5)], bars: bars);

        Assert.That(result.Lanes[0].Points.Select(x => x.Time), Is.EqualTo(new[] { H(2), H(6) }));
    }
}
