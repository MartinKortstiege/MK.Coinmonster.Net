using CryptoManager.Net.Charts.Abstractions;
using Microsoft.AspNetCore.Components;

namespace CryptoManager.Net.Charts.Components;

public partial class ChartToolbar
{
    [Parameter, EditorRequired]
    public IReadOnlyList<WatchlistItem> Symbols { get; set; } = [];

    [Parameter]
    public string? SelectedSymbol { get; set; }

    [Parameter]
    public EventCallback<string?> SelectedSymbolChanged { get; set; }

    [Parameter, EditorRequired]
    public IReadOnlyList<TimeSpan> Intervals { get; set; } = [];

    [Parameter]
    public TimeSpan SelectedInterval { get; set; }

    [Parameter]
    public EventCallback<TimeSpan> SelectedIntervalChanged { get; set; }

    [Parameter, EditorRequired]
    public ChartDisplaySettings Settings { get; set; } = new();

    [Parameter]
    public EventCallback SettingsChanged { get; set; }

    [Parameter]
    public IReadOnlyList<IndicatorMenuEntry> AvailableIndicators { get; set; } = [];

    [Parameter]
    public bool HeikinAshiAvailable { get; set; }

    [Parameter]
    public EventCallback RefreshRequested { get; set; }

    [Parameter]
    public bool Refreshing { get; set; }

    /// <summary>See TradingChartPage.WatchlistCollapsible.</summary>
    [Parameter]
    public bool ShowWatchlistToggle { get; set; }

    private Task OnRefreshClicked() => RefreshRequested.InvokeAsync();

    private Task ToggleOrderPanel()
    {
        Settings.ShowOrderPanel = !Settings.ShowOrderPanel;
        return SettingsChanged.InvokeAsync();
    }

    private Task ToggleWatchlist()
    {
        Settings.WatchlistCollapsed = !Settings.WatchlistCollapsed;
        return SettingsChanged.InvokeAsync();
    }

    private Task<IEnumerable<string>> SearchSymbols(string? value, CancellationToken ct)
    {
        var matches = string.IsNullOrWhiteSpace(value)
            ? Symbols
            : Symbols.Where(x => x.DisplayName.Contains(value, StringComparison.OrdinalIgnoreCase) || x.Symbol.Contains(value, StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(matches.Select(x => x.Symbol));
    }

    /// <summary>MudAutocomplete's Value/options are the real symbol id (what DataProvider calls expect) -
    /// this renders each one back to its clean DisplayName ("BTC/USDT" instead of "Binance-BTC-USDT").</summary>
    private string DisplayNameFor(string? symbol)
        => symbol == null ? string.Empty : Symbols.FirstOrDefault(x => x.Symbol == symbol)?.DisplayName ?? symbol;

    private Task OnSymbolChanged(string? symbol) => SelectedSymbolChanged.InvokeAsync(symbol);

    private Task OnIntervalChanged(TimeSpan interval) => SelectedIntervalChanged.InvokeAsync(interval);

    private Task SetChartType(ChartDisplayType type)
    {
        Settings.ChartType = type;
        return SettingsChanged.InvokeAsync();
    }

    private Task SetFlag(bool value, Action<ChartDisplaySettings> apply)
    {
        apply(Settings);
        return SettingsChanged.InvokeAsync();
    }

    private Task ToggleIndicator(string key, bool visible)
    {
        Settings.SetSeriesVisible(key, visible);
        return SettingsChanged.InvokeAsync();
    }

    private IEnumerable<IGrouping<string, IndicatorMenuEntry>> IndicatorGroups() => AvailableIndicators.GroupBy(x => x.Group);

    private static string IntervalLabel(TimeSpan interval) => interval switch
    {
        _ when interval.TotalDays >= 1 => $"{(int)interval.TotalDays}D",
        _ when interval.TotalHours >= 1 => $"{(int)interval.TotalHours}h",
        _ => $"{(int)interval.TotalMinutes}m"
    };

    private static string ChartTypeLabel(ChartDisplayType type) => type switch
    {
        ChartDisplayType.Line => "Line",
        ChartDisplayType.HeikinAshi => "Heikin-Ashi",
        _ => "Candles"
    };
}
