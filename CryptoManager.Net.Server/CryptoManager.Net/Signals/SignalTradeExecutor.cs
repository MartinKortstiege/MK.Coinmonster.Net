using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace CryptoManager.Net.Signals
{
    /// <summary>Outcome of SignalTradeExecutor.ApproveAsync/RejectPendingApprovalAsync - lets
    /// SignalController map NotFound/AlreadyAnswered onto distinct API errors instead of a single generic
    /// failure.</summary>
    public enum PendingApprovalActionResult
    {
        Success,
        NotFound,
        AlreadyAnswered
    }

    /// <summary>
    /// Executes a single SignalLink's reaction to a signal already correlated (by SignalCorrelator, in
    /// SignalEngineService's group worker) to a specific SignalPosition - Signal-Trading's counterpart to
    /// CopyTradeExecutor. Scoped, same per-link-per-signal fresh-instance/fresh-scope isolation contract as
    /// CopyTradeExecutor (see its own doc comment) - SignalEngineService resolves a fresh instance per link
    /// per signal, each in its own try/catch, so one link's failure never affects another.
    ///
    /// Deliberately duplicates (rather than reuses) CopyTradeExecutor's PollForFillAsync/
    /// ResolveOrderPositionSideAsync/IsChildPositionStillOpenAsync below - see the ST-4 plan's Design-
    /// Entscheidung #1: these three are domain-neutral (only IChildTradingClient + primitives, no CopyTrade
    /// reference) but their timing/retry behavior is exactly the part that has caused real Copytrading
    /// incidents before (90-minute stalls, race-condition escalations) - touching CopyTradeExecutor for a
    /// code-sharing benefit this task doesn't require was avoided on purpose.
    ///
    /// Signal-Trading has no Master account to inherit a trading mode from (unlike CopyGroup.MasterTradingMode)
    /// - every position/TP-SL concept here only makes sense for Futures, so the Child client is always built
    /// for TradingMode.PerpetualLinear (see BuildChildClientAsync).
    /// </summary>
    public class SignalTradeExecutor
    {
        private readonly TrackerContext _dbContext;
        private readonly ISignalJournal _journal;
        private readonly IAccountResolver _accountResolver;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly VolumeCalculator _volumeCalculator;
        private readonly IConfiguration _configuration;
        private readonly ILogger<SignalTradeExecutor> _logger;
        private readonly PositionCloseNotifier _positionCloseNotifier;

        public SignalTradeExecutor(
            TrackerContext dbContext,
            ISignalJournal journal,
            IAccountResolver accountResolver,
            IChildTradingClientFactory clientFactory,
            VolumeCalculator volumeCalculator,
            IConfiguration configuration,
            ILogger<SignalTradeExecutor> logger,
            PositionCloseNotifier positionCloseNotifier)
        {
            _dbContext = dbContext;
            _journal = journal;
            _accountResolver = accountResolver;
            _clientFactory = clientFactory;
            _volumeCalculator = volumeCalculator;
            _configuration = configuration;
            _logger = logger;
            _positionCloseNotifier = positionCloseNotifier;
        }

        public async Task HandleOpenAsync(int signalLinkId, int signalPositionId, Signal signal, CancellationToken ct)
        {
            var link = await _dbContext.SignalLinks.Include(x => x.SignalGroup).SingleOrDefaultAsync(x => x.Id == signalLinkId, ct);
            if (link == null || !link.Enabled)
                return;

            var group = link.SignalGroup;
            var position = await _dbContext.SignalPositions.SingleOrDefaultAsync(x => x.Id == signalPositionId, ct);
            if (position == null)
                return;

            var existing = await _dbContext.SignalTrades.SingleOrDefaultAsync(x => x.SignalLinkId == link.Id && x.SignalPositionId == position.Id, ct);
            if (existing != null)
            {
                // Journal-only - existing may well be a real, currently open (Copied) trade, and a
                // re-delivered Open must never overwrite its live status/RejectReasonCode with "Duplicate".
                await LogTradeEventAsync(group, existing, SignalJournalLevel.Info, SignalJournalEventType.Rejected, new { RejectReasonCode = SignalRejectReasonCode.DuplicateSignal.ToString() }, ct);
                return;
            }

            var isSymbolBlocked = await _dbContext.SignalLinkSymbolBlocks.AnyAsync(x => x.SignalLinkId == link.Id && x.Symbol == position.Symbol && x.PositionSide == position.Side, ct);
            var entrySide = position.Side == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;

            var trade = new SignalTrade
            {
                SignalLinkId = link.Id,
                SignalPositionId = position.Id,
                Symbol = position.Symbol,
                Side = entrySide,
                Status = SignalTradeStatus.Pending,
                CreatedAt = DateTime.UtcNow
            };
            (trade.BaseAsset, trade.QuoteAsset) = SplitUsdtQuotedSymbol(position.Symbol);
            _dbContext.SignalTrades.Add(trade);
            try
            {
                await _dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Unique index (SignalLinkId, SignalPositionId) race - the engine-guard from the ST-4 plan.
                await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.Rejected,
                    before: null, after: new { RejectReasonCode = SignalRejectReasonCode.DuplicateSignal.ToString(), Reason = "Race" }, ct);
                return;
            }

            // ST-5 one-way door - set by SignalGuardService (equity breach) or CheckAndApplyDailyOpenLimitAsync
            // below (this exact method, on a prior call) - blocks new Opens only, Close/PartialClose/
            // ModifyTpSl never check it (see ST-5 plan's Design-Entscheidung #2).
            if (link.OpeningStopped)
            {
                await RejectAsync(group, link, trade, SignalJournalLevel.Info, SignalRejectReasonCode.OpeningStopped, ct);
                return;
            }

            if (isSymbolBlocked)
            {
                await RejectAsync(group, link, trade, SignalJournalLevel.Info, SignalRejectReasonCode.SymbolCopyingStopped, ct);
                return;
            }

            if (await CheckAndApplyDailyOpenLimitAsync(group, link, trade, ct))
                return;

            if (link.ApprovalRequired)
            {
                await DeferForApprovalAsync(group, link, trade, signal, ct);
                return;
            }

            await ExecuteOpenAsync(group, link, trade, position, signal, ct);
        }

        /// <summary>Rolling-24h cap on new Opens for this link (ST-5) - mirrors CopyTradeExecutor.
        /// CheckAndApplyDailyLimitBrakeAsync's counting query exactly (every SignalTrade row for the link
        /// created in the window, regardless of status), but unlike that Copytrading brake this is per-link
        /// configurable (SignalLink.DailyOpenLimit, not a global config default) and DOES persist a pause
        /// (SignalLink.OpeningStopped) rather than re-evaluating the rolling count on every call - a
        /// deliberate, stricter ST-5 policy. Safe here in a way Copytrading's own pause-on-breach attempt
        /// wasn't (see doc/Feature Copytrading/IMPROVEMENTS.md): this pauses only the single LINK, not the
        /// whole group, and SignalEngineService.ProcessSignalAsync already filters per-link
        /// (Where(x => x.Enabled)), so a paused link never drags down any other link's processing.</summary>
        private async Task<bool> CheckAndApplyDailyOpenLimitAsync(SignalGroup group, SignalLink link, SignalTrade trade, CancellationToken ct)
        {
            if (link.DailyOpenLimit == null)
                return false;

            var since = DateTime.UtcNow.AddHours(-24);
            var count = await _dbContext.SignalTrades.CountAsync(x => x.SignalLinkId == link.Id && x.CreatedAt >= since, ct);
            if (count <= link.DailyOpenLimit.Value)
                return false;

            trade.Status = SignalTradeStatus.Rejected;
            trade.RejectReasonCode = SignalRejectReasonCode.DailyLimit.ToString();
            await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Warning, SignalJournalEventType.Rejected,
                before: null, after: new { trade.RejectReasonCode }, ct, signalTradeId: trade.Id);

            // link is a tracked entity (loaded via _dbContext, not AsNoTracking) - safe to mutate directly.
            link.OpeningStopped = true;
            await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Warning, SignalJournalEventType.DailyLimitExceeded,
                before: null, after: new { LinkId = link.Id, Count = count, Limit = link.DailyOpenLimit }, ct);

            await _dbContext.SaveChangesAsync(ct);
            return true;
        }

        /// <summary>ST-5 approval-mode: freezes the signal as JSON (same convention as Signal.RawPayload/
        /// SignalJournalEntry.MessageJson) into a new SignalPendingApproval row instead of executing - the
        /// SignalTrade stays PendingApproval until a human (or SignalApprovalTimeoutService) answers it via
        /// ApproveAsync/RejectPendingApprovalAsync. Warning level per ST-5 acceptance criteria, so
        /// SignalJournalTelegramDecorator mirrors it - no dedicated bot flow in this story.</summary>
        private async Task DeferForApprovalAsync(SignalGroup group, SignalLink link, SignalTrade trade, Signal signal, CancellationToken ct)
        {
            trade.Status = SignalTradeStatus.PendingApproval;

            var timeoutMinutes = _configuration.GetValue<int?>("SignalTrading:ApprovalTimeoutMinutes") ?? 15;
            var pending = new SignalPendingApproval
            {
                SignalTradeId = trade.Id,
                SignalJson = JsonSerializer.Serialize(signal),
                Answer = SignalPendingApprovalAnswer.Pending,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddMinutes(timeoutMinutes)
            };
            _dbContext.SignalPendingApprovals.Add(pending);
            await _dbContext.SaveChangesAsync(ct);

            await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Warning, SignalJournalEventType.ApprovalPending,
                before: null, after: new { trade.Symbol, trade.Side, PendingApprovalId = pending.Id, pending.ExpiresAt }, ct, signalTradeId: trade.Id);
        }

        /// <summary>ST-5: a human approved a pending Open (SignalController's approve endpoint) - re-enters
        /// the normal execution path against the SAME SignalTrade row. Price/equity/sizing are resolved
        /// FRESH here (not reused from whatever was computed, if anything, at signal-arrival time) - an
        /// approval can take minutes, and a stale reference price/quantity would be less correct at actual
        /// order-placement time than a fresh market read (see ST-5 plan's Design-Entscheidung #3). Returns
        /// false if the approval no longer exists or was already answered (by a human or the timeout
        /// monitor) - the caller (controller) maps that to a 404/409-style API error.</summary>
        public async Task<PendingApprovalActionResult> ApproveAsync(int pendingApprovalId, CancellationToken ct)
        {
            var pending = await _dbContext.SignalPendingApprovals.Include(x => x.SignalTrade).SingleOrDefaultAsync(x => x.Id == pendingApprovalId, ct);
            if (pending == null)
                return PendingApprovalActionResult.NotFound;
            if (pending.Answer != SignalPendingApprovalAnswer.Pending)
                return PendingApprovalActionResult.AlreadyAnswered;

            var trade = pending.SignalTrade;
            var link = await _dbContext.SignalLinks.Include(x => x.SignalGroup).SingleAsync(x => x.Id == trade.SignalLinkId, ct);
            var group = link.SignalGroup;
            var position = await _dbContext.SignalPositions.SingleAsync(x => x.Id == trade.SignalPositionId, ct);
            var signal = JsonSerializer.Deserialize<Signal>(pending.SignalJson)!;

            pending.Answer = SignalPendingApprovalAnswer.Approved;
            pending.AnsweredAt = DateTime.UtcNow;
            await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.ApprovalGranted,
                before: null, after: new { PendingApprovalId = pending.Id }, ct, signalTradeId: trade.Id);
            await _dbContext.SaveChangesAsync(ct);

            await ExecuteOpenAsync(group, link, trade, position, signal, ct);
            return PendingApprovalActionResult.Success;
        }

        /// <summary>ST-5: a human rejected a pending Open (SignalController's reject endpoint) - marks the
        /// SignalTrade Rejected directly, same terminal shape as any other Open rejection, never touches the
        /// exchange (nothing was ever placed).</summary>
        public async Task<PendingApprovalActionResult> RejectPendingApprovalAsync(int pendingApprovalId, CancellationToken ct)
        {
            var pending = await _dbContext.SignalPendingApprovals.Include(x => x.SignalTrade).SingleOrDefaultAsync(x => x.Id == pendingApprovalId, ct);
            if (pending == null)
                return PendingApprovalActionResult.NotFound;
            if (pending.Answer != SignalPendingApprovalAnswer.Pending)
                return PendingApprovalActionResult.AlreadyAnswered;

            var trade = pending.SignalTrade;
            var link = await _dbContext.SignalLinks.Include(x => x.SignalGroup).SingleAsync(x => x.Id == trade.SignalLinkId, ct);
            var group = link.SignalGroup;

            pending.Answer = SignalPendingApprovalAnswer.Rejected;
            pending.AnsweredAt = DateTime.UtcNow;
            trade.Status = SignalTradeStatus.Rejected;
            trade.RejectReasonCode = SignalRejectReasonCode.ApprovalRejected.ToString();

            await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.ApprovalRejected,
                before: null, after: new { PendingApprovalId = pending.Id }, ct, signalTradeId: trade.Id);
            await _dbContext.SaveChangesAsync(ct);
            return PendingApprovalActionResult.Success;
        }

        /// <summary>The actual Open execution (Child-account resolution through TP/SL) - extracted out of
        /// HandleOpenAsync so ApproveAsync can re-enter exactly this path against an existing SignalTrade
        /// row instead of duplicating it (ST-5 plan's Design-Entscheidung #3). Everything before this point
        /// (blocklist/DailyOpenLimit/ApprovalRequired gates) only ever runs once, at signal-arrival time.</summary>
        private async Task ExecuteOpenAsync(SignalGroup group, SignalLink link, SignalTrade trade, SignalPosition position, Signal signal, CancellationToken ct)
        {
            var entrySide = position.Side == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;

            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildApiKeyId, ct);
            if (childAccount == null)
            {
                _logger.LogError("SignalTradeExecutor: child account {AccountId} not found for link {LinkId}", link.ChildApiKeyId, link.Id);
                await RejectAsync(group, link, trade, SignalJournalLevel.Error, SignalRejectReasonCode.NoChildAccount, ct, isError: true);
                return;
            }

            var childClient = _clientFactory.Create(childAccount, TradingMode.PerpetualLinear);
            var cacheKey = $"{childAccount.Exchange}:{TradingMode.PerpetualLinear}";
            var orderPositionSide = await ResolveOrderPositionSideAsync(childClient, trade.BaseAsset, trade.QuoteAsset, position.Side, ct);

            // Same OneWay-vs-Hedge conflict CopyTradeExecutor.PlaceEntryOrderAsync guards against - a OneWay
            // Child has a single slot per symbol, so entering this side while an independent opposite-side
            // position is already open would net against/close it instead of opening a second one.
            if (orderPositionSide == null)
            {
                var oppositeSide = position.Side == SharedPositionSide.Long ? SharedPositionSide.Short : SharedPositionSide.Long;
                var existingChildPositions = await childClient.GetPositionsAsync(ct);
                var hasOppositeChildPosition = existingChildPositions.Any(x => x.Symbol.Equals(trade.Symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == oppositeSide && x.PositionSize != 0);
                if (hasOppositeChildPosition)
                {
                    if (await childClient.TrySetHedgeModeAsync(trade.BaseAsset, trade.QuoteAsset, ct))
                        orderPositionSide = position.Side;
                    else
                    {
                        await RejectAsync(group, link, trade, SignalJournalLevel.Error, SignalRejectReasonCode.ChildAccountNotInHedgeMode, ct);
                        return;
                    }
                }
            }

            // Market: the signal's own EntryPrice is never used, even when the source captured one - only
            // Limit actually needs/uses it as the order price (SignalLink.OrderType's own doc comment).
            var referencePrice = link.OrderType == SignalLinkOrderType.Market
                ? await childClient.GetLastPriceAsync(trade.BaseAsset, trade.QuoteAsset, ct)
                : signal.EntryPrice ?? await childClient.GetLastPriceAsync(trade.BaseAsset, trade.QuoteAsset, ct);
            if (referencePrice is null or 0m)
            {
                trade.Status = SignalTradeStatus.Rejected;
                trade.RejectReasonCode = "NoReferencePrice";
                await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Warning, SignalJournalEventType.Rejected,
                    before: null, after: new { trade.RejectReasonCode }, ct, signalTradeId: trade.Id);
                await _dbContext.SaveChangesAsync(ct);
                return;
            }

            // ST-5: Signal-Trading's own risk cap - a Signal-supplied SL further from entry than allowed
            // rejects the Open outright rather than capping it, deliberately stricter than Copytrading's own
            // MaxSlPct (RuleEvaluator caps a mirrored SL instead of rejecting the trade) - see
            // SignalLink.MaxSlDistancePct's own doc comment. Reuses CopyRuleCalculator.RiskPct directly
            // (pure, direction-aware percentage math with zero CopyLink/CopyTrade coupling - safe to share,
            // unlike the domain-specific helpers this class otherwise duplicates on purpose).
            if (link.MaxSlDistancePct != null)
            {
                if (signal.SlPrice == null)
                {
                    await RejectAsync(group, link, trade, SignalJournalLevel.Info, SignalRejectReasonCode.NoSlDefined, ct);
                    return;
                }

                var riskPct = CopyRuleCalculator.RiskPct(referencePrice.Value, signal.SlPrice.Value, position.Side);
                if (riskPct > link.MaxSlDistancePct.Value)
                {
                    await RejectAsync(group, link, trade, SignalJournalLevel.Info, SignalRejectReasonCode.MaxSlExceeded, ct,
                        extraDetail: new { RejectReasonCode = SignalRejectReasonCode.MaxSlExceeded.ToString(), ActualRiskPct = riskPct, MaxAllowedPct = link.MaxSlDistancePct });
                    return;
                }
            }

            var qtyResult = await ResolveOpenQuantityAsync(link, signal, referencePrice.Value, ct);
            if (qtyResult.RejectCode != null)
            {
                await RejectAsync(group, link, trade, SignalJournalLevel.Info, qtyResult.RejectCode.Value, ct);
                return;
            }

            var roundedQty = await _volumeCalculator.RoundToSymbolStepAsync(childClient, cacheKey, trade.BaseAsset, trade.QuoteAsset, qtyResult.Qty!.Value, ct);
            var sizeCheck = await CheckMinOrderSizeAsync(childClient, trade.BaseAsset, trade.QuoteAsset, roundedQty, referencePrice.Value, ct);
            if (!sizeCheck)
            {
                await RejectAsync(group, link, trade, SignalJournalLevel.Info, SignalRejectReasonCode.MinOrderSize, ct);
                return;
            }

            var clientOrderId = SignalOrderIds.Build(link.Id, SignalOrderTag.Entry, trade.Id);
            var openOrders = await childClient.GetOpenOrdersAsync(trade.BaseAsset, trade.QuoteAsset, ct);
            var existingOrder = openOrders.FirstOrDefault(x => x.ClientOrderId == clientOrderId);

            string orderId;
            if (existingOrder != null)
            {
                orderId = existingOrder.OrderId;
            }
            else
            {
                await TryApplyLeverageAsync(group, link, trade.Id, childClient, trade.BaseAsset, trade.QuoteAsset, signal, orderPositionSide, ct);

                var placeResult = link.OrderType == SignalLinkOrderType.Limit
                    ? await childClient.PlaceLimitOrderAsync(trade.BaseAsset, trade.QuoteAsset, entrySide, roundedQty, referencePrice.Value, clientOrderId, orderPositionSide, ct)
                    : await childClient.PlaceMarketOrderAsync(trade.BaseAsset, trade.QuoteAsset, entrySide, roundedQty, clientOrderId, referencePrice, reduceOnly: false, orderPositionSide, ct);
                if (!placeResult.Success)
                {
                    trade.Status = SignalTradeStatus.Error;
                    trade.RejectReasonCode = placeResult.Error?.ErrorCode ?? SignalRejectReasonCode.OrderPlacementFailed.ToString();
                    await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Error, SignalJournalEventType.Error,
                        before: null, after: new { trade.RejectReasonCode, Message = placeResult.Error?.Message }, ct, signalTradeId: trade.Id);
                    await _dbContext.SaveChangesAsync(ct);
                    return;
                }
                orderId = placeResult.Data!;
            }

            trade.ChildEntryOrderId = orderId;
            trade.ChildQty = roundedQty;
            // Durably record "order is placed" before polling for the fill, so a crash mid-poll resumes
            // deterministically - same reasoning as CopyTradeExecutor.PlaceEntryOrderAsync's own checkpoint.
            await _dbContext.SaveChangesAsync(ct);

            var fillPrice = await PollForFillAsync(childClient, trade.BaseAsset, trade.QuoteAsset, orderId, ct);

            trade.Status = SignalTradeStatus.Copied;
            if (fillPrice != null)
            {
                trade.ChildEntryPrice = fillPrice;
                trade.SignalPriceEntry = signal.EntryPrice;
                trade.SlippagePct = signal.EntryPrice is > 0 ? (fillPrice.Value - signal.EntryPrice.Value) / signal.EntryPrice.Value * 100m : null;

                await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.TradeOpened,
                    before: null, after: new { trade.ChildQty, ChildEntryPrice = fillPrice, trade.SlippagePct }, ct, signalTradeId: trade.Id);

                await ApplyInitialTpSlAsync(group, link, trade, signal, childClient, cacheKey, orderPositionSide, position.Side, ct);
            }
            else
            {
                await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Warning, SignalJournalEventType.TradeOpened,
                    before: null, after: new { trade.ChildQty, ChildEntryPrice = (decimal?)null, Note = "Fill price not confirmed within poll window" }, ct, signalTradeId: trade.Id);
            }

            await _dbContext.SaveChangesAsync(ct);
        }

        /// <summary>TG-6: mirrors CopyTradeExecutor.TryApplyMaxLeverageAsync/ResolveDesiredLeverage exactly,
        /// with the signal's own Leverage standing in for a Copytrading Master's live position leverage. Best
        /// effort - a failed SetLeverageAsync call never blocks the entry order (the Child simply trades at
        /// whatever leverage it already had), it's only journaled (LeverageSetFailed) so it's never silently
        /// lost - same lesson as the real Copytrading incident that added the equivalent event type there.</summary>
        private async Task TryApplyLeverageAsync(SignalGroup group, SignalLink link, int? signalTradeId, IChildTradingClient childClient, string baseAsset, string quoteAsset, Signal signal, SharedPositionSide? orderPositionSide, CancellationToken ct)
        {
            if (link.LeverageMode == SignalLinkLeverageMode.None)
                return;

            var desiredLeverage = link.LeverageMode == SignalLinkLeverageMode.Fixed
                ? link.LeverageValue!.Value
                : ResolveDesiredLeverage(link.LeverageValue!.Value, signal.Leverage);

            var result = await childClient.SetLeverageAsync(baseAsset, quoteAsset, desiredLeverage, orderPositionSide, ct);
            if (!result.Success)
            {
                _logger.LogWarning("SignalTradeExecutor: failed to set leverage {Leverage} for link {LinkId} symbol {BaseAsset}{QuoteAsset}: {Error}", desiredLeverage, link.Id, baseAsset, quoteAsset, result.Error?.Message);
                await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Warning, SignalJournalEventType.LeverageSetFailed,
                    before: null, after: new { DesiredLeverage = desiredLeverage, SignalLeverage = signal.Leverage, link.LeverageMode, link.LeverageValue, Message = result.Error?.Message }, ct, signalTradeId: signalTradeId);
            }
        }

        /// <summary>Same rule as CopyTradeExecutor.ResolveDesiredLeverage: the signal's own suggested leverage
        /// is used unless it exceeds the configured cap, in which case the cap wins - a lower suggestion is
        /// never raised up to the cap. Falls back to the cap outright when the signal carries no suggestion at
        /// all (fails closed).</summary>
        public static decimal ResolveDesiredLeverage(decimal configuredCap, decimal? signalLeverage)
            => signalLeverage != null ? Math.Min(signalLeverage.Value, configuredCap) : configuredCap;

        /// <summary>Sets the signal's own TpPrice/SlPrice on the just-filled Child position, when the signal
        /// carried one - absolute prices from the signal, unlike CopyTradeExecutor's percentage-of-entry
        /// DefaultTpPct/DefaultSlPct fallback (Signal-Trading has no Master position to translate a
        /// percentage from a default link setting; the signal itself is the only source of a TP/SL here).
        /// Best-effort, same failure handling as CopyTradeExecutor.ApplyDefaultTpSlFallbackAsync.</summary>
        private async Task ApplyInitialTpSlAsync(SignalGroup group, SignalLink link, SignalTrade trade, Signal signal, IChildTradingClient childClient, string cacheKey, SharedPositionSide? orderPositionSide, SharedPositionSide positionSide, CancellationToken ct)
        {
            var positionMode = orderPositionSide == null ? SharedPositionMode.OneWay : SharedPositionMode.HedgeMode;

            if (signal.TpPrice != null)
            {
                var tpPrice = await _volumeCalculator.RoundPriceToSymbolStepAsync(childClient, cacheKey, trade.BaseAsset, trade.QuoteAsset, signal.TpPrice.Value, ct);
                var result = await childClient.SetPositionTpSlAsync(trade.BaseAsset, trade.QuoteAsset, isTakeProfit: true, tpPrice, positionMode, positionSide, ct);
                if (result.Success)
                {
                    trade.TpPrice = tpPrice;
                    trade.ChildTpOrderId = result.Data;
                    await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.TpSlModified,
                        before: null, after: new { Side = "TP", ChildPrice = tpPrice }, ct, signalTradeId: trade.Id);
                }
                else
                {
                    _logger.LogWarning("SignalTradeExecutor: failed to set TP for link {LinkId} symbol {Symbol}: {Error}", link.Id, trade.Symbol, result.Error?.Message);
                }
            }

            if (signal.SlPrice != null)
            {
                var slPrice = await _volumeCalculator.RoundPriceToSymbolStepAsync(childClient, cacheKey, trade.BaseAsset, trade.QuoteAsset, signal.SlPrice.Value, ct);
                var result = await childClient.SetPositionTpSlAsync(trade.BaseAsset, trade.QuoteAsset, isTakeProfit: false, slPrice, positionMode, positionSide, ct);
                if (result.Success)
                {
                    trade.SlPrice = slPrice;
                    trade.ChildSlOrderId = result.Data;
                    await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.TpSlModified,
                        before: null, after: new { Side = "SL", ChildPrice = slPrice }, ct, signalTradeId: trade.Id);
                }
                else
                {
                    _logger.LogWarning("SignalTradeExecutor: failed to set SL for link {LinkId} symbol {Symbol}: {Error}", link.Id, trade.Symbol, result.Error?.Message);
                }
            }
        }

        public async Task HandleCloseAsync(int signalLinkId, int signalPositionId, Signal signal, CancellationToken ct)
        {
            var (group, link, trade) = await LoadOpenTradeAsync(signalLinkId, signalPositionId, ct);
            if (link == null)
                return;
            if (trade == null)
            {
                await RejectGroupLevelAsync(group!, link, SignalRejectReasonCode.NoOpenPosition, signalPositionId, ct);
                return;
            }

            await ExecuteCloseAsync(group!, link, trade, trade.ChildQty, isFullClose: true, ct);
        }

        public async Task HandlePartialCloseAsync(int signalLinkId, int signalPositionId, Signal signal, CancellationToken ct)
        {
            var (group, link, trade) = await LoadOpenTradeAsync(signalLinkId, signalPositionId, ct);
            if (link == null)
                return;
            if (trade == null)
            {
                await RejectGroupLevelAsync(group!, link, SignalRejectReasonCode.NoOpenPosition, signalPositionId, ct);
                return;
            }

            // Only a Percent QtySpec is safely interpretable on a PartialClose - there's no Master-style
            // reference quantity to scale an Absolute value against (see ST-4 plan's Design-Entscheidung #3).
            // Journal-only rejection - trade is a real, currently open position, so a signal-shape problem
            // must never overwrite its live Status/RejectReasonCode (unlike HandleOpenAsync's fresh-row case).
            if (signal.QtySpec.Mode != QtySpecMode.Percent || signal.QtySpec.Value is null or <= 0m or > 100m)
            {
                await LogTradeEventAsync(group!, trade, SignalJournalLevel.Info, SignalJournalEventType.Rejected, new { RejectReasonCode = SignalRejectReasonCode.AmbiguousQtySpec.ToString() }, ct);
                return;
            }

            var childAccount = await _accountResolver.ResolveAsync(group!.UserId, link.ChildApiKeyId, ct);
            if (childAccount == null)
            {
                await LogTradeEventAsync(group, trade, SignalJournalLevel.Error, SignalJournalEventType.Error, new { RejectReasonCode = SignalRejectReasonCode.NoChildAccount.ToString() }, ct);
                return;
            }
            var childClient = _clientFactory.Create(childAccount, TradingMode.PerpetualLinear);
            var cacheKey = $"{childAccount.Exchange}:{TradingMode.PerpetualLinear}";

            var rawQty = trade.ChildQty * (signal.QtySpec.Value.Value / 100m);
            var roundedQty = await _volumeCalculator.RoundToSymbolStepAsync(childClient, cacheKey, trade.BaseAsset, trade.QuoteAsset, rawQty, ct);
            if (roundedQty <= 0m)
                return; // rounds down to nothing to close yet - same graceful no-op as CopyTradeExecutor's own partial-close rounding guard

            var isFullClose = roundedQty >= trade.ChildQty;
            await ExecuteCloseAsync(group, link, trade, roundedQty, isFullClose, ct);
        }

        public async Task HandleModifyTpSlAsync(int signalLinkId, int signalPositionId, Signal signal, CancellationToken ct)
        {
            var (group, link, trade) = await LoadOpenTradeAsync(signalLinkId, signalPositionId, ct);
            if (link == null)
                return;
            if (trade == null)
            {
                await RejectGroupLevelAsync(group!, link, SignalRejectReasonCode.NoOpenPosition, signalPositionId, ct);
                return;
            }

            if (signal.TpPrice == null && signal.SlPrice == null)
                return; // nothing carried to modify

            var childAccount = await _accountResolver.ResolveAsync(group!.UserId, link.ChildApiKeyId, ct);
            if (childAccount == null)
            {
                await LogTradeEventAsync(group, trade, SignalJournalLevel.Error, SignalJournalEventType.Error, new { RejectReasonCode = SignalRejectReasonCode.NoChildAccount.ToString() }, ct);
                return;
            }
            var childClient = _clientFactory.Create(childAccount, TradingMode.PerpetualLinear);
            var cacheKey = $"{childAccount.Exchange}:{TradingMode.PerpetualLinear}";
            var orderPositionSide = await ResolveOrderPositionSideAsync(childClient, trade.BaseAsset, trade.QuoteAsset, trade.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long, ct);
            var positionSide = trade.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long;

            await ApplyInitialTpSlAsync(group, link, trade, signal, childClient, cacheKey, orderPositionSide, positionSide, ct);
            await _dbContext.SaveChangesAsync(ct);
        }

        /// <summary>Shared close logic for both a full Close and a (possibly escalated-to-full) PartialClose -
        /// mirrors CopyTradeExecutor.HandleExitFilledAsync's per-trade close branch, simplified since a
        /// SignalTrade is one row per (link, position) rather than several FIFO-allocated rows.</summary>
        private async Task ExecuteCloseAsync(SignalGroup group, SignalLink link, SignalTrade trade, decimal childQtyToClose, bool isFullClose, CancellationToken ct)
        {
            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildApiKeyId, ct);
            if (childAccount == null)
            {
                // Journal-only - trade is a real, currently open position; a failed close ATTEMPT must never
                // overwrite its live Status/RejectReasonCode (mirrors CopyTradeExecutor.HandleExitFilledAsync's
                // own "log and leave the trade open for a future retry" handling of a failed exit).
                await LogTradeEventAsync(group, trade, SignalJournalLevel.Error, SignalJournalEventType.Error, new { RejectReasonCode = SignalRejectReasonCode.NoChildAccount.ToString() }, ct);
                return;
            }

            var childClient = _clientFactory.Create(childAccount, TradingMode.PerpetualLinear);
            var cacheKey = $"{childAccount.Exchange}:{TradingMode.PerpetualLinear}";
            var positionSide = trade.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long;
            var orderPositionSide = await ResolveOrderPositionSideAsync(childClient, trade.BaseAsset, trade.QuoteAsset, positionSide, ct);
            var positionMode = orderPositionSide == null ? SharedPositionMode.OneWay : SharedPositionMode.HedgeMode;

            // Best-effort TP/SL cleanup on a full close only - a partial close leaves the existing TP/SL in
            // place for the remaining position, same posture as CopyTradeExecutor.
            if (isFullClose)
            {
                if (trade.TpPrice != null)
                {
                    try { await childClient.CancelPositionTpSlAsync(trade.BaseAsset, trade.QuoteAsset, isTakeProfit: true, positionMode, positionSide, ct); }
                    catch (Exception ex) { _logger.LogWarning(ex, "SignalTradeExecutor: failed to cancel child TP for trade {TradeId}", trade.Id); }
                }
                if (trade.SlPrice != null)
                {
                    try { await childClient.CancelPositionTpSlAsync(trade.BaseAsset, trade.QuoteAsset, isTakeProfit: false, positionMode, positionSide, ct); }
                    catch (Exception ex) { _logger.LogWarning(ex, "SignalTradeExecutor: failed to cancel child SL for trade {TradeId}", trade.Id); }
                }
            }

            trade.ExitAttemptCount++;
            await _dbContext.SaveChangesAsync(ct);

            var clientOrderId = SignalOrderIds.Build(link.Id, SignalOrderTag.Exit, trade.Id, revision: trade.ExitAttemptCount);
            var openOrders = await childClient.GetOpenOrdersAsync(trade.BaseAsset, trade.QuoteAsset, ct);
            var existingOrder = openOrders.FirstOrDefault(x => x.ClientOrderId == clientOrderId);

            string orderId;
            if (existingOrder != null)
            {
                orderId = existingOrder.OrderId;
            }
            else
            {
                var exitSide = trade.Side == SharedOrderSide.Buy ? SharedOrderSide.Sell : SharedOrderSide.Buy;
                var referencePrice = await childClient.GetLastPriceAsync(trade.BaseAsset, trade.QuoteAsset, ct);
                var placeResult = await childClient.PlaceMarketOrderAsync(trade.BaseAsset, trade.QuoteAsset, exitSide, childQtyToClose, clientOrderId, referencePrice, reduceOnly: true, orderPositionSide, ct);
                if (!placeResult.Success)
                {
                    // A reduce-only order can only be rejected for "nothing left to reduce" if the Child's
                    // real position is already flat - re-check ground truth before giving up, same reasoning
                    // as CopyTradeExecutor.HandleExitFilledAsync's own recheck.
                    var stillOpen = await IsChildPositionStillOpenAsync(childClient, trade.Symbol, positionSide, ct);
                    if (!stillOpen)
                    {
                        trade.Status = SignalTradeStatus.Closed;
                        trade.ClosedAt = DateTime.UtcNow;
                        await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Warning, SignalJournalEventType.TradeClosed,
                            before: null, after: new { Reason = "AlreadyFlatOnChild", Message = placeResult.Error?.Message }, ct, signalTradeId: trade.Id);
                        await _dbContext.SaveChangesAsync(ct);
                        return;
                    }

                    await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Error, SignalJournalEventType.Error,
                        before: null, after: new { Reason = "ExitPlaceOrderFailed", Message = placeResult.Error?.Message }, ct, signalTradeId: trade.Id);
                    await _dbContext.SaveChangesAsync(ct);
                    return;
                }
                orderId = placeResult.Data!;
            }

            var exitPrice = await PollForFillAsync(childClient, trade.BaseAsset, trade.QuoteAsset, orderId, ct);

            var direction = trade.Side == SharedOrderSide.Buy ? 1m : -1m;
            decimal? realizedPnl = exitPrice != null && trade.ChildEntryPrice != null
                ? (exitPrice.Value - trade.ChildEntryPrice.Value) * childQtyToClose * direction
                : null;

            if (exitPrice != null)
            {
                trade.ChildExitPrice = exitPrice.Value;
                trade.ChildExitOrderId = orderId;
            }

            if (isFullClose)
            {
                trade.Status = SignalTradeStatus.Closed;
                trade.ClosedAt = DateTime.UtcNow;
                trade.RealizedPnl = (trade.RealizedPnl ?? 0m) + (realizedPnl ?? 0m);
                trade.LastRealizedAt = trade.ClosedAt;

                await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.TradeClosed,
                    before: null, after: new { ExitPrice = exitPrice, RealizedPnl = realizedPnl }, ct, signalTradeId: trade.Id);

                if (realizedPnl != null && trade.ChildEntryPrice != null)
                    await _positionCloseNotifier.NotifyAsync(group.UserId, trade.Symbol, trade.BaseAsset, realizedPnl.Value, trade.ChildEntryPrice.Value, childQtyToClose, ct);
            }
            else
            {
                trade.ChildQty -= childQtyToClose;
                trade.RealizedPnl = (trade.RealizedPnl ?? 0m) + (realizedPnl ?? 0m);
                trade.LastRealizedAt = DateTime.UtcNow;

                await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.TradePartiallyClosed,
                    before: null, after: new { ExitPrice = exitPrice, RealizedPnl = realizedPnl, ClosedQty = childQtyToClose, RemainingChildQty = trade.ChildQty }, ct, signalTradeId: trade.Id);
            }

            await _dbContext.SaveChangesAsync(ct);
        }

        private async Task<(SignalGroup? Group, SignalLink? Link, SignalTrade? Trade)> LoadOpenTradeAsync(int signalLinkId, int signalPositionId, CancellationToken ct)
        {
            var link = await _dbContext.SignalLinks.Include(x => x.SignalGroup).SingleOrDefaultAsync(x => x.Id == signalLinkId, ct);
            if (link == null || !link.Enabled)
                return (link?.SignalGroup, null, null);

            var trade = await _dbContext.SignalTrades.SingleOrDefaultAsync(x => x.SignalLinkId == link.Id && x.SignalPositionId == signalPositionId && x.Status == SignalTradeStatus.Copied, ct);
            return (link.SignalGroup, link, trade);
        }

        private async Task RejectGroupLevelAsync(SignalGroup group, SignalLink link, SignalRejectReasonCode code, int signalPositionId, CancellationToken ct)
        {
            await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.Rejected,
                before: null, after: new { RejectReasonCode = code.ToString(), SignalPositionId = signalPositionId }, ct);
        }

        /// <summary>Only ever safe to call against a fresh, not-yet-real SignalTrade row (i.e. from within
        /// HandleOpenAsync, before the entry order is placed) - mutates trade.Status/RejectReasonCode. A
        /// Close/PartialClose/ModifyTpSl-path failure against an ALREADY-open trade must use
        /// LogTradeEventAsync instead, which never touches the trade's own fields.</summary>
        private async Task RejectAsync(SignalGroup group, SignalLink link, SignalTrade trade, SignalJournalLevel level, SignalRejectReasonCode code, CancellationToken ct, bool isError = false, object? extraDetail = null)
        {
            trade.Status = isError ? SignalTradeStatus.Error : SignalTradeStatus.Rejected;
            trade.RejectReasonCode = code.ToString();
            await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, level, isError ? SignalJournalEventType.Error : SignalJournalEventType.Rejected,
                before: null, after: extraDetail ?? new { trade.RejectReasonCode }, ct, signalTradeId: trade.Id);
            await _dbContext.SaveChangesAsync(ct);
        }

        /// <summary>Journal-only, no trade field mutation - see RejectAsync's doc comment for why this
        /// distinction matters. Used for Close/PartialClose/ModifyTpSl-path failures against an already-open
        /// SignalTrade, mirroring CopyTradeExecutor.HandleExitFilledAsync's "log the failed attempt, leave
        /// the trade open for a future retry" handling.</summary>
        private Task LogTradeEventAsync(SignalGroup group, SignalTrade trade, SignalJournalLevel level, SignalJournalEventType eventType, object after, CancellationToken ct)
            => _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, level, eventType, before: null, after, ct, signalTradeId: trade.Id);

        private record OpenQtyResult(decimal? Qty, SignalRejectReasonCode? RejectCode);

        /// <summary>Sizing math per SignalLink.SizingMode - see ST-4 plan's Design-Entscheidung #3 for the
        /// full reasoning (why VolumeCalculator.CalculateAsync's masterQty*factor contract doesn't fit here).</summary>
        private async Task<OpenQtyResult> ResolveOpenQuantityAsync(SignalLink link, Signal signal, decimal referencePrice, CancellationToken ct)
        {
            switch (link.SizingMode)
            {
                case SignalLinkSizingMode.FixedNotional:
                    return new OpenQtyResult(link.SizingValue!.Value / referencePrice, null);

                case SignalLinkSizingMode.EquityPercent:
                {
                    var equity = await ResolveChildEquityAsync(link, ct);
                    if (equity == null)
                        return new OpenQtyResult(null, SignalRejectReasonCode.NoQty);
                    return new OpenQtyResult(equity.Value * (link.SizingValue!.Value / 100m) / referencePrice, null);
                }

                case SignalLinkSizingMode.FromSignal:
                    if (signal.QtySpec.Mode == QtySpecMode.Absolute && signal.QtySpec.Value != null)
                        return new OpenQtyResult(signal.QtySpec.Value.Value, null);

                    if (signal.QtySpec.Mode == QtySpecMode.Percent && signal.QtySpec.Value != null)
                    {
                        var equity = await ResolveChildEquityAsync(link, ct);
                        if (equity == null)
                            return new OpenQtyResult(null, SignalRejectReasonCode.NoQty);
                        return new OpenQtyResult(equity.Value * (signal.QtySpec.Value.Value / 100m) / referencePrice, null);
                    }

                    return new OpenQtyResult(null, SignalRejectReasonCode.NoQty);

                default:
                    return new OpenQtyResult(null, SignalRejectReasonCode.NoQty);
            }
        }

        private async Task<decimal?> ResolveChildEquityAsync(SignalLink link, CancellationToken ct)
        {
            var childAccount = await _accountResolver.ResolveAsync(link.SignalGroup.UserId, link.ChildApiKeyId, ct);
            if (childAccount == null)
                return null;
            var childClient = _clientFactory.Create(childAccount, TradingMode.PerpetualLinear);
            return await childClient.GetTotalEquityAsync(ct);
        }

        /// <summary>New, inline MinTradeQuantity/MinNotionalValue check (see ST-4 plan's Design-Entscheidung
        /// #3) - queries the Child's own symbol rules directly (bypassing VolumeCalculator's private cache,
        /// which is keyed for its own CalculateAsync contract) since this is a small, self-contained check.</summary>
        private static async Task<bool> CheckMinOrderSizeAsync(IChildTradingClient client, string baseAsset, string quoteAsset, decimal qty, decimal referencePrice, CancellationToken ct)
        {
            if (qty <= 0m)
                return false;

            var rules = await client.GetAllSymbolRulesAsync(ct);
            var match = rules.FirstOrDefault(x => x.BaseAsset.Equals(baseAsset, StringComparison.OrdinalIgnoreCase) && x.QuoteAsset.Equals(quoteAsset, StringComparison.OrdinalIgnoreCase));
            if (match == null || !match.Trading)
                return false;

            if (match.MinTradeQuantity.HasValue && qty < match.MinTradeQuantity.Value)
                return false;
            if (match.MinNotionalValue.HasValue && qty * referencePrice < match.MinNotionalValue.Value)
                return false;

            return true;
        }

        // Signal.Symbol is a combined string only (e.g. "DOGEUSDT") - same best-effort USDT-quoted split
        // CopySyncCalculator.SplitUsdtQuotedSymbol/FuturesTradeSyncService.SplitUsdtQuotedSymbol already use
        // elsewhere in this codebase, inlined here since both existing helpers take a different input shape
        // (a SharedPosition, or are private to their own class) than the raw string available here.
        private static (string BaseAsset, string QuoteAsset) SplitUsdtQuotedSymbol(string symbol)
        {
            const string quoteAsset = "USDT";
            return symbol.EndsWith(quoteAsset, StringComparison.OrdinalIgnoreCase)
                ? (symbol[..^quoteAsset.Length], quoteAsset)
                : (symbol, string.Empty);
        }

        /// <summary>Ground-truth check used when a reduce-only close order gets rejected - duplicated from
        /// CopyTradeExecutor verbatim, see this class's own doc comment for why.</summary>
        private static async Task<bool> IsChildPositionStillOpenAsync(IChildTradingClient client, string symbol, SharedPositionSide positionSide, CancellationToken ct)
        {
            try
            {
                var positions = await client.GetPositionsAsync(ct);
                return positions.Any(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide && x.PositionSize != 0);
            }
            catch
            {
                return true;
            }
        }

        /// <summary>Duplicated from CopyTradeExecutor verbatim, see this class's own doc comment for why.</summary>
        private static async Task<SharedPositionSide?> ResolveOrderPositionSideAsync(IChildTradingClient client, string baseAsset, string quoteAsset, SharedPositionSide side, CancellationToken ct)
        {
            var mode = await client.GetPositionModeAsync(baseAsset, quoteAsset, ct);
            return mode == SharedPositionMode.HedgeMode ? side : (SharedPositionSide?)null;
        }

        /// <summary>Duplicated from CopyTradeExecutor verbatim, see this class's own doc comment for why.</summary>
        private async Task<decimal?> PollForFillAsync(IChildTradingClient client, string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var attempts = _configuration.GetValue<int?>("Copytrading:FillPollAttempts") ?? 5;
            var delayMs = _configuration.GetValue<int?>("Copytrading:FillPollDelayMs") ?? 500;

            for (var i = 0; i < attempts; i++)
            {
                var order = await client.GetOrderAsync(baseAsset, quoteAsset, orderId, ct);
                if (order?.Status == SharedOrderStatus.Filled && order.AveragePrice != null)
                    return order.AveragePrice;

                await Task.Delay(delayMs, ct);
            }

            return null;
        }
    }
}
