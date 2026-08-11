using CryptoExchange.Net.Objects;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Controllers
{
    /// <summary>Signal-Trading's CRUD surface for SignalGroups/SignalLinks/SignalLinkSymbolBlocks - modeled
    /// directly on CopyController's own Group/Link/SymbolBlock endpoints (ST-3). Execution (actually running
    /// signals against these links) lands in ST-4 - this controller is configuration-only, same scope as
    /// CopyController's own group/link management endpoints.</summary>
    [ApiController]
    [Route("[controller]")]
    public class SignalController : ApiController
    {
        private readonly ILogger _logger;
        private readonly IAccountResolver _accountResolver;
        private readonly ISignalJournal _journal;
        private readonly SignalTradeExecutor _executor;

        public SignalController(ILogger<SignalController> logger, TrackerContext dbContext, IAccountResolver accountResolver, ISignalJournal journal, SignalTradeExecutor executor) : base(dbContext)
        {
            _logger = logger;
            _accountResolver = accountResolver;
            _journal = journal;
            _executor = executor;
        }

        [HttpGet("groups")]
        public async Task<ApiResultPaged<IEnumerable<ApiSignalGroup>>> ListGroupsAsync(int page = 1, int pageSize = 10)
        {
            var query = _dbContext.SignalGroups.Where(x => x.UserId == UserId).OrderBy(x => x.Name);

            var total = await query.CountAsync();
            var groups = await query.Skip((page - 1) * pageSize).Take(pageSize)
                .Include(x => x.SignalSource)
                .Include(x => x.Links).ThenInclude(x => x.ChildApiKey)
                .AsNoTracking()
                .ToListAsync();

            return ApiResultPaged<IEnumerable<ApiSignalGroup>>.Ok(page, pageSize, total, groups.Select(ToApiSignalGroup));
        }

        [HttpGet("groups/{id}")]
        public async Task<ApiResult<ApiSignalGroupDetails>> GetGroupAsync(int id)
        {
            var group = await _dbContext.SignalGroups
                .Where(x => x.UserId == UserId && x.Id == id)
                .Include(x => x.SignalSource)
                .Include(x => x.Links).ThenInclude(x => x.ChildApiKey)
                .Include(x => x.Links).ThenInclude(x => x.SymbolBlocks)
                .AsNoTracking()
                .SingleOrDefaultAsync();
            if (group == null)
                return ApiResult<ApiSignalGroupDetails>.Error(ApiErrors.SignalGroupNotFound);

            return ApiResult<ApiSignalGroupDetails>.Ok(ToApiSignalGroupDetails(group));
        }

        [HttpPost("groups")]
        public async Task<ApiResult<int>> AddGroupAsync(AddSignalGroupRequest request)
        {
            var source = await _dbContext.SignalSources.Where(x => x.UserId == UserId && x.Id == request.SignalSourceId).SingleOrDefaultAsync();
            if (source == null)
                return ApiResult<int>.Error(ApiErrors.SignalSourceNotFound);

            var group = new SignalGroup
            {
                UserId = UserId,
                SignalSourceId = request.SignalSourceId,
                Name = request.Name,
                Status = SignalGroupStatus.Active,
                CreatedAt = DateTime.UtcNow
            };
            _dbContext.SignalGroups.Add(group);
            await _dbContext.SaveChangesAsync();

            await _journal.LogAsync(UserId, source.Id, group.Id, SignalJournalLevel.Info, SignalJournalEventType.GroupCreated,
                before: null, after: new { group.Name, group.SignalSourceId });

            return ApiResult<int>.Ok(group.Id);
        }

        [HttpPut("groups/{id}")]
        public async Task<ApiResult> UpdateGroupAsync(int id, UpdateSignalGroupRequest request)
        {
            var group = await _dbContext.SignalGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult.Error(ApiErrors.SignalGroupNotFound);

            var before = new { group.Name };
            group.Name = request.Name;
            await _dbContext.SaveChangesAsync();

            await _journal.LogAsync(UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.GroupUpdated, before, new { group.Name });
            return ApiResult.Ok();
        }

        [HttpDelete("groups/{id}")]
        public async Task<ApiResult> DeleteGroupAsync(int id)
        {
            var group = await _dbContext.SignalGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult.Ok();

            // Unlike CopyController.DeleteGroupAsync, there's no SignalTrades table yet (ST-4) to check for
            // open positions against - nothing to block deletion on until execution exists.
            await _journal.LogAsync(UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.GroupDeleted, before: new { group.Name }, after: null);

            _dbContext.SignalGroups.Remove(group);
            await _dbContext.SaveChangesAsync();
            return ApiResult.Ok();
        }

        [HttpPost("groups/{id}/pause")]
        public async Task<ApiResult> PauseGroupAsync(int id)
        {
            var group = await _dbContext.SignalGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult.Error(ApiErrors.SignalGroupNotFound);
            if (group.Status == SignalGroupStatus.Paused)
                return ApiResult.Ok();

            group.Status = SignalGroupStatus.Paused;
            await _dbContext.SaveChangesAsync();

            await _journal.LogAsync(UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.GroupPaused,
                before: new { Status = SignalGroupStatus.Active }, after: new { Status = SignalGroupStatus.Paused });
            return ApiResult.Ok();
        }

        [HttpPost("groups/{id}/resume")]
        public async Task<ApiResult> ResumeGroupAsync(int id)
        {
            var group = await _dbContext.SignalGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult.Error(ApiErrors.SignalGroupNotFound);
            if (group.Status == SignalGroupStatus.Active)
                return ApiResult.Ok();

            group.Status = SignalGroupStatus.Active;
            await _dbContext.SaveChangesAsync();

            await _journal.LogAsync(UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.GroupResumed,
                before: new { Status = SignalGroupStatus.Paused }, after: new { Status = SignalGroupStatus.Active });
            return ApiResult.Ok();
        }

        [HttpPost("groups/{id}/links")]
        public async Task<ApiResult<int>> AddLinkAsync(int id, AddSignalLinkRequest request)
        {
            var group = await _dbContext.SignalGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult<int>.Error(ApiErrors.SignalGroupNotFound);

            var sizingError = ValidateSizing(request.SizingMode, request.SizingValue);
            if (sizingError != null)
                return ApiResult<int>.Error(sizingError);

            var ruleError = ValidateOptionalRules(request.MaxSlDistancePct, request.DailyOpenLimit, request.EquityGuardMaxLossPct, request.EquityGuardMaxLossAbs);
            if (ruleError != null)
                return ApiResult<int>.Error(ruleError);

            var child = await _accountResolver.ResolveAsync(UserId, request.ChildApiKeyId);
            if (child == null)
                return ApiResult<int>.Error(ApiErrors.NoApiKeyConfigured);

            var duplicate = await _dbContext.SignalLinks.AnyAsync(x => x.SignalGroupId == id && x.ChildApiKeyId == request.ChildApiKeyId);
            if (duplicate)
                return ApiResult<int>.Error(ApiErrors.DuplicateChildInSignalGroup);

            var link = new SignalLink
            {
                SignalGroupId = id,
                ChildApiKeyId = request.ChildApiKeyId,
                Enabled = request.Enabled,
                SizingMode = request.SizingMode,
                SizingValue = request.SizingValue,
                MaxSlDistancePct = request.MaxSlDistancePct,
                DailyOpenLimit = request.DailyOpenLimit,
                ApprovalRequired = request.ApprovalRequired,
                EquityGuardEnabled = request.EquityGuardEnabled,
                EquityGuardMaxLossPct = request.EquityGuardMaxLossPct,
                EquityGuardMaxLossAbs = request.EquityGuardMaxLossAbs
            };
            _dbContext.SignalLinks.Add(link);
            await _dbContext.SaveChangesAsync();

            await _journal.LogAsync(UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.LinkCreated, before: null, after: ToLinkSnapshot(link));
            return ApiResult<int>.Ok(link.Id);
        }

        [HttpPut("groups/{id}/links/{linkId}")]
        public async Task<ApiResult> UpdateLinkAsync(int id, int linkId, UpdateSignalLinkRequest request)
        {
            var link = await _dbContext.SignalLinks.Where(x => x.Id == linkId && x.SignalGroupId == id && x.SignalGroup.UserId == UserId).SingleOrDefaultAsync();
            if (link == null)
                return ApiResult.Error(ApiErrors.SignalLinkNotFound);

            var sizingError = ValidateSizing(request.SizingMode, request.SizingValue);
            if (sizingError != null)
                return ApiResult.Error(sizingError);

            var ruleError = ValidateOptionalRules(request.MaxSlDistancePct, request.DailyOpenLimit, request.EquityGuardMaxLossPct, request.EquityGuardMaxLossAbs);
            if (ruleError != null)
                return ApiResult.Error(ruleError);

            var before = ToLinkSnapshot(link);

            link.Enabled = request.Enabled;
            link.SizingMode = request.SizingMode;
            link.SizingValue = request.SizingValue;
            link.MaxSlDistancePct = request.MaxSlDistancePct;
            link.DailyOpenLimit = request.DailyOpenLimit;
            link.ApprovalRequired = request.ApprovalRequired;
            link.EquityGuardEnabled = request.EquityGuardEnabled;
            link.EquityGuardMaxLossPct = request.EquityGuardMaxLossPct;
            link.EquityGuardMaxLossAbs = request.EquityGuardMaxLossAbs;
            link.OpeningStopped = request.OpeningStopped;
            await _dbContext.SaveChangesAsync();

            var group = await _dbContext.SignalGroups.SingleAsync(x => x.Id == id);
            await _journal.LogAsync(UserId, group.SignalSourceId, id, SignalJournalLevel.Info, SignalJournalEventType.LinkUpdated, before, ToLinkSnapshot(link));
            return ApiResult.Ok();
        }

        [HttpDelete("groups/{id}/links/{linkId}")]
        public async Task<ApiResult> DeleteLinkAsync(int id, int linkId)
        {
            var link = await _dbContext.SignalLinks.Where(x => x.Id == linkId && x.SignalGroupId == id && x.SignalGroup.UserId == UserId).SingleOrDefaultAsync();
            if (link == null)
                return ApiResult.Ok();

            var group = await _dbContext.SignalGroups.SingleAsync(x => x.Id == id);
            await _journal.LogAsync(UserId, group.SignalSourceId, id, SignalJournalLevel.Info, SignalJournalEventType.LinkDeleted, before: ToLinkSnapshot(link), after: null);

            _dbContext.SignalLinks.Remove(link);
            await _dbContext.SaveChangesAsync();
            return ApiResult.Ok();
        }

        [HttpPost("groups/{id}/links/{linkId}/symbol-blocks")]
        public async Task<ApiResult<int>> AddSymbolBlockAsync(int id, int linkId, AddSignalLinkSymbolBlockRequest request)
        {
            var link = await _dbContext.SignalLinks.Where(x => x.Id == linkId && x.SignalGroupId == id && x.SignalGroup.UserId == UserId).SingleOrDefaultAsync();
            if (link == null)
                return ApiResult<int>.Error(ApiErrors.SignalLinkNotFound);

            var symbol = request.Symbol.ToUpperInvariant();
            // Idempotent, not a raw unique-constraint DbUpdateException - mirrors CopyController.StopCopyingPositionAsync's
            // own "already blocked" no-op convention.
            var existing = await _dbContext.SignalLinkSymbolBlocks.SingleOrDefaultAsync(x => x.SignalLinkId == linkId && x.Symbol == symbol && x.PositionSide == request.PositionSide);
            if (existing != null)
                return ApiResult<int>.Ok(existing.Id);

            var block = new SignalLinkSymbolBlock { SignalLinkId = linkId, Symbol = symbol, PositionSide = request.PositionSide, CreatedAt = DateTime.UtcNow };
            _dbContext.SignalLinkSymbolBlocks.Add(block);
            await _dbContext.SaveChangesAsync();

            var group = await _dbContext.SignalGroups.SingleAsync(x => x.Id == id);
            await _journal.LogAsync(UserId, group.SignalSourceId, id, SignalJournalLevel.Info, SignalJournalEventType.SymbolBlockAdded,
                before: null, after: new { link.Id, block.Symbol, block.PositionSide });
            return ApiResult<int>.Ok(block.Id);
        }

        [HttpDelete("groups/{id}/links/{linkId}/symbol-blocks/{blockId}")]
        public async Task<ApiResult> RemoveSymbolBlockAsync(int id, int linkId, int blockId)
        {
            var block = await _dbContext.SignalLinkSymbolBlocks
                .Where(x => x.Id == blockId && x.SignalLinkId == linkId && x.SignalLink.SignalGroupId == id && x.SignalLink.SignalGroup.UserId == UserId)
                .SingleOrDefaultAsync();
            if (block == null)
                return ApiResult.Ok();

            var group = await _dbContext.SignalGroups.SingleAsync(x => x.Id == id);
            await _journal.LogAsync(UserId, group.SignalSourceId, id, SignalJournalLevel.Info, SignalJournalEventType.SymbolBlockRemoved,
                before: new { block.Symbol, block.PositionSide }, after: null);

            _dbContext.SignalLinkSymbolBlocks.Remove(block);
            await _dbContext.SaveChangesAsync();
            return ApiResult.Ok();
        }

        /// <summary>ST-5 kill-switch: closes every open SignalTrade in the group via the executor (full
        /// journal/PositionCloseNotifier audit trail - deliberately NOT SignalGuardService's direct-exchange
        /// bypass, see ST-5 plan's Design-Entscheidung #4, since this is a visible, deliberate user action
        /// rather than an automatic circuit breaker), then pauses the group and every link (Enabled=false -
        /// a full stop including future closes, not just SignalLink.OpeningStopped's "block new opens only").</summary>
        [HttpPost("groups/{id}/panic")]
        public async Task<ApiResult> PanicAsync(int id)
        {
            var group = await _dbContext.SignalGroups.Include(x => x.Links).Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult.Error(ApiErrors.SignalGroupNotFound);

            // Deliberately not HttpContext.RequestAborted - mirrors CopyController.ClosePositionAsync's
            // identical reasoning: this places real reduce-only close orders, a client-side disconnect must
            // not cancel an order already committed to the exchange.
            var ct = CancellationToken.None;

            var openTrades = await _dbContext.SignalTrades
                .Where(x => x.SignalLink.SignalGroupId == id && x.Status == SignalTradeStatus.Copied)
                .Select(x => new { x.SignalLinkId, x.SignalPositionId })
                .ToListAsync();

            foreach (var trade in openTrades)
            {
                var closeSignal = new Signal { SignalSourceId = group.SignalSourceId, SourceRef = $"panic:{Guid.NewGuid()}", Action = SignalAction.Close };
                try
                {
                    await _executor.HandleCloseAsync(trade.SignalLinkId, trade.SignalPositionId, closeSignal, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalController: panic close failed for group {GroupId} link {LinkId} position {PositionId}", id, trade.SignalLinkId, trade.SignalPositionId);
                }
            }

            // Panic bypasses SignalEngineService entirely, so the position-level bookkeeping it would
            // normally do on a Close (marking the SignalPosition Closed regardless of per-link outcome - see
            // the ST-4 plan's own "Close schließt die Position unabhängig vom Pro-Link-Ergebnis" philosophy)
            // has to be replicated here.
            var openPositions = await _dbContext.SignalPositions.Where(x => x.SignalGroupId == id && x.Status == SignalPositionStatus.Open).ToListAsync();
            foreach (var position in openPositions)
            {
                position.Status = SignalPositionStatus.Closed;
                position.ClosedAt = DateTime.UtcNow;
            }

            group.Status = SignalGroupStatus.Paused;
            foreach (var link in group.Links)
                link.Enabled = false;

            await _dbContext.SaveChangesAsync();

            await _journal.LogAsync(UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Warning, SignalJournalEventType.PanicTriggered,
                before: null, after: new { ClosedTradeCount = openTrades.Count, ClosedPositionCount = openPositions.Count });

            return ApiResult.Ok();
        }

        [HttpGet("groups/{id}/approvals")]
        public async Task<ApiResult<IEnumerable<ApiSignalPendingApproval>>> ListPendingApprovalsAsync(int id)
        {
            var group = await _dbContext.SignalGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult<IEnumerable<ApiSignalPendingApproval>>.Error(ApiErrors.SignalGroupNotFound);

            var pending = await _dbContext.SignalPendingApprovals
                .Where(x => x.Answer == SignalPendingApprovalAnswer.Pending && x.SignalTrade.SignalLink.SignalGroupId == id)
                .Include(x => x.SignalTrade).ThenInclude(x => x.SignalLink).ThenInclude(x => x.ChildApiKey)
                .AsNoTracking()
                .ToListAsync();

            return ApiResult<IEnumerable<ApiSignalPendingApproval>>.Ok(pending.Select(ToApiPendingApproval));
        }

        [HttpPost("groups/{id}/approvals/{approvalId}/approve")]
        public async Task<ApiResult> ApprovePendingApprovalAsync(int id, int approvalId)
        {
            var owned = await _dbContext.SignalPendingApprovals.AnyAsync(x => x.Id == approvalId && x.SignalTrade.SignalLink.SignalGroupId == id && x.SignalTrade.SignalLink.SignalGroup.UserId == UserId);
            if (!owned)
                return ApiResult.Error(ApiErrors.SignalPendingApprovalNotFound);

            // Deliberately not HttpContext.RequestAborted - places a real order, same reasoning as PanicAsync.
            var result = await _executor.ApproveAsync(approvalId, CancellationToken.None);
            return result switch
            {
                PendingApprovalActionResult.NotFound => ApiResult.Error(ApiErrors.SignalPendingApprovalNotFound),
                PendingApprovalActionResult.AlreadyAnswered => ApiResult.Error(ApiErrors.SignalPendingApprovalAlreadyAnswered),
                _ => ApiResult.Ok()
            };
        }

        [HttpPost("groups/{id}/approvals/{approvalId}/reject")]
        public async Task<ApiResult> RejectPendingApprovalAsync(int id, int approvalId)
        {
            var owned = await _dbContext.SignalPendingApprovals.AnyAsync(x => x.Id == approvalId && x.SignalTrade.SignalLink.SignalGroupId == id && x.SignalTrade.SignalLink.SignalGroup.UserId == UserId);
            if (!owned)
                return ApiResult.Error(ApiErrors.SignalPendingApprovalNotFound);

            // Unlike ApproveAsync/PanicAsync, this never touches the exchange (no order was ever placed for
            // a still-pending approval) - a plain DB write is fine to cancel on client disconnect.
            var result = await _executor.RejectPendingApprovalAsync(approvalId, HttpContext.RequestAborted);
            return result switch
            {
                PendingApprovalActionResult.NotFound => ApiResult.Error(ApiErrors.SignalPendingApprovalNotFound),
                PendingApprovalActionResult.AlreadyAnswered => ApiResult.Error(ApiErrors.SignalPendingApprovalAlreadyAnswered),
                _ => ApiResult.Ok()
            };
        }

        [HttpGet("journal")]
        public async Task<ApiResultPaged<IEnumerable<ApiSignalJournalEntry>>> GetJournalAsync(
            int? groupId = null, int? signalSourceId = null, DateTime? from = null, DateTime? to = null,
            SignalJournalEventType? eventType = null, SignalJournalLevel? level = null, int page = 1, int pageSize = 20)
        {
            var query = _dbContext.SignalJournalEntries.Where(x => x.UserId == UserId);
            if (groupId != null) query = query.Where(x => x.SignalGroupId == groupId);
            if (signalSourceId != null) query = query.Where(x => x.SignalSourceId == signalSourceId);
            if (from != null) query = query.Where(x => x.Timestamp >= from);
            if (to != null) query = query.Where(x => x.Timestamp <= to);
            if (eventType != null) query = query.Where(x => x.EventType == eventType);
            if (level != null) query = query.Where(x => x.Level == level);

            var total = await query.CountAsync();
            var entries = await query.OrderByDescending(x => x.Timestamp).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();

            return ApiResultPaged<IEnumerable<ApiSignalJournalEntry>>.Ok(page, pageSize, total, entries.Select(ToApiJournalEntry));
        }

        private static ApiError? ValidateSizing(SignalLinkSizingMode mode, decimal? value)
        {
            if (mode != SignalLinkSizingMode.FromSignal && value == null)
                return ApiErrors.SignalLinkSizingValueRequired;
            if (value != null && value <= 0)
                return ApiErrors.InvalidSignalLinkRuleValue;
            return null;
        }

        private static ApiError? ValidateOptionalRules(decimal? maxSlDistancePct, int? dailyOpenLimit, decimal? equityGuardMaxLossPct, decimal? equityGuardMaxLossAbs)
        {
            if (maxSlDistancePct is <= 0)
                return ApiErrors.InvalidSignalLinkRuleValue;
            if (dailyOpenLimit is <= 0)
                return ApiErrors.InvalidSignalLinkRuleValue;
            if (equityGuardMaxLossPct is <= 0)
                return ApiErrors.InvalidSignalLinkRuleValue;
            if (equityGuardMaxLossAbs is <= 0)
                return ApiErrors.InvalidSignalLinkRuleValue;
            return null;
        }

        private static ApiSignalGroup ToApiSignalGroup(SignalGroup group) => new ApiSignalGroup
        {
            Id = group.Id,
            Name = group.Name,
            Status = group.Status,
            SignalSourceId = group.SignalSourceId,
            SignalSourceLabel = group.SignalSource.Label,
            SignalSourceType = group.SignalSource.SourceType.ToString(),
            ChildCount = group.Links.Count,
            HasLiveChild = group.Links.Any(x => string.Equals(x.ChildApiKey.Environment, TradeEnvironmentNames.Live, StringComparison.OrdinalIgnoreCase)),
            CreatedAt = group.CreatedAt
        };

        private static ApiSignalGroupDetails ToApiSignalGroupDetails(SignalGroup group) => new ApiSignalGroupDetails
        {
            Id = group.Id,
            Name = group.Name,
            Status = group.Status,
            SignalSourceId = group.SignalSourceId,
            SignalSourceLabel = group.SignalSource.Label,
            SignalSourceType = group.SignalSource.SourceType.ToString(),
            HasLiveChild = group.Links.Any(x => string.Equals(x.ChildApiKey.Environment, TradeEnvironmentNames.Live, StringComparison.OrdinalIgnoreCase)),
            CreatedAt = group.CreatedAt,
            Links = group.Links.Select(ToApiSignalLink).ToList()
        };

        private static ApiSignalLink ToApiSignalLink(SignalLink link) => new ApiSignalLink
        {
            Id = link.Id,
            SignalGroupId = link.SignalGroupId,
            ChildApiKeyId = link.ChildApiKeyId,
            ChildApiKeyLabel = $"{link.ChildApiKey.Exchange} - {link.ChildApiKey.Name}",
            ChildApiKeyExchange = link.ChildApiKey.Exchange,
            ChildApiKeyEnvironment = link.ChildApiKey.Environment,
            Enabled = link.Enabled,
            SizingMode = link.SizingMode,
            SizingValue = link.SizingValue,
            MaxSlDistancePct = link.MaxSlDistancePct,
            DailyOpenLimit = link.DailyOpenLimit,
            ApprovalRequired = link.ApprovalRequired,
            RequiresManualSync = link.RequiresManualSync,
            EquityGuardEnabled = link.EquityGuardEnabled,
            EquityGuardMaxLossPct = link.EquityGuardMaxLossPct,
            EquityGuardMaxLossAbs = link.EquityGuardMaxLossAbs,
            OpeningStopped = link.OpeningStopped,
            SymbolBlocks = link.SymbolBlocks.Select(x => new ApiSignalLinkSymbolBlock { Id = x.Id, Symbol = x.Symbol, PositionSide = x.PositionSide, CreatedAt = x.CreatedAt }).ToList()
        };

        private static object ToLinkSnapshot(SignalLink link) => new
        {
            link.ChildApiKeyId, link.Enabled, link.SizingMode, link.SizingValue, link.MaxSlDistancePct, link.DailyOpenLimit, link.ApprovalRequired,
            link.EquityGuardEnabled, link.EquityGuardMaxLossPct, link.EquityGuardMaxLossAbs, link.OpeningStopped
        };

        private static ApiSignalPendingApproval ToApiPendingApproval(SignalPendingApproval pending) => new ApiSignalPendingApproval
        {
            Id = pending.Id,
            SignalTradeId = pending.SignalTradeId,
            SignalLinkId = pending.SignalTrade.SignalLinkId,
            ChildApiKeyLabel = $"{pending.SignalTrade.SignalLink.ChildApiKey.Exchange} - {pending.SignalTrade.SignalLink.ChildApiKey.Name}",
            Symbol = pending.SignalTrade.Symbol,
            Side = pending.SignalTrade.Side,
            CreatedAt = pending.CreatedAt,
            ExpiresAt = pending.ExpiresAt
        };

        private static ApiSignalJournalEntry ToApiJournalEntry(SignalJournalEntry entry) => new ApiSignalJournalEntry
        {
            Id = entry.Id,
            SignalSourceId = entry.SignalSourceId,
            SignalGroupId = entry.SignalGroupId,
            Timestamp = entry.Timestamp,
            Level = entry.Level,
            EventType = entry.EventType,
            MessageJson = entry.MessageJson
        };
    }
}
