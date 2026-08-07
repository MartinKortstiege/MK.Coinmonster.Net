using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Publish;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Services
{
    /// <summary>Watches IServiceHeartbeatTracker for the critical Copytrading background services and alerts
    /// via Telegram the moment one goes stale (see doc/Feature Reliability Monitoring/IMPROVEMENTS.md -
    /// motivated by CopyEngineService silently stalling for 90+ minutes with zero log trace on 2026-08-07).
    /// Deliberately its own simple timer loop, not reusing any infra it's meant to watch (own
    /// IBackgroundService registration, no DB, no ICopyJournal - going through the journal would double-send
    /// via CopyJournalTelegramDecorator, which already forwards every Warning/Error journal entry to the same
    /// fixed admin Telegram chat this class alerts to directly; a system-wide "service X is stale" event also
    /// has no natural userId/copyGroupId to log it under).</summary>
    public class ReliabilityWatchdogService : IBackgroundService
    {
        private readonly ILogger<ReliabilityWatchdogService> _logger;
        private readonly IServiceHeartbeatTracker _tracker;
        private readonly ReliabilityMonitoringOptions _options;
        private readonly ITelegramNotifier _telegramNotifier;

        // Touched only from this service's own single ExecuteAsync loop - no locking needed (same pattern as
        // MasterTrackerService._sessions / CopyEngineService._groupChannels).
        private readonly HashSet<string> _currentlyStale = new();

        public ReliabilityWatchdogService(
            ILogger<ReliabilityWatchdogService> logger,
            IServiceHeartbeatTracker tracker,
            ReliabilityMonitoringOptions options,
            ITelegramNotifier telegramNotifier)
        {
            _logger = logger;
            _tracker = tracker;
            _options = options;
            _telegramNotifier = telegramNotifier;
        }

        public async Task ExecuteAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await CheckAllAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "ReliabilityWatchdogService check failed");
                }

                try
                {
                    await Task.Delay(_options.WatchdogInterval, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        // public: same testability pattern as EquityGuardService.SweepAllAsync / PositionReconciliationService.ReconcileAllAsync
        public async Task CheckAllAsync(CancellationToken ct)
        {
            var heartbeats = _tracker.GetHeartbeats();
            var now = DateTime.UtcNow;

            foreach (var serviceName in _options.StalenessThresholds.Keys)
            {
                DateTime? last = heartbeats.TryGetValue(serviceName, out var lastRaw) ? lastRaw : null;
                var isStale = _options.IsStale(serviceName, last, now);
                var wasStale = _currentlyStale.Contains(serviceName);

                if (isStale && !wasStale)
                {
                    _currentlyStale.Add(serviceName);
                    var age = now - (last ?? _options.StartedAtUtc);
                    _logger.LogCritical("ReliabilityWatchdog: {Service} heartbeat stale (no signal for {Age}, threshold {Threshold}) - it may have silently stopped processing", serviceName, age, _options.StalenessThresholds[serviceName]);
                    await NotifyAsync($"\U0001F534 CryptoManager.Net: {serviceName} scheint hängen geblieben zu sein - kein Lebenszeichen seit {age:mm\\:ss} (Schwelle {_options.StalenessThresholds[serviceName]:mm\\:ss}). Bitte Server/Logs prüfen.", ct);
                }
                else if (!isStale && wasStale)
                {
                    _currentlyStale.Remove(serviceName);
                    _logger.LogWarning("ReliabilityWatchdog: {Service} heartbeat recovered", serviceName);
                    await NotifyAsync($"\U0001F7E2 CryptoManager.Net: {serviceName} sendet wieder Lebenszeichen - Störung behoben.", ct);
                }
            }
        }

        private async Task NotifyAsync(string message, CancellationToken ct)
        {
            try
            {
                await _telegramNotifier.NotifyAsync(message, ct);
            }
            catch (Exception ex)
            {
                // Alerting must never take down the watchdog loop itself.
                _logger.LogError(ex, "ReliabilityWatchdog: failed to send Telegram alert for a staleness transition");
            }
        }
    }
}
