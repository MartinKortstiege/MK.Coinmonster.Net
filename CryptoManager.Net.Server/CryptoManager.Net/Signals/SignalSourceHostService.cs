using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Signals
{
    /// <summary>Starts/stops one ISignalSource instance per enabled SignalSource row, reconciling against the
    /// DB on a fixed interval (mirrors EquityGuardService's own sweep-loop shape: IDbContextFactory for reads/
    /// writes since this is a singleton background service and TrackerContext is scoped). Today only
    /// SourceType.Manual has a real runtime instance (ManualSignalSource, a trivial no-op - see its own doc
    /// comment) - Telegram/TradingView sources are left alone (not started, Status untouched) until their own
    /// stories (T2/V1) add real implementations; this loop already has everything needed to pick them up once
    /// they exist.</summary>
    public class SignalSourceHostService : IBackgroundService
    {
        private readonly ILogger<SignalSourceHostService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly TimeSpan _interval;
        private readonly Dictionary<int, ISignalSource> _running = new();

        public SignalSourceHostService(ILogger<SignalSourceHostService> logger, IDbContextFactory<TrackerContext> dbContextFactory, IConfiguration configuration)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Signals:SourceReconcileIntervalSeconds") ?? 30);
        }

        public async Task ExecuteAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await ReconcileAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalSourceHostService: reconcile failed");
                }

                try
                {
                    await Task.Delay(_interval, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            foreach (var id in _running.Keys.ToList())
                await StopAndRemoveAsync(id);
        }

        /// <summary>Whether SignalSourceId is currently tracked as a running instance - public (like
        /// EquityGuardService.SweepAllAsync) so tests can call ReconcileAsync directly and assert on
        /// start/stop transitions without driving the real ExecuteAsync timer loop.</summary>
        public bool IsRunning(int signalSourceId) => _running.ContainsKey(signalSourceId);

        public async Task ReconcileAsync(CancellationToken ct)
        {
            List<SignalSource> enabledSources;
            using (var db = _dbContextFactory.CreateDbContext())
            {
                enabledSources = await db.SignalSources.Where(x => x.Enabled).AsNoTracking().ToListAsync(ct);
            }

            var enabledIds = enabledSources.Select(x => x.Id).ToHashSet();
            foreach (var id in _running.Keys.Where(x => !enabledIds.Contains(x)).ToList())
                await StopAndRemoveAsync(id);

            foreach (var source in enabledSources.Where(x => x.SourceType == SignalSourceType.Manual && !_running.ContainsKey(x.Id)))
                await StartAsync(source, ct);
        }

        private async Task StartAsync(SignalSource source, CancellationToken ct)
        {
            var instance = new ManualSignalSource(source.Id);
            var (success, error) = await instance.StartAsync(ct);

            using var db = _dbContextFactory.CreateDbContext();
            var tracked = await db.SignalSources.SingleOrDefaultAsync(x => x.Id == source.Id, ct);
            if (tracked == null)
                return; // deleted between the reconcile query and here

            if (success)
            {
                _running[source.Id] = instance;
                tracked.Status = SignalSourceStatus.Ok;
                tracked.LastError = null;
            }
            else
            {
                tracked.Status = SignalSourceStatus.Error;
                tracked.LastError = error;
                _logger.LogWarning("SignalSourceHostService: failed to start source {Id}: {Error}", source.Id, error);
            }
            tracked.LastActivityAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        private async Task StopAndRemoveAsync(int id)
        {
            if (!_running.Remove(id, out var instance))
                return;

            try
            {
                await instance.StopAsync();
                await instance.DisposeAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SignalSourceHostService: failed to cleanly stop source {Id}", id);
            }
        }
    }
}
