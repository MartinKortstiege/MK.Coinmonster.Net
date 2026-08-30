using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Email;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Real-money circuit breaker: periodically checks each Enabled + EquityGuardEnabled CopyLink's total
    /// unrealized PnL across all of its open Child positions against the link's configured loss threshold
    /// (percentage of the Child's total account equity, and/or an absolute USDT amount - whichever is set
    /// and breached first triggers). On breach: force-closes every open Child position for that link (Child
    /// side only - the Master is never touched, this is purely a Child-side risk cutoff) and sets
    /// CopyLink.CopyingStopped = true, which is a ONE-WAY door - explicit ask is no auto-resume, only a
    /// manual re-enable. Also sends a one-time warning notification per "tier" (10%/5% away from the
    /// threshold) so the user has a chance to act before the guard actually fires.
    ///
    /// Deliberately does not reuse CopyController.ClosePositionAsync (that closes both Master AND Child) or
    /// PositionReconciliationService's synthetic-event approach (that goes through the normal
    /// CopyEngineService pipeline, which is exactly what needs to stop here) - this places real, direct
    /// reduce-only Child orders itself, independent of both.
    /// </summary>
    public class EquityGuardService : IBackgroundService
    {
        private readonly ILogger<EquityGuardService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ITelegramNotifier _telegramNotifier;
        private readonly IEmailSender _emailSender;
        private readonly IServiceHeartbeatTracker _heartbeatTracker;
        private readonly TimeSpan _interval;

        // ICopyJournal is Scoped (backed by a scoped TrackerContext - see CopyJournal), so it can't be
        // constructor-injected directly into this singleton background service (mirrors CopyEngineService's
        // per-link IServiceScopeFactory.CreateScope() pattern) - resolved fresh per journal write instead.
        public EquityGuardService(
            ILogger<EquityGuardService> logger,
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
            _interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Copytrading:EquityGuardIntervalSeconds") ?? 30);
        }

        private async Task LogJournalAsync(int userId, int copyGroupId, CopyJournalLevel level, CopyJournalEventType eventType, object? after, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var journal = scope.ServiceProvider.GetRequiredService<ICopyJournal>();
            await journal.LogAsync(userId, copyGroupId, null, level, eventType, before: null, after: after, ct: ct);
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
                    _logger.LogError(ex, "EquityGuardService sweep failed");
                }

                _heartbeatTracker.RecordHeartbeat(ServiceHeartbeatNames.EquityGuard);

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
            List<CopyGroup> groups;
            using (var db = _dbContextFactory.CreateDbContext())
            {
                groups = await db.CopyGroups
                    .Where(x => x.Status == CopyGroupStatus.Active)
                    .Include(x => x.User)
                    .Include(x => x.Links).ThenInclude(x => x.ChildAccount)
                    .AsNoTracking()
                    .ToListAsync(ct);
            }

            foreach (var group in groups)
            {
                foreach (var link in group.Links.Where(x => x.Enabled && x.EquityGuardEnabled && !x.CopyingStopped))
                {
                    try
                    {
                        await CheckLinkAsync(group, link, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "EquityGuardService failed checking group {GroupId} link {LinkId}", group.Id, link.Id);
                    }
                }
            }
        }

        private async Task CheckLinkAsync(CopyGroup group, CopyLink link, CancellationToken ct)
        {
            var childClient = _clientFactory.Create(link.ChildAccount, group.MasterTradingMode, applySymbolMapping: true);
            var positions = await childClient.GetPositionsAsync(ct);
            var openPositions = positions.Where(x => x.PositionSize != 0).ToList();
            var unrealizedPnl = openPositions.Sum(x => x.UnrealizedPnl ?? 0m);

            if (unrealizedPnl >= 0)
            {
                // In profit or flat - clear any pending warning tier so a future approach warns again
                // instead of staying silently suppressed forever.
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
        /// otherwise null. E.g. threshold=1000, current=920 -> 8% headroom left -> tier 5 (the more urgent of
        /// the two bands it also satisfies, 10 and 5).</summary>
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

        private async Task TriggerAsync(CopyGroup group, CopyLink link, IChildTradingClient childClient, List<SharedPosition> openPositions, decimal loss, decimal? lossPct, CancellationToken ct)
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
                    var clientOrderId = CopyOrderIds.BuildManual(link.Id, CopyOrderTag.EquityGuardClose);
                    var result = await childClient.PlaceMarketOrderAsync(baseAsset, quoteAsset, closeSide, Math.Abs(position.PositionSize), clientOrderId, position.AverageOpenPrice, reduceOnly: true, position.PositionSide, ct);
                    if (result.Success)
                        closedSymbols.Add(position.Symbol);
                    else
                        _logger.LogError("EquityGuardService: failed to close {Symbol}/{Side} for link {LinkId}: {Error}", position.Symbol, position.PositionSide, link.Id, result.Error?.Message);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "EquityGuardService: exception closing {Symbol}/{Side} for link {LinkId}", position.Symbol, position.PositionSide, link.Id);
                }
            }

            using (var db = _dbContextFactory.CreateDbContext())
            {
                var dbLink = await db.CopyLinks.SingleAsync(x => x.Id == link.Id, ct);
                dbLink.CopyingStopped = true;
                dbLink.EquityGuardLastWarnedTier = null;
                await db.SaveChangesAsync(ct);
            }

            _logger.LogCritical("EquityGuardService TRIGGERED for group {GroupId} link {LinkId} - loss {Loss} ({LossPct}%), closed {Count}/{Total} positions, copying stopped",
                group.Id, link.Id, loss, lossPct, closedSymbols.Count, openPositions.Count);

            await LogJournalAsync(group.UserId, group.Id, CopyJournalLevel.Error, CopyJournalEventType.EquityGuardTriggered,
                new { LinkId = link.Id, ChildAccountId = link.ChildAccountId, Loss = loss, LossPct = lossPct, ClosedSymbols = closedSymbols, AttemptedCount = openPositions.Count }, ct);

            var pctText = lossPct != null ? $" ({lossPct.Value:F1}%)" : "";
            await NotifyAsync(group,
                "Equityguard ausgelöst",
                $"Equityguard für Copy-Gruppe '{group.Name}' hat ausgelöst: Verlust {loss:F2} USDT{pctText}. {closedSymbols.Count} Position(en) geschlossen, Copying für diesen Child dauerhaft gestoppt (kein Auto-Resume - manuell im Copy-Link reaktivieren).",
                ct);
        }

        private async Task WarnAsync(CopyGroup group, CopyLink link, int tier, decimal loss, decimal? lossPct, CancellationToken ct)
        {
            var pctText = lossPct != null ? $" ({lossPct.Value:F1}%)" : "";
            var message = $"Equityguard-Warnung für Copy-Gruppe '{group.Name}': aktueller Verlust {loss:F2} USDT{pctText} liegt innerhalb {tier}% der konfigurierten Schwelle.";

            await LogJournalAsync(group.UserId, group.Id, CopyJournalLevel.Warning, CopyJournalEventType.EquityGuardWarning,
                new { LinkId = link.Id, Tier = tier, Loss = loss, LossPct = lossPct }, ct);

            await NotifyAsync(group, "Equityguard-Warnung", message, ct);
        }

        private async Task SetWarningTierAsync(int linkId, int? tier, CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();
            var dbLink = await db.CopyLinks.SingleAsync(x => x.Id == linkId, ct);
            dbLink.EquityGuardLastWarnedTier = tier;
            await db.SaveChangesAsync(ct);
        }

        /// <summary>Sends via whichever Alert channel(s) the user opted into on their Profile page - both,
        /// one, or neither. Telegram alerts default to enabled for existing users (see User.
        /// NotifyAlertTelegram's doc comment); Email alerts default off until the user opts in. Takes the
        /// CopyGroup (not just its User) so the Telegram send can route into the user's configured "Alerts"
        /// topic (User.TelegramAlertsTopicId) - deliberately group-independent (every group's alerts share
        /// this one topic, unlike CopyGroup.TelegramTopicId's per-group Close-category routing).</summary>
        private async Task NotifyAsync(CopyGroup group, string subject, string message, CancellationToken ct)
        {
            var user = group.User;

            if (user.NotifyAlertEmail)
            {
                try
                {
                    await _emailSender.SendAsync(user.Email, $"CoinMonster.Net - {subject}", $"<p>{message}</p>", ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "EquityGuardService: failed to send alert email to {Email}", user.Email);
                }
            }

            if (user.NotifyAlertTelegram && !string.IsNullOrEmpty(user.TelegramChatId))
            {
                try
                {
                    await _telegramNotifier.NotifyAsync($"⚠️ {subject}: {message}", user.TelegramChatId, user.TelegramAlertsTopicId, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "EquityGuardService: failed to send alert Telegram message to user {UserId}", user.Id);
                }
            }
        }
    }
}
