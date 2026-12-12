using CryptoManager.Net.UI.Models.ApiModels.Response;
using MudBlazor;

namespace CryptoManager.Net.UI.Components.Signal
{
    /// <summary>Shared formatting/color helpers for Signal-Trading's Positions/P&amp;L/Orderhistory tabs -
    /// mirrors CopyReconciliationDisplay's role for Copytrading.</summary>
    public static class SignalReconciliationDisplay
    {
        public static string FormatMoney(decimal? value) => value == null ? "-" : value.Value.ToString("0.##");
        public static string FormatPct(decimal? value) => value == null ? "-" : $"{value.Value:0.##}%";
        public static string FormatTime(DateTime? value) => value == null ? "-" : value.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        public static Color PnlColor(decimal? value) => value == null ? Color.Default : value.Value >= 0 ? Color.Success : Color.Error;

        public static Color StatusColor(SignalReconciliationStatus status) => status switch
        {
            SignalReconciliationStatus.InSync => Color.Success,
            SignalReconciliationStatus.Diverged => Color.Error,
            _ => Color.Warning
        };

        public static string StatusTooltip(SignalReconciliationStatus status) => status switch
        {
            SignalReconciliationStatus.InSync => "Child-Position stimmt mit dem erwarteten TP/SL überein",
            SignalReconciliationStatus.Diverged => "Abweichung - Child TP/SL weicht vom erwarteten Wert ab, manuelle Prüfung nötig",
            _ => "Child-Position ist nicht mehr vorhanden - als Bookkeeping geschlossen"
        };
    }
}
