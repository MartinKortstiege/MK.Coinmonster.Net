using CryptoManager.Net.Charts.Abstractions;
using Microsoft.AspNetCore.Components;

namespace CryptoManager.Net.Charts.Components;

public partial class SymbolInfoPanel
{
    [Parameter]
    public WatchlistItem? Item { get; set; }

    private string ChangeColor => Item != null && Item.ChangePercent < 0 ? "#f6465d" : "#3dd68c";
}
