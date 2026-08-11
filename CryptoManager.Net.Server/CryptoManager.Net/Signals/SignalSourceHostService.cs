using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Signals
{
    /// <summary>Starts/stops one ISignalSource instance per enabled SignalSource row, reconciling against the
    /// DB on a fixed interval (mirrors EquityGuardService's own sweep-loop shape: IDbContextFactory for reads/
    /// writes since this is a singleton background service and TrackerContext is scoped). Manual sources get
    /// a trivial no-op instance (ManualSignalSource); Telegram sources (TG-2) get a real TelegramSignalSource
    /// wired to the shared ITelegramPollingCoordinator - its config (token/chat/freshness window) is
    /// resolved/decrypted here, once, at start time. TradingView is left alone (not started, Status
    /// untouched) until its own story (V1) adds a real implementation.</summary>
    public class SignalSourceHostService : IBackgroundService
    {
        private readonly ILogger<SignalSourceHostService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly ITelegramPollingCoordinator _telegramPollingCoordinator;
        private readonly ITelegramBotApiClient _telegramApiClient;
        private readonly ISignalSourceDescriptorRegistry _descriptorRegistry;
        private readonly SignalSourceConfigProtector _protector;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILoggerFactory _loggerFactory;
        private readonly TimeSpan _interval;
        private readonly Dictionary<int, ISignalSource> _running = new();

        public SignalSourceHostService(
            ILogger<SignalSourceHostService> logger, IDbContextFactory<TrackerContext> dbContextFactory, IConfiguration configuration,
            ITelegramPollingCoordinator telegramPollingCoordinator, ITelegramBotApiClient telegramApiClient,
            ISignalSourceDescriptorRegistry descriptorRegistry, SignalSourceConfigProtector protector, IServiceScopeFactory scopeFactory, ILoggerFactory loggerFactory)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _telegramPollingCoordinator = telegramPollingCoordinator;
            _telegramApiClient = telegramApiClient;
            _descriptorRegistry = descriptorRegistry;
            _protector = protector;
            _scopeFactory = scopeFactory;
            _loggerFactory = loggerFactory;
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

            foreach (var source in enabledSources.Where(x => x.SourceType is SignalSourceType.Manual or SignalSourceType.Telegram && !_running.ContainsKey(x.Id)))
                await StartAsync(source, ct);
        }

        private async Task StartAsync(SignalSource source, CancellationToken ct)
        {
            ISignalSource? instance = source.SourceType switch
            {
                SignalSourceType.Manual => new ManualSignalSource(source.Id),
                SignalSourceType.Telegram => BuildTelegramSignalSource(source),
                _ => null
            };
            if (instance == null)
                return;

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

        /// <summary>Returns null (nothing started, Status left untouched) while the source's chat-setup
        /// assistant hasn't run yet (ChatId empty - TG-1 AC #1's expected intermediate state, driven by
        /// SignalSourcesController's own one-shot discover-chats endpoint, not this host service) or the
        /// ChatId isn't parseable. A missing/invalid bot token is NOT special-cased here - the constructed
        /// instance's own StartAsync (a real getMe call) surfaces that as a normal Error, same as any other
        /// source-type failure path below.</summary>
        private TelegramSignalSource? BuildTelegramSignalSource(SignalSource source)
        {
            var descriptor = (TelegramSignalSourceDescriptor)_descriptorRegistry.Get(SignalSourceType.Telegram);
            var config = _protector.Decrypt(descriptor, source.ConfigJson);

            var chatIdRaw = config.GetValueOrDefault(TelegramSignalSourceDescriptor.FieldChatId, "");
            if (!long.TryParse(chatIdRaw, out var chatId))
                return null;

            var token = descriptor.ResolveToken(config) ?? "";
            var freshnessWindow = TelegramSignalSourceDescriptor.ResolveFreshnessWindow(config);
            var normalizationRules = TelegramNormalizationRules.Parse(config);

            return new TelegramSignalSource(
                source.Id, source.UserId, chatId, token, freshnessWindow, normalizationRules,
                _telegramPollingCoordinator, _telegramApiClient, _scopeFactory, _loggerFactory.CreateLogger<TelegramSignalSource>());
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
