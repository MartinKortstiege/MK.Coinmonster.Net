namespace CryptoManager.Net.Services
{
    /// <summary>In-memory "I'm alive" board for the handful of critical background services (see
    /// ServiceHeartbeatNames) - deliberately not DB-backed (see doc/Feature Reliability Monitoring/
    /// IMPROVEMENTS.md: a DB table would add its own failure mode into the very thing meant to detect
    /// failures - the same reasoning as the SQL-log-full incident that started this investigation). Resets
    /// to empty on every process restart, which is fine/desired - a fresh process legitimately has no history
    /// to report yet, and ReliabilityMonitoringOptions.IsStale's never-heartbeated handling covers that gap.</summary>
    public interface IServiceHeartbeatTracker
    {
        void RecordHeartbeat(string serviceName);

        /// <summary>Snapshot of every service that has recorded at least one heartbeat since process start. A
        /// service not present in the returned dictionary has never recorded one yet.</summary>
        IReadOnlyDictionary<string, DateTime> GetHeartbeats();
    }
}
