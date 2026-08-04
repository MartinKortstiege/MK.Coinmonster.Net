using CryptoExchange.Net.Objects.Errors;
using CryptoManager.Net.Copytrading.Simulator;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Controllers
{
    /// <summary>
    /// Manages Ablaufplan (replay run-plan) CSVs for "Simulator"-exchange accounts - see
    /// doc/AI/Architecture.md's Exchange Simulator section (or the plan this was built from) for the full
    /// design. Starting/pausing a replay itself needs no endpoint here - it's the existing CopyGroup
    /// Active/Paused toggle (CopytradingGroupsPage.razor), unchanged.
    /// </summary>
    [ApiController]
    [Route("[controller]")]
    public class SimulatorController : ApiController
    {
        public SimulatorController(TrackerContext dbContext) : base(dbContext)
        {
        }

        [HttpGet("apikeys/{id}/plans")]
        public async Task<ApiResult<IEnumerable<ApiSimulatorPlanSummary>>> ListPlansAsync(int id)
        {
            var (_, error) = await ResolveSimulatorAccountAsync(id);
            if (error != null)
                return ApiResult<IEnumerable<ApiSimulatorPlanSummary>>.Error(error);

            var plans = await _dbContext.SimulatorPlans
                .Where(x => x.UserApiKeyId == id)
                .OrderByDescending(x => x.ImportedAt)
                .Select(x => new ApiSimulatorPlanSummary
                {
                    PlanId = x.Id,
                    Name = x.Name,
                    SourceFileName = x.SourceFileName,
                    EntryCount = x.Entries.Count,
                    ImportedAt = x.ImportedAt
                })
                .ToListAsync();

            return ApiResult<IEnumerable<ApiSimulatorPlanSummary>>.Ok(plans);
        }

        [HttpPost("apikeys/{id}/plan")]
        [RequestSizeLimit(20_000_000)]
        public async Task<ApiResult<ApiSimulatorPlanImportResult>> ImportPlanAsync(int id, IFormFile file)
        {
            var (account, error) = await ResolveSimulatorAccountAsync(id);
            if (error != null)
                return ApiResult<ApiSimulatorPlanImportResult>.Error(error);

            if (file == null || file.Length == 0)
                return ApiResult<ApiSimulatorPlanImportResult>.Error(ErrorType.InvalidParameter, null, "No file uploaded.");

            SimulatorPlanCsvResult parsed;
            using (var reader = new StreamReader(file.OpenReadStream()))
                parsed = SimulatorPlanCsv.Parse(reader);

            if (parsed.Errors.Count > 0)
                return ApiResult<ApiSimulatorPlanImportResult>.Error(ErrorType.InvalidParameter, null, string.Join("; ", parsed.Errors.Take(20)));

            if (parsed.Entries.Count == 0)
                return ApiResult<ApiSimulatorPlanImportResult>.Error(ErrorType.InvalidParameter, null, "No entries found in file.");

            var plan = new SimulatorPlan
            {
                UserApiKeyId = account!.Id,
                Name = Path.GetFileNameWithoutExtension(file.FileName),
                SourceFileName = file.FileName,
                ImportedAt = DateTime.UtcNow,
                Entries = parsed.Entries
            };
            _dbContext.SimulatorPlans.Add(plan);
            await _dbContext.SaveChangesAsync();

            return ApiResult<ApiSimulatorPlanImportResult>.Ok(new ApiSimulatorPlanImportResult { PlanId = plan.Id, EntryCount = parsed.Entries.Count });
        }

        [HttpDelete("plans/{planId}")]
        public async Task<ApiResult> DeletePlanAsync(int planId)
        {
            var plan = await _dbContext.SimulatorPlans.Include(x => x.UserApiKey).SingleOrDefaultAsync(x => x.Id == planId && x.UserApiKey.UserId == UserId);
            if (plan == null)
                return ApiResult.Ok();

            _dbContext.SimulatorPlans.Remove(plan);
            await _dbContext.SaveChangesAsync();
            return ApiResult.Ok();
        }

        private async Task<(UserApiKey? Account, ApiError? Error)> ResolveSimulatorAccountAsync(int apiKeyId)
        {
            var account = await _dbContext.UserApiKeys.SingleOrDefaultAsync(x => x.UserId == UserId && x.Id == apiKeyId);
            if (account == null)
                return (null, ApiErrors.NoApiKeyConfigured);

            if (!string.Equals(account.Exchange, "Simulator", StringComparison.OrdinalIgnoreCase))
                return (null, new ApiError(ErrorType.InvalidOperation, null, "Only Simulator accounts can have an Ablaufplan."));

            return (account, null);
        }
    }
}
