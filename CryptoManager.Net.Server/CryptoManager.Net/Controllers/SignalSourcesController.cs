using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Signals;
using CryptoExchange.Net.Objects.Errors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CryptoManager.Net.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class SignalSourcesController : ApiController
    {
        private readonly ILogger _logger;
        private readonly ISignalSourceDescriptorRegistry _descriptorRegistry;
        private readonly SignalSourceConfigProtector _protector;
        private readonly ITelegramBotApiClient _telegramApiClient;

        public SignalSourcesController(ILogger<SignalSourcesController> logger, TrackerContext dbContext, ISignalSourceDescriptorRegistry descriptorRegistry, SignalSourceConfigProtector protector, ITelegramBotApiClient telegramApiClient) : base(dbContext)
        {
            _logger = logger;
            _descriptorRegistry = descriptorRegistry;
            _protector = protector;
            _telegramApiClient = telegramApiClient;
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
                    IsSecret = f.IsSecret,
                    Options = f.Options?.ToList() ?? []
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

            var conflictLabel = await FindConflictingSourceLabelAsync(descriptor, sourceType, request.Config, excludeSourceId: null);
            if (conflictLabel != null)
                return ApiResult<int>.Error(ApiErrors.SignalSourceDuplicateConfig(conflictLabel));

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

            // Secret fields in request.Config may be blank ("keep unchanged" - same convention
            // BuildForUpdate uses below) - resolve against the existing decrypted config BEFORE validating
            // (not after), otherwise an update that only touches a non-secret field (e.g. the chat-setup
            // assistant saving ChatId) fails validation for an "empty" BotToken that was never actually
            // being cleared - confirmed live: OwnBot-mode sources couldn't save a discovered chat id at all.
            var effectiveConfig = ResolveEffectiveConfig(descriptor, existing.ConfigJson, request.Config);
            var (valid, error) = descriptor.ValidateConfig(effectiveConfig);
            if (!valid)
                return ApiResult.Error(ApiErrors.SignalSourceInvalidConfig(error ?? "invalid"));

            var conflictLabel = await FindConflictingSourceLabelAsync(descriptor, existing.SourceType, effectiveConfig, excludeSourceId: id);
            if (conflictLabel != null)
                return ApiResult.Error(ApiErrors.SignalSourceDuplicateConfig(conflictLabel));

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

        /// <summary>TG-1 chat-setup assistant: a one-shot getUpdates poll (no persistent offset - see the
        /// TG-1 plan's Design-Entscheidung #6) so the UI can show which chats the bot has seen so far while
        /// the user adds it to a group/channel or sends a message. Telegram-specific, not part of the
        /// generic ISignalSourceDescriptor surface - the other source types have no equivalent concept.</summary>
        [HttpPost("{id}/telegram/discover-chats")]
        public async Task<ApiResult<IEnumerable<ApiTelegramDiscoveredChat>>> DiscoverTelegramChatsAsync(int id, CancellationToken ct)
        {
            var existing = await _dbContext.SignalSources.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (existing == null)
                return ApiResult<IEnumerable<ApiTelegramDiscoveredChat>>.Error(ApiErrors.SignalSourceNotFound);
            if (existing.SourceType != SignalSourceType.Telegram)
                return ApiResult<IEnumerable<ApiTelegramDiscoveredChat>>.Error(ApiErrors.SignalSourceNotTelegram);

            var descriptor = (TelegramSignalSourceDescriptor)_descriptorRegistry.Get(existing.SourceType);
            var config = _protector.Decrypt(descriptor, existing.ConfigJson);
            var token = descriptor.ResolveToken(config);
            if (string.IsNullOrEmpty(token))
                return ApiResult<IEnumerable<ApiTelegramDiscoveredChat>>.Error(ApiErrors.SignalSourceInvalidConfig("No bot token available"));

            // offset:null - a one-shot "replay whatever's still queued" read (TG-1's wizard usage, see
            // ITelegramBotApiClient.GetUpdatesAsync's own doc comment) - TG-2's persistent-offset polling
            // loop (TelegramPollingCoordinator) is a separate consumer of the same endpoint.
            var updates = await _telegramApiClient.GetUpdatesAsync(token, offset: null, timeoutSeconds: 3, ct);
            if (!updates.Success)
                return ApiResult<IEnumerable<ApiTelegramDiscoveredChat>>.Error(ApiErrors.SignalSourceInvalidConfig(updates.Error ?? "failed to fetch updates"));

            var distinctChats = updates.Data!
                .GroupBy(x => x.Chat.Id)
                .Select(g => g.First().Chat)
                .Select(x => new ApiTelegramDiscoveredChat { ChatId = x.Id, Type = x.Type, Title = x.Title, Username = x.Username });

            return ApiResult<IEnumerable<ApiTelegramDiscoveredChat>>.Ok(distinctChats);
        }

        [HttpGet("{id}/telegram/templates")]
        public async Task<ApiResult<IEnumerable<ApiTelegramParseTemplate>>> GetTelegramTemplatesAsync(int id)
        {
            var (_, error) = await ResolveTelegramSourceAsync(id);
            if (error != null)
                return ApiResult<IEnumerable<ApiTelegramParseTemplate>>.Error(error);

            var templates = await _dbContext.TelegramParseTemplates.Where(x => x.SignalSourceId == id).OrderBy(x => x.Order).AsNoTracking().ToListAsync();
            return ApiResult<IEnumerable<ApiTelegramParseTemplate>>.Ok(templates.Select(ToApiModel));
        }

        [HttpPost("{id}/telegram/templates")]
        public async Task<ApiResult<int>> AddTelegramTemplateAsync(int id, SaveTelegramParseTemplateRequest request)
        {
            var (_, error) = await ResolveTelegramSourceAsync(id);
            if (error != null)
                return ApiResult<int>.Error(error);

            if (!Enum.TryParse<SignalAction>(request.Action, ignoreCase: true, out var action))
                return ApiResult<int>.Error(ApiErrors.TelegramTemplateInvalidAction(request.Action));

            var patternError = ValidateTemplatePattern(request.Pattern);
            if (patternError != null)
                return ApiResult<int>.Error(ApiErrors.TelegramTemplateInvalidPattern(patternError));

            var template = new TelegramParseTemplate
            {
                SignalSourceId = id,
                Order = request.Order,
                Name = request.Name,
                Pattern = request.Pattern,
                Action = action.ToString(),
                Enabled = request.Enabled,
                CreatedAt = DateTime.UtcNow
            };
            _dbContext.TelegramParseTemplates.Add(template);
            await _dbContext.SaveChangesAsync();

            return ApiResult<int>.Ok(template.Id);
        }

        [HttpPut("{id}/telegram/templates/{templateId}")]
        public async Task<ApiResult> UpdateTelegramTemplateAsync(int id, int templateId, SaveTelegramParseTemplateRequest request)
        {
            var (_, error) = await ResolveTelegramSourceAsync(id);
            if (error != null)
                return ApiResult.Error(error);

            var existing = await _dbContext.TelegramParseTemplates.SingleOrDefaultAsync(x => x.SignalSourceId == id && x.Id == templateId);
            if (existing == null)
                return ApiResult.Error(ApiErrors.TelegramTemplateNotFound);

            if (!Enum.TryParse<SignalAction>(request.Action, ignoreCase: true, out var action))
                return ApiResult.Error(ApiErrors.TelegramTemplateInvalidAction(request.Action));

            var patternError = ValidateTemplatePattern(request.Pattern);
            if (patternError != null)
                return ApiResult.Error(ApiErrors.TelegramTemplateInvalidPattern(patternError));

            existing.Order = request.Order;
            existing.Name = request.Name;
            existing.Pattern = request.Pattern;
            existing.Action = action.ToString();
            existing.Enabled = request.Enabled;
            await _dbContext.SaveChangesAsync();

            return ApiResult.Ok();
        }

        [HttpDelete("{id}/telegram/templates/{templateId}")]
        public async Task<ApiResult> DeleteTelegramTemplateAsync(int id, int templateId)
        {
            var (_, error) = await ResolveTelegramSourceAsync(id);
            if (error != null)
                return ApiResult.Error(error);

            var existing = await _dbContext.TelegramParseTemplates.SingleOrDefaultAsync(x => x.SignalSourceId == id && x.Id == templateId);
            if (existing == null)
                return ApiResult.Ok();

            _dbContext.TelegramParseTemplates.Remove(existing);
            await _dbContext.SaveChangesAsync();
            return ApiResult.Ok();
        }

        /// <summary>TG-3 AC #2's live preview: runs SampleText against every one of the (possibly unsaved,
        /// possibly disabled) draft templates in the request, independently - one result per template, in the
        /// given order, unlike real ingest which stops at the first match.</summary>
        [HttpPost("{id}/telegram/templates/preview")]
        public async Task<ApiResult<List<ApiTelegramParseResult>>> PreviewTelegramTemplatesAsync(int id, PreviewTelegramTemplatesRequest request)
        {
            var (_, error) = await ResolveTelegramSourceAsync(id);
            if (error != null)
                return ApiResult<List<ApiTelegramParseResult>>.Error(error);

            var config = await GetTelegramNormalizationRulesAsync(id);

            var results = request.Templates.Select(t =>
            {
                var action = Enum.TryParse<SignalAction>(t.Action, ignoreCase: true, out var parsed) ? parsed : SignalAction.Open;
                var definition = new TelegramTemplateDefinition(t.Name, t.Pattern, action, t.Enabled, t.Order);
                return ToApiModel(TelegramSignalParser.TryParseTemplate(request.SampleText, definition, config));
            }).ToList();

            return ApiResult<List<ApiTelegramParseResult>>.Ok(results);
        }

        /// <summary>TG-3 AC #4's test-case source material - the last 50 Unparsed/Received journal entries for
        /// this source, newest first, read straight from the existing journal rather than a new message-log
        /// table (see the TG-3 plan's Design-Entscheidung #8).</summary>
        [HttpGet("{id}/telegram/recent-messages")]
        public async Task<ApiResult<IEnumerable<ApiTelegramRecentMessage>>> GetTelegramRecentMessagesAsync(int id)
        {
            var (_, error) = await ResolveTelegramSourceAsync(id);
            if (error != null)
                return ApiResult<IEnumerable<ApiTelegramRecentMessage>>.Error(error);

            var entries = await _dbContext.SignalJournalEntries
                .Where(x => x.SignalSourceId == id && (x.EventType == SignalJournalEventType.Unparsed || x.EventType == SignalJournalEventType.Received))
                .OrderByDescending(x => x.Timestamp)
                .Take(50)
                .AsNoTracking()
                .ToListAsync();

            var messages = entries
                .Select(x => new ApiTelegramRecentMessage { Timestamp = x.Timestamp, EventType = x.EventType.ToString(), Text = ExtractMessageText(x.MessageJson) })
                .Where(x => !string.IsNullOrEmpty(x.Text));

            return ApiResult<IEnumerable<ApiTelegramRecentMessage>>.Ok(messages);
        }

        [HttpGet("{id}/telegram/test-cases")]
        public async Task<ApiResult<IEnumerable<ApiTelegramParserTestCase>>> GetTelegramTestCasesAsync(int id)
        {
            var (_, error) = await ResolveTelegramSourceAsync(id);
            if (error != null)
                return ApiResult<IEnumerable<ApiTelegramParserTestCase>>.Error(error);

            var testCases = await _dbContext.TelegramParserTestCases.Where(x => x.SignalSourceId == id).OrderBy(x => x.CreatedAt).AsNoTracking().ToListAsync();
            return ApiResult<IEnumerable<ApiTelegramParserTestCase>>.Ok(testCases.Select(ToApiModel));
        }

        [HttpPost("{id}/telegram/test-cases")]
        public async Task<ApiResult<int>> AddTelegramTestCaseAsync(int id, AddTelegramParserTestCaseRequest request)
        {
            var (_, error) = await ResolveTelegramSourceAsync(id);
            if (error != null)
                return ApiResult<int>.Error(error);

            var testCase = new TelegramParserTestCase
            {
                SignalSourceId = id,
                Text = request.Text,
                ExpectedResultJson = JsonSerializer.Serialize(request.Expected),
                CreatedAt = DateTime.UtcNow
            };
            _dbContext.TelegramParserTestCases.Add(testCase);
            await _dbContext.SaveChangesAsync();

            return ApiResult<int>.Ok(testCase.Id);
        }

        [HttpDelete("{id}/telegram/test-cases/{testCaseId}")]
        public async Task<ApiResult> DeleteTelegramTestCaseAsync(int id, int testCaseId)
        {
            var (_, error) = await ResolveTelegramSourceAsync(id);
            if (error != null)
                return ApiResult.Error(error);

            var existing = await _dbContext.TelegramParserTestCases.SingleOrDefaultAsync(x => x.SignalSourceId == id && x.Id == testCaseId);
            if (existing == null)
                return ApiResult.Ok();

            _dbContext.TelegramParserTestCases.Remove(existing);
            await _dbContext.SaveChangesAsync();
            return ApiResult.Ok();
        }

        /// <summary>TG-3 AC #4's "Alle Testfälle prüfen" - runs every saved test case against the source's
        /// currently SAVED templates (unlike the preview endpoint, which runs against drafts).</summary>
        [HttpPost("{id}/telegram/test-cases/run")]
        public async Task<ApiResult<List<ApiTelegramTestCaseResult>>> RunTelegramTestCasesAsync(int id)
        {
            var (_, error) = await ResolveTelegramSourceAsync(id);
            if (error != null)
                return ApiResult<List<ApiTelegramTestCaseResult>>.Error(error);

            var templateRows = await _dbContext.TelegramParseTemplates.Where(x => x.SignalSourceId == id && x.Enabled).OrderBy(x => x.Order).AsNoTracking().ToListAsync();
            var templates = templateRows.Select(x => new TelegramTemplateDefinition(x.Name, x.Pattern, Enum.Parse<SignalAction>(x.Action), x.Enabled, x.Order)).ToList();
            var rules = await GetTelegramNormalizationRulesAsync(id);

            var testCaseRows = await _dbContext.TelegramParserTestCases.Where(x => x.SignalSourceId == id).OrderBy(x => x.CreatedAt).AsNoTracking().ToListAsync();
            var definitions = testCaseRows.Select(x => new TelegramParserTestCaseDefinition(x.Text, FromApiModel(JsonSerializer.Deserialize<ApiTelegramParseResult>(x.ExpectedResultJson) ?? new()))).ToList();

            var outcomes = TelegramParserRegressionRunner.Run(templates, rules, definitions);

            var results = testCaseRows.Zip(outcomes, (row, outcome) => new ApiTelegramTestCaseResult
            {
                TestCaseId = row.Id,
                Text = outcome.Text,
                Expected = ToApiModel(outcome.Expected),
                Actual = ToApiModel(outcome.Actual),
                Passed = outcome.Passed
            }).ToList();

            return ApiResult<List<ApiTelegramTestCaseResult>>.Ok(results);
        }

        private async Task<(SignalSource? Source, ApiError? Error)> ResolveTelegramSourceAsync(int id)
        {
            var source = await _dbContext.SignalSources.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (source == null)
                return (null, ApiErrors.SignalSourceNotFound);
            if (source.SourceType != SignalSourceType.Telegram)
                return (null, ApiErrors.SignalSourceNotTelegram);
            return (source, null);
        }

        private async Task<TelegramNormalizationRules> GetTelegramNormalizationRulesAsync(int signalSourceId)
        {
            var source = await _dbContext.SignalSources.AsNoTracking().SingleAsync(x => x.Id == signalSourceId);
            var descriptor = (TelegramSignalSourceDescriptor)_descriptorRegistry.Get(SignalSourceType.Telegram);
            var config = _protector.Decrypt(descriptor, source.ConfigJson);
            return TelegramNormalizationRules.Parse(config);
        }

        /// <summary>A structurally invalid pattern (unbalanced [ ] or { }, unknown placeholder) never crashes
        /// TelegramSignalParser - it surfaces as TelegramParseResult.Error instead (AC #6) - so validating a
        /// pattern here just means running it once against an empty sample and checking that Error field,
        /// without exposing the parser's internal compilation step.</summary>
        private static string? ValidateTemplatePattern(string pattern)
        {
            var probe = new TelegramTemplateDefinition("probe", pattern, SignalAction.Open, true, 0);
            return TelegramSignalParser.TryParseTemplate("", probe, TelegramNormalizationRules.None).Error;
        }

        /// <summary>MessageJson is always {"Before":..,"After":..} (SignalJournal.LogAsync) - Unparsed's After
        /// carries "Text" (TelegramSignalSource), Received's After carries "RawPayload" (SignalIngestGate) -
        /// this tries both rather than branching on EventType, so it stays correct if either shape changes.</summary>
        private static string ExtractMessageText(string messageJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(messageJson);
                if (!doc.RootElement.TryGetProperty("After", out var after) || after.ValueKind != JsonValueKind.Object)
                    return "";
                if (after.TryGetProperty("Text", out var text) && text.ValueKind == JsonValueKind.String)
                    return text.GetString() ?? "";
                if (after.TryGetProperty("RawPayload", out var raw) && raw.ValueKind == JsonValueKind.String)
                    return raw.GetString() ?? "";
                return "";
            }
            catch (JsonException)
            {
                return "";
            }
        }

        private static ApiTelegramParseTemplate ToApiModel(TelegramParseTemplate template) => new()
        {
            Id = template.Id,
            Order = template.Order,
            Name = template.Name,
            Pattern = template.Pattern,
            Action = template.Action,
            Enabled = template.Enabled,
            CreatedAt = template.CreatedAt
        };

        private static ApiTelegramParserTestCase ToApiModel(TelegramParserTestCase testCase) => new()
        {
            Id = testCase.Id,
            Text = testCase.Text,
            Expected = JsonSerializer.Deserialize<ApiTelegramParseResult>(testCase.ExpectedResultJson) ?? new(),
            CreatedAt = testCase.CreatedAt
        };

        private static ApiTelegramParseResult ToApiModel(TelegramParseResult result) => new()
        {
            Matched = result.Matched,
            TemplateName = result.TemplateName,
            Action = result.Action?.ToString(),
            Symbol = result.Symbol,
            Side = result.Side?.ToString(),
            Entry = result.Entry,
            Tp = result.Tp,
            Sl = result.Sl,
            QtyMode = result.Qty?.Mode.ToString(),
            QtyValue = result.Qty?.Value,
            Ref = result.Ref,
            Confidence = result.Confidence,
            Error = result.Error,
            Leverage = result.Leverage
        };

        private static TelegramParseResult FromApiModel(ApiTelegramParseResult api)
        {
            var action = Enum.TryParse<SignalAction>(api.Action, ignoreCase: true, out var parsedAction) ? parsedAction : (SignalAction?)null;
            var side = Enum.TryParse<CryptoExchange.Net.SharedApis.SharedPositionSide>(api.Side, ignoreCase: true, out var parsedSide) ? parsedSide : (CryptoExchange.Net.SharedApis.SharedPositionSide?)null;
            QtySpec? qty = api.QtyMode != null && Enum.TryParse<QtySpecMode>(api.QtyMode, ignoreCase: true, out var parsedMode) ? new QtySpec(parsedMode, api.QtyValue) : null;
            return new TelegramParseResult(api.Matched, api.TemplateName, action, api.Symbol, side, api.Entry, api.Tp, api.Sl, qty, api.Ref, api.Confidence, api.Error, api.Leverage);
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

        private async Task<string?> FindBlockingSignalGroupNameAsync(int userId, int signalSourceId)
        {
            return await _dbContext.SignalGroups
                .Where(x => x.UserId == userId && x.SignalSourceId == signalSourceId)
                .Select(x => x.Name)
                .FirstOrDefaultAsync();
        }

        /// <summary>Checks newConfig (already plaintext) against every other source of this user with the
        /// same SourceType via descriptor.ConflictsWith - returns the conflicting source's Label, or null.
        /// Secrets aren't deterministically encrypted (see the TG-1 plan's Recherche-Ergebnisse), so this
        /// decrypts each candidate rather than comparing ciphertext.</summary>
        private async Task<string?> FindConflictingSourceLabelAsync(ISignalSourceDescriptor descriptor, SignalSourceType sourceType, IReadOnlyDictionary<string, string> newConfig, int? excludeSourceId)
        {
            var candidates = await _dbContext.SignalSources
                .Where(x => x.UserId == UserId && x.SourceType == sourceType && (excludeSourceId == null || x.Id != excludeSourceId))
                .AsNoTracking()
                .ToListAsync();

            foreach (var candidate in candidates)
            {
                var existingConfig = _protector.Decrypt(descriptor, candidate.ConfigJson);
                if (descriptor.ConflictsWith(newConfig, existingConfig))
                    return candidate.Label;
            }

            return null;
        }

        /// <summary>Merges an Update request's incoming config with the existing decrypted config, exactly
        /// the way SignalSourceConfigProtector.BuildForUpdate resolves secrets (blank incoming = keep
        /// existing) - needed so the duplicate check compares the config as it will actually end up after
        /// saving, not a half-blank "just typed" one.</summary>
        private Dictionary<string, string> ResolveEffectiveConfig(ISignalSourceDescriptor descriptor, string existingConfigJson, IReadOnlyDictionary<string, string> incoming)
        {
            var existing = _protector.Decrypt(descriptor, existingConfigJson);
            var effective = new Dictionary<string, string>();
            foreach (var field in descriptor.ConfigFields)
            {
                var incomingValue = incoming.TryGetValue(field.Key, out var v) ? v : "";
                effective[field.Key] = field.IsSecret && string.IsNullOrEmpty(incomingValue)
                    ? existing.GetValueOrDefault(field.Key, "")
                    : incomingValue;
            }
            return effective;
        }
    }
}
