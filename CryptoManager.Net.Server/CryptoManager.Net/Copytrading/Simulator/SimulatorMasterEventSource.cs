using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Copytrading.Simulator
{
    public class SimulatorMasterEventSourceFactory : IMasterEventSourceFactory
    {
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly ITelegramNotifier _telegramNotifier;
        private readonly ILoggerFactory _loggerFactory;
        private readonly TimeSpan _realTimeStepDelay;
        private readonly TimeSpan _fastModeStepDelay;

        public SimulatorMasterEventSourceFactory(IDbContextFactory<TrackerContext> dbContextFactory, ITelegramNotifier telegramNotifier, ILoggerFactory loggerFactory, IConfiguration configuration)
        {
            _dbContextFactory = dbContextFactory;
            _telegramNotifier = telegramNotifier;
            _loggerFactory = loggerFactory;
            _realTimeStepDelay = TimeSpan.FromSeconds(configuration.GetValue<int?>("Simulator:RealTimeChildStepDelaySeconds") ?? 60);
            // A genuinely zero-delay replay makes every trade land in the same instant, which is hard to
            // follow live on the dashboard - a small pause between entries lets each one actually be visible
            // as it comes in without meaningfully slowing down a "months in minutes" run.
            _fastModeStepDelay = TimeSpan.FromSeconds(configuration.GetValue<int?>("Simulator:FastModeStepDelaySeconds") ?? 2);
        }

        public IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
        {
            // userIdentifier is always "copygroup-{group.Id}" - see MasterTrackerService.StartSessionAsync.
            var groupId = int.Parse(userIdentifier.Split('-')[1]);
            return new SimulatorMasterEventSource(_dbContextFactory, _telegramNotifier, _loggerFactory.CreateLogger<SimulatorMasterEventSource>(), groupId, tradingMode, _realTimeStepDelay, _fastModeStepDelay);
        }
    }

    /// <summary>
    /// IMasterEventSource for the "Simulator" pseudo-exchange - StartAsync loads the CopyGroup's linked
    /// SimulatorPlan and kicks off a detached background replay loop, then returns almost immediately
    /// (MasterTrackerService.StartSessionAsync awaits every group's StartAsync sequentially - blocking until
    /// a whole plan finishes would stall every other group's startup). The loop raises only
    /// FuturesOrdersUpdated, never PositionsUpdated - MasterOrderClassifier.ClassifyPositionDiff's zero-size-
    /// position fallback would otherwise independently synthesize a second, differently-keyed Exit for every
    /// close (harmless - both paths are idempotent downstream - but noisy), and skipping it also keeps TP/SL
    /// (which lives in that same position-diff path) cleanly out of Phase 1's scope.
    /// </summary>
    public class SimulatorMasterEventSource : IMasterEventSource
    {
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly ITelegramNotifier _telegramNotifier;
        private readonly ILogger _logger;
        private readonly int _groupId;
        private readonly TimeSpan _realTimeStepDelay;
        private readonly TimeSpan _fastModeStepDelay;

        private CancellationTokenSource? _cts;
        private Task? _replayTask;

        public TradingMode TradingMode { get; }

        public event Action<bool>? ConnectedChanged;
        public event Func<SharedSpotOrder[], Task>? SpotOrdersUpdated;
        public event Func<SharedFuturesOrder[], Task>? FuturesOrdersUpdated;
        public event Func<SharedPosition[], Task>? PositionsUpdated;

        public SimulatorMasterEventSource(IDbContextFactory<TrackerContext> dbContextFactory, ITelegramNotifier telegramNotifier, ILogger logger, int groupId, TradingMode tradingMode, TimeSpan realTimeStepDelay, TimeSpan fastModeStepDelay)
        {
            _dbContextFactory = dbContextFactory;
            _telegramNotifier = telegramNotifier;
            _logger = logger;
            _groupId = groupId;
            TradingMode = tradingMode;
            _realTimeStepDelay = realTimeStepDelay;
            _fastModeStepDelay = fastModeStepDelay;
        }

        public async Task<(bool Success, string? Error)> StartAsync(CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var group = await db.CopyGroups
                .Include(x => x.MasterAccount)
                .Include(x => x.Links).ThenInclude(x => x.ChildAccount)
                .SingleOrDefaultAsync(x => x.Id == _groupId, ct);
            if (group == null)
                return (false, "CopyGroup not found");

            // Defense-in-depth - only the dispatching factory should ever route here for a Simulator account,
            // but this class must never replay against anything else regardless of how it got constructed.
            if (!string.Equals(group.MasterAccount.Exchange, "Simulator", StringComparison.OrdinalIgnoreCase))
                return (false, "Master account is not a Simulator account");

            var enabledChildren = group.Links.Where(x => x.Enabled).Select(x => x.ChildAccount).ToList();

            // Hard safety guard - hard-coded, no config value or flag anywhere bypasses this. Deliberately
            // stricter than MasterSimulator's existing --confirm-live override (see class doc comment).
            var liveChild = enabledChildren.FirstOrDefault(x => string.Equals(x.Environment, "live", StringComparison.OrdinalIgnoreCase));
            if (liveChild != null)
            {
                var refusalJournal = new CopyJournalTelegramDecorator(new CopyJournal(db), _telegramNotifier);
                await refusalJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Error, CopyJournalEventType.SimulatorReplayRefused, before: null,
                    after: new { Reason = "LiveChild", ChildAccountId = liveChild.Id, ChildAccountName = liveChild.Name }, ct);
                return (false, $"Refusing to run: Child account '{liveChild.Name}' is configured for a LIVE environment. The Exchange Simulator only replays against Demo/Testnet/Simulator Child accounts.");
            }

            var plan = await db.SimulatorPlans
                .Include(x => x.Entries)
                .Where(x => x.UserApiKeyId == group.MasterAccountId)
                .OrderByDescending(x => x.ImportedAt)
                .FirstOrDefaultAsync(ct);
            if (plan == null || plan.Entries.Count == 0)
                return (false, "No Ablaufplan imported for this Simulator Master account");

            var entries = plan.Entries.OrderBy(x => x.SequenceNumber).ToList();

            // A replay is meant to be re-runnable against the same plan (re-activating the group again to
            // test a different Copy configuration, or simply because the previous attempt never got past
            // MasterTrackerService's own dedup otherwise: ProcessedMasterEvents is keyed by (CopyGroupId,
            // ExchangeEventId) and exists to survive a process restart re-delivering the same real exchange
            // fill - for a Simulator plan, whose ExchangeOrderIds are fixed and reused every run, that same
            // guard would otherwise permanently block this group from ever reprocessing this plan again after
            // the very first run (confirmed live: every entry silently no-op'd on the second/third/fourth
            // re-activation, no error anywhere). Scoped to just this group so it can never affect a real
            // exchange session's own dedup history.
            var previouslyProcessed = db.ProcessedMasterEvents.Where(x => x.CopyGroupId == group.Id);
            db.ProcessedMasterEvents.RemoveRange(previouslyProcessed);
            await db.SaveChangesAsync(ct);

            // Fast mode (short, fixed pause - see Simulator:FastModeStepDelaySeconds) when every enabled
            // Child is also a Simulator account; otherwise a real, non-Simulator Child needs the much longer
            // real Task.Delay since actual exchange orders take real time and can't be compressed. v1 pacing
            // is deliberately simple: one fixed delay applied between every consecutive plan entry (not
            // specifically paired per Entry-to-its-own-Exit) - see Simulator:RealTimeChildStepDelaySeconds.
            var fastMode = enabledChildren.Count == 0 || enabledChildren.All(x => string.Equals(x.Exchange, "Simulator", StringComparison.OrdinalIgnoreCase));

            // Scopes every order id this run emits to this specific replay attempt - see the doc comment on
            // BuildSharedFuturesOrder's runId parameter for why the plan's own (fixed, re-used-every-run)
            // ExchangeOrderId can't be sent downstream unmodified.
            var runId = DateTime.UtcNow.Ticks.ToString("x");

            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var replayCts = _cts;
            _replayTask = Task.Run(() => RunReplayAsync(entries, group.MasterAccountId, fastMode, runId, replayCts.Token));

            ConnectedChanged?.Invoke(true);
            return (true, null);
        }

        public async Task StopAsync()
        {
            if (_cts == null)
                return;

            _cts.Cancel();
            if (_replayTask != null)
            {
                try
                {
                    await _replayTask;
                }
                catch (OperationCanceledException)
                {
                }
            }
            ConnectedChanged?.Invoke(false);
        }

        public ValueTask DisposeAsync()
        {
            _cts?.Cancel();
            return ValueTask.CompletedTask;
        }

        /// <summary>
        /// Detached background loop - nothing else ever awaits this, so every exception must be caught and
        /// logged here rather than left to crash silently (mirrors CopyEngineService.GroupWorkerLoopAsync's
        /// own reasoning for the same shape).
        /// </summary>
        private async Task RunReplayAsync(List<SimulatorPlanEntry> entries, int masterAccountId, bool fastMode, string runId, CancellationToken ct)
        {
            try
            {
                foreach (var entry in entries)
                {
                    if (ct.IsCancellationRequested)
                        return;

                    await using (var db = await _dbContextFactory.CreateDbContextAsync(ct))
                    {
                        await ApplyToMasterPositionAsync(db, masterAccountId, entry, ct);
                    }

                    var order = BuildSharedFuturesOrder(entry, runId);
                    if (FuturesOrdersUpdated != null)
                        await FuturesOrdersUpdated.Invoke([order]);

                    await Task.Delay(fastMode ? _fastModeStepDelay : _realTimeStepDelay, ct);
                }

                await MarkReplayCompletedAsync(ct);
            }
            catch (OperationCanceledException)
            {
                // Expected on StopAsync - the group was paused/deactivated deliberately, nothing to log.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SimulatorMasterEventSource: replay loop for group {GroupId} failed", _groupId);
            }
        }

        /// <summary>Mirrors SimulatorChildTradingClient's own position-update logic (kept separate rather than
        /// shared, since this always applies a full fill unconditionally - no order/fill-status branching
        /// needed for a scripted replay) - writes to the SAME SimulatorPosition rows a
        /// SimulatorChildTradingClient built for the Master's own UserApiKeyId would read/write, so
        /// PositionReconciliationService's Master-vs-Child comparison never desyncs.</summary>
        private static async Task ApplyToMasterPositionAsync(TrackerContext db, int masterAccountId, SimulatorPlanEntry entry, CancellationToken ct)
        {
            var position = await db.SimulatorPositions.SingleOrDefaultAsync(x => x.UserApiKeyId == masterAccountId && x.Symbol == entry.Symbol && x.PositionSide == entry.PositionSide, ct);
            if (position == null)
            {
                position = new SimulatorPosition { UserApiKeyId = masterAccountId, Symbol = entry.Symbol, PositionSide = entry.PositionSide };
                db.SimulatorPositions.Add(position);
            }

            if (entry.EventType == SimulatorPlanEventType.Exit)
            {
                position.Qty = Math.Max(0m, position.Qty - entry.Qty);
            }
            else
            {
                var newQty = position.Qty + entry.Qty;
                position.AverageOpenPrice = newQty > 0
                    ? (position.Qty * position.AverageOpenPrice + entry.Qty * entry.Price) / newQty
                    : entry.Price;
                position.Qty = newQty;
            }
            position.UpdatedAt = entry.Timestamp;
            await db.SaveChangesAsync(ct);
        }

        /// <summary>
        /// Builds the raw order MasterOrderClassifier.ClassifyFuturesFill expects - Side/ReduceOnly are
        /// derived from EventType+PositionSide (the inverse of the classifier's own Side+ReduceOnly ->
        /// PositionSide derivation): Entry+Long->Buy, Entry+Short->Sell, Exit+Long->Sell/ReduceOnly,
        /// Exit+Short->Buy/ReduceOnly. ClientOrderId is left null - a "CPY-"/"MKO-" prefix would mark it as
        /// engine-owned and get the whole order silently ignored (IsOwnedByEngine).
        ///
        /// The emitted OrderId is entry.ExchangeOrderId suffixed with this replay attempt's runId, NOT the
        /// plan's raw value - CopyTradeExecutor keys its own idempotency check off (CopyLinkId, MasterOrderId)
        /// via a unique index and, independently of MasterTrackerService's own ProcessedMasterEvents dedup
        /// (already reset per-run in StartAsync), treats any pre-existing non-Pending CopyTrade row for that
        /// exact id as an already-finished trade and silently rejects it as "DuplicateEvent" - confirmed live,
        /// re-activating a group to replay the same plan again produced zero new CopyTrades even after the
        /// upstream dedup was cleared, because the very first entry's old (Rejected) row was still sitting
        /// there under the plan's fixed id. Scoping the id to this run sidesteps that layer entirely instead
        /// of trying to delete/reset old CopyTrade rows (blocked anyway by the FK from CopyJournalEntries), and
        /// as a side effect preserves full CopyTrade/journal history across every past replay attempt.
        /// </summary>
        private static SharedFuturesOrder BuildSharedFuturesOrder(SimulatorPlanEntry entry, string runId)
        {
            var isExit = entry.EventType == SimulatorPlanEventType.Exit;
            var isLong = entry.PositionSide == SharedPositionSide.Long;
            var side = (isLong, isExit) switch
            {
                (true, false) => SharedOrderSide.Buy,   // Entry, Long
                (false, false) => SharedOrderSide.Sell,  // Entry, Short
                (true, true) => SharedOrderSide.Sell,  // Exit, Long (closes via Sell)
                (false, true) => SharedOrderSide.Buy    // Exit, Short (closes via Buy)
            };

            var sharedSymbol = new SharedSymbol(TradingMode.PerpetualLinear, entry.BaseAsset, entry.QuoteAsset);
            var runScopedOrderId = $"{entry.ExchangeOrderId}-{runId}";
            return new SharedFuturesOrder(sharedSymbol, entry.Symbol, runScopedOrderId, SharedOrderType.Market, side, SharedOrderStatus.Filled, entry.Timestamp)
            {
                ReduceOnly = isExit,
                QuantityFilled = new SharedOrderQuantity(baseAssetQuantity: entry.Qty),
                AveragePrice = entry.Price
            };
        }

        private async Task MarkReplayCompletedAsync(CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var group = await db.CopyGroups.SingleOrDefaultAsync(x => x.Id == _groupId, ct);
            if (group == null || group.Status != CopyGroupStatus.Active)
                return; // already paused/deleted by something else (e.g. StopAsync racing the last entry) - nothing to do

            group.Status = CopyGroupStatus.Paused;
            group.UpdatedAt = DateTime.UtcNow;

            var journal = new CopyJournal(db);
            await journal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.SimulatorReplayCompleted, before: null, after: null, ct);

            await db.SaveChangesAsync(ct);
            _logger.LogInformation("SimulatorMasterEventSource: replay for group {GroupId} completed, group set to Paused", _groupId);
        }
    }
}
