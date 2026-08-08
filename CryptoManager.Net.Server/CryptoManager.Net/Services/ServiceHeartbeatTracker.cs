using System.Collections.Concurrent;

namespace CryptoManager.Net.Services
{
    public class ServiceHeartbeatTracker : IServiceHeartbeatTracker
    {
        // ConcurrentDictionary: RecordHeartbeat is called concurrently from up to 4 independent background
        // loops (EquityGuardService, PositionReconciliationService, MasterTrackerService's config-watch
        // loop, CopyEngineService's independent heartbeat Task.Run), and read concurrently by
        // ReliabilityWatchdogService's own loop and any SystemController request - no external locking needed.
        private readonly ConcurrentDictionary<string, DateTime> _lastHeartbeatUtc = new();

        public void RecordHeartbeat(string serviceName) => _lastHeartbeatUtc[serviceName] = DateTime.UtcNow;

        public IReadOnlyDictionary<string, DateTime> GetHeartbeats() => new Dictionary<string, DateTime>(_lastHeartbeatUtc);
    }
}
