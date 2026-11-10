using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Features;

/// <summary>DCA-20: the kinds of price levels a bot can aim at (DCA-21: take profit at a level) - one feature each.</summary>
public enum LevelFamily
{
    VwapDay,
    VwapWeek,
    VwapMonth,

    /// <summary>Point of control of the previous UTC day.</summary>
    PocDay,

    /// <summary>Point of control of the previous UTC week.</summary>
    PocWeek,

    /// <summary>VWAP anchored at the all-time high.</summary>
    AvwapAth,

    /// <summary>VWAP anchored at the last confirmed swing low.</summary>
    AvwapSwingLow,

    /// <summary>VWAP anchored at the last confirmed swing high.</summary>
    AvwapSwingHigh
}

/// <summary>One level known at a candle close: family, feature name and price.</summary>
public sealed record Level(LevelFamily Family, string Name, double Price);

/// <summary>Levels close to each other merged (within clusterPct of the zone's first level): the edge facing the price
/// counts - <see cref="High"/> for a zone below the price (support, the first touch from above), <see cref="Low"/> for
/// one above.</summary>
public sealed record LevelZone(double Low, double High, IReadOnlyList<Level> Levels)
{
    /// <summary>The edge the price reaches first; inside the zone the price itself.</summary>
    public double EdgeFacing(double price) => price >= High ? High : price <= Low ? Low : price;

    /// <summary>The level at the edge facing <paramref name="price"/> (the zone's lowest for a price below it).</summary>
    public Level EdgeLevel(double price) => price >= High ? Levels[^1] : Levels[0];
}

/// <summary>
/// The level model (DCA-20, pure): which feature makes up a family, the levels of a <see cref="MarketContext"/> and
/// their clustering into zones. Levels whose feature is not available (warm-up, history) are left out.
/// </summary>
public static class LevelModel
{
    /// <summary>Default swing size of the swing-anchored VWAPs, as in the indicator catalog.</summary>
    public const int DefaultSwingPct = 2;

    public static IReadOnlyList<LevelFamily> All { get; } = Enum.GetValues<LevelFamily>();

    public static string DisplayName(LevelFamily family) => family switch
    {
        LevelFamily.VwapDay => "Tages-VWAP",
        LevelFamily.VwapWeek => "Wochen-VWAP",
        LevelFamily.VwapMonth => "Monats-VWAP",
        LevelFamily.PocDay => "POC Vortag",
        LevelFamily.PocWeek => "POC Vorwoche",
        LevelFamily.AvwapAth => "Anchored VWAP ATH",
        LevelFamily.AvwapSwingLow => "Anchored VWAP Swing-Tief",
        _ => "Anchored VWAP Swing-Hoch"
    };

    /// <summary>The feature of a family, computed on 1m (the price is read at every 1m close).</summary>
    public static FeatureDefinition Feature(LevelFamily family, int swingPct = DefaultSwingPct) => family switch
    {
        LevelFamily.VwapDay => FeatureDefinition.Vwap(VwapPeriod.Day, FeatureTimeframe.M1),
        LevelFamily.VwapWeek => FeatureDefinition.Vwap(VwapPeriod.Week, FeatureTimeframe.M1),
        LevelFamily.VwapMonth => FeatureDefinition.Vwap(VwapPeriod.Month, FeatureTimeframe.M1),
        LevelFamily.PocDay => FeatureDefinition.Poc(VwapPeriod.Day, FeatureTimeframe.M1),
        LevelFamily.PocWeek => FeatureDefinition.Poc(VwapPeriod.Week, FeatureTimeframe.M1),
        LevelFamily.AvwapAth => FeatureDefinition.AnchoredVwapAth(FeatureTimeframe.M1),
        LevelFamily.AvwapSwingLow => FeatureDefinition.AnchoredVwapSwing(AvwapAnchor.SwingLow, swingPct, FeatureTimeframe.M1),
        _ => FeatureDefinition.AnchoredVwapSwing(AvwapAnchor.SwingHigh, swingPct, FeatureTimeframe.M1)
    };

    /// <summary>Every feature the chosen families need - for the run's feature list.</summary>
    public static IReadOnlyList<FeatureDefinition> Features(IEnumerable<LevelFamily> families, int swingPct = DefaultSwingPct)
        => families.Distinct().Select(f => Feature(f, swingPct)).ToList();

    /// <summary>The available levels of the chosen families, ascending by price (name breaks ties - deterministic).</summary>
    public static IReadOnlyList<Level> From(MarketContext context, IEnumerable<LevelFamily> families, int swingPct = DefaultSwingPct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var levels = new List<Level>();
        foreach (var family in families.Distinct())
        {
            var feature = Feature(family, swingPct);
            if (context.Features.TryGetValue(feature.Name, out var price) && double.IsFinite(price) && price > 0)
            {
                levels.Add(new Level(family, feature.Name, price));
            }
        }

        return levels.OrderBy(l => l.Price).ThenBy(l => l.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Levels sorted by price, merged while each next one lies within <paramref name="clusterPct"/> % above the
    /// zone's lowest level (no chaining of a long ladder into one zone).</summary>
    public static IReadOnlyList<LevelZone> Cluster(IEnumerable<Level> levels, double clusterPct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(clusterPct);
        var zones = new List<LevelZone>();
        List<Level>? current = null;
        foreach (var level in levels.OrderBy(l => l.Price).ThenBy(l => l.Name, StringComparer.Ordinal))
        {
            if (current != null && level.Price <= current[0].Price * (1 + clusterPct / 100))
            {
                current.Add(level);
                continue;
            }

            if (current != null)
            {
                zones.Add(new LevelZone(current[0].Price, current[^1].Price, current));
            }

            current = [level];
        }

        if (current != null)
        {
            zones.Add(new LevelZone(current[0].Price, current[^1].Price, current));
        }

        return zones;
    }
}
