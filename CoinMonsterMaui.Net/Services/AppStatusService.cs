namespace CoinMonsterMaui.Net.Services
{
    /// <summary>
    /// Tiny pub/sub so the app-shell's bottom status bar (MainLayout.razor) can show what TradingChartPage is
    /// currently doing - e.g. "Lade Daten und berechne Monats-VWAP..." while AppIndicatorDataProvider's
    /// background VWAP baseline fetch is still running. Needed because MainLayout and TradingChartPage aren't
    /// parent/child (TradingChartPage lives several components deep inside @Body, hosted by Home.razor) - a
    /// DI singleton both can reach is the same established pattern CryptoManager.Net.UI's own MainLayout
    /// already uses for StreamService.OnStatusChanged.
    /// </summary>
    public class AppStatusService
    {
        public string? Status { get; private set; }

        public event Action? Changed;

        public void SetStatus(string? status)
        {
            if (Status == status)
            {
                return;
            }

            Status = status;
            Changed?.Invoke();
        }
    }
}
