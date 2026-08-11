using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Email;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Signals
{
    /// <summary>
    /// Signal-Trading's real-money circuit breaker - deliberately a separate class from
    /// CopyTrading.EquityGuardService rather than an extension of it (ST-5 plan's Design-Entscheidung #1,
    /// same "duplicate rather than touch the Copytrading incident-hardened original" posture ST-4's
    /// SignalTradeExecutor already established for CopyTradeExecutor). Mirrors EquityGuardService's sweep/
    /// trigger/warn logic 1:1, against SignalGroup/SignalLink instead of CopyGroup/CopyLink: periodically
    /// checks each Enabled + EquityGuardEnabled SignalLink's total unrealized PnL across all of its open
    /// Child positions against the link's configured loss threshold. On breach: force-closes every open Child
    /// position for that link directly (Child side only, same as the Copytrading original - not through
    /// SignalTradeExecutor, unlike the group-wide Panic kill-switch which deliberately does go through the
    /// executor for its full audit trail, see ST-5 plan's Design-Entscheidung #4) and sets
    /// SignalLink.OpeningStopped = true - a ONE-WAY door, no auto-resume, only a manual re-enable (same UI
    /// pattern as CopyLinkDialog's CopyingStopped switch). Does NOT touch any SignalTrade row - like the
    /// Copytrading original, that bookkeeping cleanup is left to the periodic reconciliation sweep
    /// (SignalReconciliationService, ST-6, not yet built) once it observes both sides flat. This is a
    /// deliberate parity with EquityGuardService, not an oversight.
    /// </summary>
    public class SignalGuardService : IBackgroundService
    {
        private readonly ILogger<SignalGuardService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ITelegramNotifier _telegramNotifier;
        private readonly IEmailSender _emailSender;
        private readonly IServiceHeartbeatTracker _heartbeatTracker;
        private readonly TimeSpan _interval;

        public SignalGuardService(
            ILogger<SignalGuardService> logger,
            IConfiguration configuration,
            IDbContextFactory<TrackerContext> dbContextFactory,
            IChildTradingClientFactory clientFactory,
            IServiceScopeFactory scopeFactory,
            ITelegramNotifier telegramNotifier,
            IEmailSender emailSender,
            IServiceHeartbeatTracker heartbeatTracker)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _clientFactory = clientFactory;
            _scopeFactory = scopeFactory;
            _telegramNotifier = telegramNotifier;
            _emailSender = emailSender;
            _heartbeatTracker = heartbeatTracker;
            _interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("SignalTrading:EquityGuardIntervalSeconds") ?? 30);
        }

        // ISignalJournal is Scoped (backed by a scoped TrackerContext), so it can't be constructor-injected
        // directly into this singleton background service - resolved fresh per journal write, same pattern
        // as EquityGuardService.LogJournalAsync.
        private async Task LogJournalAsync(int userId, int signalGroupId, int? signalSourceId, SignalJournalLevel level, SignalJournalEventType eventType, object? after, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var journal = scope.ServiceProvider.GetRequiredService<ISignalJournal>();
            await journal.LogAsync(userId, signalSourceId, signalGroupId, level, eventType, before: null, after, ct);
        }

        public async Task ExecuteAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await SweepAllAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalGuardService sweep failed");
                }

                _heartbeatTracker.RecordHeartbeat(ServiceHeartbeatNames.SignalGuard);

                try
                {
                    await Task.Delay(_interval, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        public async Task SweepAllAsync(CancellationToken ct)
        {
            List<SignalGroup> groups;
            using (var db = _dbContextFactory.CreateDbContext())
            {
                groups = await db.SignalGroups
                    .Where(x => x.Status == SignalGroupStatus.Active)
                    .Include(x => x.User)
                    .Include(x => x.Links).ThenInclude(x => x.ChildApiKey)
                    .AsNoTracking()
                    .ToListAsync(ct);
            }

            foreach (var group in groups)
            {
                foreach (var link in group.Links.Where(x => x.Enabled && x.EquityGuardEnabled && !x.OpeningStopped))
                {
                    try
                    {
                        await CheckLinkAsync(group, link, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "SignalGuardService failed checking group {GroupId} link {LinkId}", group.Id, link.Id);
                    }
                }
            }
        }

        private async Task CheckLinkAsync(SignalGroup group, SignalLink link, CancellationToken ct)
        {
            var childClient = _clientFactory.Create(link.ChildApiKey, TradingMode.PerpetualLinear);
            var positions = await childClient.GetPositionsAsync(ct);
            var openPositions = positions.Where(x => x.PositionSize != 0).ToList();
            var unrealizedPnl = openPositions.Sum(x => x.UnrealizedPnl ?? 0m);

            if (unrealizedPnl >= 0)
            {
                if (link.EquityGuardLastWarnedTier != null)
                    await SetWarningTierAsync(link.Id, null, ct);
                return;
            }

            var loss = -unrealizedPnl; // positive number from here on
            decimal? lossPct = null;
            if (link.EquityGuardMaxLossPct != null)
            {
                var equity = await childClient.GetTotalEquityAsync(ct);
                if (equity is > 0)
                    lossPct = loss / equity.Value * 100m;
            }

            var absBreached = link.EquityGuardMaxLossAbs != null && loss >= link.EquityGuardMaxLossAbs.Value;
            var pctBreached = link.EquityGuardMaxLossPct != null && lossPct != null && lossPct.Value >= link.EquityGuardMaxLossPct.Value;

            if (absBreached || pctBreached)
            {
                await TriggerAsync(group, link, childClient, openPositions, loss, lossPct, ct);
                return;
            }

            int? tier = null;
            if (link.EquityGuardMaxLossAbs != null)
                tier = MoreUrgent(tier, ComputeWarningTier(loss, link.EquityGuardMaxLossAbs.Value));
            if (link.EquityGuardMaxLossPct != null && lossPct != null)
                tier = MoreUrgent(tier, ComputeWarningTier(lossPct.Value, link.EquityGuardMaxLossPct.Value));

            if (tier != link.EquityGuardLastWarnedTier)
            {
                if (tier != null)
                    await WarnAsync(group, link, tier.Value, loss, lossPct, ct);
                await SetWarningTierAsync(link.Id, tier, ct);
            }
        }

        /// <summary>10 or 5 if current is within that many percent of headroom before breaching threshold,
        /// otherwise null - duplicated verbatim from EquityGuardService.ComputeWarningTier.</summary>
        private static int? ComputeWarningTier(decimal current, decimal threshold)
        {
            if (threshold <= 0)
                return null;

            var remainingPct = (threshold - current) / threshold * 100m;
            if (remainingPct <= 5m)
                return 5;
            if (remainingPct <= 10m)
                return 10;
            return null;
        }

        private static int? MoreUrgent(int? a, int? b)
        {
            if (a == null) return b;
            if (b == null) return a;
            return Math.Min(a.Value, b.Value);
        }

        private async Task TriggerAsync(SignalGroup group, SignalLink link, IChildTradingClient childClient, List<SharedPosition> openPositions, decimal loss, decimal? lossPct, CancellationToken ct)
        {
            var closedSymbols = new List<string>();
            foreach (var position in openPositions)
            {
                try
                {
                    var (baseAsset, quoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(position);
                    if (string.IsNullOrEmpty(baseAsset))
                        continue;

                    var closeSide = position.PositionSide == SharedPositionSide.Short ? SharedOrderSide.Buy : SharedOrderSide.Sell;
                    var clientOrderId = SignalOrderIds.BuildManual(link.Id, SignalOrderTag.GuardClose);
                    var result = await childClient.PlaceMarketOrderAsync(baseAsset, quoteAsset, closeSide, Math.Abs(position.PositionSize), clientOrderId, position.AverageOpenPrice, reduceOnly: true, position.PositionSide, ct);
                    if (result.Success)
                        closedSymbols.Add(position.Symbol);
                    else
                        _logger.LogError("SignalGuardService: failed to close {Symbol}/{Side} for link {LinkId}: {Error}", position.Symbol, position.PositionSide, link.Id, result.Error?.Message);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalGuardService: exception closing {Symbol}/{Side} for link {LinkId}", position.Symbol, position.PositionSide, link.Id);
                }
            }

            using (var db = _dbContextFactory.CreateDbContext())
            {
                var dbLink = await db.SignalLinks.SingleAsync(x => x.Id == link.Id, ct);
                dbLink.OpeningStopped = true;
                dbLink.EquityGuardLastWarnedTier = null;
                await db.SaveChangesAsync(ct);
            }

            _logger.LogCritical("SignalGuardService TRIGGERED for group {GroupId} link {LinkId} - loss {Loss} ({LossPct}%), closed {Count}/{Total} positions, opening stopped",
                group.Id, link.Id, loss, lossPct, closedSymbols.Count, openPositions.Count);

            await LogJournalAsync(group.UserId, group.Id, group.SignalSourceId, SignalJournalLevel.Error, SignalJournalEventType.EquityGuardTriggered,
                new { LinkId = link.Id, ChildApiKeyId = link.ChildApiKeyId, Loss = loss, LossPct = lossPct, ClosedSymbols = closedSymbols, AttemptedCount = openPositions.Count }, ct);

            var pctText = lossPct != null ? $" ({lossPct.Value:F1}%)" : "";
            await NotifyAsync(group.User,
                "Signal-Guard ausgelöst",
                $"Signal-Guard für Signal-Gruppe '{group.Name}' hat ausgelöst: Verlust {loss:F2} USDT{pctText}. {closedSymbols.Count} Position(en) geschlossen, neue Opens für diesen Child dauerhaft gestoppt (kein Auto-Resume - manuell im Signal-Link reaktivieren).",
                ct);
        }

        private async Task WarnAsync(SignalGroup group, SignalLink link, int tier, decimal loss, decimal? lossPct, CancellationToken ct)
        {
            var pctText = lossPct != null ? $" ({lossPct.Value:F1}%)" : "";
            var message = $"Signal-Guard-Warnung für Signal-Gruppe '{group.Name}': aktueller Verlust {loss:F2} USDT{pctText} liegt innerhalb {tier}% der konfigurierten Schwelle.";

            await LogJournalAsync(group.UserId, group.Id, group.SignalSourceId, SignalJournalLevel.Warning, SignalJournalEventType.EquityGuardWarning,
                new { LinkId = link.Id, Tier = tier, Loss = loss, LossPct = lossPct }, ct);

            await NotifyAsync(group.User, "Signal-Guard-Warnung", message, ct);
        }

        private async Task SetWarningTierAsync(int linkId, int? tier, CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();
            var dbLink = await db.SignalLinks.SingleAsync(x => x.Id == linkId, ct);
            dbLink.EquityGuardLastWarnedTier = tier;
            await db.SaveChangesAsync(ct);
        }

        /// <summary>Duplicated from EquityGuardService.NotifyAsync verbatim - see this class's own doc
        /// comment for why.</summary>
        private async Task NotifyAsync(User user, string subject, string message, CancellationToken ct)
        {
            if (user.NotifyAlertEmail)
            {
                try
                {
                    await _emailSender.SendAsync(user.Email, $"CoinMonster.Net - {subject}", $"<p>{message}</p>", ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalGuardService: failed to send alert email to {Email}", user.Email);
                }
            }

            if (user.NotifyAlertTelegram && !string.IsNullOrEmpty(user.TelegramChatId))
            {
                try
                {
                    await _telegramNotifier.NotifyAsync($"⚠️ {subject}: {message}", user.TelegramChatId, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalGuardService: failed to send alert Telegram message to user {UserId}", user.Id);
                }
            }
        }
    }
}
