namespace CoinMonsterMaui.Net.Components.Bots
{
    /// <summary>The footer's status line - Bitsgap's "Durchführbar".</summary>
    public enum PanelStatus
    {
        Feasible,
        ConfigError,
        Loading,

        /// <summary>The pair is not available as perpetual (or its rules/price could not be loaded).</summary>
        NotAvailable
    }
}
