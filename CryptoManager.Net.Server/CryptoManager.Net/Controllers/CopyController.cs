using CryptoExchange.Net.Objects.Errors;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Serialization;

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
        private readonly ICopyFeeHistoryClient _feeHistoryClient;
        private readonly VolumeCalculator _volumeCalculator;
        private readonly IReconciliationTrigger _reconciliationTrigger;
        private readonly CopyTradeExecutor _executor;

        public CopyController(
            ILogger<CopyController> logger,
            TrackerContext dbContext,
            IAccountResolver accountResolver,
            ICopyJournal copyJournal,
            IChildTradingClientFactory clientFactory,
            ICopyFeeHistoryClient feeHistoryClient,
            VolumeCalculator volumeCalculator,
            IReconciliationTrigger reconciliationTrigger,
            CopyTradeExecutor executor) : base(dbContext)
        {
            _logger = logger;
            _accountResolver = accountResolver;
            _copyJournal = copyJournal;
            _clientFactory = clientFactory;
            _feeHistoryClient = feeHistoryClient;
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
                .Select(x => new
                {
                    x.Id,
                    x.Name,
                    x.Status,
                    x.MasterAccountId,
                    MasterAccountExchange = x.MasterAccount.Exchange,
                    x.MasterTradingMode,
                    x.CreatedAt,
                    x.UpdatedAt,
                    ChildCount = x.Links.Count,
                    EnabledLinks = x.Links.Where(l => l.Enabled).Select(l => new { l.RequiresManualSync, l.OutOfSyncRecoveryMode }).ToList()
                })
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
                MasterAccountExchange = x.MasterAccountExchange,
                MasterTradingMode = x.MasterTradingMode,
                ChildCount = x.ChildCount,
                SyncStatus = ComputeSyncStatus(x.Status, x.EnabledLinks.Select(l => (l.RequiresManualSync, l.OutOfSyncRecoveryMode))),
                OutOfSyncLinksCount = x.EnabledLinks.Count(l => l.RequiresManualSync),
                CreatedAt = x.CreatedAt,
                UpdatedAt = x.UpdatedAt
            }));
        }

        private static CopyGroupSyncStatus ComputeSyncStatus(CopyGroupStatus groupStatus, IEnumerable<(bool RequiresManualSync, CopyLinkRecoveryMode Mode)> enabledLinks)
        {
            if (groupStatus != CopyGroupStatus.Active)
                return CopyGroupSyncStatus.Paused;

            var links = enabledLinks.ToList();
            if (links.Count == 0)
                return CopyGroupSyncStatus.InSyncManual;

            var outOfSync = links.Where(x => x.RequiresManualSync).ToList();
            if (outOfSync.Count > 0)
                return outOfSync.All(x => x.Mode == CopyLinkRecoveryMode.Automatic) ? CopyGroupSyncStatus.OutOfSyncAutomatic : CopyGroupSyncStatus.OutOfSyncManual;

            return links.All(x => x.Mode == CopyLinkRecoveryMode.Automatic) ? CopyGroupSyncStatus.InSyncAutomatic : CopyGroupSyncStatus.InSyncManual;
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
                TelegramTopicId = group.TelegramTopicId,
                MasterAccountLabel = labels.GetValueOrDefault(group.MasterAccountId, string.Empty),
                MasterAccountExchange = group.MasterAccount.Exchange,
                MasterTradingMode = group.MasterTradingMode,
                ChildCount = group.Links.Count,
                SyncStatus = ComputeSyncStatus(group.Status, group.Links.Where(l => l.Enabled).Select(l => (l.RequiresManualSync, l.OutOfSyncRecoveryMode))),
                OutOfSyncLinksCount = group.Links.Count(l => l.Enabled && l.RequiresManualSync),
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

            var trimmedTopicId = string.IsNullOrWhiteSpace(request.TelegramTopicId) ? null : request.TelegramTopicId.Trim();
            if (trimmedTopicId != null && !long.TryParse(trimmedTopicId, out _))
                return ApiResult.Error(ApiErrors.TelegramTopicIdMustBeNumeric);

            var before = new { group.Name, group.MasterAccountId };
            group.Name = request.Name;
            group.MasterAccountId = request.MasterAccountId;
            group.TelegramTopicId = trimmedTopicId;
            group.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.GroupUpdated,
                before,
                after: new { group.Name, group.MasterAccountId });

            return ApiResult.Ok();
        }

        /// <summary>
        /// force=true bypasses the open-trades check (explicit ask - the DB record of what was open, and
        /// this app's tracking of it, is gone either way once the group/link is removed; any real exchange
        /// position those trades represented is untouched by this and needs closing separately, on the
        /// exchange or via the dashboard's Close button, before or after deleting). Still logged with the
        /// open-trade count either way, so a force-delete that abandoned open trades is visible after the
        /// fact, not just silently allowed.
        /// </summary>
        [HttpDelete("groups/{id}")]
        public async Task<ApiResult> DeleteGroupAsync(int id, bool force = false)
        {
            var group = await _dbContext.CopyGroups.Where(x => x.UserId == UserId && x.Id == id).Include(x => x.Links).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult.Ok();

            var linkIds = group.Links.Select(l => l.Id).ToList();
            var openTradeCount = await _dbContext.CopyTrades
                .Where(x => linkIds.Contains(x.CopyLinkId) && !TerminalCopyTradeStatuses.Contains(x.Status))
                .CountAsync();
            if (openTradeCount > 0 && !force)
                return ApiResult.Error(ApiErrors.CopyGroupHasOpenTrades);

            var tradeIds = await _dbContext.CopyTrades.Where(x => linkIds.Contains(x.CopyLinkId)).Select(x => x.Id).ToListAsync();
            await DetachJournalEntriesFromTradesAsync(tradeIds);

            await _copyJournal.LogAsync(UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.GroupDeleted,
                before: new { group.Name, group.MasterAccountId, group.Status, LinkCount = group.Links.Count, OpenTradeCount = openTradeCount, ForcedWithOpenTrades = openTradeCount > 0 },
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

            var equityGuardError = CopyLinkRuleValidator.ValidateEquityGuard(request.EquityGuardMaxLossPct, request.EquityGuardMaxLossAbs);
            if (equityGuardError != null)
                return ApiResult<int>.Error(equityGuardError);

            var defaultTpSlError = CopyLinkRuleValidator.ValidateDefaultTpSl(request.DefaultTpPct, request.DefaultSlPct);
            if (defaultTpSlError != null)
                return ApiResult<int>.Error(defaultTpSlError);

            var maxLeverageError = CopyLinkRuleValidator.ValidateMaxLeverage(request.MaxLeverage);
            if (maxLeverageError != null)
                return ApiResult<int>.Error(maxLeverageError);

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
                Enabled = request.Enabled,
                OutOfSyncRecoveryMode = request.OutOfSyncRecoveryMode,
                EquityGuardEnabled = request.EquityGuardEnabled,
                EquityGuardMaxLossPct = request.EquityGuardMaxLossPct,
                EquityGuardMaxLossAbs = request.EquityGuardMaxLossAbs,
                DefaultTpPct = request.DefaultTpPct,
                DefaultSlPct = request.DefaultSlPct,
                MaxLeverage = request.MaxLeverage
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

            var equityGuardError = CopyLinkRuleValidator.ValidateEquityGuard(request.EquityGuardMaxLossPct, request.EquityGuardMaxLossAbs);
            if (equityGuardError != null)
                return ApiResult.Error(equityGuardError);

            var defaultTpSlError = CopyLinkRuleValidator.ValidateDefaultTpSl(request.DefaultTpPct, request.DefaultSlPct);
            if (defaultTpSlError != null)
                return ApiResult.Error(defaultTpSlError);

            var maxLeverageError = CopyLinkRuleValidator.ValidateMaxLeverage(request.MaxLeverage);
            if (maxLeverageError != null)
                return ApiResult.Error(maxLeverageError);

            var before = ToLinkSnapshot(link);
            link.Factor = request.Factor;
            link.MinProfitRatePct = request.MinProfitRatePct;
            link.MinProfitAmount = request.MinProfitAmount;
            link.MaxSlPct = request.MaxSlPct;
            link.TrailingSlPct = request.TrailingSlPct;
            link.Enabled = request.Enabled;
            link.OutOfSyncRecoveryMode = request.OutOfSyncRecoveryMode;
            link.EquityGuardEnabled = request.EquityGuardEnabled;
            link.EquityGuardMaxLossPct = request.EquityGuardMaxLossPct;
            link.EquityGuardMaxLossAbs = request.EquityGuardMaxLossAbs;
            link.DefaultTpPct = request.DefaultTpPct;
            link.DefaultSlPct = request.DefaultSlPct;
            link.MaxLeverage = request.MaxLeverage;
            link.CopyingStopped = request.CopyingStopped;
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, id, null, CopyJournalLevel.Info, CopyJournalEventType.LinkUpdated,
                before,
                after: ToLinkSnapshot(link));

            return ApiResult.Ok();
        }

        /// <summary>
        /// Manual, explicit "un-stick" for CopyLink.CopyingStopped - the only way it's ever cleared once set
        /// (by EquityGuardService or the Phase 4 stop-copying toggle), matching the plan's explicit "kein
        /// Auto-Resume" requirement. Does not touch EquityGuardLastWarnedTier (already null by the time
        /// CopyingStopped was set - see EquityGuardService.TriggerAsync) or re-enable EquityGuardEnabled
        /// itself, since a re-triggered breach right after reactivating would otherwise be silent/unexpected.
        /// </summary>
        [HttpPost("groups/{id}/links/{linkId}/reactivate")]
        public async Task<ApiResult> ReactivateLinkAsync(int id, int linkId)
        {
            var link = await _dbContext.CopyLinks.Where(x => x.Id == linkId && x.CopyGroupId == id && x.CopyGroup.UserId == UserId).SingleOrDefaultAsync();
            if (link == null)
                return ApiResult.Error(ApiErrors.CopyLinkNotFound);

            if (!link.CopyingStopped)
                return ApiResult.Ok();

            var before = ToLinkSnapshot(link);
            link.CopyingStopped = false;
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, id, null, CopyJournalLevel.Info, CopyJournalEventType.LinkUpdated,
                before,
                after: ToLinkSnapshot(link));

            return ApiResult.Ok();
        }

        /// <summary>
        /// Toggles CopyLink.HideNonTradableSymbols - a purely cosmetic positions-dashboard preference (see
        /// its own doc comment), so this is a narrow single-field endpoint like ReactivateLinkAsync above
        /// rather than routing through UpdateLinkAsync's full-form validation. Not journalled - a display
        /// toggle flipped every session isn't audit-worthy the way a trading-relevant config change is.
        /// </summary>
        [HttpPut("groups/{id}/links/{linkId}/hide-non-tradable")]
        public async Task<ApiResult> SetHideNonTradableSymbolsAsync(int id, int linkId, bool value)
        {
            var link = await _dbContext.CopyLinks.Where(x => x.Id == linkId && x.CopyGroupId == id && x.CopyGroup.UserId == UserId).SingleOrDefaultAsync();
            if (link == null)
                return ApiResult.Error(ApiErrors.CopyLinkNotFound);

            link.HideNonTradableSymbols = value;
            await _dbContext.SaveChangesAsync();

            return ApiResult.Ok();
        }

        /// <summary>force=true bypasses the open-trades check - see DeleteGroupAsync's identical doc comment.</summary>
        [HttpDelete("groups/{id}/links/{linkId}")]
        public async Task<ApiResult> DeleteLinkAsync(int id, int linkId, bool force = false)
        {
            var link = await _dbContext.CopyLinks.Where(x => x.Id == linkId && x.CopyGroupId == id && x.CopyGroup.UserId == UserId).SingleOrDefaultAsync();
            if (link == null)
                return ApiResult.Ok();

            var openTradeCount = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == linkId && !TerminalCopyTradeStatuses.Contains(x.Status))
                .CountAsync();
            if (openTradeCount > 0 && !force)
                return ApiResult.Error(ApiErrors.CopyLinkHasOpenTrades);

            var tradeIds = await _dbContext.CopyTrades.Where(x => x.CopyLinkId == linkId).Select(x => x.Id).ToListAsync();
            await DetachJournalEntriesFromTradesAsync(tradeIds);

            await _copyJournal.LogAsync(UserId, id, null, CopyJournalLevel.Info, CopyJournalEventType.LinkDeleted,
                before: ToLinkSnapshot(link),
                after: new { OpenTradeCount = openTradeCount, ForcedWithOpenTrades = openTradeCount > 0 });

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
            // Only needed to check tradability for a symbol the Child doesn't hold yet (see the
            // ChildSymbolTradable computation below) - fetched once per request either way, cheap relative
            // to the position/margin-mode calls above.
            var childSymbolRules = await childClient.GetAllSymbolRulesAsync(ct);
            // Loaded once up front rather than per-row, so the not-tradable dedupe check below (which scans
            // this list) doesn't re-query the DB for every row missing a Child position.
            var tradelessEntries = await _dbContext.CopyJournalEntries
                .Where(x => x.CopyGroupId == group!.Id && x.CopyTradeId == null)
                .OrderByDescending(x => x.Timestamp)
                .AsNoTracking()
                .ToListAsync();
            var blockedSymbols = await _dbContext.CopyLinkSymbolBlocks
                .Where(x => x.CopyLinkId == link!.Id)
                .Select(x => new { x.Symbol, x.PositionSide, x.Mode })
                .AsNoTracking()
                .ToListAsync();
            // Loaded once up front, same posture as blockedSymbols above - filtered to just rule-rejected
            // rows (SQL-side, via the RuleCode names) rather than every Rejected row for the link, which
            // could otherwise be a very large set on a link that's tripped the daily-limit brake repeatedly.
            var ruleCodeNames = Enum.GetNames<RuleCode>();
            // Fallback source for ChildTpPrice/ChildSlPrice below - some exchanges' position object never
            // carries TP/SL at all (confirmed: Bitget's BitgetPosition model has no such field - TP/SL lives
            // as a separate plan/trigger order there, not a position attribute the way Bybit's does), so
            // c?.TakeProfitPrice/StopLossPrice from the live GetPositionsAsync call above is always null for
            // those, even seconds after a real TP/SL was successfully set. CopyTrade.TpPrice/SlPrice is this
            // app's own record of what was actually applied (see CopyTradeExecutor.ApplyDefaultTpSlFallbackAsync/
            // HandleTpSlEventAsync and PositionReconciliationService.ReconcileTpSlAsync, which now keeps it
            // truthful even when nothing needs correcting).
            var openCopyTrades = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link!.Id && x.Status == CopyTradeStatus.Copied)
                .Select(x => new { x.Symbol, x.Side, x.TpPrice, x.SlPrice })
                .AsNoTracking()
                .ToListAsync();
            // Backs ChildClosedIndependently below - the mirror image of the IsOrphaned signal. "openCopyTrade
            // == null" (checked alongside this) is what makes the flag clear itself automatically once a
            // fresh entry re-establishes a Copied trade for the same (symbol, side) - no cleanup needed here.
            var closedIndependentTrades = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link!.Id && x.Status == CopyTradeStatus.Closed && x.ClosedIndependentlyOfMaster)
                .Select(x => new { x.Symbol, x.Side })
                .AsNoTracking()
                .ToListAsync();
            var forceCopyableTrades = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link!.Id && x.Status == CopyTradeStatus.Rejected && ruleCodeNames.Contains(x.RejectReasonCode!))
                .AsNoTracking()
                .ToListAsync();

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

                // Long opens via Buy, Short opens via Sell - see MasterEvent.PositionSide's doc comment
                // (CopyTrade.Side is stored the same way HandleEntryFilledAsync computed it).
                var entrySideForRow = positionSide == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;
                var forceCopyTrade = forceCopyableTrades
                    .Where(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.Side == entrySideForRow)
                    .OrderByDescending(x => x.CreatedAt)
                    .FirstOrDefault();

                var openCopyTrade = openCopyTrades.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.Side == entrySideForRow);

                // Only meaningful (and only checked) when the Child doesn't hold this position yet - a
                // symbol that's already open on the Child obviously trades there. Reported live: MASKUSDT
                // - sorry, FILUSDT couldn't be manually copied because it isn't (yet) listed for trading on
                // the Child exchange at all, which otherwise only surfaces as an opaque order-placement
                // failure after clicking Copy.
                var childSymbolTradable = true;
                if (c == null && sample != null)
                {
                    var rule = childSymbolRules.FirstOrDefault(x => x.BaseAsset.Equals(sampleBaseAsset, StringComparison.OrdinalIgnoreCase) && x.QuoteAsset.Equals(sampleQuoteAsset, StringComparison.OrdinalIgnoreCase));
                    childSymbolTradable = rule?.Trading == true;
                    if (!childSymbolTradable)
                        await LogChildSymbolNotTradableOnceAsync(group!, link!, symbol, positionSide, tradelessEntries);
                }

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
                    ChildTpPrice = c?.TakeProfitPrice is > 0 ? c.TakeProfitPrice : openCopyTrade?.TpPrice,
                    ChildSlPrice = c?.StopLossPrice is > 0 ? c.StopLossPrice : openCopyTrade?.SlPrice,
                    ChildUnrealizedPnl = c?.UnrealizedPnl,
                    IsInSync = CopySyncCalculator.IsInSync(signedMasterQty, link!.Factor, signedChildQty),
                    ChildSymbolTradable = childSymbolTradable,
                    StopMode = blockedSymbols.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide)?.Mode.ToString(),
                    ForceCopyableTradeId = forceCopyTrade?.Id,
                    ForceCopyReasonCode = forceCopyTrade?.RejectReasonCode,
                    IsOrphaned = m == null && openCopyTrade != null,
                    ChildClosedIndependently = c == null && openCopyTrade == null
                        && closedIndependentTrades.Any(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.Side == entrySideForRow)
                });
            }

            return ApiResult<IEnumerable<ApiCopyPosition>>.Ok(result);
        }

        /// <summary>
        /// All journal entries relevant to one specific (group, child, symbol, side) position, newest first -
        /// backs the positions dashboard's per-row "Detail" history popup. Two sources, since not every entry
        /// carries a CopyTradeId: (1) entries tied to a CopyTrade for this exact (link, symbol, side) - covers
        /// the bulk of the lifecycle (entry filled, TP/SL synced, partial/full close, rejections tied to a
        /// trade); (2) trade-less entries (manual sync/close errors, the One-Way/Hedge-mode refusal, etc. -
        /// these fire before or without ever creating a CopyTrade row) matched by inspecting their JSON
        /// payload's Symbol/LinkId fields directly, since those aren't queryable columns. Deliberately not
        /// paginated - a single position's full history is expected to stay small, unlike the group-wide
        /// GetJournalAsync.
        /// </summary>
        [HttpGet("groups/{id}/positions/{symbol}/history")]
        public async Task<ApiResult<IEnumerable<ApiCopyJournalEntry>>> GetPositionHistoryAsync(int id, string symbol, int childAccountId, SharedPositionSide side)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult<IEnumerable<ApiCopyJournalEntry>>.Error(error);

            var tradeSide = side == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;
            var tradeIds = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link!.Id && x.Symbol == symbol && x.Side == tradeSide)
                .Select(x => x.Id)
                .ToListAsync();

            var candidates = await _dbContext.CopyJournalEntries
                .Where(x => x.UserId == UserId && x.CopyGroupId == group!.Id && ((x.CopyTradeId != null && tradeIds.Contains(x.CopyTradeId.Value)) || x.CopyTradeId == null))
                .OrderByDescending(x => x.Timestamp)
                .AsNoTracking()
                .ToListAsync();

            var relevant = candidates.Where(x => x.CopyTradeId != null || MatchesPosition(x.MessageJson, symbol, link!.Id));

            return ApiResult<IEnumerable<ApiCopyJournalEntry>>.Ok(relevant.Select(x => new ApiCopyJournalEntry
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

        /// <summary>Checks the entry's serialized {Before, After} payload for a Symbol+LinkId pair matching this position - see GetPositionHistoryAsync's doc comment for why trade-less entries need this instead of a queryable column.</summary>
        private static bool MatchesPosition(string messageJson, string symbol, int linkId)
        {
            try
            {
                using var doc = JsonDocument.Parse(messageJson);
                foreach (var partName in new[] { "Before", "After" })
                {
                    if (!doc.RootElement.TryGetProperty(partName, out var part) || part.ValueKind != JsonValueKind.Object)
                        continue;

                    var hasSymbol = part.TryGetProperty("Symbol", out var symbolProp) && symbolProp.ValueKind == JsonValueKind.String && string.Equals(symbolProp.GetString(), symbol, StringComparison.OrdinalIgnoreCase);
                    var hasLink = part.TryGetProperty("LinkId", out var linkProp) && linkProp.ValueKind == JsonValueKind.Number && linkProp.GetInt32() == linkId;
                    if (hasSymbol && hasLink)
                        return true;
                }
            }
            catch (JsonException)
            {
                // Malformed/unexpected payload shape - treat as non-matching rather than throwing.
            }
            return false;
        }

        /// <summary>Reads the "After.Reason" field of a journal entry's payload, if present - used to check whether the most recent entry for a position already flags the same condition, so re-checking on every page load doesn't spam a fresh entry each time.</summary>
        private static string? GetReasonField(string messageJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(messageJson);
                if (doc.RootElement.TryGetProperty("After", out var after) && after.ValueKind == JsonValueKind.Object
                    && after.TryGetProperty("Reason", out var reasonProp) && reasonProp.ValueKind == JsonValueKind.String)
                    return reasonProp.GetString();
            }
            catch (JsonException)
            {
                // Malformed/unexpected payload shape.
            }
            return null;
        }

        /// <summary>
        /// Logs a "Symbol not tradable on Child" journal entry (visible via the positions dashboard's
        /// Detail history popup) - but only if the most recent trade-less entry for this exact position
        /// doesn't already say the same thing, so repeated page loads/refreshes while the condition persists
        /// don't spam a fresh entry every time.
        /// </summary>
        private async Task LogChildSymbolNotTradableOnceAsync(CopyGroup group, CopyLink link, string symbol, SharedPositionSide positionSide, List<CopyJournalEntry> tradelessEntriesDesc)
        {
            const string reason = "ChildSymbolNotTradable";
            var mostRecentForThisPosition = tradelessEntriesDesc.FirstOrDefault(x => MatchesPosition(x.MessageJson, symbol, link.Id));
            if (mostRecentForThisPosition != null && GetReasonField(mostRecentForThisPosition.MessageJson) == reason)
                return;

            await _copyJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Warning, CopyJournalEventType.Error,
                before: null, after: new { Symbol = symbol, LinkId = link.Id, PositionSide = positionSide, Reason = reason, Message = $"{symbol}: Symbol auf Childbörse nicht verfügbar - Kopieren ist deaktiviert, bis es dort gelistet ist." });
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
            // places a real reduce-only close order; a client-side disconnect/timeout must not cancel an
            // order already committed to the exchange.
            var ct = CancellationToken.None;
            // Master and Child both run Hedge mode - a symbol can carry independent, simultaneous Long AND
            // Short positions, so the side must be explicit (from the dashboard row the user clicked) to
            // disambiguate which one this close targets.
            //
            // Master-side is intentionally READ-ONLY here (informational only - see MasterStillOpen below).
            // This button must never place an order on the Master: the Master's own trades are opened/closed
            // by an external bot the user runs independently, and this app copying its positions must not
            // also start acting back on it - a close here closing the Master too would fight that bot the
            // next time it re-opens the same position, and (worse) could close a Master position the bot
            // still considers open, corrupting the bot's own state for a position this app has no business
            // touching at all. Only the Child leg - the one this app actually opened - is ever closed here.
            var masterPosition = (await masterClient!.GetPositionsAsync(ct))
                .FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == side && x.PositionSize != 0);
            var childPosition = (await childClient!.GetPositionsAsync(ct))
                .FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == side && x.PositionSize != 0);

            if (childPosition == null)
                return ApiResult.Error(ApiErrors.CopyPositionNotFound);

            var (baseAsset, quoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(childPosition);
            // Closing side is always the opposite of the position's own side - Sell closes a Long, Buy closes a Short.
            var closeSide = side == SharedPositionSide.Short ? SharedOrderSide.Buy : SharedOrderSide.Sell;

            var childMode = await childClient!.GetPositionModeAsync(baseAsset, quoteAsset, ct);
            var childOrderPositionSide = childMode == SharedPositionMode.HedgeMode ? side : (SharedPositionSide?)null;
            var clientOrderId = CopyOrderIds.BuildManual(link!.Id, CopyOrderTag.ManualClose);
            var result = await childClient.PlaceMarketOrderAsync(baseAsset, quoteAsset, closeSide, childPosition.PositionSize, clientOrderId, childPosition.AverageOpenPrice, reduceOnly: true, childOrderPositionSide, ct);
            if (!result.Success)
            {
                // Persisted, not just a transient Snackbar - otherwise the exact exchange error is gone
                // the moment the toast disappears, making a failed manual action impossible to diagnose
                // after the fact.
                await _copyJournal.LogAsync(UserId, group!.Id, null, CopyJournalLevel.Error, CopyJournalEventType.Error,
                    before: null, after: new { Action = "ManualClose", Side = "Child", Symbol = symbol, PositionSide = side, LinkId = link!.Id, ClientOrderId = clientOrderId, Qty = childPosition.PositionSize, ErrorCode = result.Error?.ErrorCode, Message = result.Error?.Message });
                return ApiResult.Error(ApiErrors.OrderPlacementFailed(result.Error?.Message));
            }

            await _copyJournal.LogAsync(UserId, group!.Id, null, CopyJournalLevel.Info, CopyJournalEventType.ManualClose,
                before: null, after: new { Symbol = symbol, PositionSide = side, LinkId = link!.Id, ClosedChild = true, MasterStillOpen = masterPosition != null });

            // The manual close moved real exchange state without going through the normal event pipeline -
            // nudge reconciliation to converge any stale CopyTrade/TP-SL bookkeeping onto the new reality
            // instead of duplicating that logic here.
            _reconciliationTrigger.RequestReconciliation();

            return ApiResult.Ok();
        }

        [HttpPost("groups/{id}/positions/{symbol}/sync")]
        public async Task<ApiResult> SyncPositionAsync(int id, string symbol, int childAccountId, SharedPositionSide side, decimal? slippageTolerancePct = null)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult.Error(error);

            // Deliberately not HttpContext.RequestAborted: this places (and, since the fill-confirmation
            // poll, may take several seconds to confirm) a real exchange order. A client-side disconnect or
            // HttpClient timeout (confirmed live: the UI's 15s timeout can be shorter than this flow now
            // legitimately takes) must not cancel a real, in-flight order operation - the browser giving up
            // on the response is not a reason to abandon money already committed to the exchange.
            var (outcome, syncError) = await _executor.SyncChildToMasterAsync(group!.Id, link!.Id, symbol, side, isAutomatic: false, CancellationToken.None, slippageTolerancePct);
            if (outcome is SyncOutcome.MasterHasNoPosition or SyncOutcome.OrderFailed)
                return ApiResult.Error(syncError!);
            if (outcome == SyncOutcome.AlreadyInSync)
                return ApiResult.Error(ApiErrors.CopyPositionAlreadyInSync);

            _reconciliationTrigger.RequestReconciliation();

            return ApiResult.Ok();
        }

        /// <summary>
        /// Explicit ask: when a manual sync fails with a Bybit price-band rejection (30208/30209), the UI
        /// asks the user whether to retry with a larger slippage tolerance - this records a "no" answer so
        /// that decision (not just the original failure) is visible in the position's Detail history.
        /// A "yes" answer doesn't call this - it just re-calls SyncPositionAsync above with a higher
        /// slippageTolerancePct, which logs its own outcome (success or a fresh failure) either way.
        /// </summary>
        [HttpPost("groups/{id}/positions/{symbol}/sync-retry-declined")]
        public async Task<ApiResult> LogSyncRetryDeclinedAsync(int id, string symbol, int childAccountId, SharedPositionSide side)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult.Error(error);

            await _copyJournal.LogAsync(UserId, group!.Id, null, CopyJournalLevel.Info, CopyJournalEventType.Rejected,
                before: null, after: new { Action = "ManualSync", Symbol = symbol, LinkId = link!.Id, PositionSide = side, Reason = "UserDeclinedTolerantRetry" });

            return ApiResult.Ok();
        }

        /// <summary>
        /// Re-attempts a specific entry previously rejected by one of this link's optional copy-rules
        /// (MinProfitRatePct/MinProfitAmount/MaxSlPct - see RuleEvaluator), bypassing rule evaluation for
        /// this one trade - the "Force Copy" override from doc/Feature Copytrading/
        /// FEATURE_Copytrading_Userstories.md US-5/US-7. Ownership is checked here, not in
        /// CopyTradeExecutor (which has no per-request user context) - the trade must belong to a CopyLink
        /// whose CopyGroup is owned by the current user and matches the route's group id, so a user can
        /// never force-copy a trade belonging to someone else's link by guessing an id.
        /// </summary>
        [HttpPost("groups/{id}/copy-trades/{copyTradeId}/force-copy")]
        public async Task<ApiResult> ForceCopyAsync(int id, int copyTradeId)
        {
            var owned = await _dbContext.CopyTrades
                .AnyAsync(x => x.Id == copyTradeId && x.CopyLink.CopyGroup.Id == id && x.CopyLink.CopyGroup.UserId == UserId);
            if (!owned)
                return ApiResult.Error(ApiErrors.CopyTradeNotFound);

            // Deliberately not HttpContext.RequestAborted - same reasoning as SyncPositionAsync/ClosePositionAsync:
            // this places a real exchange order, a client-side disconnect must not cancel it mid-flight.
            var (success, error) = await _executor.ForceCopyRejectedTradeAsync(copyTradeId, CancellationToken.None);
            if (!success)
                return ApiResult.Error(error!);

            _reconciliationTrigger.RequestReconciliation();
            return ApiResult.Ok();
        }

        /// <summary>
        /// Per-position "Soft-Stop" - blocks new/enlarging entries and mirrored pending entry orders, and
        /// stops mirroring TP/SL changes, for this exact (link, symbol, side) via a CopyLinkSymbolBlock row
        /// with Mode = SoftStop (see GetSymbolStopModeAsync's callers in CopyTradeExecutor). An already-open
        /// position still winds down naturally - Close/PartialClose is still mirrored. Idempotent - a no-op
        /// if already SoftStop; downgrades an existing Paused row back to SoftStop otherwise (a direct-call
        /// path the normal 3-click UI cycle never takes, but kept consistent for API callers).
        /// </summary>
        [HttpPost("groups/{id}/positions/{symbol}/stop-copying")]
        public async Task<ApiResult> StopCopyingPositionAsync(int id, string symbol, int childAccountId, SharedPositionSide side)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult.Error(error);

            await ApplySoftStopBlockAsync(group!, link!, symbol, side);

            return ApiResult.Ok();
        }

        /// <summary>Idempotent upsert of a SoftStop CopyLinkSymbolBlock for (link, symbol, side), journaling
        /// SymbolCopyingStopped only when it actually changes something - shared by StopCopyingPositionAsync
        /// and SetPositionTpSlAsync (which applies this automatically after a manual TP/SL set, so the
        /// reconciliation sweep never reverts the value the user just chose).</summary>
        private async Task ApplySoftStopBlockAsync(CopyGroup group, CopyLink link, string symbol, SharedPositionSide side)
        {
            var block = await _dbContext.CopyLinkSymbolBlocks.SingleOrDefaultAsync(x => x.CopyLinkId == link.Id && x.Symbol == symbol && x.PositionSide == side);
            if (block != null)
            {
                if (block.Mode == CopySymbolStopMode.SoftStop)
                    return;

                block.Mode = CopySymbolStopMode.SoftStop;
            }
            else
            {
                block = new CopyLinkSymbolBlock { CopyLinkId = link.Id, Symbol = symbol, PositionSide = side, Mode = CopySymbolStopMode.SoftStop, CreatedAt = DateTime.UtcNow };
                _dbContext.CopyLinkSymbolBlocks.Add(block);
            }
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.SymbolCopyingStopped,
                before: null, after: new { Symbol = symbol, PositionSide = side, LinkId = link.Id });
        }

        /// <summary>
        /// Manually sets the Child's own Take Profit and/or Stop Loss directly, as an absolute price the user
        /// chooses themselves - bypassing the normal Master-mirrored ratio translation entirely. The Master is
        /// never touched (same posture as ClosePositionAsync's own doc comment: the Master is driven by an
        /// external bot this app must not act back on) - this only ever places/replaces a trigger order on the
        /// Child's own exchange position. Automatically applies a SoftStop block for this (link, symbol, side)
        /// afterwards (explicit product requirement) so the background TP/SL reconciliation sweep - which
        /// otherwise re-derives Child TP/SL from the Master every ~15s - doesn't silently revert this manual
        /// value within seconds of setting it.
        /// </summary>
        [HttpPost("groups/{id}/positions/{symbol}/set-tpsl")]
        public async Task<ApiResult> SetPositionTpSlAsync(int id, string symbol, int childAccountId, SharedPositionSide side, decimal? tpPrice, decimal? slPrice)
        {
            if (tpPrice == null && slPrice == null)
                return ApiResult.Error(ApiErrors.TpSlRequiresAtLeastOneValue);

            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult.Error(error);

            if (group!.MasterTradingMode == TradingMode.Spot)
                return ApiResult.Error(ApiErrors.TpSlNotApplicableToSpot);

            var (_, childClient, clientError) = await CreateClientsAsync(group, childAccountId);
            if (clientError != null)
                return ApiResult.Error(clientError);

            // Deliberately not HttpContext.RequestAborted - same reasoning as Close/Sync/ForceCopy: this
            // places a real exchange order, a client-side disconnect must not cancel it mid-flight.
            var ct = CancellationToken.None;

            var childPosition = (await childClient!.GetPositionsAsync(ct))
                .FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == side && x.PositionSize != 0);
            if (childPosition == null)
                return ApiResult.Error(ApiErrors.CopyPositionNotFound);

            var (baseAsset, quoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(childPosition);
            var positionMode = await childClient.GetPositionModeAsync(baseAsset, quoteAsset, ct);
            var cacheKey = $"{childAccountId}:{group.MasterTradingMode}";

            decimal? roundedTp = null, roundedSl = null;
            string? tpOrderId = null, slOrderId = null;

            if (tpPrice != null)
            {
                roundedTp = await _volumeCalculator.RoundPriceToSymbolStepAsync(childClient, cacheKey, baseAsset, quoteAsset, tpPrice.Value, ct);
                var tpResult = await childClient.SetPositionTpSlAsync(baseAsset, quoteAsset, isTakeProfit: true, roundedTp.Value, positionMode, side, ct);
                if (!tpResult.Success)
                {
                    await _copyJournal.LogAsync(UserId, group.Id, null, CopyJournalLevel.Error, CopyJournalEventType.Error,
                        before: null, after: new { Action = "ManualTpSlSet", Side = "TP", Symbol = symbol, PositionSide = side, LinkId = link!.Id, Message = tpResult.Error?.Message });
                    return ApiResult.Error(ApiErrors.OrderPlacementFailed(tpResult.Error?.Message));
                }
                tpOrderId = tpResult.Data;
            }

            if (slPrice != null)
            {
                roundedSl = await _volumeCalculator.RoundPriceToSymbolStepAsync(childClient, cacheKey, baseAsset, quoteAsset, slPrice.Value, ct);
                var slResult = await childClient.SetPositionTpSlAsync(baseAsset, quoteAsset, isTakeProfit: false, roundedSl.Value, positionMode, side, ct);
                if (!slResult.Success)
                {
                    await _copyJournal.LogAsync(UserId, group.Id, null, CopyJournalLevel.Error, CopyJournalEventType.Error,
                        before: null, after: new { Action = "ManualTpSlSet", Side = "SL", Symbol = symbol, PositionSide = side, LinkId = link!.Id, Message = slResult.Error?.Message });
                    return ApiResult.Error(ApiErrors.OrderPlacementFailed(slResult.Error?.Message));
                }
                slOrderId = slResult.Data;
            }

            // Keep the app's own record of what's actually on the exchange in sync, same convention as
            // CopyTradeExecutor.HandleTpSlEventAsync - every open Copied row for this (link, symbol, side)
            // shares the same position-level TP/SL.
            var entrySide = side == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;
            var openTrades = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link!.Id && x.Symbol == symbol && x.Status == CopyTradeStatus.Copied && x.Side == entrySide)
                .ToListAsync();
            foreach (var trade in openTrades)
            {
                if (roundedTp != null) { trade.TpPrice = roundedTp; trade.ChildTpOrderId = tpOrderId; }
                if (roundedSl != null) { trade.SlPrice = roundedSl; trade.ChildSlOrderId = slOrderId; }
            }
            await _dbContext.SaveChangesAsync();

            await ApplySoftStopBlockAsync(group, link!, symbol, side);

            await _copyJournal.LogAsync(UserId, group.Id, openTrades.FirstOrDefault()?.Id, CopyJournalLevel.Info, CopyJournalEventType.ManualTpSlSet,
                before: null, after: new { Symbol = symbol, PositionSide = side, LinkId = link!.Id, TpPrice = roundedTp, SlPrice = roundedSl });

            return ApiResult.Ok();
        }

        /// <summary>
        /// Searches this Child exchange's real, currently tradable symbol list for a coin whose name doesn't
        /// exist under the Master's own naming on this exchange (ChildSymbolTradable=false) - backs the
        /// positions dashboard's "Map" dialog. Deliberately creates the Child client WITHOUT
        /// applySymbolMapping - this endpoint's whole point is showing the exchange's REAL symbol names,
        /// including one this user may already have mapped for this exact Master coin (the re-mapping case);
        /// a mapping-aware client would rewrite that one entry back to the Master's own name in the results,
        /// hiding the very thing the user is trying to find/change.
        /// </summary>
        [HttpGet("groups/{id}/positions/{symbol}/child-symbol-candidates")]
        public async Task<ApiResult<ApiChildSymbolCandidates>> GetChildSymbolCandidatesAsync(int id, string symbol, int childAccountId)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult<ApiChildSymbolCandidates>.Error(error);

            var childAccount = await _accountResolver.ResolveAsync(UserId, childAccountId);
            if (childAccount == null)
                return ApiResult<ApiChildSymbolCandidates>.Error(ApiErrors.NoApiKeyConfigured);

            var (masterBaseAsset, masterQuoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(symbol);
            if (masterBaseAsset.Length == 0)
                return ApiResult<ApiChildSymbolCandidates>.Error(ApiErrors.UnrecognizedSymbolFormat);

            var ct = HttpContext.RequestAborted;
            var childClient = _clientFactory.Create(childAccount, group!.MasterTradingMode);
            var rules = await childClient.GetAllSymbolRulesAsync(ct);

            var suggestion = await _dbContext.CopySymbolMappings
                .Where(x => x.UserId != UserId && x.ChildExchange == childAccount.Exchange && x.MasterBaseAsset == masterBaseAsset && x.MasterQuoteAsset == masterQuoteAsset)
                .Select(x => new { x.ChildBaseAsset, x.ChildQuoteAsset })
                .FirstOrDefaultAsync();

            return ApiResult<ApiChildSymbolCandidates>.Ok(new ApiChildSymbolCandidates
            {
                Candidates = rules.Where(x => x.Trading)
                    .Select(x => new ApiChildSymbolCandidate { BaseAsset = x.BaseAsset, QuoteAsset = x.QuoteAsset })
                    .OrderBy(x => x.BaseAsset, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                SuggestedBaseAsset = suggestion?.ChildBaseAsset,
                SuggestedQuoteAsset = suggestion?.ChildQuoteAsset
            });
        }

        /// <summary>
        /// Saves (or updates) this user's own CopySymbolMapping for a Master coin whose name doesn't exist
        /// as-is on this Child exchange - scoped to (User, ChildExchange), not this specific link/account, so
        /// it immediately applies to every CopyLink this user has to the same exchange. Upsert on the unique
        /// (UserId, ChildExchange, MasterBaseAsset, MasterQuoteAsset) index, so correcting a mistake is just
        /// calling this again with a different childBaseAsset/childQuoteAsset.
        /// </summary>
        [HttpPost("groups/{id}/positions/{symbol}/symbol-mapping")]
        public async Task<ApiResult> SetSymbolMappingAsync(int id, string symbol, int childAccountId, string childBaseAsset, string childQuoteAsset)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult.Error(error);

            var childAccount = await _accountResolver.ResolveAsync(UserId, childAccountId);
            if (childAccount == null)
                return ApiResult.Error(ApiErrors.NoApiKeyConfigured);

            var (masterBaseAsset, masterQuoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(symbol);
            if (masterBaseAsset.Length == 0)
                return ApiResult.Error(ApiErrors.UnrecognizedSymbolFormat);

            var mapping = await _dbContext.CopySymbolMappings.SingleOrDefaultAsync(x =>
                x.UserId == UserId && x.ChildExchange == childAccount.Exchange && x.MasterBaseAsset == masterBaseAsset && x.MasterQuoteAsset == masterQuoteAsset);
            if (mapping == null)
            {
                mapping = new CopySymbolMapping { UserId = UserId, ChildExchange = childAccount.Exchange, MasterBaseAsset = masterBaseAsset, MasterQuoteAsset = masterQuoteAsset, CreatedAt = DateTime.UtcNow };
                _dbContext.CopySymbolMappings.Add(mapping);
            }
            mapping.ChildBaseAsset = childBaseAsset;
            mapping.ChildQuoteAsset = childQuoteAsset;
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, group!.Id, null, CopyJournalLevel.Info, CopyJournalEventType.SymbolMappingSet,
                before: null, after: new { Symbol = symbol, ChildExchange = childAccount.Exchange, MasterBaseAsset = masterBaseAsset, MasterQuoteAsset = masterQuoteAsset, ChildBaseAsset = childBaseAsset, ChildQuoteAsset = childQuoteAsset });

            return ApiResult.Ok();
        }

        /// <summary>
        /// Per-position "Paused" - the strongest of the two block modes: nothing at all is mirrored for this
        /// (link, symbol, side) anymore, not even Close/PartialClose (unlike SoftStop, which still winds an
        /// existing position down). Idempotent - a no-op if already Paused; upgrades an existing SoftStop row
        /// to Paused otherwise.
        /// </summary>
        [HttpPost("groups/{id}/positions/{symbol}/pause-copying")]
        public async Task<ApiResult> PauseCopyingPositionAsync(int id, string symbol, int childAccountId, SharedPositionSide side)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult.Error(error);

            var block = await _dbContext.CopyLinkSymbolBlocks.SingleOrDefaultAsync(x => x.CopyLinkId == link!.Id && x.Symbol == symbol && x.PositionSide == side);
            if (block != null)
            {
                if (block.Mode == CopySymbolStopMode.Paused)
                    return ApiResult.Ok();

                block.Mode = CopySymbolStopMode.Paused;
            }
            else
            {
                block = new CopyLinkSymbolBlock { CopyLinkId = link!.Id, Symbol = symbol, PositionSide = side, Mode = CopySymbolStopMode.Paused, CreatedAt = DateTime.UtcNow };
                _dbContext.CopyLinkSymbolBlocks.Add(block);
            }
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, group!.Id, null, CopyJournalLevel.Info, CopyJournalEventType.SymbolCopyingPaused,
                before: null, after: new { Symbol = symbol, PositionSide = side, LinkId = link!.Id });

            return ApiResult.Ok();
        }

        /// <summary>Removes the CopyLinkSymbolBlock row set by StopCopyingPositionAsync/PauseCopyingPositionAsync (regardless of which Mode it's currently in), resuming full normal copying for this (link, symbol, side). Idempotent - a no-op if no block exists.</summary>
        [HttpPost("groups/{id}/positions/{symbol}/resume-copying")]
        public async Task<ApiResult> ResumeCopyingPositionAsync(int id, string symbol, int childAccountId, SharedPositionSide side)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult.Error(error);

            var block = await _dbContext.CopyLinkSymbolBlocks.SingleOrDefaultAsync(x => x.CopyLinkId == link!.Id && x.Symbol == symbol && x.PositionSide == side);
            if (block == null)
                return ApiResult.Ok();

            _dbContext.CopyLinkSymbolBlocks.Remove(block);
            await _dbContext.SaveChangesAsync();

            await _copyJournal.LogAsync(UserId, group!.Id, null, CopyJournalLevel.Info, CopyJournalEventType.SymbolCopyingResumed,
                before: null, after: new { Symbol = symbol, PositionSide = side, LinkId = link!.Id });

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

            return (_clientFactory.Create(masterAccount, group.MasterTradingMode), _clientFactory.Create(childAccount, group.MasterTradingMode, applySymbolMapping: true), null);
        }

        private async Task<CopyGroup?> ResolveGroupAsync(int groupId)
        {
            return await _dbContext.CopyGroups.Where(x => x.UserId == UserId && x.Id == groupId)
                .Include(x => x.Links)
                .AsNoTracking()
                .SingleOrDefaultAsync();
        }

        // Matches CopyJournal.LogAsync's on-disk shape exactly: it wraps every logged payload as
        // { Before, After } (see CopyJournal.cs) and serializes enums as strings via JsonStringEnumConverter
        // - deserializing straight into MasterEvent (skipping the Before/After wrapper, without the enum
        // converter) would silently succeed but leave every property at its default (PositionSide always
        // reading back as the default Long) instead of throwing, which is worse than a parse failure.
        private record JournalMessagePayload(MasterEvent? After);

        private static readonly JsonSerializerOptions MasterEventJsonOptions = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

        [HttpGet("groups/{id}/trades-today")]
        public async Task<ApiResult<ApiCopyGroupTradesToday>> GetTradesTodayAsync(int id)
        {
            var group = await ResolveGroupAsync(id);
            if (group == null)
                return ApiResult<ApiCopyGroupTradesToday>.Error(ApiErrors.CopyGroupNotFound);

            var todayUtc = DateTime.UtcNow.Date;

            var childSides = await _dbContext.CopyTrades
                .Where(x => x.CopyLink.CopyGroupId == id && x.CopyLink.CopyGroup.UserId == UserId && x.CreatedAt >= todayUtc)
                .Select(x => x.Side)
                .ToListAsync();
            var childLong = childSides.Count(x => x == SharedOrderSide.Buy);
            var childShort = childSides.Count(x => x == SharedOrderSide.Sell);

            var masterFillMessages = await _dbContext.CopyJournalEntries
                .Where(x => x.CopyGroupId == id && x.UserId == UserId && x.EventType == CopyJournalEventType.MasterEntryFilled && x.Timestamp >= todayUtc)
                .Select(x => x.MessageJson)
                .ToListAsync();

            var masterLong = 0;
            var masterShort = 0;
            foreach (var json in masterFillMessages)
            {
                MasterEvent? evt;
                try
                {
                    evt = JsonSerializer.Deserialize<JournalMessagePayload>(json, MasterEventJsonOptions)?.After;
                }
                catch (JsonException)
                {
                    // Skip a row we can't parse rather than fail the whole request - see the doc comment on
                    // ApiCopyGroupTradesToday for why Master fills are only ever journaled as JSON.
                    continue;
                }
                if (evt == null)
                    continue;

                if (evt.PositionSide == SharedPositionSide.Short)
                    masterShort++;
                else
                    masterLong++;
            }

            return ApiResult<ApiCopyGroupTradesToday>.Ok(new ApiCopyGroupTradesToday
            {
                GroupId = id,
                MasterTotal = masterLong + masterShort,
                MasterLong = masterLong,
                MasterShort = masterShort,
                ChildTotal = childLong + childShort,
                ChildLong = childLong,
                ChildShort = childShort
            });
        }

        [HttpGet("groups/{id}/pnl")]
        public async Task<ApiResult<ApiCopyGroupPnl>> GetPnlAsync(int id)
        {
            var group = await ResolveGroupAsync(id);
            if (group == null)
                return ApiResult<ApiCopyGroupPnl>.Error(ApiErrors.CopyGroupNotFound);

            var ct = HttpContext.RequestAborted;
            var partialFailure = false;

            decimal? masterPnl = null;
            var masterAccount = await _accountResolver.ResolveAsync(UserId, group.MasterAccountId);
            if (masterAccount != null)
            {
                try
                {
                    var masterClient = _clientFactory.Create(masterAccount, group.MasterTradingMode);
                    var masterPositions = await masterClient.GetPositionsAsync(ct);
                    masterPnl = masterPositions.Where(x => x.PositionSize != 0).Sum(x => x.UnrealizedPnl ?? 0m);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to fetch Master unrealized PnL for group {GroupId}", id);
                    partialFailure = true;
                }
            }
            else
            {
                partialFailure = true;
            }

            decimal? childPnl = null;
            foreach (var link in group.Links.Where(x => x.Enabled))
            {
                var childAccount = await _accountResolver.ResolveAsync(UserId, link.ChildAccountId);
                if (childAccount == null)
                {
                    partialFailure = true;
                    continue;
                }

                try
                {
                    var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode, applySymbolMapping: true);
                    var childPositions = await childClient.GetPositionsAsync(ct);
                    childPnl = (childPnl ?? 0m) + childPositions.Where(x => x.PositionSize != 0).Sum(x => x.UnrealizedPnl ?? 0m);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to fetch Child unrealized PnL for group {GroupId}, childAccountId {ChildAccountId}", id, link.ChildAccountId);
                    partialFailure = true;
                }
            }

            return ApiResult<ApiCopyGroupPnl>.Ok(new ApiCopyGroupPnl
            {
                GroupId = id,
                MasterUnrealizedPnl = masterPnl,
                ChildUnrealizedPnl = childPnl,
                PartialFailure = partialFailure
            });
        }

        [HttpGet("groups/{id}/performance")]
        public async Task<ApiResult<ApiCopyGroupPerformance>> GetPerformanceAsync(int id, int? childAccountId = null)
        {
            var group = await ResolveGroupAsync(id);
            if (group == null)
                return ApiResult<ApiCopyGroupPerformance>.Error(ApiErrors.CopyGroupNotFound);

            int? linkId = null;
            if (childAccountId != null)
            {
                var link = group.Links.SingleOrDefault(x => x.ChildAccountId == childAccountId);
                if (link == null)
                    return ApiResult<ApiCopyGroupPerformance>.Error(ApiErrors.CopyLinkNotFound);
                linkId = link.Id;
            }

            var todayUtc = DateTime.UtcNow.Date;
            var groupAgeDays = Math.Max(1, (todayUtc - group.CreatedAt.Date).Days);

            // Master is always exactly one account regardless of the childAccountId filter; Child can span
            // every link in the group when no filter is given, so that side needs a per-link fee lookup -
            // see ProfitFeeCalculator's own doc comment for why this must be applied per-trade, not to the
            // final summed total.
            var masterAccount = await _accountResolver.ResolveAsync(UserId, group.MasterAccountId);
            var feeByLinkId = new Dictionary<int, decimal?>();
            if (linkId != null)
            {
                var childAccount = await _accountResolver.ResolveAsync(UserId, childAccountId!.Value);
                feeByLinkId[linkId.Value] = childAccount?.ForeignFeePct;
            }
            else
            {
                var feeByChildAccountId = await _accountResolver.GetForeignFeePctsAsync(UserId, group.Links.Select(x => x.ChildAccountId));
                foreach (var l in group.Links)
                    feeByLinkId[l.Id] = feeByChildAccountId.GetValueOrDefault(l.ChildAccountId);
            }

            var childClosedQuery = _dbContext.CopyTrades
                .Where(x => x.CopyLink.CopyGroupId == id && x.CopyLink.CopyGroup.UserId == UserId && x.RealizedPnl != null);
            if (linkId != null)
                childClosedQuery = childClosedQuery.Where(x => x.CopyLinkId == linkId.Value);
            var childClosed = await childClosedQuery
                .Select(x => new { x.CopyLinkId, x.RealizedPnl, x.ChildEntryPrice, x.ChildQty, x.LastRealizedAt })
                .ToListAsync();
            var (childSinceStartAbs, childSinceStartPct, childTodayAbs, childTodayPct) = SummarizePerformance(
                childClosed.Select(x => (ProfitFeeCalculator.Apply(x.RealizedPnl!.Value, feeByLinkId[x.CopyLinkId]), (x.ChildEntryPrice ?? 0m) * x.ChildQty, x.LastRealizedAt)), todayUtc);

            var masterClosed = await _dbContext.MasterTrades
                .Where(x => x.CopyGroupId == id && x.RealizedPnl != null)
                .Select(x => new { x.RealizedPnl, x.EntryPrice, x.Qty, x.LastRealizedAt })
                .ToListAsync();
            var (masterSinceStartAbs, masterSinceStartPct, masterTodayAbs, masterTodayPct) = SummarizePerformance(
                masterClosed.Select(x => (ProfitFeeCalculator.Apply(x.RealizedPnl!.Value, masterAccount?.ForeignFeePct), x.EntryPrice * x.Qty, x.LastRealizedAt)), todayUtc);

            return ApiResult<ApiCopyGroupPerformance>.Ok(new ApiCopyGroupPerformance
            {
                GroupId = id,
                MasterSinceStartAbs = masterSinceStartAbs,
                MasterSinceStartPct = masterSinceStartPct,
                MasterTodayAbs = masterTodayAbs,
                MasterTodayPct = masterTodayPct,
                MasterAvgDailyProfit = masterSinceStartAbs / groupAgeDays,
                ChildSinceStartAbs = childSinceStartAbs,
                ChildSinceStartPct = childSinceStartPct,
                ChildTodayAbs = childTodayAbs,
                ChildTodayPct = childTodayPct,
                ChildAvgDailyProfit = childSinceStartAbs / groupAgeDays
            });
        }

        /// <summary>Shared since-start/today abs+pct rollup for either side of GetPerformanceAsync - Pct is
        /// return-on-notional (RealizedPnl / Σ notional), null when notional was zero rather than a
        /// misleading "0%".</summary>
        private static (decimal SinceStartAbs, decimal? SinceStartPct, decimal TodayAbs, decimal? TodayPct) SummarizePerformance(
            IEnumerable<(decimal RealizedPnl, decimal Notional, DateTime? LastRealizedAt)> closedTrades, DateTime todayUtc)
        {
            var all = closedTrades.ToList();
            var sinceStartAbs = all.Sum(x => x.RealizedPnl);
            var sinceStartNotional = all.Sum(x => x.Notional);
            var sinceStartPct = sinceStartNotional > 0 ? sinceStartAbs / sinceStartNotional * 100m : (decimal?)null;

            var today = all.Where(x => x.LastRealizedAt != null && x.LastRealizedAt.Value >= todayUtc).ToList();
            var todayAbs = today.Sum(x => x.RealizedPnl);
            var todayNotional = today.Sum(x => x.Notional);
            var todayPct = todayNotional > 0 ? todayAbs / todayNotional * 100m : (decimal?)null;

            return (sinceStartAbs, sinceStartPct, todayAbs, todayPct);
        }

        [HttpGet("groups/{id}/performance-chart")]
        public async Task<ApiResult<ApiCopyGroupPerformanceChart>> GetPerformanceChartAsync(int id, string period = "30d", int? year = null, int? month = null, int? childAccountId = null)
        {
            var group = await ResolveGroupAsync(id);
            if (group == null)
                return ApiResult<ApiCopyGroupPerformanceChart>.Error(ApiErrors.CopyGroupNotFound);

            int? linkId = null;
            if (childAccountId != null)
            {
                var link = group.Links.SingleOrDefault(x => x.ChildAccountId == childAccountId);
                if (link == null)
                    return ApiResult<ApiCopyGroupPerformanceChart>.Error(ApiErrors.CopyLinkNotFound);
                linkId = link.Id;
            }

            var todayUtc = DateTime.UtcNow.Date;
            DateTime startDate, endDate;
            switch (period)
            {
                case "7d":
                    startDate = todayUtc.AddDays(-6);
                    endDate = todayUtc;
                    break;
                case "90d":
                    startDate = todayUtc.AddDays(-89);
                    endDate = todayUtc;
                    break;
                case "month":
                    if (year == null || month == null)
                        return ApiResult<ApiCopyGroupPerformanceChart>.Error(ErrorType.InvalidParameter, null, "year and month are required for period=month");
                    startDate = new DateTime(year.Value, month.Value, 1, 0, 0, 0, DateTimeKind.Utc);
                    endDate = startDate.AddMonths(1).AddDays(-1);
                    break;
                case "all":
                    startDate = group.CreatedAt.Date;
                    endDate = todayUtc;
                    break;
                case "30d":
                default:
                    startDate = todayUtc.AddDays(-29);
                    endDate = todayUtc;
                    break;
            }

            // Same Master-single/Child-per-link fee resolution as GetPerformanceAsync above.
            var masterAccount = await _accountResolver.ResolveAsync(UserId, group.MasterAccountId);
            var feeByLinkId = new Dictionary<int, decimal?>();
            if (linkId != null)
            {
                var childAccount = await _accountResolver.ResolveAsync(UserId, childAccountId!.Value);
                feeByLinkId[linkId.Value] = childAccount?.ForeignFeePct;
            }
            else
            {
                var feeByChildAccountId = await _accountResolver.GetForeignFeePctsAsync(UserId, group.Links.Select(x => x.ChildAccountId));
                foreach (var l in group.Links)
                    feeByLinkId[l.Id] = feeByChildAccountId.GetValueOrDefault(l.ChildAccountId);
            }

            var childDailyQuery = _dbContext.CopyTrades
                .Where(x => x.CopyLink.CopyGroupId == id && x.CopyLink.CopyGroup.UserId == UserId
                    && x.RealizedPnl != null && x.LastRealizedAt != null
                    && x.LastRealizedAt.Value.Date >= startDate && x.LastRealizedAt.Value.Date <= endDate);
            if (linkId != null)
                childDailyQuery = childDailyQuery.Where(x => x.CopyLinkId == linkId.Value);
            // Materialized first (rather than summing inside the EF query) so the fee can be applied per
            // trade before grouping - see ProfitFeeCalculator's own doc comment.
            var childRows = await childDailyQuery
                .Select(x => new { x.CopyLinkId, x.LastRealizedAt, x.RealizedPnl })
                .ToListAsync();
            var childByDate = childRows
                .GroupBy(x => x.LastRealizedAt!.Value.Date)
                .ToDictionary(g => g.Key, g => g.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl!.Value, feeByLinkId[x.CopyLinkId])));

            var masterRows = await _dbContext.MasterTrades
                .Where(x => x.CopyGroupId == id
                    && x.RealizedPnl != null && x.LastRealizedAt != null
                    && x.LastRealizedAt.Value.Date >= startDate && x.LastRealizedAt.Value.Date <= endDate)
                .Select(x => new { x.LastRealizedAt, x.RealizedPnl })
                .ToListAsync();
            var masterByDate = masterRows
                .GroupBy(x => x.LastRealizedAt!.Value.Date)
                .ToDictionary(g => g.Key, g => g.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl!.Value, masterAccount?.ForeignFeePct)));

            var dates = new List<DateTime>();
            var masterCumulative = new List<decimal>();
            var childCumulative = new List<decimal>();
            var masterRunning = 0m;
            var childRunning = 0m;
            for (var day = startDate; day <= endDate; day = day.AddDays(1))
            {
                masterRunning += masterByDate.GetValueOrDefault(day, 0m);
                childRunning += childByDate.GetValueOrDefault(day, 0m);
                dates.Add(day);
                masterCumulative.Add(masterRunning);
                childCumulative.Add(childRunning);
            }

            return ApiResult<ApiCopyGroupPerformanceChart>.Ok(new ApiCopyGroupPerformanceChart
            {
                GroupId = id,
                Dates = dates.ToArray(),
                MasterCumulativeAbs = masterCumulative.ToArray(),
                ChildCumulativeAbs = childCumulative.ToArray()
            });
        }

        /// <summary>Live account-level balance snapshot for the Child dashboard - Equity/Wallet
        /// Balance/Available Margin/Unrealized P&amp;L come from one Bybit-native call
        /// (IChildTradingClient.GetAccountBalanceSummaryAsync), Activated Coins is the distinct count of
        /// currently open position symbols from the already-existing GetPositionsAsync. Not persisted - a
        /// failed exchange call returns Available = false rather than a partial/misleading result.</summary>
        [HttpGet("groups/{id}/child-balance")]
        public async Task<ApiResult<ApiChildAccountBalance>> GetChildBalanceAsync(int id, int childAccountId)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult<ApiChildAccountBalance>.Error(error);

            var childAccount = await _accountResolver.ResolveAsync(UserId, childAccountId);
            if (childAccount == null)
                return ApiResult<ApiChildAccountBalance>.Ok(new ApiChildAccountBalance { Available = false });

            var ct = HttpContext.RequestAborted;
            var childClient = _clientFactory.Create(childAccount, group!.MasterTradingMode, applySymbolMapping: true);

            try
            {
                var summary = await childClient.GetAccountBalanceSummaryAsync(ct);
                var positions = await childClient.GetPositionsAsync(ct);
                var activatedCoins = positions.Where(x => x.PositionSize != 0).Select(x => x.Symbol).Distinct().Count();

                if (summary == null)
                    return ApiResult<ApiChildAccountBalance>.Ok(new ApiChildAccountBalance { Available = false, ActivatedCoins = activatedCoins });

                return ApiResult<ApiChildAccountBalance>.Ok(new ApiChildAccountBalance
                {
                    Available = true,
                    Equity = summary.Equity,
                    WalletBalance = summary.WalletBalance,
                    AvailableMargin = summary.AvailableMargin,
                    UnrealizedPnl = summary.UnrealizedPnl,
                    ActivatedCoins = activatedCoins
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch Child account balance for group {GroupId}, childAccountId {ChildAccountId}", id, childAccountId);
                return ApiResult<ApiChildAccountBalance>.Ok(new ApiChildAccountBalance { Available = false });
            }
        }

        /// <summary>Non-cumulative per-day realized PnL for a single Child link within one calendar month -
        /// the Trading Calendar. Same daily-grouping query shape as GetPerformanceChartAsync, just scoped to
        /// a month grid instead of a rolling window and returned per-day rather than as a running total.
        /// Only days with at least one close are included - a missing date means no data, not zero.</summary>
        [HttpGet("groups/{id}/child-calendar")]
        public async Task<ApiResult<IEnumerable<ApiCopyChildCalendarDay>>> GetChildCalendarAsync(int id, int childAccountId, int year, int month)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult<IEnumerable<ApiCopyChildCalendarDay>>.Error(error);

            var startDate = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
            var endDate = startDate.AddMonths(1).AddDays(-1);

            var childAccount = await _accountResolver.ResolveAsync(UserId, childAccountId);
            var rows = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link!.Id && x.RealizedPnl != null && x.LastRealizedAt != null
                    && x.LastRealizedAt.Value.Date >= startDate && x.LastRealizedAt.Value.Date <= endDate)
                .Select(x => new { x.LastRealizedAt, x.RealizedPnl })
                .ToListAsync();
            var days = rows
                .GroupBy(x => x.LastRealizedAt!.Value.Date)
                .Select(g => new ApiCopyChildCalendarDay { Date = g.Key, RealizedPnl = g.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl!.Value, childAccount?.ForeignFeePct)) })
                .ToList();

            return ApiResult<IEnumerable<ApiCopyChildCalendarDay>>.Ok(days);
        }

        /// <summary>Realized PnL summed per symbol for a single Child link, within the requested period - the
        /// P&amp;L-per-coin bar list.</summary>
        [HttpGet("groups/{id}/child-pnl-by-symbol")]
        public async Task<ApiResult<IEnumerable<ApiCopyChildSymbolPnl>>> GetChildPnlBySymbolAsync(int id, int childAccountId, string period = "7d")
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult<IEnumerable<ApiCopyChildSymbolPnl>>.Error(error);

            var todayUtc = DateTime.UtcNow.Date;
            DateTime? startDate = period switch
            {
                "1d" => todayUtc,
                "7d" => todayUtc.AddDays(-6),
                "30d" => todayUtc.AddDays(-29),
                _ => null // "all"
            };

            var query = _dbContext.CopyTrades.Where(x => x.CopyLinkId == link!.Id && x.RealizedPnl != null && x.LastRealizedAt != null);
            if (startDate != null)
                query = query.Where(x => x.LastRealizedAt!.Value.Date >= startDate.Value);

            var childAccount = await _accountResolver.ResolveAsync(UserId, childAccountId);
            var rows = await query.Select(x => new { x.Symbol, x.RealizedPnl }).ToListAsync();
            var bySymbol = rows
                .GroupBy(x => x.Symbol)
                .Select(g => new ApiCopyChildSymbolPnl { Symbol = g.Key, RealizedPnl = g.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl!.Value, childAccount?.ForeignFeePct)) })
                .ToList();

            return ApiResult<IEnumerable<ApiCopyChildSymbolPnl>>.Ok(bySymbol.OrderByDescending(x => Math.Abs(x.RealizedPnl)));
        }

        /// <summary>Closed-trade reconciliation rows only - Master vs. Child, for auditing whether
        /// Copytrading actually executed correctly. See GetOrderHistoryAsync for the same join including
        /// still-open trades.</summary>
        [HttpGet("groups/{id}/pnl-history")]
        public async Task<ApiResult<ApiCopyReconciliationPage>> GetPnlHistoryAsync(int id, int childAccountId, int page = 1, int pageSize = 50)
            => await GetReconciliationPageAsync(id, childAccountId, includeOpen: false, page, pageSize);

        /// <summary>Same Master/Child reconciliation join as GetPnlHistoryAsync, but including still-open
        /// trades (Status = Pending on those rows) - not literal individual-fill granularity, one row per
        /// MasterTrade/CopyTrade lifecycle same as the P&amp;L tab.</summary>
        [HttpGet("groups/{id}/order-history")]
        public async Task<ApiResult<ApiCopyReconciliationPage>> GetOrderHistoryAsync(int id, int childAccountId, int page = 1, int pageSize = 50)
            => await GetReconciliationPageAsync(id, childAccountId, includeOpen: true, page, pageSize);

        /// <summary>
        /// Shared implementation behind GetPnlHistoryAsync/GetOrderHistoryAsync. Joins MasterTrades and
        /// CopyTrades by MasterTrade.ExchangeOrderId == CopyTrade.MasterOrderId (exact, already-unique key -
        /// no time-window/heuristic matching needed), sorts the merged rows descending by whichever side's
        /// close time (or, for a still-open row, creation time) is more recent, pages the result, and only
        /// then fetches live fee data for the rows actually being returned - batched per distinct symbol so
        /// a page with many rows on the same few symbols doesn't make one exchange call per row.
        /// </summary>
        private async Task<ApiResult<ApiCopyReconciliationPage>> GetReconciliationPageAsync(int id, int childAccountId, bool includeOpen, int page, int pageSize)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childAccountId);
            if (error != null)
                return ApiResult<ApiCopyReconciliationPage>.Error(error);

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            var ct = HttpContext.RequestAborted;

            // Grows with page - cheap, local, indexed reads (no exchange calls yet); fine for v1, see the
            // plan's own note on a possible future keyset-pagination optimization if a group's history ever
            // gets large enough for this to matter. +1 beyond the exact page window so HasMore can actually
            // be computed - fetching exactly windowStart+pageSize from each side would make "is there more"
            // unanswerable (the merge could only ever produce at most that many rows, never more, so a naive
            // Count > windowStart+pageSize check would always be false regardless of how much real history
            // exists beyond it).
            var fetchCount = page * pageSize + 1;

            var masterQuery = _dbContext.MasterTrades.Where(x => x.CopyGroupId == id);
            if (!includeOpen)
                masterQuery = masterQuery.Where(x => x.Status == MasterTradeStatus.Closed);
            var masterRows = await masterQuery
                .OrderByDescending(x => x.ClosedAt ?? x.CreatedAt)
                .Take(fetchCount)
                .AsNoTracking()
                .ToListAsync(ct);

            var childQuery = _dbContext.CopyTrades.Where(x => x.CopyLinkId == link!.Id);
            if (!includeOpen)
                childQuery = childQuery.Where(x => x.Status == CopyTradeStatus.Closed);

            // PositionReconciliationService marks a CopyTrade Closed in two pure-bookkeeping paths - a
            // "both sides already flat, nothing to reconcile" stale-trade cleanup, and a bootstrapped
            // position (predates tracking) that the Master exits before ever actually getting mirrored -
            // neither ever records a real fill, so ChildQty stays 0 and RealizedPnl stays null forever.
            // These carry zero audit value and can vastly outnumber genuine trades (observed live: 1698 of
            // 1777 closed rows on one link), so they're excluded here rather than in the UI. A row that DID
            // have a real ChildQty but still has no RealizedPnl (closed outside the copy engine's own
            // exit-handling, e.g. manually on the exchange) is kept - "we know it closed, PnL unknown" is
            // still a meaningful audit signal.
            childQuery = childQuery.Where(x => !(x.Status == CopyTradeStatus.Closed && x.ChildQty == 0 && x.RealizedPnl == null));

            var childRows = await childQuery
                .OrderByDescending(x => x.ClosedAt ?? x.CreatedAt)
                .Take(fetchCount)
                .AsNoTracking()
                .ToListAsync(ct);

            var merged = MergeAndSort(masterRows, childRows);

            var windowStart = (page - 1) * pageSize;
            var pageRows = merged.Skip(windowStart).Take(pageSize).ToList();
            var hasMore = merged.Count > windowStart + pageSize;

            // Live fee fetch, ONLY for the rows on this page, batched per distinct symbol - separately for
            // Master (its own account) and Child (a different account).
            var masterAccount = await _accountResolver.ResolveAsync(UserId, group!.MasterAccountId);
            var masterFeesBySymbol = new Dictionary<string, IReadOnlyDictionary<string, decimal>>(StringComparer.OrdinalIgnoreCase);
            if (masterAccount != null)
            {
                foreach (var symbolGroup in pageRows.Where(x => x.Master != null).GroupBy(x => x.Master!.Symbol))
                {
                    var sample = symbolGroup.First().Master!;
                    masterFeesBySymbol[symbolGroup.Key] = await _feeHistoryClient.GetFeesByOrderIdAsync(masterAccount, group.MasterTradingMode, sample.BaseAsset, sample.QuoteAsset, limit: 100, ct);
                }
            }

            var childAccount = await _accountResolver.ResolveAsync(UserId, childAccountId);
            var childFeesBySymbol = new Dictionary<string, IReadOnlyDictionary<string, decimal>>(StringComparer.OrdinalIgnoreCase);
            if (childAccount != null)
            {
                foreach (var symbolGroup in pageRows.Where(x => x.Child != null).GroupBy(x => x.Child!.Symbol))
                {
                    var sample = symbolGroup.First().Child!;
                    childFeesBySymbol[symbolGroup.Key] = await _feeHistoryClient.GetFeesByOrderIdAsync(childAccount, group.MasterTradingMode, sample.BaseAsset, sample.QuoteAsset, limit: 100, ct);
                }
            }

            var items = pageRows.Select(x => BuildReconciliationRow(x.Master, x.Child, masterFeesBySymbol, childFeesBySymbol, link!.Factor, masterAccount?.ForeignFeePct, childAccount?.ForeignFeePct)).ToList();

            return ApiResult<ApiCopyReconciliationPage>.Ok(new ApiCopyReconciliationPage { Items = items, HasMore = hasMore });
        }

        /// <summary>Outer join by MasterTrade.Id == CopyTrade.MasterTradeId - a real FK populated by every
        /// CopyTrade-creation path (see doc/Feature Copytrading/PLAN_MasterChild_Row_Linking.md), independent
        /// of whatever synthetic marker (BOOTSTRAP-..., CPY-... manual-sync id, reconcile-autorecovery|...)
        /// that path also writes into MasterOrderId for its own idempotency purposes. Falls back to the old
        /// MasterOrderId==ExchangeOrderId string match, but only among Child rows with no MasterTradeId at
        /// all - i.e. only for rows created before this FK existed; never as a second chance for rows the FK
        /// join already had a shot at. When more than one Child row shares a MasterTradeId (e.g. an
        /// auto-recovery attempt that got rejected, sitting alongside the row that actually got copied),
        /// shows only a Copied/Closed row over a Rejected one on the merged line - the user wants to see the
        /// real trade, not the rejection - and the losing row(s) are dropped entirely rather than appended as
        /// their own orphan "unmatched" rows: they're redundant history for the same already-represented
        /// position, not a second real trade. Sorted descending by whichever side's ClosedAt (or CreatedAt
        /// while still open) is more recent - a Master-only or Child-only row uses its own single available
        /// time, interleaved among the matched rows on that same axis rather than being appended separately.</summary>
        private static List<(MasterTrade? Master, CopyTrade? Child)> MergeAndSort(List<MasterTrade> masterRows, List<CopyTrade> childRows)
        {
            var childByMasterTradeId = childRows.Where(x => x.MasterTradeId != null).ToLookup(x => x.MasterTradeId!.Value);
            var childByMasterOrderId = childRows.Where(x => x.MasterTradeId == null).ToLookup(x => x.MasterOrderId);
            var matchedChildIds = new HashSet<int>();
            var merged = new List<(MasterTrade? Master, CopyTrade? Child)>();
            foreach (var m in masterRows)
            {
                var candidates = childByMasterTradeId[m.Id].ToList();
                CopyTrade? c;
                if (candidates.Count > 0)
                {
                    c = candidates
                        .OrderByDescending(x => x.Status is CopyTradeStatus.Copied or CopyTradeStatus.Closed)
                        .ThenByDescending(x => x.CreatedAt)
                        .First();
                    // Every candidate is "spoken for" by this Master row, not just the one actually shown -
                    // an unpicked Rejected attempt for the same position must not also appear as an orphan.
                    foreach (var candidate in candidates)
                        matchedChildIds.Add(candidate.Id);
                }
                else
                {
                    c = childByMasterOrderId[m.ExchangeOrderId].FirstOrDefault();
                    if (c != null)
                        matchedChildIds.Add(c.Id);
                }
                merged.Add((m, c));
            }
            foreach (var c in childRows.Where(x => !matchedChildIds.Contains(x.Id)))
                merged.Add((null, c));

            return merged
                .OrderByDescending(x =>
                {
                    var masterTime = x.Master?.ClosedAt ?? x.Master?.CreatedAt;
                    var childTime = x.Child?.ClosedAt ?? x.Child?.CreatedAt;
                    if (masterTime == null) return childTime ?? DateTime.MinValue;
                    if (childTime == null) return masterTime.Value;
                    return masterTime.Value > childTime.Value ? masterTime.Value : childTime.Value;
                })
                .ToList();
        }

        private static ApiCopyReconciliationRow BuildReconciliationRow(MasterTrade? master, CopyTrade? child,
            Dictionary<string, IReadOnlyDictionary<string, decimal>> masterFeesBySymbol, Dictionary<string, IReadOnlyDictionary<string, decimal>> childFeesBySymbol, decimal factor,
            decimal? masterFeePct, decimal? childFeePct)
        {
            // Fee-adjusted (ProfitFeeCalculator.Apply) for what's actually displayed - Pct is derived from
            // the adjusted Abs value too, so the two columns never disagree. The RAW master?.RealizedPnl/
            // child?.RealizedPnl still goes into ComputeStatus below - that comparison exists to catch a
            // genuine Master-vs-Child execution mismatch and must not be confused by an unrelated fee cut.
            decimal? masterProfitAbs = master?.RealizedPnl != null ? ProfitFeeCalculator.Apply(master.RealizedPnl.Value, masterFeePct) : null;
            decimal? childProfitAbs = child?.RealizedPnl != null ? ProfitFeeCalculator.Apply(child.RealizedPnl.Value, childFeePct) : null;

            decimal? masterValue = master?.ExitPrice != null ? master.Qty * master.ExitPrice.Value : null;
            var masterNotional = master != null ? master.EntryPrice * master.Qty : 0m;
            decimal? masterProfitPct = masterProfitAbs != null && masterNotional != 0
                ? masterProfitAbs.Value / masterNotional * 100m
                : null;

            decimal? masterFees = null;
            var masterFeesApproximate = false;
            if (master != null && masterFeesBySymbol.TryGetValue(master.Symbol, out var masterFeeDict))
                (masterFees, masterFeesApproximate) = LookupMasterFee(master, masterFeeDict);

            decimal? childValue = child?.ChildExitPrice != null ? child.ChildQty * child.ChildExitPrice.Value : null;
            var childNotional = child?.ChildEntryPrice != null ? child.ChildEntryPrice.Value * child.ChildQty : 0m;
            decimal? childProfitPct = childProfitAbs != null && childNotional != 0
                ? childProfitAbs.Value / childNotional * 100m
                : null;

            decimal? childFees = null;
            if (child != null && childFeesBySymbol.TryGetValue(child.Symbol, out var childFeeDict))
                childFees = SumKnownFees(childFeeDict, child.ChildEntryOrderId, child.ChildExitOrderId);

            var status = CopyReconciliationCalculator.ComputeStatus(master != null, child != null, master?.Status, child?.Status, master?.RealizedPnl, child?.RealizedPnl, factor);

            return new ApiCopyReconciliationRow
            {
                Symbol = master?.Symbol ?? child!.Symbol,
                PositionSide = master?.PositionSide ?? (child!.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long),

                HasMasterTrade = master != null,
                MasterStatus = master?.Status.ToString(),
                MasterQty = master?.Qty,
                MasterValue = masterValue,
                MasterProfitAbs = masterProfitAbs,
                MasterProfitPct = masterProfitPct,
                MasterFeesUsdt = masterFees,
                MasterFeesApproximate = masterFeesApproximate,
                MasterClosedAt = master?.ClosedAt,
                MasterCreatedAt = master?.CreatedAt ?? default,

                HasChildTrade = child != null,
                ChildStatus = child?.Status.ToString(),
                ChildQty = child?.ChildQty,
                ChildValue = childValue,
                ChildProfitAbs = childProfitAbs,
                ChildProfitPct = childProfitPct,
                ChildFeesUsdt = childFees,
                ChildClosedAt = child?.ClosedAt,
                ChildCreatedAt = child?.CreatedAt ?? default,
                ChildClosedIndependently = child?.ClosedIndependentlyOfMaster ?? false,

                Status = status
            };
        }

        /// <summary>Sums entry + exit fee for the Master's close, when both are known. The exit portion is
        /// only ever findable when the exit was detected via a real order-fill event (a real order id) - an
        /// exit detected via the poll-based position-diff path has no real order id at all (see
        /// MasterTrade.ExitOrderId's own doc comment), so this simply reports the entry fee alone in that
        /// case (rather than guessing) and flags the result as approximate.</summary>
        private static (decimal? Fee, bool Approximate) LookupMasterFee(MasterTrade master, IReadOnlyDictionary<string, decimal> feeDict)
        {
            decimal entryFee = 0m, exitFee = 0m;
            var hasEntry = feeDict.TryGetValue(master.ExchangeOrderId, out entryFee);
            var hasExit = master.ExitOrderId != null && master.ExitOrderId != master.ExchangeOrderId && feeDict.TryGetValue(master.ExitOrderId, out exitFee);

            if (!hasEntry && !hasExit)
                return (null, true);

            return (entryFee + exitFee, !hasExit);
        }

        /// <summary>Sums whichever of the given order ids are actually present in the fetched fee dict - null
        /// (not zero) only when NEITHER is found at all, so a genuinely-zero fee is never confused with
        /// "unknown".</summary>
        private static decimal? SumKnownFees(IReadOnlyDictionary<string, decimal> feeDict, string? entryOrderId, string? exitOrderId)
        {
            decimal entryFee = 0m, exitFee = 0m;
            var hasEntry = entryOrderId != null && feeDict.TryGetValue(entryOrderId, out entryFee);
            var hasExit = exitOrderId != null && exitOrderId != entryOrderId && feeDict.TryGetValue(exitOrderId, out exitFee);
            if (!hasEntry && !hasExit)
                return null;

            return entryFee + exitFee;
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
            RequiresManualSync = link.RequiresManualSync,
            OutOfSyncRecoveryMode = link.OutOfSyncRecoveryMode,
            CopyingStopped = link.CopyingStopped,
            EquityGuardEnabled = link.EquityGuardEnabled,
            EquityGuardMaxLossPct = link.EquityGuardMaxLossPct,
            EquityGuardMaxLossAbs = link.EquityGuardMaxLossAbs,
            DefaultTpPct = link.DefaultTpPct,
            DefaultSlPct = link.DefaultSlPct,
            MaxLeverage = link.MaxLeverage,
            HideNonTradableSymbols = link.HideNonTradableSymbols
        };

        private static object ToLinkSnapshot(CopyLink link) => new
        {
            link.ChildAccountId,
            link.Factor,
            link.MinProfitRatePct,
            link.MinProfitAmount,
            link.MaxSlPct,
            link.TrailingSlPct,
            link.Enabled,
            link.OutOfSyncRecoveryMode,
            link.EquityGuardEnabled,
            link.EquityGuardMaxLossPct,
            link.EquityGuardMaxLossAbs,
            link.CopyingStopped,
            link.DefaultTpPct,
            link.DefaultSlPct,
            link.MaxLeverage
        };
    }
}
