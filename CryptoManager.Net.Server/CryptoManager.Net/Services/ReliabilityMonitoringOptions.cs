using Microsoft.Extensions.Configuration;

namespace CryptoManager.Net.Services
{
    /// <summary>Single source of truth for which services are heartbeat-monitored, how stale is "too stale"
    /// for each (see doc/Feature Reliability Monitoring/IMPROVEMENTS.md for the per-service reasoning), and
    /// the shared process-start reference point used to judge a service that hasn't heartbeated yet.
    /// Registered as a singleton and injected into both ReliabilityWatchdogService (alerting) and
    /// SystemController (reporting) so the two can never silently disagree on the numbers.</summary>
    public class ReliabilityMonitoringOptions
    {
        public DateTime StartedAtUtc { get; }
        public TimeSpan WatchdogInterval { get; }
        public IReadOnlyDictionary<string, TimeSpan> StalenessThresholds { get; }

        public ReliabilityMonitoringOptions(IConfiguration configuration) : this(configuration, DateTime.UtcNow)
        {
        }

        /// <summary>Test seam - lets a test control "when did the watchdog start" without a real-clock delay,
        /// needed to exercise the never-heartbeated-yet path deterministically.</summary>
        public ReliabilityMonitoringOptions(IConfiguration configuration, DateTime startedAtUtc)
        {
            StartedAtUtc = startedAtUtc;
            WatchdogInterval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Reliability:WatchdogIntervalSeconds") ?? 30);
            StalenessThresholds = new Dictionary<string, TimeSpan>
            {
                [ServiceHeartbeatNames.CopyEngine] = TimeSpan.FromSeconds(configuration.GetValue<int?>("Reliability:CopyEngineStalenessThresholdSeconds") ?? 60),
                [ServiceHeartbeatNames.PositionReconciliation] = TimeSpan.FromSeconds(configuration.GetValue<int?>("Reliability:PositionReconciliationStalenessThresholdSeconds") ?? 120),
                [ServiceHeartbeatNames.EquityGuard] = TimeSpan.FromSeconds(configuration.GetValue<int?>("Reliability:EquityGuardStalenessThresholdSeconds") ?? 150),
                [ServiceHeartbeatNames.MasterTracker] = TimeSpan.FromSeconds(configuration.GetValue<int?>("Reliability:MasterTrackerStalenessThresholdSeconds") ?? 150),
                [ServiceHeartbeatNames.SignalEngine] = TimeSpan.FromSeconds(configuration.GetValue<int?>("Reliability:SignalEngineStalenessThresholdSeconds") ?? 60),
                [ServiceHeartbeatNames.SignalGuard] = TimeSpan.FromSeconds(configuration.GetValue<int?>("Reliability:SignalGuardStalenessThresholdSeconds") ?? 150),
                [ServiceHeartbeatNames.SignalReconciliation] = TimeSpan.FromSeconds(configuration.GetValue<int?>("Reliability:SignalReconciliationStalenessThresholdSeconds") ?? 120),
            };
        }

        /// <summary>Shared "is this too old" rule - a service with no heartbeat yet (lastHeartbeatUtc == null)
        /// is judged as if its heartbeat were exactly StartedAtUtc, so it only trips once it's been silent as
        /// long as a mid-run gap would need to be - not immediately on boot, and not invisibly forever.</summary>
        public bool IsStale(string serviceName, DateTime? lastHeartbeatUtc, DateTime nowUtc)
            => nowUtc - (lastHeartbeatUtc ?? StartedAtUtc) > StalenessThresholds[serviceName];
    }
}
