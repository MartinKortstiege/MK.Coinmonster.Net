using CryptoManager.Net.Charts.Abstractions;
using Microsoft.AspNetCore.Components;

namespace CryptoManager.Net.Charts.Components;

public partial class WatchlistPanel
{
    [Parameter, EditorRequired]
    public IReadOnlyList<WatchlistItem> Items { get; set; } = [];

    [Parameter]
    public string? SelectedSymbol { get; set; }

    [Parameter]
    public EventCallback<string> SymbolSelected { get; set; }

    private string _filter = string.Empty;
    private string? _exchangeFilter;

    /// <summary>
    /// Auto-selects the exchange filter once exactly one exchange is present in the watchlist (the normal
    /// case today - AppWatchlistProvider only ever loads one exchange) - without this the dropdown showed
    /// the generic "Alle Börsen" placeholder even though the list was already effectively filtered to just
    /// that one exchange, misleadingly implying no filter was active.
    /// </summary>
    protected override void OnParametersSet()
    {
        if (string.IsNullOrEmpty(_exchangeFilter))
        {
            var exchanges = Exchanges().ToArray();
            if (exchanges.Length == 1)
            {
                _exchangeFilter = exchanges[0];
            }
        }
    }

    private Task OnFilterChanged(string value)
    {
        _filter = value;
        return Task.CompletedTask;
    }

    private Task OnExchangeFilterChanged(string? value)
    {
        _exchangeFilter = value;
        return Task.CompletedTask;
    }

    private Task OnItemClicked(string symbol) => SymbolSelected.InvokeAsync(symbol);

    private IEnumerable<string> Exchanges() => Items
        .Select(x => x.Exchange)
        .Where(x => !string.IsNullOrEmpty(x))
        .Distinct()
        .OrderBy(x => x)!;

    private IEnumerable<IGrouping<string?, WatchlistItem>> FilteredGroups()
    {
        IEnumerable<WatchlistItem> filtered = Items;

        if (!string.IsNullOrEmpty(_exchangeFilter))
        {
            filtered = filtered.Where(x => x.Exchange == _exchangeFilter);
        }

        if (!string.IsNullOrWhiteSpace(_filter))
        {
            filtered = filtered.Where(x => x.DisplayName.Contains(_filter, StringComparison.OrdinalIgnoreCase)
                || x.Symbol.Contains(_filter, StringComparison.OrdinalIgnoreCase));
        }

        return filtered.GroupBy(x => x.Group);
    }

    private static string ChangeColor(WatchlistItem item) => item.ChangePercent >= 0 ? "#3dd68c" : "#f6465d";
}
