namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// Optional companion to <see cref="IIndicatorDataProvider"/> for indicators that are expensive to fetch
/// (e.g. TradingView studies - a full server round trip per symbol/interval): lets the provider skip the
/// fetch for anything the user has switched off in the indicator menu, instead of paying for data nobody
/// sees. TradingChartPage hands over its own visibility check once, on init; the provider calls it with a
/// series key or <see cref="IndicatorToggle.Key"/> whenever it needs to know.
/// </summary>
/// <remarks>
/// The provider must still RETURN such a series (with no points) while it is hidden - the menu entry only
/// exists for series TradingChartPage has actually seen, so returning nothing would make the switch to turn
/// it back on disappear.
/// </remarks>
public interface IIndicatorVisibilityAware
{
    void SetVisibilityResolver(Func<string, bool> isVisible);
}
