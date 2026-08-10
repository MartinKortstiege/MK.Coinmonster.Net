using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class SignalSourcesController : ApiController
    {
        private readonly ILogger _logger;
        private readonly ISignalSourceDescriptorRegistry _descriptorRegistry;
        private readonly SignalSourceConfigProtector _protector;

        public SignalSourcesController(ILogger<SignalSourcesController> logger, TrackerContext dbContext, ISignalSourceDescriptorRegistry descriptorRegistry, SignalSourceConfigProtector protector) : base(dbContext)
        {
            _logger = logger;
            _descriptorRegistry = descriptorRegistry;
            _protector = protector;
        }

        [HttpGet]
        public async Task<ApiResult<IEnumerable<ApiSignalSource>>> ListAsync()
        {
            var sources = await _dbContext.SignalSources.Where(x => x.UserId == UserId).OrderBy(x => x.Label).AsNoTracking().ToListAsync();
            return ApiResult<IEnumerable<ApiSignalSource>>.Ok(sources.Select(ToApiModel));
        }

        [HttpGet("descriptors")]
        public ApiResult<List<ApiSignalSourceDescriptor>> GetDescriptors()
        {
            return ApiResult<List<ApiSignalSourceDescriptor>>.Ok(_descriptorRegistry.All.Select(x => new ApiSignalSourceDescriptor
            {
                SourceType = x.SourceType.ToString(),
                DisplayName = x.DisplayName,
                ConfigFields = x.ConfigFields.Select(f => new ApiSignalSourceConfigField
                {
                    Key = f.Key,
                    Label = f.Label,
                    Type = f.Type.ToString(),
                    Required = f.Required,
                    IsSecret = f.IsSecret
                }).ToList()
            }).ToList());
        }

        [HttpPost]
        public async Task<ApiResult<int>> AddAsync(AddSignalSourceRequest request)
        {
            if (!Enum.TryParse<SignalSourceType>(request.SourceType, ignoreCase: true, out var sourceType))
                return ApiResult<int>.Error(ApiErrors.SignalSourceInvalidConfig($"Unknown source type '{request.SourceType}'"));

            var duplicateLabel = await _dbContext.SignalSources.Where(x => x.UserId == UserId && x.Label == request.Label).AsNoTracking().AnyAsync();
            if (duplicateLabel)
                return ApiResult<int>.Error(ApiErrors.SignalSourceLabelInUse(request.Label));

            var descriptor = _descriptorRegistry.Get(sourceType);
            var (valid, error) = descriptor.ValidateConfig(request.Config);
            if (!valid)
                return ApiResult<int>.Error(ApiErrors.SignalSourceInvalidConfig(error ?? "invalid"));

            var source = new SignalSource
            {
                UserId = UserId,
                SourceType = sourceType,
                Label = request.Label,
                Enabled = request.Enabled,
                Status = SignalSourceStatus.Ok,
                ConfigJson = _protector.BuildForCreate(descriptor, request.Config),
                CreatedAt = DateTime.UtcNow
            };
            _dbContext.SignalSources.Add(source);
            await _dbContext.SaveChangesAsync();

            return ApiResult<int>.Ok(source.Id);
        }

        [HttpPut("{id}")]
        public async Task<ApiResult> UpdateAsync(int id, UpdateSignalSourceRequest request)
        {
            var existing = await _dbContext.SignalSources.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (existing == null)
                return ApiResult.Error(ApiErrors.SignalSourceNotFound);

            if (existing.Label != request.Label)
            {
                var duplicateLabel = await _dbContext.SignalSources.Where(x => x.UserId == UserId && x.Label == request.Label && x.Id != id).AsNoTracking().AnyAsync();
                if (duplicateLabel)
                    return ApiResult.Error(ApiErrors.SignalSourceLabelInUse(request.Label));
            }

            var descriptor = _descriptorRegistry.Get(existing.SourceType);
            var (valid, error) = descriptor.ValidateConfig(request.Config);
            if (!valid)
                return ApiResult.Error(ApiErrors.SignalSourceInvalidConfig(error ?? "invalid"));

            existing.Label = request.Label;
            existing.Enabled = request.Enabled;
            existing.ConfigJson = _protector.BuildForUpdate(descriptor, existing.ConfigJson, request.Config);

            await _dbContext.SaveChangesAsync();
            return ApiResult.Ok();
        }

        [HttpDelete("{id}")]
        public async Task<ApiResult> DeleteAsync(int id)
        {
            var existing = await _dbContext.SignalSources.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (existing == null)
                return ApiResult.Ok();

            var blockingGroupName = await FindBlockingSignalGroupNameAsync(UserId, id);
            if (blockingGroupName != null)
                return ApiResult.Error(ApiErrors.SignalSourceInUse(blockingGroupName));

            _dbContext.SignalSources.Remove(existing);
            await _dbContext.SaveChangesAsync();
            return ApiResult.Ok();
        }

        [HttpPost("{id}/test")]
        public async Task<ApiResult<bool>> TestAsync(int id, CancellationToken ct)
        {
            var existing = await _dbContext.SignalSources.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (existing == null)
                return ApiResult<bool>.Error(ApiErrors.SignalSourceNotFound);

            var descriptor = _descriptorRegistry.Get(existing.SourceType);
            var config = _protector.Decrypt(descriptor, existing.ConfigJson);
            var (success, error) = await descriptor.TestConnectionAsync(config, ct);

            existing.Status = success ? SignalSourceStatus.Ok : SignalSourceStatus.Error;
            existing.LastError = success ? null : error;
            existing.LastActivityAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync();

            if (!success)
            {
                _logger.LogWarning("SignalSourcesController: connection test failed for source {Id} user {User}: {Error}", id, UserId, error);
                return ApiResult<bool>.Error(ApiErrors.SignalSourceInvalidConfig(error ?? "connection test failed"));
            }

            return ApiResult<bool>.Ok(true);
        }

        private ApiSignalSource ToApiModel(SignalSource source)
        {
            var descriptor = _descriptorRegistry.Get(source.SourceType);
            return new ApiSignalSource
            {
                Id = source.Id,
                SourceType = source.SourceType.ToString(),
                Label = source.Label,
                Enabled = source.Enabled,
                Status = source.Status.ToString(),
                LastError = source.LastError,
                LastActivityAt = source.LastActivityAt,
                Config = _protector.Mask(descriptor, source.ConfigJson),
                CreatedAt = source.CreatedAt
            };
        }

        // TODO(ST-3): SignalGroups doesn't exist yet - once it does, look up whether any SignalGroup for
        // this user references this source (mirrors IAccountResolver.FindBlockingCopyGroupNameAsync's role
        // for UserApiKeys/CopyGroups) and return its name here instead of always null.
        private Task<string?> FindBlockingSignalGroupNameAsync(int userId, int signalSourceId)
            => Task.FromResult<string?>(null);
    }
}
