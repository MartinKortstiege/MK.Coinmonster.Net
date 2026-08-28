using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CryptoManager.Net.Futures
{
    /// <summary>
    /// Background sweep for FuturesTrailingTp rows - once a configured plain (non-Copytrading) Futures
    /// position's price reaches its ActivationPrice, ratchets the real exchange Take-Profit tighter (never
    /// looser) as price keeps moving favorably, so a later pullback locks in profit instead of giving it all
    /// back. Mirrors Copytrading's own Trailing SL algorithm (PositionReconciliationService.ReconcileTpSlAsync's
    /// trailing block) but for TP instead of SL, on a user's own direct account, gated by an activation
    /// threshold that SL trailing has no equivalent of (SL trails from the moment a position opens; this only
    /// starts trailing once price has actually reached the configured activation price).
    ///
    /// Purely a fallback for exchanges with no native trailing-stop position attribute of their own (Bitget,
    /// Bitunix) - Bybit sets/manages its own native trailing stop directly (FuturesController.
    /// SetTrailingTpAsync, via IChildTradingClient.SetNativeTrailingStopAsync), so this sweep skips any
    /// account where client.SupportsNativeTrailingStop is true (see SweepAccountAsync).
    ///
    /// Deliberately skips any UserApiKey that's currently an active (Enabled) Copytrading ChildAccount -
    /// PositionReconciliationService already manages TP/SL for that account/symbol/side, and running both
    /// would make them fight over the same TP order every sweep.
    /// </summary>
    public class FuturesTrailingTpService : IBackgroundService
    {
        private readonly ILogger<FuturesTrailingTpService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly VolumeCalculator _volumeCalculator;
        private readonly IServiceHeartbeatTracker _heartbeatTracker;
        private readonly TimeSpan _interval;

        private const TradingMode Mode = TradingMode.PerpetualLinear;

        public FuturesTrailingTpService(
            ILogger<FuturesTrailingTpService> logger,
            IConfiguration configuration,
            IDbContextFactory<TrackerContext> dbContextFactory,
            IChildTradingClientFactory clientFactory,
            VolumeCalculator volumeCalculator,
            IServiceHeartbeatTracker heartbeatTracker)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _clientFactory = clientFactory;
            _volumeCalculator = volumeCalculator;
            _heartbeatTracker = heartbeatTracker;
            _interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Futures:TrailingTpIntervalSeconds") ?? 15);
        }

        public async Task ExecuteAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await SweepAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "FuturesTrailingTpService sweep failed");
                }

                _heartbeatTracker.RecordHeartbeat(ServiceHeartbeatNames.FuturesTrailingTp);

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

        public async Task SweepAsync(CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();

            var configs = await db.FuturesTrailingTps.Include(x => x.UserApiKey).ToListAsync(ct);
            if (configs.Count == 0)
                return;

            foreach (var group in configs.GroupBy(x => x.UserApiKeyId))
            {
                try
                {
                    await SweepAccountAsync(db, group.Key, group.ToList(), ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "FuturesTrailingTpService: sweep failed for account {AccountId}", group.Key);
                }
            }
        }

        private async Task SweepAccountAsync(TrackerContext db, int userApiKeyId, List<FuturesTrailingTp> configs, CancellationToken ct)
        {
            // See this class's own doc comment - never manage TP for an account Copytrading is already
            // actively managing TP/SL for.
            var isActiveCopyChild = await db.CopyLinks.AnyAsync(x => x.ChildAccountId == userApiKeyId && x.Enabled, ct);
            if (isActiveCopyChild)
                return;

            var account = configs[0].UserApiKey;
            var client = _clientFactory.Create(account, Mode);

            // Bybit manages its own native trailing stop continuously once set (FuturesController.
            // SetTrailingTpAsync sets it directly, at write time) - this app-side polling emulation exists
            // only for exchanges with no such position attribute (Bitget/Bitunix). Running both for the same
            // account would just have this sweep fight the exchange's own trailing over the plain TP price.
            if (client.SupportsNativeTrailingStop)
                return;

            IReadOnlyList<SharedPosition> positions;
            try
            {
                positions = await client.GetPositionsAsync(ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FuturesTrailingTpService: failed to fetch positions for account {AccountId}", userApiKeyId);
                return;
            }

            foreach (var config in configs)
            {
                var position = positions.FirstOrDefault(x => x.Symbol.Equals(config.Symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == config.PositionSide && x.PositionSize != 0);
                if (position == null)
                {
                    // Position closed since this config was created (whether via this service's own TP
                    // trigger or manually) - clean up rather than leaving an orphaned row.
                    db.FuturesTrailingTps.Remove(config);
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                await ApplyTrailingTpAsync(db, client, account, config, position, ct);
            }
        }

        private async Task ApplyTrailingTpAsync(TrackerContext db, IChildTradingClient client, UserApiKey account, FuturesTrailingTp config, SharedPosition position, CancellationToken ct)
        {
            var (baseAsset, quoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(position);
            if (baseAsset.Length == 0)
                return;

            var livePrice = await client.GetLastPriceAsync(baseAsset, quoteAsset, ct);
            if (livePrice == null)
                return; // missing data this sweep - retried next sweep, same posture as Copytrading's own trailing block

            var isLong = config.PositionSide != SharedPositionSide.Short;

            if (config.HighWatermark == null)
            {
                // Not activated yet - only starts trailing once price actually reaches the configured
                // activation price in the favorable direction. Before that, this config does nothing at all.
                var activated = isLong ? livePrice.Value >= config.ActivationPrice : livePrice.Value <= config.ActivationPrice;
                if (!activated)
                    return;

                config.HighWatermark = livePrice.Value;
            }
            else
            {
                var watermark = isLong ? Math.Max(config.HighWatermark.Value, livePrice.Value) : Math.Min(config.HighWatermark.Value, livePrice.Value);
                if (watermark != config.HighWatermark)
                    config.HighWatermark = watermark;
            }
            await db.SaveChangesAsync(ct);

            var cacheKey = $"{account.Exchange}:{Mode}";
            var trailingTpPrice = config.HighWatermark.Value + (isLong ? -1 : 1) * config.TrailingDistance;
            trailingTpPrice = await _volumeCalculator.RoundPriceToSymbolStepAsync(client, cacheKey, baseAsset, quoteAsset, trailingTpPrice, ct);

            // Only ever tighten whatever TP is currently live (manually set, from an earlier sweep, or none at
            // all) - never loosen it, mirroring Copytrading's identical Math.Max/Min-vs-desired comparison for
            // its own trailing SL.
            var currentTp = position.TakeProfitPrice;
            var desiredTp = currentTp == null ? trailingTpPrice : isLong ? Math.Max(currentTp.Value, trailingTpPrice) : Math.Min(currentTp.Value, trailingTpPrice);
            if (currentTp != null && desiredTp == currentTp.Value)
                return; // already at (or past) the trailing target - no exchange call needed

            var positionMode = await client.GetPositionModeAsync(baseAsset, quoteAsset, ct);
            var result = await client.SetPositionTpSlAsync(baseAsset, quoteAsset, isTakeProfit: true, desiredTp, positionMode, config.PositionSide, ct);
            if (!result.Success)
                _logger.LogWarning("FuturesTrailingTpService: failed to set trailing TP for account {AccountId} symbol {Symbol} side {Side}: {Error}", account.Id, config.Symbol, config.PositionSide, result.Error?.Message);
        }
    }
}
