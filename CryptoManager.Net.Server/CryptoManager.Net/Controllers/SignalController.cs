using CryptoExchange.Net.Objects;
using CryptoExchange.Net.Objects.Errors;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CryptoManager.Net.Controllers
{
    /// <summary>Signal-Trading's CRUD surface for SignalGroups/SignalLinks/SignalLinkSymbolBlocks - modeled
    /// directly on CopyController's own Group/Link/SymbolBlock endpoints (ST-3). Execution (actually running
    /// signals against these links) lands in ST-4 - this controller is configuration-only, same scope as
    /// CopyController's own group/link management endpoints. ST-6/ST-7 adds the read-mostly Positions/P&amp;L/
    /// Orderhistory/Stats endpoints, single-sided (no Master fields) versions of CopyController's own -
    /// see the ST-6/ST-7 plan's Design-Entscheidung #5.</summary>
    [ApiController]
    [Route("[controller]")]
    public class SignalController : ApiController
    {
        private readonly ILogger _logger;
        private readonly IAccountResolver _accountResolver;
        private readonly ISignalJournal _journal;
        private readonly SignalTradeExecutor _executor;
        private readonly SignalCorrelationApprovalService _correlationApprovalService;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly ICopyFeeHistoryClient _feeHistoryClient;

        public SignalController(
            ILogger<SignalController> logger, TrackerContext dbContext, IAccountResolver accountResolver, ISignalJournal journal, SignalTradeExecutor executor,
            SignalCorrelationApprovalService correlationApprovalService, IChildTradingClientFactory clientFactory, ICopyFeeHistoryClient feeHistoryClient) : base(dbContext)
        {
            _logger = logger;
            _accountResolver = accountResolver;
            _journal = journal;
            _executor = executor;
            _correlationApprovalService = correlationApprovalService;
            _clientFactory = clientFactory;
            _feeHistoryClient = feeHistoryClient;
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
                PositionMode = request.PositionMode,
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

            var before = new { group.Name, group.PositionMode };
            group.Name = request.Name;
            group.PositionMode = request.PositionMode;
            await _dbContext.SaveChangesAsync();

            await _journal.LogAsync(UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.GroupUpdated, before, new { group.Name, group.PositionMode });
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

            var leverageError = ValidateLeverage(request.LeverageMode, request.LeverageValue);
            if (leverageError != null)
                return ApiResult<int>.Error(leverageError);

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
                EquityGuardMaxLossAbs = request.EquityGuardMaxLossAbs,
                OrderType = request.OrderType,
                LeverageMode = request.LeverageMode,
                LeverageValue = request.LeverageValue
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

            var leverageError = ValidateLeverage(request.LeverageMode, request.LeverageValue);
            if (leverageError != null)
                return ApiResult.Error(leverageError);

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
            link.OrderType = request.OrderType;
            link.LeverageMode = request.LeverageMode;
            link.LeverageValue = request.LeverageValue;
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

        /// <summary>TG-4: ambiguous Close/PartialClose/ModifyTpSl correlations awaiting a human's candidate
        /// pick - only ever created when the group has an ApprovalRequired link (see
        /// SignalEngineService.ProcessSignalAsync's Ambiguous branch); a plain Ambiguous correlation without
        /// approval mode never shows up here, only in the journal.</summary>
        [HttpGet("groups/{id}/correlation-approvals")]
        public async Task<ApiResult<IEnumerable<ApiSignalCorrelationPendingApproval>>> ListCorrelationApprovalsAsync(int id)
        {
            var group = await _dbContext.SignalGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult<IEnumerable<ApiSignalCorrelationPendingApproval>>.Error(ApiErrors.SignalGroupNotFound);

            var pending = await _dbContext.SignalCorrelationPendingApprovals
                .Where(x => x.SignalGroupId == id && x.Answer == SignalCorrelationPendingApprovalAnswer.Pending)
                .AsNoTracking()
                .ToListAsync();

            var result = new List<ApiSignalCorrelationPendingApproval>();
            foreach (var p in pending)
            {
                var candidateIds = JsonSerializer.Deserialize<List<int>>(p.CandidatePositionIdsJson) ?? [];
                var positions = await _dbContext.SignalPositions.Where(x => candidateIds.Contains(x.Id)).AsNoTracking().ToListAsync();
                var signal = JsonSerializer.Deserialize<Signal>(p.SignalJson)!;

                result.Add(new ApiSignalCorrelationPendingApproval
                {
                    Id = p.Id,
                    SignalGroupId = p.SignalGroupId,
                    Action = signal.Action.ToString(),
                    Symbol = signal.Symbol,
                    RefSourceRef = signal.RefSourceRef,
                    CreatedAt = p.CreatedAt,
                    ExpiresAt = p.ExpiresAt,
                    Candidates = positions.Select(x => new ApiSignalPositionCandidate
                    {
                        SignalPositionId = x.Id,
                        Symbol = x.Symbol,
                        Side = x.Side,
                        OpenSourceRef = x.OpenSourceRef,
                        OpenedAt = x.OpenedAt
                    }).ToList()
                });
            }

            return ApiResult<IEnumerable<ApiSignalCorrelationPendingApproval>>.Ok(result);
        }

        [HttpPost("groups/{id}/correlation-approvals/{approvalId}/resolve")]
        public async Task<ApiResult> ResolveCorrelationApprovalAsync(int id, int approvalId, ResolveSignalCorrelationApprovalRequest request)
        {
            var owned = await _dbContext.SignalCorrelationPendingApprovals.AnyAsync(x => x.Id == approvalId && x.SignalGroupId == id && x.SignalGroup.UserId == UserId);
            if (!owned)
                return ApiResult.Error(ApiErrors.SignalCorrelationPendingApprovalNotFound);

            // Deliberately not HttpContext.RequestAborted - places real orders, same reasoning as
            // ApprovePendingApprovalAsync/PanicAsync.
            var result = await _correlationApprovalService.ResolveAsync(approvalId, request.SelectedSignalPositionId, CancellationToken.None);
            return result switch
            {
                CorrelationApprovalActionResult.NotFound => ApiResult.Error(ApiErrors.SignalCorrelationPendingApprovalNotFound),
                CorrelationApprovalActionResult.AlreadyAnswered => ApiResult.Error(ApiErrors.SignalCorrelationPendingApprovalAlreadyAnswered),
                CorrelationApprovalActionResult.InvalidCandidate => ApiResult.Error(ApiErrors.SignalCorrelationPendingApprovalInvalidCandidate),
                _ => ApiResult.Ok()
            };
        }

        [HttpPost("groups/{id}/correlation-approvals/{approvalId}/reject")]
        public async Task<ApiResult> RejectCorrelationApprovalAsync(int id, int approvalId)
        {
            var owned = await _dbContext.SignalCorrelationPendingApprovals.AnyAsync(x => x.Id == approvalId && x.SignalGroupId == id && x.SignalGroup.UserId == UserId);
            if (!owned)
                return ApiResult.Error(ApiErrors.SignalCorrelationPendingApprovalNotFound);

            // Unlike ResolveCorrelationApprovalAsync, this never touches the exchange - safe to cancel on
            // client disconnect.
            var result = await _correlationApprovalService.RejectAsync(approvalId, HttpContext.RequestAborted);
            return result switch
            {
                CorrelationApprovalActionResult.NotFound => ApiResult.Error(ApiErrors.SignalCorrelationPendingApprovalNotFound),
                CorrelationApprovalActionResult.AlreadyAnswered => ApiResult.Error(ApiErrors.SignalCorrelationPendingApprovalAlreadyAnswered),
                _ => ApiResult.Ok()
            };
        }

        [HttpGet("journal")]
        public async Task<ApiResultPaged<IEnumerable<ApiSignalJournalEntry>>> GetJournalAsync(
            int? groupId = null, int? signalSourceId = null, string? symbol = null, DateTime? from = null, DateTime? to = null,
            SignalJournalEventType? eventType = null, SignalJournalLevel? level = null, int page = 1, int pageSize = 20)
        {
            var query = _dbContext.SignalJournalEntries.Where(x => x.UserId == UserId);
            if (groupId != null) query = query.Where(x => x.SignalGroupId == groupId);
            if (signalSourceId != null) query = query.Where(x => x.SignalSourceId == signalSourceId);
            // Text match against the journal's own {Before, After} JSON dump - there's no dedicated Symbol
            // column on SignalJournalEntry (group/link-level events aren't always symbol-scoped), same
            // technique CopyController.MatchesPosition uses against CopyJournalEntry.MessageJson.
            if (!string.IsNullOrWhiteSpace(symbol)) query = query.Where(x => x.MessageJson.Contains(symbol));
            if (from != null) query = query.Where(x => x.Timestamp >= from);
            if (to != null) query = query.Where(x => x.Timestamp <= to);
            if (eventType != null) query = query.Where(x => x.EventType == eventType);
            if (level != null) query = query.Where(x => x.Level == level);

            var total = await query.CountAsync();
            var entries = await query.OrderByDescending(x => x.Timestamp).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();

            return ApiResultPaged<IEnumerable<ApiSignalJournalEntry>>.Ok(page, pageSize, total, entries.Select(ToApiJournalEntry));
        }

        /// <summary>Open positions for a single Child link (Positionen tab) - single-sided version of
        /// CopyController.GetPositionsAsync: no Master pairing, no Sync action (there is no Master to sync
        /// against). Each row's ReconciliationStatus is computed live via SignalReconciliationCalculator from
        /// this same snapshot, same "live comparison, not the last sweep's flag" posture as the Copytrading
        /// P&amp;L tab's own status dot.</summary>
        [HttpGet("groups/{id}/positions")]
        public async Task<ApiResult<IEnumerable<ApiSignalPosition>>> GetPositionsAsync(int id, int childApiKeyId)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childApiKeyId);
            if (error != null)
                return ApiResult<IEnumerable<ApiSignalPosition>>.Error(error);

            var openTrades = await _dbContext.SignalTrades
                .Where(x => x.SignalLinkId == link!.Id && x.Status == SignalTradeStatus.Copied)
                .AsNoTracking()
                .ToListAsync();
            if (openTrades.Count == 0)
                return ApiResult<IEnumerable<ApiSignalPosition>>.Ok(Enumerable.Empty<ApiSignalPosition>());

            var ct = HttpContext.RequestAborted;
            var childClient = _clientFactory.Create(link!.ChildApiKey, TradingMode.PerpetualLinear);
            IReadOnlyList<SharedPosition> childPositions;
            try
            {
                childPositions = await childClient.GetPositionsAsync(ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch Child positions for signal group {GroupId}, childApiKeyId {ChildApiKeyId}", id, childApiKeyId);
                childPositions = [];
            }

            var result = openTrades.Select(trade =>
            {
                var positionSide = trade.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long;
                var childPosition = childPositions.FirstOrDefault(x => x.Symbol.Equals(trade.Symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide && x.PositionSize != 0);
                var status = SignalReconciliationCalculator.Classify(
                    childPositionExists: childPosition != null,
                    expectedTp: trade.TpPrice, actualTp: childPosition?.TakeProfitPrice,
                    expectedSl: trade.SlPrice, actualSl: childPosition?.StopLossPrice);

                return new ApiSignalPosition
                {
                    SignalTradeId = trade.Id,
                    Symbol = trade.Symbol,
                    PositionSide = positionSide,
                    Qty = childPosition?.PositionSize ?? trade.ChildQty,
                    EntryPrice = childPosition?.AverageOpenPrice ?? trade.ChildEntryPrice,
                    UnrealizedPnl = childPosition?.UnrealizedPnl,
                    TpPrice = childPosition?.TakeProfitPrice ?? trade.TpPrice,
                    SlPrice = childPosition?.StopLossPrice ?? trade.SlPrice,
                    ReconciliationStatus = status
                };
            });

            return ApiResult<IEnumerable<ApiSignalPosition>>.Ok(result);
        }

        /// <summary>Closes a single open position via the executor (full journal/PositionCloseNotifier audit
        /// trail, same as Panic - see ST-5 plan's Design-Entscheidung #4), not a direct exchange bypass.
        /// There is no separate "Sync" action here - unlike Copytrading, Signal-Trading has no Master leg to
        /// sync a Child position against.</summary>
        [HttpPost("groups/{id}/positions/{symbol}/close")]
        public async Task<ApiResult> ClosePositionAsync(int id, string symbol, int childApiKeyId, SharedPositionSide side)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childApiKeyId);
            if (error != null)
                return ApiResult.Error(error);

            var tradeSide = side == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;
            var trade = await _dbContext.SignalTrades
                .SingleOrDefaultAsync(x => x.SignalLinkId == link!.Id && x.Symbol == symbol && x.Side == tradeSide && x.Status == SignalTradeStatus.Copied);
            if (trade == null)
                return ApiResult.Error(ApiErrors.SignalPositionNotFound);

            // Deliberately not HttpContext.RequestAborted - places a real reduce-only close order, same
            // reasoning as CopyController.ClosePositionAsync/SignalController.PanicAsync.
            var closeSignal = new Signal { SignalSourceId = group!.SignalSourceId, SourceRef = $"manual-close:{Guid.NewGuid()}", Action = SignalAction.Close };
            await _executor.HandleCloseAsync(link!.Id, trade.SignalPositionId, closeSignal, CancellationToken.None);

            return ApiResult.Ok();
        }

        /// <summary>Closed-trade history only (P&amp;L tab) - single-sided version of
        /// CopyController.GetPnlHistoryAsync.</summary>
        [HttpGet("groups/{id}/pnl-history")]
        public async Task<ApiResult<ApiSignalTradeHistoryPage>> GetPnlHistoryAsync(int id, int childApiKeyId, int page = 1, int pageSize = 50)
            => await GetTradeHistoryPageAsync(id, childApiKeyId, includeOpen: false, page, pageSize);

        /// <summary>Every SignalTrade regardless of status (Order History tab) - single-sided version of
        /// CopyController.GetOrderHistoryAsync.</summary>
        [HttpGet("groups/{id}/order-history")]
        public async Task<ApiResult<ApiSignalTradeHistoryPage>> GetOrderHistoryAsync(int id, int childApiKeyId, int page = 1, int pageSize = 50)
            => await GetTradeHistoryPageAsync(id, childApiKeyId, includeOpen: true, page, pageSize);

        /// <summary>Shared implementation behind GetPnlHistoryAsync/GetOrderHistoryAsync - single-sided, no
        /// Master/Child merge needed (CopyController.GetReconciliationPageAsync's whole reason for existing).
        /// Bookkeeping rows (Status == Closed &amp;&amp; ChildQty == 0 &amp;&amp; RealizedPnl == null -
        /// SignalReconciliationService's "Child position gone" cleanup, see that class's doc comment) are
        /// filtered out, same convention as CopyController's own history endpoints. Fees are fetched live,
        /// only for the rows on this page, batched per distinct symbol.</summary>
        private async Task<ApiResult<ApiSignalTradeHistoryPage>> GetTradeHistoryPageAsync(int id, int childApiKeyId, bool includeOpen, int page, int pageSize)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childApiKeyId);
            if (error != null)
                return ApiResult<ApiSignalTradeHistoryPage>.Error(error);

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            var ct = HttpContext.RequestAborted;

            var query = _dbContext.SignalTrades.Where(x => x.SignalLinkId == link!.Id);
            if (!includeOpen)
                query = query.Where(x => x.Status == SignalTradeStatus.Closed);
            query = query.Where(x => !(x.Status == SignalTradeStatus.Closed && x.ChildQty == 0 && x.RealizedPnl == null));

            var total = await query.CountAsync();
            var pageRows = await query
                .OrderByDescending(x => x.ClosedAt ?? x.CreatedAt)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .AsNoTracking()
                .ToListAsync();

            var childAccount = await _accountResolver.ResolveAsync(UserId, childApiKeyId);
            var feesBySymbol = new Dictionary<string, IReadOnlyDictionary<string, decimal>>(StringComparer.OrdinalIgnoreCase);
            if (childAccount != null)
            {
                foreach (var symbolGroup in pageRows.GroupBy(x => x.Symbol))
                {
                    feesBySymbol[symbolGroup.Key] = await _feeHistoryClient.GetFeesByOrderIdAsync(childAccount, TradingMode.PerpetualLinear, symbolGroup.First().BaseAsset, symbolGroup.First().QuoteAsset, limit: 100, ct);
                }
            }

            var items = pageRows.Select(trade => BuildTradeHistoryRow(trade, feesBySymbol, childAccount?.ForeignFeePct)).ToList();
            return ApiResult<ApiSignalTradeHistoryPage>.Ok(new ApiSignalTradeHistoryPage { Items = items, HasMore = total > page * pageSize });
        }

        private static ApiSignalTradeHistoryRow BuildTradeHistoryRow(SignalTrade trade, Dictionary<string, IReadOnlyDictionary<string, decimal>> feesBySymbol, decimal? feePct)
        {
            decimal? realizedPnlAbs = trade.RealizedPnl != null ? ProfitFeeCalculator.Apply(trade.RealizedPnl.Value, feePct) : null;
            var value = trade.ChildExitPrice != null ? trade.ChildQty * trade.ChildExitPrice.Value : (decimal?)null;
            var notional = trade.ChildEntryPrice != null ? trade.ChildEntryPrice.Value * trade.ChildQty : 0m;
            var realizedPnlPct = realizedPnlAbs != null && notional != 0 ? realizedPnlAbs.Value / notional * 100m : (decimal?)null;

            decimal? fees = null;
            if (feesBySymbol.TryGetValue(trade.Symbol, out var feeDict))
                fees = SumKnownFees(feeDict, trade.ChildEntryOrderId, trade.ChildExitOrderId);

            return new ApiSignalTradeHistoryRow
            {
                SignalTradeId = trade.Id,
                Symbol = trade.Symbol,
                Side = trade.Side,
                Status = trade.Status.ToString(),
                ChildQty = trade.ChildQty,
                ChildEntryPrice = trade.ChildEntryPrice,
                ChildExitPrice = trade.ChildExitPrice,
                Value = value,
                RealizedPnlAbs = realizedPnlAbs,
                RealizedPnlPct = realizedPnlPct,
                FeesUsdt = fees,
                SlippagePct = trade.SlippagePct,
                RejectReasonCode = trade.RejectReasonCode,
                CreatedAt = trade.CreatedAt,
                ClosedAt = trade.ClosedAt
            };
        }

        /// <summary>Sums whichever of the given order ids are actually present in the fetched fee dict - null
        /// (not zero) only when NEITHER is found at all - duplicated from CopyController.SumKnownFees
        /// verbatim (small, controller-local helper - not worth extracting a shared utility for).</summary>
        private static decimal? SumKnownFees(IReadOnlyDictionary<string, decimal> feeDict, string? entryOrderId, string? exitOrderId)
        {
            decimal entryFee = 0m, exitFee = 0m;
            var hasEntry = entryOrderId != null && feeDict.TryGetValue(entryOrderId, out entryFee);
            var hasExit = exitOrderId != null && exitOrderId != entryOrderId && feeDict.TryGetValue(exitOrderId, out exitFee);
            if (!hasEntry && !hasExit)
                return null;

            return entryFee + exitFee;
        }

        /// <summary>Realized-PnL-only performance for a single Child link - single-sided version of
        /// CopyController.GetPerformanceAsync.</summary>
        [HttpGet("groups/{id}/performance")]
        public async Task<ApiResult<ApiSignalGroupPerformance>> GetPerformanceAsync(int id, int childApiKeyId)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childApiKeyId);
            if (error != null)
                return ApiResult<ApiSignalGroupPerformance>.Error(error);

            var todayUtc = DateTime.UtcNow.Date;
            var groupAgeDays = Math.Max(1, (todayUtc - group!.CreatedAt.Date).Days);
            var childAccount = await _accountResolver.ResolveAsync(UserId, childApiKeyId);

            var closed = await _dbContext.SignalTrades
                .Where(x => x.SignalLinkId == link!.Id && x.RealizedPnl != null)
                .Select(x => new { x.RealizedPnl, x.ChildEntryPrice, x.ChildQty, x.LastRealizedAt })
                .ToListAsync();
            var (sinceStartAbs, sinceStartPct, todayAbs, todayPct) = SummarizePerformance(
                closed.Select(x => (ProfitFeeCalculator.Apply(x.RealizedPnl!.Value, childAccount?.ForeignFeePct), (x.ChildEntryPrice ?? 0m) * x.ChildQty, x.LastRealizedAt)), todayUtc);

            return ApiResult<ApiSignalGroupPerformance>.Ok(new ApiSignalGroupPerformance
            {
                GroupId = id,
                SinceStartAbs = sinceStartAbs,
                SinceStartPct = sinceStartPct,
                TodayAbs = todayAbs,
                TodayPct = todayPct,
                AvgDailyProfit = sinceStartAbs / groupAgeDays
            });
        }

        /// <summary>Shared since-start/today abs+pct rollup - duplicated from
        /// CopyController.SummarizePerformance verbatim (small, controller-local helper).</summary>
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

        /// <summary>Daily cumulative realized PnL series - single-sided version of
        /// CopyController.GetPerformanceChartAsync.</summary>
        [HttpGet("groups/{id}/performance-chart")]
        public async Task<ApiResult<ApiSignalGroupPerformanceChart>> GetPerformanceChartAsync(int id, int childApiKeyId, string period = "30d", int? year = null, int? month = null)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childApiKeyId);
            if (error != null)
                return ApiResult<ApiSignalGroupPerformanceChart>.Error(error);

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
                        return ApiResult<ApiSignalGroupPerformanceChart>.Error(ErrorType.InvalidParameter, null, "year and month are required for period=month");
                    startDate = new DateTime(year.Value, month.Value, 1, 0, 0, 0, DateTimeKind.Utc);
                    endDate = startDate.AddMonths(1).AddDays(-1);
                    break;
                case "all":
                    startDate = group!.CreatedAt.Date;
                    endDate = todayUtc;
                    break;
                case "30d":
                default:
                    startDate = todayUtc.AddDays(-29);
                    endDate = todayUtc;
                    break;
            }

            var childAccount = await _accountResolver.ResolveAsync(UserId, childApiKeyId);
            var rows = await _dbContext.SignalTrades
                .Where(x => x.SignalLinkId == link!.Id && x.RealizedPnl != null && x.LastRealizedAt != null
                    && x.LastRealizedAt.Value.Date >= startDate && x.LastRealizedAt.Value.Date <= endDate)
                .Select(x => new { x.LastRealizedAt, x.RealizedPnl })
                .ToListAsync();
            var byDate = rows
                .GroupBy(x => x.LastRealizedAt!.Value.Date)
                .ToDictionary(g => g.Key, g => g.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl!.Value, childAccount?.ForeignFeePct)));

            var dates = new List<DateTime>();
            var cumulative = new List<decimal>();
            var running = 0m;
            for (var day = startDate; day <= endDate; day = day.AddDays(1))
            {
                running += byDate.GetValueOrDefault(day, 0m);
                dates.Add(day);
                cumulative.Add(running);
            }

            return ApiResult<ApiSignalGroupPerformanceChart>.Ok(new ApiSignalGroupPerformanceChart
            {
                GroupId = id,
                Dates = dates.ToArray(),
                CumulativeAbs = cumulative.ToArray()
            });
        }

        /// <summary>Live account-level balance snapshot for the Child dashboard - reuses ApiChildAccountBalance
        /// directly (already domain-agnostic, no Copy-specific fields) and IChildTradingClient.
        /// GetAccountBalanceSummaryAsync, same as CopyController.GetChildBalanceAsync.</summary>
        [HttpGet("groups/{id}/child-balance")]
        public async Task<ApiResult<ApiChildAccountBalance>> GetChildBalanceAsync(int id, int childApiKeyId)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childApiKeyId);
            if (error != null)
                return ApiResult<ApiChildAccountBalance>.Error(error);

            var childAccount = await _accountResolver.ResolveAsync(UserId, childApiKeyId);
            if (childAccount == null)
                return ApiResult<ApiChildAccountBalance>.Ok(new ApiChildAccountBalance { Available = false });

            var ct = HttpContext.RequestAborted;
            var childClient = _clientFactory.Create(childAccount, TradingMode.PerpetualLinear);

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
                _logger.LogWarning(ex, "Failed to fetch Child account balance for signal group {GroupId}, childApiKeyId {ChildApiKeyId}", id, childApiKeyId);
                return ApiResult<ApiChildAccountBalance>.Ok(new ApiChildAccountBalance { Available = false });
            }
        }

        /// <summary>Non-cumulative per-day realized PnL for a single Child link within one calendar month -
        /// reuses ApiCopyChildCalendarDay directly (already domain-agnostic), same query shape as
        /// CopyController.GetChildCalendarAsync.</summary>
        [HttpGet("groups/{id}/child-calendar")]
        public async Task<ApiResult<IEnumerable<ApiCopyChildCalendarDay>>> GetChildCalendarAsync(int id, int childApiKeyId, int year, int month)
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childApiKeyId);
            if (error != null)
                return ApiResult<IEnumerable<ApiCopyChildCalendarDay>>.Error(error);

            var startDate = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
            var endDate = startDate.AddMonths(1).AddDays(-1);

            var childAccount = await _accountResolver.ResolveAsync(UserId, childApiKeyId);
            var rows = await _dbContext.SignalTrades
                .Where(x => x.SignalLinkId == link!.Id && x.RealizedPnl != null && x.LastRealizedAt != null
                    && x.LastRealizedAt.Value.Date >= startDate && x.LastRealizedAt.Value.Date <= endDate)
                .Select(x => new { x.LastRealizedAt, x.RealizedPnl })
                .ToListAsync();
            var days = rows
                .GroupBy(x => x.LastRealizedAt!.Value.Date)
                .Select(g => new ApiCopyChildCalendarDay { Date = g.Key, RealizedPnl = g.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl!.Value, childAccount?.ForeignFeePct)) })
                .ToList();

            return ApiResult<IEnumerable<ApiCopyChildCalendarDay>>.Ok(days);
        }

        /// <summary>Realized PnL summed per symbol for a single Child link within the requested period -
        /// reuses ApiCopyChildSymbolPnl directly (already domain-agnostic), same query shape as
        /// CopyController.GetChildPnlBySymbolAsync.</summary>
        [HttpGet("groups/{id}/child-pnl-by-symbol")]
        public async Task<ApiResult<IEnumerable<ApiCopyChildSymbolPnl>>> GetChildPnlBySymbolAsync(int id, int childApiKeyId, string period = "7d")
        {
            var (group, link, error) = await ResolveGroupAndLinkAsync(id, childApiKeyId);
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

            var query = _dbContext.SignalTrades.Where(x => x.SignalLinkId == link!.Id && x.RealizedPnl != null && x.LastRealizedAt != null);
            if (startDate != null)
                query = query.Where(x => x.LastRealizedAt!.Value.Date >= startDate.Value);

            var childAccount = await _accountResolver.ResolveAsync(UserId, childApiKeyId);
            var rows = await query.Select(x => new { x.Symbol, x.RealizedPnl }).ToListAsync();
            var bySymbol = rows
                .GroupBy(x => x.Symbol)
                .Select(g => new ApiCopyChildSymbolPnl { Symbol = g.Key, RealizedPnl = g.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl!.Value, childAccount?.ForeignFeePct)) })
                .ToList();

            return ApiResult<IEnumerable<ApiCopyChildSymbolPnl>>.Ok(bySymbol.OrderByDescending(x => Math.Abs(x.RealizedPnl)));
        }

        /// <summary>Correlation hit-rate, average slippage, and reject-reason breakdown (ST-6/ST-7 acceptance
        /// criteria #4) - all computed from existing SignalJournalEntry/SignalTrade rows. CorrelationHitRatePct
        /// is always group-wide even when signalLinkId is given - see ApiSignalStats's own doc comment for
        /// why.</summary>
        [HttpGet("groups/{id}/stats")]
        public async Task<ApiResult<ApiSignalStats>> GetStatsAsync(int id, int? signalLinkId = null)
        {
            var group = await _dbContext.SignalGroups.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (group == null)
                return ApiResult<ApiSignalStats>.Error(ApiErrors.SignalGroupNotFound);

            if (signalLinkId != null && !await _dbContext.SignalLinks.AnyAsync(x => x.Id == signalLinkId && x.SignalGroupId == id))
                return ApiResult<ApiSignalStats>.Error(ApiErrors.SignalLinkNotFound);

            var correlationEventTypes = new[] { SignalJournalEventType.PositionOpened, SignalJournalEventType.PositionMatched, SignalJournalEventType.CorrelationAmbiguous, SignalJournalEventType.CorrelationNoMatch };
            var correlationCounts = await _dbContext.SignalJournalEntries
                .Where(x => x.SignalGroupId == id && correlationEventTypes.Contains(x.EventType))
                .GroupBy(x => x.EventType)
                .Select(g => new { EventType = g.Key, Count = g.Count() })
                .ToListAsync();
            var correlationTotal = correlationCounts.Sum(x => x.Count);
            var correlationHits = correlationCounts.Where(x => x.EventType is SignalJournalEventType.PositionOpened or SignalJournalEventType.PositionMatched).Sum(x => x.Count);
            decimal? correlationHitRatePct = correlationTotal > 0 ? (decimal)correlationHits / correlationTotal * 100m : null;

            var tradeQuery = _dbContext.SignalTrades.Where(x => x.SignalLink.SignalGroupId == id);
            if (signalLinkId != null)
                tradeQuery = tradeQuery.Where(x => x.SignalLinkId == signalLinkId);

            var slippageValues = await tradeQuery.Where(x => x.SlippagePct != null).Select(x => x.SlippagePct!.Value).ToListAsync();
            decimal? avgSlippagePct = slippageValues.Count > 0 ? slippageValues.Average() : null;

            var totalAttempts = await tradeQuery.CountAsync();
            var rejectRows = await tradeQuery
                .Where(x => x.Status == SignalTradeStatus.Rejected && x.RejectReasonCode != null)
                .GroupBy(x => x.RejectReasonCode)
                .Select(g => new { ReasonCode = g.Key!, Count = g.Count() })
                .ToListAsync();
            var rejectBreakdown = rejectRows
                .Select(x => new ApiSignalRejectReasonStat { ReasonCode = x.ReasonCode, Count = x.Count, RatePct = totalAttempts > 0 ? (decimal)x.Count / totalAttempts * 100m : 0m })
                .OrderByDescending(x => x.Count)
                .ToList();

            return ApiResult<ApiSignalStats>.Ok(new ApiSignalStats
            {
                GroupId = id,
                SignalLinkId = signalLinkId,
                CorrelationHitRatePct = correlationHitRatePct,
                CorrelationTotalCount = correlationTotal,
                AvgSlippagePct = avgSlippagePct,
                TotalOpenAttempts = totalAttempts,
                RejectReasonBreakdown = rejectBreakdown
            });
        }

        private async Task<(SignalGroup? Group, SignalLink? Link, ApiError? Error)> ResolveGroupAndLinkAsync(int groupId, int childApiKeyId)
        {
            var group = await _dbContext.SignalGroups.Where(x => x.UserId == UserId && x.Id == groupId).Include(x => x.Links).ThenInclude(x => x.ChildApiKey).AsNoTracking().SingleOrDefaultAsync();
            if (group == null)
                return (null, null, ApiErrors.SignalGroupNotFound);

            var link = group.Links.SingleOrDefault(x => x.ChildApiKeyId == childApiKeyId);
            if (link == null)
                return (null, null, ApiErrors.SignalLinkNotFound);

            return (group, link, null);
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

        private static ApiError? ValidateLeverage(SignalLinkLeverageMode mode, decimal? value)
        {
            if (mode != SignalLinkLeverageMode.None && value == null)
                return ApiErrors.SignalLinkLeverageValueRequired;
            if (value != null && value <= 0)
                return ApiErrors.InvalidSignalLinkRuleValue;
            return null;
        }

        private static ApiSignalGroup ToApiSignalGroup(SignalGroup group) => new ApiSignalGroup
        {
            Id = group.Id,
            Name = group.Name,
            Status = group.Status,
            PositionMode = group.PositionMode,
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
            PositionMode = group.PositionMode,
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
            OrderType = link.OrderType,
            LeverageMode = link.LeverageMode,
            LeverageValue = link.LeverageValue,
            SymbolBlocks = link.SymbolBlocks.Select(x => new ApiSignalLinkSymbolBlock { Id = x.Id, Symbol = x.Symbol, PositionSide = x.PositionSide, CreatedAt = x.CreatedAt }).ToList()
        };

        private static object ToLinkSnapshot(SignalLink link) => new
        {
            link.ChildApiKeyId, link.Enabled, link.SizingMode, link.SizingValue, link.MaxSlDistancePct, link.DailyOpenLimit, link.ApprovalRequired,
            link.EquityGuardEnabled, link.EquityGuardMaxLossPct, link.EquityGuardMaxLossAbs, link.OpeningStopped, link.OrderType, link.LeverageMode, link.LeverageValue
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
