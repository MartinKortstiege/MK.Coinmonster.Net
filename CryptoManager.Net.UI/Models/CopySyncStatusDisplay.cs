using CryptoManager.Net.UI.Models.ApiModels.Response;
using MudBlazor;

namespace CryptoManager.Net.UI.Models
{
    /// <summary>Icon/color/tooltip for the 5-state CopyGroupSyncStatus enum - shared by NavMenu.razor's menu
    /// entries and CopyGroupStatsCard.razor's tiles so both render the exact same scheme instead of two
    /// independent copies of the same switch expressions.</summary>
    public static class CopySyncStatusDisplay
    {
        public static string StatusIcon(CopyGroupSyncStatus status) => status switch
        {
            CopyGroupSyncStatus.Paused => Icons.Material.Filled.Cancel,
            CopyGroupSyncStatus.OutOfSyncAutomatic or CopyGroupSyncStatus.InSyncAutomatic => Icons.Material.Filled.CheckCircle,
            _ => Icons.Material.Filled.Circle
        };

        public static Color StatusColor(CopyGroupSyncStatus status) => status switch
        {
            CopyGroupSyncStatus.Paused => Color.Error,
            CopyGroupSyncStatus.OutOfSyncManual or CopyGroupSyncStatus.OutOfSyncAutomatic => Color.Warning,
            _ => Color.Success
        };

        public static string StatusTooltip(CopyGroupSyncStatus status) => status switch
        {
            CopyGroupSyncStatus.Paused => "Pausiert",
            CopyGroupSyncStatus.OutOfSyncManual => "Out of sync - manuelles Copy nötig",
            CopyGroupSyncStatus.OutOfSyncAutomatic => "Out of sync - wird automatisch synchronisiert",
            CopyGroupSyncStatus.InSyncManual => "In sync",
            CopyGroupSyncStatus.InSyncAutomatic => "In sync - automatischer Re-Sync aktiv",
            _ => string.Empty
        };
    }
}
