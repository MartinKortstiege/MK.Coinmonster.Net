using System.Globalization;
using CryptoManager.Net.Charts.Abstractions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace CryptoManager.Net.Charts;

/// <summary>
/// Host-defined context menu on a candle: a right click anywhere in the plot area (every pane shares the time axis)
/// picks the candle under the cursor and shows <see cref="CandleContextMenu"/> there. Without entries the browser's
/// own context menu stays.
/// </summary>
public partial class TradingChartPage
{
    [Parameter]
    public IReadOnlyList<ChartContextMenuItem>? CandleContextMenu { get; set; }

    private const double ContextMenuWidthPx = 290;
    private const double ContextMenuHeaderPx = 34;
    private const double ContextMenuItemPx = 40;

    /// <summary>The open menu: its candle and its top left corner inside the chart container.</summary>
    private (ChartCandleContext Candle, double Left, double Top)? _contextMenu;

    private bool HasCandleContextMenu => CandleContextMenu is { Count: > 0 };

    private async Task OnChartContextMenuAsync(MouseEventArgs e)
    {
        _contextMenu = null;
        if (!HasCandleContextMenu || _mainTimeScale == null || SelectedSymbol == null || _candles.Count == 0 || _isLoadingSymbol || _disposed)
        {
            return;
        }

        _interopModule ??= await JsRuntime.InvokeAsync<IJSObjectReference>("import", "./_content/CryptoManager.Net.Charts/chartInterop.js");
        var rect = await _interopModule.InvokeAsync<ElementRect>("getElementRect", _chartContainerId);
        var x = e.ClientX - rect.Left;
        var y = e.ClientY - rect.Top;

        // Only the plot area: over the price axis on the right the coordinate maps to bars that may lie off-screen.
        if (x < 0 || x > await _mainTimeScale.Width() || await _mainTimeScale.CoordinateToLogical(x) is not { } logical)
        {
            return;
        }

        // Logical index = index into _candles (as in GetVisibleCenterTimeAsync); one past the end is the still-open
        // live candle, which only exists as a series update.
        var index = (int)Math.Round(logical);
        DateTime openTime;
        if (index >= 0 && index < _candles.Count)
        {
            openTime = _candles[index].OpenTime;
        }
        else if (index == _candles.Count && _liveCandleOpenTime > _candles[^1].OpenTime)
        {
            openTime = _liveCandleOpenTime;
        }
        else
        {
            return;
        }

        // Keep the menu inside the chart: flip it to the left of/above the cursor near the right/bottom edge.
        var height = ContextMenuHeaderPx + ContextMenuItemPx * CandleContextMenu!.Count;
        var left = x + ContextMenuWidthPx > rect.Width ? Math.Max(0, x - ContextMenuWidthPx) : x;
        var top = y + height > rect.Height ? Math.Max(0, y - height) : y;
        var utcOpen = DateTime.SpecifyKind(openTime, DateTimeKind.Utc);
        _contextMenu = (new ChartCandleContext(SelectedSymbol, SelectedInterval, utcOpen, utcOpen + SelectedInterval), left, top);
    }

    private async Task SelectContextMenuItemAsync(ChartContextMenuItem item)
    {
        if (_contextMenu is not { } menu)
        {
            return;
        }

        _contextMenu = null;
        await item.Selected(menu.Candle);
    }

    private void CloseContextMenu() => _contextMenu = null;

    /// <summary>"Kerze 25.09.2026 14:00 UTC · 4h" - UTC like the time axis.</summary>
    private static string ContextMenuTitle(ChartCandleContext candle)
    {
        var interval = candle.Interval;
        var label = interval.TotalDays >= 1 ? $"{interval.TotalDays:0}d" : interval.TotalHours >= 1 ? $"{interval.TotalHours:0}h" : $"{interval.TotalMinutes:0}m";
        return $"Kerze {candle.OpenTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)} UTC · {label}";
    }

    private static string Px(double value) => value.ToString("0.#", CultureInfo.InvariantCulture) + "px";
}
