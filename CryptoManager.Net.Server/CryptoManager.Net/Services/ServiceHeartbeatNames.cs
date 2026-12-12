namespace CryptoManager.Net.Services
{
    /// <summary>Well-known keys used by IServiceHeartbeatTracker/ReliabilityMonitoringOptions - centralised so
    /// the producing services, ReliabilityWatchdogService, and SystemController's reliability endpoint can
    /// never drift out of sync via a typo'd string literal.</summary>
    public static class ServiceHeartbeatNames
    {
        public const string CopyEngine = "CopyEngineService";
        public const string SignalEngine = "SignalEngineService";
        public const string EquityGuard = "EquityGuardService";
        public const string SignalGuard = "SignalGuardService";
        public const string MasterTracker = "MasterTrackerService";
        public const string PositionReconciliation = "PositionReconciliationService";
        public const string SignalReconciliation = "SignalReconciliationService";
        public const string FuturesTrailingTp = "FuturesTrailingTpService";
    }
}
