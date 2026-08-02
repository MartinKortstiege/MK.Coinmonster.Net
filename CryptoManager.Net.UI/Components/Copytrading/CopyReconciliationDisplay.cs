using CryptoManager.Net.UI.Models.ApiModels.Response;
using MudBlazor;

namespace CryptoManager.Net.UI.Components.Copytrading
{
    /// <summary>Shared formatting/color helpers for the P&amp;L and Order History tabs - both tables render
    /// the same row shape, this keeps their MudTable markup identical instead of duplicating logic.</summary>
    public static class CopyReconciliationDisplay
    {
        public static string FormatMoney(decimal? value) => value == null ? "-" : value.Value.ToString("0.##");
        public static string FormatPct(decimal? value) => value == null ? "-" : $"{value.Value:0.##}%";
        public static string FormatTime(DateTime? value) => value == null ? "-" : value.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        public static Color PnlColor(decimal? value) => value == null ? Color.Default : value.Value >= 0 ? Color.Success : Color.Error;

        public static Color StatusColor(CopyReconciliationStatus status) => status switch
        {
            CopyReconciliationStatus.Green => Color.Success,
            CopyReconciliationStatus.Red => Color.Error,
            CopyReconciliationStatus.Yellow => Color.Warning,
            _ => Color.Default
        };

        public static string StatusTooltip(CopyReconciliationStatus status) => status switch
        {
            CopyReconciliationStatus.Green => "Master und Child stimmen überein",
            CopyReconciliationStatus.Red => "Abweichung - Child-Ergebnis weicht erheblich vom erwarteten Wert ab",
            CopyReconciliationStatus.Yellow => "Keine passende Order auf der Gegenseite gefunden",
            _ => "Noch offen"
        };
    }
}
