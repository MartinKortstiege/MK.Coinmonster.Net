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
        private readonly ILogger _logger;
        private readonly IAccountResolver _accountResolver;
        private readonly ICopyJournal _copyJournal;

        public CopyController(ILogger<CopyController> logger, TrackerContext dbContext, IAccountResolver accountResolver, ICopyJournal copyJournal) : base(dbContext)
        {
            _logger = logger;
            _accountResolver = accountResolver;
            _copyJournal = copyJournal;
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
            var group = await _dbContext.CopyGroups.Where(x => x.UserId == UserId && x.Id == id).Include(x => x.Links).AsNoTracking().SingleOrDefaultAsync();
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

            var hasOpenTrades = await _dbContext.CopyTrades
                .Where(x => group.Links.Select(l => l.Id).Contains(x.CopyLinkId))
                .AnyAsync(x => x.Status != CopyTradeStatus.Closed && x.Status != CopyTradeStatus.Rejected && x.Status != CopyTradeStatus.Error);
            if (hasOpenTrades)
                return ApiResult.Error(ApiErrors.CopyGroupHasOpenTrades);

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
                .AnyAsync(x => x.Status != CopyTradeStatus.Closed && x.Status != CopyTradeStatus.Rejected && x.Status != CopyTradeStatus.Error);
            if (hasOpenTrades)
                return ApiResult.Error(ApiErrors.CopyLinkHasOpenTrades);

            await _copyJournal.LogAsync(UserId, id, null, CopyJournalLevel.Info, CopyJournalEventType.LinkDeleted,
                before: ToLinkSnapshot(link),
                after: null);

            _dbContext.CopyLinks.Remove(link);
            await _dbContext.SaveChangesAsync();

            return ApiResult.Ok();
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
            Factor = link.Factor,
            MinProfitRatePct = link.MinProfitRatePct,
            MinProfitAmount = link.MinProfitAmount,
            MaxSlPct = link.MaxSlPct,
            TrailingSlPct = link.TrailingSlPct,
            Enabled = link.Enabled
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
