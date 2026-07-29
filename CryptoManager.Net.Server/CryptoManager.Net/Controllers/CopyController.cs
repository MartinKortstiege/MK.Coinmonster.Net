using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class CopyController : ApiController
    {
        /// <summary>
        /// Statuses that mean a CopyTrade row no longer represents anything actually open, on either the
        /// Master or Child side - used by DeleteLinkAsync/DeleteGroupAsync to decide whether a delete is
        /// safe. Cancelled explicitly means "a mirrored entry Limit order was queued but the Master's own
        /// order was cancelled before it ever filled - nothing was really opened" (see CopyTradeStatus's own
        /// doc comment) - it was previously missing here, so a link/group that had ever had so much as one
        /// cancelled entry order (a completely normal, safe lifecycle event, not an error) could never be
        /// deleted again, permanently, with no workaround short of editing the database directly.
        /// </summary>
        private static readonly CopyTradeStatus[] TerminalCopyTradeStatuses =
        [
            CopyTradeStatus.Closed,
            CopyTradeStatus.Rejected,
            CopyTradeStatus.Error,
            CopyTradeStatus.Cancelled
        ];

        private readonly ILogger _logger;
        private readonly IAccountResolver _accountResolver;
        private readonly ICopyJournal _copyJournal;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly VolumeCalculator _volumeCalculator;
        private readonly IReconciliationTrigger _reconciliationTrigger;
        private readonly CopyTradeExecutor _executor;

        public CopyController(
            ILogger<CopyController> logger,
            TrackerContext dbContext,
            IAccountResolver accountResolver,
            ICopyJournal copyJournal,
            IChildTradingClientFactory clientFactory,
            VolumeCalculator volumeCalculator,
            IReconciliationTrigger reconciliationTrigger,
            CopyTradeExecutor executor) : base(dbContext)
        {
            _logger = logger;
            _accountResolver = accountResolver;
            _copyJournal = copyJournal;
            _clientFactory = clientFactory;
            _volumeCalculator = volumeCalculator;
            _reconciliationTrigger = reconciliationTrigger;
            _executor = executor;
        }

        [HttpGet("groups")]
        public async Task<ApiResultPaged<IEnumerable<ApiCopyGroup>>> ListGroupsAsync(int page = 1, int pageSize = 10)
        {
            var query = _dbContext.CopyGroups.Where(x => x.UserId == UserId).OrderBy(x => x.Name);

            var total = await query.CountAsync();
            var groups = await query
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(x => new { x.Id, x.Name, x.Status, x.MasterAccountId, x.MasterTradingMode, x.CreatedAt, x.UpdatedAt, ChildCount = x.Links.Count })
                .AsNoTracking()
                .ToListAsync();

            var labels = await _accountResolver.GetLabelsAsync(UserId, groups.Select(x => x.MasterAccountId));
            return ApiResultPaged<IEnumerable<ApiCopyGroup>>.Ok(page, pageSize, total, groups.Select(x => new ApiCopyGroup
            {
                Id = x.Id,
                Name = x.Name,
                Status = x.Status,
                MasterAccountId = x.MasterAccountId,
                MasterAccountLabel = labels.GetValueOrDefault(x.MasterAccountId, string.Empty),
                MasterTradingMode = x.MasterTradingMode,
                ChildCount = x.ChildCount,
                CreatedAt = x.CreatedAt,
                UpdatedAt = x.UpdatedAt
            }));
        }

        [HttpPost("groups")]
        public async Task<ApiResult<int>> AddGroupAsync(AddCopyGroupRequest request)
        {
            if (request.MasterTradingMode is not (TradingMode.Spot or TradingMode.PerpetualLinear))
                return ApiResult<int>.Error(ApiErrors.UnsupportedTradingMode);

            var master = await _accountResolver.ResolveAsync(UserId, request.MasterAccountId);
            if (master == null)
                return ApiResult<int>.Error(ApiErrors.NoApiKeyConfigured);

            var usages = await _accountResolver.GetRoleUsagesAsync(UserId);
            var roleError = CopyRoleValidator.ValidateMaster(request.MasterAccountId, null, usages);
            if (roleError != null)
                return ApiResult<int>.Error(roleError);

            var group = new CopyGroup
            {
                UserId = UserId,
                Name = request.Name,
                MasterAccountId = request.MasterAccountId,
                MasterTradingMode = request.MasterTradingMode,
                Status = CopyGroupStatus.Active,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            _dbContext.CopyGroups.Add(group);
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.GroupCreated,
                before: null,
                after: new { group.Name, group.MasterAccountId, group.MasterTradingMode });

            return ApiResult<int>.Ok(group.Id);
        }

        [HttpGet("groups/{id}")]
        public async Task<ApiResult<ApiCopyGroupDetails>> GetGroupAsync(int id)
        {
            var group = await _dbContext.CopyGroups.Where(x => x.UserId == UserId && x.Id == id)
                .Include(x => x.MasterAccount)
                .Include(x => x.Links).ThenInclude(x => x.ChildAccount)
                .AsNoTracking().SingleOrDefaultAsync();
            if (group == null)
                return ApiResult<ApiCopyGroupDetails>.Error(ApiErrors.CopyGroupNotFound);

            var accountIds = group.Links.Select(x => x.ChildAccountId).Append(group.MasterAccountId);
            var labels = await _accountResolver.GetLabelsAsync(UserId, accountIds);

            return ApiResult<ApiCopyGroupDetails>.Ok(new ApiCopyGroupDetails
            {
                Id = group.Id,
                Name = group.Name,
                Status = group.Status,
                MasterAccountId = group.MasterAccountId,
                MasterAccountLabel = labels.GetValueOrDefault(group.MasterAccountId, string.Empty),
                MasterAccountExchange = group.MasterAccount.Exchange,
                MasterTradingMode = group.MasterTradingMode,
                CreatedAt = group.CreatedAt,
                UpdatedAt = group.UpdatedAt,
                Links = group.Links.Select(x => ToApiCopyLink(x, labels)).ToList()
            });
        }

        [HttpPut("groups/{id}")]
        public async Task<ApiResult> UpdateGroupAsync(int id, UpdateCopyGroupRequest request)
        {
            var group = await _dbContext.CopyGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult.Error(ApiErrors.CopyGroupNotFound);

            if (group.MasterAccountId != request.MasterAccountId)
            {
                var master = await _accountResolver.ResolveAsync(UserId, request.MasterAccountId);
                if (master == null)
                    return ApiResult.Error(ApiErrors.NoApiKeyConfigured);

                var childAccountIds = await _dbContext.CopyLinks.Where(x => x.CopyGroupId == id).Select(x => x.ChildAccountId).ToListAsync();
                if (childAccountIds.Contains(request.MasterAccountId))
                    return ApiResult.Error(ApiErrors.MasterCannotBeChildOfOwnGroup);

                var usages = await _accountResolver.GetRoleUsagesAsync(UserId);
                var roleError = CopyRoleValidator.ValidateMaster(request.MasterAccountId, id, usages);
                if (roleError != null)
                    return ApiResult.Error(roleError);
            }

            var before = new { group.Name, group.MasterAccountId };
            group.Name = request.Name;
            group.MasterAccountId = request.MasterAccountId;
            group.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.GroupUpdated,
                before,
                after: new { group.Name, group.MasterAccountId });

            return ApiResult.Ok();
        }

        [HttpDelete("groups/{id}")]
        public async Task<ApiResult> DeleteGroupAsync(int id)
        {
            var group = await _dbContext.CopyGroups.Where(x => x.UserId == UserId && x.Id == id).Include(x => x.Links).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult.Ok();

            var linkIds = group.Links.Select(l => l.Id).ToList();
            var hasOpenTrades = await _dbContext.CopyTrades
                .Where(x => linkIds.Contains(x.CopyLinkId))
                .AnyAsync(x => !TerminalCopyTradeStatuses.Contains(x.Status));
            if (hasOpenTrades)
                return ApiResult.Error(ApiErrors.CopyGroupHasOpenTrades);

            var tradeIds = await _dbContext.CopyTrades.Where(x => linkIds.Contains(x.CopyLinkId)).Select(x => x.Id).ToListAsync();
            await DetachJournalEntriesFromTradesAsync(tradeIds);

            await _copyJournal.LogAsync(UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.GroupDeleted,
                before: new { group.Name, group.MasterAccountId, group.Status, LinkCount = group.Links.Count },
                after: null);

            _dbContext.CopyGroups.Remove(group);
            await _dbContext.SaveChangesAsync();

            return ApiResult.Ok();
        }

        [HttpPost("groups/{id}/pause")]
        public async Task<ApiResult> PauseGroupAsync(int id)
        {
            var group = await _dbContext.CopyGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult.Error(ApiErrors.CopyGroupNotFound);

            if (group.Status == CopyGroupStatus.Paused)
                return ApiResult.Ok();

            var before = group.Status;
            group.Status = CopyGroupStatus.Paused;
            group.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.GroupPaused,
                before: new { Status = before },
                after: new { Status = group.Status });

            return ApiResult.Ok();
        }

        [HttpPost("groups/{id}/resume")]
        public async Task<ApiResult> ResumeGroupAsync(int id)
        {
            var group = await _dbContext.CopyGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult.Error(ApiErrors.CopyGroupNotFound);

            if (group.Status == CopyGroupStatus.Active)
                return ApiResult.Ok();

            var before = group.Status;
            group.Status = CopyGroupStatus.Active;
            group.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.GroupResumed,
                before: new { Status = before },
                after: new { Status = group.Status });

            return ApiResult.Ok();
        }

        [HttpPost("groups/{id}/links")]
        public async Task<ApiResult<int>> AddLinkAsync(int id, AddCopyLinkRequest request)
        {
            var group = await _dbContext.CopyGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult<int>.Error(ApiErrors.CopyGroupNotFound);

            var factorError = CopyLinkRuleValidator.ValidateFactor(request.Factor);
            if (factorError != null)
                return ApiResult<int>.Error(factorError);

            var ruleError = CopyLinkRuleValidator.ValidateOptionalRules(request.MinProfitRatePct, request.MinProfitAmount, request.MaxSlPct, request.TrailingSlPct);
            if (ruleError != null)
                return ApiResult<int>.Error(ruleError);

            var child = await _accountResolver.ResolveAsync(UserId, request.ChildAccountId);
            if (child == null)
                return ApiResult<int>.Error(ApiErrors.NoApiKeyConfigured);

            var usages = await _accountResolver.GetRoleUsagesAsync(UserId);
            var roleError = CopyRoleValidator.ValidateChild(request.ChildAccountId, id, group.MasterAccountId, usages);
            if (roleError != null)
                return ApiResult<int>.Error(roleError);

            var link = new CopyLink
            {
                CopyGroupId = id,
                ChildAccountId = request.ChildAccountId,
                Factor = request.Factor,
                MinProfitRatePct = request.MinProfitRatePct,
                MinProfitAmount = request.MinProfitAmount,
                MaxSlPct = request.MaxSlPct,
                TrailingSlPct = request.TrailingSlPct,
                Enabled = request.Enabled
            };
            _dbContext.CopyLinks.Add(link);
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, id, null, CopyJournalLevel.Info, CopyJournalEventType.LinkCreated,
                before: null,
                after: ToLinkSnapshot(link));

            return ApiResult<int>.Ok(link.Id);
        }

        [HttpPut("groups/{id}/links/{linkId}")]
        public async Task<ApiResult> UpdateLinkAsync(int id, int linkId, UpdateCopyLinkRequest request)
        {
            var link = await _dbContext.CopyLinks.Where(x => x.Id == linkId && x.CopyGroupId == id && x.CopyGroup.UserId == UserId).SingleOrDefaultAsync();
            if (link == null)
                return ApiResult.Error(ApiErrors.CopyLinkNotFound);

            var factorError = CopyLinkRuleValidator.ValidateFactor(request.Factor);
            if (factorError != null)
                return ApiResult.Error(factorError);

            var ruleError = CopyLinkRuleValidator.ValidateOptionalRules(request.MinProfitRatePct, request.MinProfitAmount, request.MaxSlPct, request.TrailingSlPct);
            if (ruleError != null)
                return ApiResult.Error(ruleError);

            var before = ToLinkSnapshot(link);
            link.Factor = request.Factor;
            link.MinProfitRatePct = request.MinProfitRatePct;
            link.MinProfitAmount = request.MinProfitAmount;
            link.MaxSlPct = request.MaxSlPct;
            link.TrailingSlPct = request.TrailingSlPct;
            link.Enabled = request.Enabled;
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, id, null, CopyJournalLevel.Info, CopyJournalEventType.LinkUpdated,
                before,
                after: ToLinkSnapshot(link));

            return ApiResult.Ok();
        }

        [HttpDelete("groups/{id}/links/{linkId}")]
        public async Task<ApiResult> DeleteLinkAsync(int id, int linkId)
        {
            var link = await _dbContext.CopyLinks.Where(x => x.Id == linkId && x.CopyGroupId == id && x.CopyGroup.UserId == UserId).SingleOrDefaultAsync();
            if (link == null)
                return ApiResult.Ok();

            var hasOpenTrades = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == linkId)
                .AnyAsync(x => !TerminalCopyTradeStatuses.Contains(x.Status));
            if (hasOpenTrades)
                return ApiResult.Error(ApiErrors.CopyLinkHasOpenTrades);

            var tradeIds = await _dbContext.CopyTrades.Where(x => x.CopyLinkId == linkId).Select(x => x.Id).ToListAsync();
            await DetachJournalEntriesFromTradesAsync(tradeIds);

            await _copyJournal.LogAsync(UserId, id, null, CopyJournalLevel.Info, CopyJournalEventType.LinkDeleted,
                before: ToLinkSnapshot(link),
                after: null);

            _dbContext.CopyLinks.Remove(link);
            await _dbContext.SaveChangesAsync();

            return ApiResult.Ok();
        }

        /// <summary>
        /// CopyJournalEntry.CopyTradeId -&gt; CopyTrade is configured DeleteBehavior.Restrict (SQL Server
        /// disallows a second cascade path to the same table - CopyJournalEntry is already reachable via
        /// CopyGroupId with Cascade, so this second edge had to be Restrict/NO ACTION at the DB level).
        /// Deleting a CopyLink/CopyGroup cascades down through CopyTrade, but the DB then refuses that
        /// delete for any CopyTrade a CopyJournalEntry still points to via CopyTradeId - even one that would
        /// itself also be removed a moment later via the CopyGroupId cascade - surfacing as an unhandled
        /// DbUpdateException (HTTP 500) rather than the intended ApiErrors.Copy{Link,Group}HasOpenTrades
        /// check above (which only guards against genuinely open trades, not this). Reported live: "Bybit
        /// Test" group delete failed with an internal server error. Fixed by explicitly detaching (nulling
        /// CopyTradeId on, not removing - keeps the historical log entry's text/timestamp intact) every
        /// CopyJournalEntry referencing one of the about-to-be-cascade-deleted trades, BEFORE the actual
        /// group/link delete - CopyTradeId is nullable specifically to support this.
        /// </summary>
        private async Task DetachJournalEntriesFromTradesAsync(List<int> tradeIds)
        {
            if (tradeIds.Count == 0)
                return;

            var entries = await _dbContext.CopyJournalEntries.Where(x => x.CopyTradeId != null && tradeIds.Contains(x.CopyTradeId!.Value)).ToListAsync();
            foreach (var entry in entries)
                entry.CopyTradeId = null;
        }

        [HttpGet("sync-status")]
        public async Task<ApiResult<IEnumerable<ApiCopySyncStatus>>> GetSyncStatusAsync()
        {
            var links = await _dbContext.CopyLinks
                .Where(x => x.CopyGroup.UserId == UserId && x.RequiresManualSync)
                .Select(x => new { x.Id, x.CopyGroupId, GroupName = x.CopyGroup.Name, x.ChildAccountId })
                .AsNoTracking()
                .ToListAsync();

            var labels = await _accountResolver.GetLabelsAsync(UserId, links.Select(x => x.ChildAccountId));

            return ApiResult<IEnumerable<ApiCopySyncStatus>>.Ok(links.Select(x => new ApiCopySyncStatus
            {
                GroupId = x.CopyGroupId,
                GroupName = x.GroupName,
                LinkId = x.Id,
                ChildAccountLabel = labels.GetValueOrDefault(x.ChildAccountId, string.Empty)
            }));
        }

        [HttpGet("groups/{id}/positions")]
        public async Task<ApiResult<IEnumerable<ApiCopyPosition>>> GetPositionsAsync(int id, int childAccountId)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult<IEnumerable<ApiCopyPosition>>.Error(error);

            var (masterClient, childClient, clientError) = await CreateClientsAsync(group!, childAccountId);
            if (clientError != null)
                return ApiResult<IEnumerable<ApiCopyPosition>>.Error(clientError);

            var ct = HttpContext.RequestAborted;
            var masterPositions = await masterClient!.GetPositionsAsync(ct);
            var childPositions = await childClient!.GetPositionsAsync(ct);
            // One extra Bybit-native call (not per symbol/row) - see GetPositionMarginModesAsync's doc
            // comment for why this can't come from the shared GetPositionsAsync call above.
            var masterMarginModes = await masterClient.GetPositionMarginModesAsync(ct);

            var masterOpen = masterPositions.Where(x => x.PositionSize != 0).ToList();
            var childOpen = childPositions.Where(x => x.PositionSize != 0).ToList();

            // Keyed by (Symbol, PositionSide) - NOT symbol alone. Master and Child both run Hedge mode
            // (confirmed live), where a symbol can carry independent, simultaneous Long AND Short
            // positions; pairing by symbol only (the old OneWay-only assumption) either merged an
            // unrelated Long+Short pair into one nonsensical row or silently dropped whichever side a
            // plain FirstOrDefault didn't happen to pick - confirmed live: the dashboard only ever showed
            // one of two simultaneously-open sides for the same symbol.
            var pairs = masterOpen.Select(x => (x.Symbol, x.PositionSide))
                .Concat(childOpen.Select(x => (x.Symbol, x.PositionSide)))
                .GroupBy(x => (Symbol: x.Symbol.ToUpperInvariant(), x.PositionSide))
                .Select(g => g.First());

            var result = new List<ApiCopyPosition>();
            foreach (var (symbol, positionSide) in pairs)
            {
                var m = masterOpen.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide);
                var c = childOpen.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide);
                var masterQty = m?.PositionSize ?? 0m;
                var childQty = c?.PositionSize ?? 0m;
                var sample = m ?? c;
                var (sampleBaseAsset, sampleQuoteAsset) = sample != null ? CopySyncCalculator.SplitUsdtQuotedSymbol(sample) : (string.Empty, string.Empty);

                // Signed (positive = Long, negative = Short) so IsInSync also catches the Child sitting on
                // the wrong side entirely, not just a magnitude mismatch - see CopySyncCalculator.SignedQty.
                // Uses the pair's own positionSide (not m?.PositionSide/c?.PositionSide, which would be
                // unavailable whenever that side is the one missing a position).
                var signedMasterQty = CopySyncCalculator.SignedQty(masterQty, positionSide);
                var signedChildQty = CopySyncCalculator.SignedQty(childQty, positionSide);
                var hasMasterMarginMode = masterMarginModes.TryGetValue((symbol.ToUpperInvariant(), positionSide), out var masterMarginMode);

                result.Add(new ApiCopyPosition
                {
                    Symbol = symbol,
                    PositionSide = positionSide,
                    BaseAsset = sampleBaseAsset,
                    QuoteAsset = sampleQuoteAsset,
                    MasterSide = m?.PositionSide.ToString() ?? string.Empty,
                    MasterQty = masterQty,
                    MasterEntryPrice = m?.AverageOpenPrice,
                    MasterLeverage = m?.Leverage,
                    MasterMarginMode = hasMasterMarginMode ? masterMarginMode : null,
                    MasterTpPrice = m?.TakeProfitPrice is > 0 ? m.TakeProfitPrice : null,
                    MasterSlPrice = m?.StopLossPrice is > 0 ? m.StopLossPrice : null,
                    MasterUnrealizedPnl = m?.UnrealizedPnl,
                    ChildSide = c?.PositionSide.ToString() ?? string.Empty,
                    ChildQty = childQty,
                    ChildEntryPrice = c?.AverageOpenPrice,
                    ChildLeverage = c?.Leverage,
                    ChildTpPrice = c?.TakeProfitPrice is > 0 ? c.TakeProfitPrice : null,
                    ChildSlPrice = c?.StopLossPrice is > 0 ? c.StopLossPrice : null,
                    ChildUnrealizedPnl = c?.UnrealizedPnl,
                    IsInSync = CopySyncCalculator.IsInSync(signedMasterQty, link!.Factor, signedChildQty)
                });
            }

            return ApiResult<IEnumerable<ApiCopyPosition>>.Ok(result);
        }

        [HttpPost("groups/{id}/positions/{symbol}/close")]
        public async Task<ApiResult> ClosePositionAsync(int id, string symbol, int childAccountId, SharedPositionSide side)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult.Error(error);

            var (masterClient, childClient, clientError) = await CreateClientsAsync(group!, childAccountId);
            if (clientError != null)
                return ApiResult.Error(clientError);

            // Deliberately not HttpContext.RequestAborted - see SyncPositionAsync's identical comment. This
            // places real reduce-only close orders; a client-side disconnect/timeout must not cancel an
            // order already committed to the exchange.
            var ct = CancellationToken.None;
            // Master and Child both run Hedge mode - a symbol can carry independent, simultaneous Long AND
            // Short positions, so the side must be explicit (from the dashboard row the user clicked) to
            // disambiguate which one this close targets.
            var masterPosition = (await masterClient!.GetPositionsAsync(ct))
                .FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == side && x.PositionSize != 0);
            var childPosition = (await childClient!.GetPositionsAsync(ct))
                .FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == side && x.PositionSize != 0);

            if (masterPosition == null && childPosition == null)
                return ApiResult.Error(ApiErrors.CopyPositionNotFound);

            var sample = masterPosition ?? childPosition;
            var (baseAsset, quoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(sample!);
            // Closing side is always the opposite of the position's own side - Sell closes a Long, Buy closes a Short.
            var closeSide = side == SharedPositionSide.Short ? SharedOrderSide.Buy : SharedOrderSide.Sell;

            if (masterPosition != null)
            {
                var masterMode = await masterClient.GetPositionModeAsync(baseAsset, quoteAsset, ct);
                var masterOrderPositionSide = masterMode == SharedPositionMode.HedgeMode ? side : (SharedPositionSide?)null;
                var clientOrderId = CopyOrderIds.BuildManual(link!.Id, CopyOrderTag.ManualClose);
                var result = await masterClient.PlaceMarketOrderAsync(baseAsset, quoteAsset, closeSide, masterPosition.PositionSize, clientOrderId, masterPosition.AverageOpenPrice, reduceOnly: true, masterOrderPositionSide, ct);
                if (!result.Success)
                {
                    // Persisted, not just a transient Snackbar - otherwise the exact exchange error is gone
                    // the moment the toast disappears, making a failed manual action impossible to diagnose
                    // after the fact.
                    await _copyJournal.LogAsync(UserId, group!.Id, null, CopyJournalLevel.Error, CopyJournalEventType.Error,
                        before: null, after: new { Action = "ManualClose", Side = "Master", Symbol = symbol, PositionSide = side, LinkId = link!.Id, ClientOrderId = clientOrderId, Qty = masterPosition.PositionSize, ErrorCode = result.Error?.ErrorCode, Message = result.Error?.Message });
                    return ApiResult.Error(ApiErrors.OrderPlacementFailed(result.Error?.Message));
                }
            }

            if (childPosition != null)
            {
                var childMode = await childClient!.GetPositionModeAsync(baseAsset, quoteAsset, ct);
                var childOrderPositionSide = childMode == SharedPositionMode.HedgeMode ? side : (SharedPositionSide?)null;
                var clientOrderId = CopyOrderIds.BuildManual(link!.Id, CopyOrderTag.ManualClose);
                var result = await childClient.PlaceMarketOrderAsync(baseAsset, quoteAsset, closeSide, childPosition.PositionSize, clientOrderId, childPosition.AverageOpenPrice, reduceOnly: true, childOrderPositionSide, ct);
                if (!result.Success)
                {
                    await _copyJournal.LogAsync(UserId, group!.Id, null, CopyJournalLevel.Error, CopyJournalEventType.Error,
                        before: null, after: new { Action = "ManualClose", Side = "Child", Symbol = symbol, PositionSide = side, LinkId = link!.Id, ClientOrderId = clientOrderId, Qty = childPosition.PositionSize, ErrorCode = result.Error?.ErrorCode, Message = result.Error?.Message });
                    return ApiResult.Error(ApiErrors.OrderPlacementFailed(result.Error?.Message));
                }
            }

            await _copyJournal.LogAsync(UserId, group!.Id, null, CopyJournalLevel.Info, CopyJournalEventType.ManualClose,
                before: null, after: new { Symbol = symbol, PositionSide = side, LinkId = link!.Id, ClosedMaster = masterPosition != null, ClosedChild = childPosition != null });

            // The manual close moved real exchange state without going through the normal event pipeline -
            // nudge reconciliation to converge any stale CopyTrade/TP-SL bookkeeping onto the new reality
            // instead of duplicating that logic here.
            _reconciliationTrigger.RequestReconciliation();

            return ApiResult.Ok();
        }

        [HttpPost("groups/{id}/positions/{symbol}/sync")]
        public async Task<ApiResult> SyncPositionAsync(int id, string symbol, int childAccountId, SharedPositionSide side)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult.Error(error);

            // Deliberately not HttpContext.RequestAborted: this places (and, since the fill-confirmation
            // poll, may take several seconds to confirm) a real exchange order. A client-side disconnect or
            // HttpClient timeout (confirmed live: the UI's 15s timeout can be shorter than this flow now
            // legitimately takes) must not cancel a real, in-flight order operation - the browser giving up
            // on the response is not a reason to abandon money already committed to the exchange.
            var (outcome, syncError) = await _executor.SyncChildToMasterAsync(group!.Id, link!.Id, symbol, side, isAutomatic: false, CancellationToken.None);
            if (outcome is SyncOutcome.MasterHasNoPosition or SyncOutcome.OrderFailed)
                return ApiResult.Error(syncError!);
            if (outcome == SyncOutcome.AlreadyInSync)
                return ApiResult.Error(ApiErrors.CopyPositionAlreadyInSync);

            _reconciliationTrigger.RequestReconciliation();

            return ApiResult.Ok();
        }

        private async Task<(CopyGroup? Group, CopyLink? Link, ApiError? Error)> ResolveGroupAndLinkAsync(int groupId, int childAccountId)
        {
            var group = await _dbContext.CopyGroups.Where(x => x.UserId == UserId && x.Id == groupId).Include(x => x.Links).AsNoTracking().SingleOrDefaultAsync();
            if (group == null)
                return (null, null, ApiErrors.CopyGroupNotFound);

            var link = group.Links.SingleOrDefault(x => x.ChildAccountId == childAccountId);
            if (link == null)
                return (null, null, ApiErrors.CopyLinkNotFound);

            return (group, link, null);
        }

        private async Task<(IChildTradingClient? Master, IChildTradingClient? Child, ApiError? Error)> CreateClientsAsync(CopyGroup group, int childAccountId)
        {
            var masterAccount = await _accountResolver.ResolveAsync(UserId, group.MasterAccountId);
            var childAccount = await _accountResolver.ResolveAsync(UserId, childAccountId);
            if (masterAccount == null || childAccount == null)
                return (null, null, ApiErrors.NoApiKeyConfigured);

            return (_clientFactory.Create(masterAccount, group.MasterTradingMode), _clientFactory.Create(childAccount, group.MasterTradingMode), null);
        }

        [HttpGet("journal")]
        public async Task<ApiResultPaged<IEnumerable<ApiCopyJournalEntry>>> GetJournalAsync(int? groupId = null, DateTime? from = null, DateTime? to = null, CopyJournalEventType? eventType = null, int page = 1, int pageSize = 20)
        {
            var query = _dbContext.CopyJournalEntries.Where(x => x.UserId == UserId);

            if (groupId != null)
                query = query.Where(x => x.CopyGroupId == groupId);
            if (from != null)
                query = query.Where(x => x.Timestamp >= from);
            if (to != null)
                query = query.Where(x => x.Timestamp <= to);
            if (eventType != null)
                query = query.Where(x => x.EventType == eventType);

            query = query.OrderByDescending(x => x.Timestamp);

            var total = await query.CountAsync();
            var entries = await query.Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();

            return ApiResultPaged<IEnumerable<ApiCopyJournalEntry>>.Ok(page, pageSize, total, entries.Select(x => new ApiCopyJournalEntry
            {
                Id = x.Id,
                CopyGroupId = x.CopyGroupId,
                CopyTradeId = x.CopyTradeId,
                Timestamp = x.Timestamp,
                Level = x.Level,
                EventType = x.EventType,
                MessageJson = x.MessageJson
            }));
        }

        private static ApiCopyLink ToApiCopyLink(CopyLink link, Dictionary<int, string> labels) => new ApiCopyLink
        {
            Id = link.Id,
            CopyGroupId = link.CopyGroupId,
            ChildAccountId = link.ChildAccountId,
            ChildAccountLabel = labels.GetValueOrDefault(link.ChildAccountId, string.Empty),
            ChildAccountExchange = link.ChildAccount.Exchange,
            Factor = link.Factor,
            MinProfitRatePct = link.MinProfitRatePct,
            MinProfitAmount = link.MinProfitAmount,
            MaxSlPct = link.MaxSlPct,
            TrailingSlPct = link.TrailingSlPct,
            Enabled = link.Enabled,
            RequiresManualSync = link.RequiresManualSync
        };

        private static object ToLinkSnapshot(CopyLink link) => new
        {
            link.ChildAccountId,
            link.Factor,
            link.MinProfitRatePct,
            link.MinProfitAmount,
            link.MaxSlPct,
            link.TrailingSlPct,
            link.Enabled
        };
    }
}
