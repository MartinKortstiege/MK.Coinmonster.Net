using CryptoManager.Net.Database.Models;
using Microsoft.Extensions.Configuration;
using System.Text.RegularExpressions;

namespace CryptoManager.Net.Signals
{
    /// <summary>TG-1: Telegram source configuration, connection test, and duplicate detection. The actual
    /// message ingest (long-polling, dedupe, catch-up) is TG-2 - this descriptor only gets a source to the
    /// point where BotTokenMode/BotToken/ChatId are valid and proven reachable.
    ///
    /// BotTokenMode "SystemBot" reuses the same bot TelegramNotifier already sends alerts through
    /// (TelegramSystemBotTokenResolver - same config-then-env-var resolution, deliberately shared rather than
    /// duplicated). "OwnBot" uses a per-source token the user supplies themselves.</summary>
    public class TelegramSignalSourceDescriptor : ISignalSourceDescriptor
    {
        public const string FieldBotTokenMode = "BotTokenMode";
        public const string FieldBotToken = "BotToken";
        public const string FieldChatId = "ChatId";
        public const string FieldFreshnessWindowMinutes = "FreshnessWindowMinutes";
        public const string FieldSymbolAliases = "SymbolAliases";
        public const string FieldSideSynonyms = "SideSynonyms";
        public const string FieldDecimalComma = "DecimalComma";
        public const string FieldKeywordFallbackEnabled = "KeywordFallbackEnabled";
        public const string FieldCloseKeywords = "CloseKeywords";
        public const string ModeSystemBot = "SystemBot";
        public const string ModeOwnBot = "OwnBot";
        public const int DefaultFreshnessWindowMinutes = 10;

        private static readonly Regex BotTokenFormat = new(@"^\d+:[A-Za-z0-9_-]{30,}$", RegexOptions.Compiled);

        private readonly IConfiguration _configuration;
        private readonly ITelegramBotApiClient _apiClient;

        public TelegramSignalSourceDescriptor(IConfiguration configuration, ITelegramBotApiClient apiClient)
        {
            _configuration = configuration;
            _apiClient = apiClient;
        }

        public SignalSourceType SourceType => SignalSourceType.Telegram;
        public string DisplayName => "Telegram";

        public IReadOnlyList<SignalSourceConfigField> ConfigFields =>
        [
            new SignalSourceConfigField(FieldBotTokenMode, "Bot", SignalSourceConfigFieldType.Enum, Required: true, IsSecret: false, Options: [ModeSystemBot, ModeOwnBot]),
            // Not Required at the field level - only required conditionally (BotTokenMode == OwnBot), which
            // this flat field model can't express; enforced in ValidateConfig instead.
            new SignalSourceConfigField(FieldBotToken, "Bot Token (own bot)", SignalSourceConfigFieldType.Text, Required: false, IsSecret: true),
            // Left empty until the chat setup assistant runs (AC #1) - never required here.
            new SignalSourceConfigField(FieldChatId, "Chat Id", SignalSourceConfigFieldType.Text, Required: false, IsSecret: false),
            // TG-2: messages older than this (Telegram's own message.date vs. now) are journaled as
            // StaleSignal and never executed - see TelegramSignalSource. Empty/unset falls back to
            // DefaultFreshnessWindowMinutes (ResolveFreshnessWindow below).
            new SignalSourceConfigField(FieldFreshnessWindowMinutes, "Freshness window (minutes)", SignalSourceConfigFieldType.Number, Required: false, IsSecret: false),
            // TG-3 normalization rules - applied by TelegramSignalParser to a template's raw captured
            // strings. "key=value;key=value" mini-DSL (TelegramNormalizationRules.ParsePairs) rather than a
            // new list/table-valued field type, since the flat Text/Number/Bool/Enum field model has no
            // concept of a repeatable sub-field.
            new SignalSourceConfigField(FieldSymbolAliases, "Symbol aliases (e.g. BTC=BTCUSDT;ETH=ETHUSDT)", SignalSourceConfigFieldType.Text, Required: false, IsSecret: false),
            // "Long"/"Short" (and Buy/Sell) are always recognized regardless of this field - it only extends
            // recognition to further source-specific wording (e.g. German "kauf"/"verkauf").
            new SignalSourceConfigField(FieldSideSynonyms, "Side synonyms (e.g. kauf=Long;verkauf=Short)", SignalSourceConfigFieldType.Text, Required: false, IsSecret: false),
            new SignalSourceConfigField(FieldDecimalComma, "Use ',' as the decimal separator", SignalSourceConfigFieldType.Bool, Required: false, IsSecret: false),
            // TG-6: opt-in, off by default - existing sources keep today's "template match or nothing" behavior
            // until explicitly switched on. See TelegramSignalParser.TryKeywordFallback for the matching rules.
            new SignalSourceConfigField(FieldKeywordFallbackEnabled, "Execute on unambiguous keyword match even without a template match", SignalSourceConfigFieldType.Bool, Required: false, IsSecret: false),
            new SignalSourceConfigField(FieldCloseKeywords, "Close keywords (e.g. SCHLIESSE;CLOSE;EXIT)", SignalSourceConfigFieldType.Text, Required: false, IsSecret: false)
        ];

        public (bool Valid, string? Error) ValidateConfig(IReadOnlyDictionary<string, string> config)
        {
            var mode = config.GetValueOrDefault(FieldBotTokenMode, "");
            if (mode != ModeSystemBot && mode != ModeOwnBot)
                return (false, $"{FieldBotTokenMode} must be '{ModeSystemBot}' or '{ModeOwnBot}'");

            if (mode == ModeOwnBot)
            {
                var token = config.GetValueOrDefault(FieldBotToken, "");
                if (string.IsNullOrWhiteSpace(token))
                    return (false, $"{FieldBotToken} is required when {FieldBotTokenMode} is {ModeOwnBot}");
                if (!BotTokenFormat.IsMatch(token))
                    return (false, "Bot Token does not look like a valid Telegram bot token (expected '<digits>:<35+ chars>')");
            }

            var chatId = config.GetValueOrDefault(FieldChatId, "");
            if (!string.IsNullOrWhiteSpace(chatId) && !long.TryParse(chatId, out _))
                return (false, $"{FieldChatId} must be a valid integer chat id");

            var freshnessWindow = config.GetValueOrDefault(FieldFreshnessWindowMinutes, "");
            if (!string.IsNullOrWhiteSpace(freshnessWindow) && (!int.TryParse(freshnessWindow, out var minutes) || minutes <= 0))
                return (false, $"{FieldFreshnessWindowMinutes} must be a positive whole number of minutes");

            var symbolAliasesError = ValidatePairsFormat(config.GetValueOrDefault(FieldSymbolAliases, ""), FieldSymbolAliases);
            if (symbolAliasesError != null)
                return (false, symbolAliasesError);
            var sideSynonymsError = ValidatePairsFormat(config.GetValueOrDefault(FieldSideSynonyms, ""), FieldSideSynonyms);
            if (sideSynonymsError != null)
                return (false, sideSynonymsError);

            return (true, null);
        }

        public async Task<(bool Success, string? Error)> TestConnectionAsync(IReadOnlyDictionary<string, string> config, CancellationToken ct)
        {
            var (valid, validationError) = ValidateConfig(config);
            if (!valid)
                return (false, validationError);

            var token = ResolveToken(config);
            if (string.IsNullOrEmpty(token))
                return (false, "No bot token available - either the system bot isn't configured, or no own token was supplied");

            var me = await _apiClient.GetMeAsync(token, ct);
            if (!me.Success)
                return (false, $"Bot token invalid: {me.Error}");

            var chatIdRaw = config.GetValueOrDefault(FieldChatId, "");
            if (string.IsNullOrWhiteSpace(chatIdRaw))
                // No chat picked yet - the setup assistant runs next. The token itself is proven valid,
                // which is everything that can be checked at this stage (AC #1's expected intermediate state).
                return (true, null);

            var chatId = long.Parse(chatIdRaw);
            var chat = await _apiClient.GetChatAsync(token, chatId, ct);
            if (!chat.Success)
                return (false, $"Could not access chat: {chat.Error}");

            var member = await _apiClient.GetChatMemberAsync(token, chatId, me.Data!.Id, ct);
            if (!member.Success)
                return (false, $"Could not determine bot membership: {member.Error}");

            // Channels only ever have admins, never a plain "member" slot for a bot - being added to a
            // channel at all requires admin rights, so this is the correct (and only) bar for channels.
            if (chat.Data!.Type == "channel")
            {
                if (member.Data!.Status is not ("administrator" or "creator"))
                    return (false, "Bot ist nicht Admin des Kanals");
            }
            else
            {
                if (member.Data!.Status is "left" or "kicked")
                    return (false, "Bot ist kein Mitglied der Gruppe");
            }

            return (true, null);
        }

        public bool ConflictsWith(IReadOnlyDictionary<string, string> newConfig, IReadOnlyDictionary<string, string> existingConfig)
        {
            var newChatId = newConfig.GetValueOrDefault(FieldChatId, "");
            var existingChatId = existingConfig.GetValueOrDefault(FieldChatId, "");
            // Both still mid-setup (no chat chosen yet) - nothing to compare, never blocks a second
            // in-progress setup.
            if (string.IsNullOrWhiteSpace(newChatId) || string.IsNullOrWhiteSpace(existingChatId))
                return false;
            if (newChatId != existingChatId)
                return false;

            var newMode = newConfig.GetValueOrDefault(FieldBotTokenMode, "");
            var existingMode = existingConfig.GetValueOrDefault(FieldBotTokenMode, "");
            if (newMode != existingMode)
                return false;

            if (newMode == ModeOwnBot)
                return newConfig.GetValueOrDefault(FieldBotToken, "") == existingConfig.GetValueOrDefault(FieldBotToken, "");

            // Both SystemBot + same ChatId - the same underlying bot reading the same chat twice.
            return true;
        }

        /// <summary>Public so SignalSourcesController's discover-chats endpoint (Telegram-specific, not part
        /// of the generic ISignalSourceDescriptor surface) can resolve the same effective token without
        /// duplicating the SystemBot-vs-OwnBot branch.</summary>
        public string? ResolveToken(IReadOnlyDictionary<string, string> config)
            => config.GetValueOrDefault(FieldBotTokenMode, "") == ModeOwnBot
                ? config.GetValueOrDefault(FieldBotToken, "")
                : TelegramSystemBotTokenResolver.Resolve(_configuration);

        /// <summary>Public so TelegramSignalSource (TG-2) can resolve the same default-applying logic
        /// without duplicating it.</summary>
        public static TimeSpan ResolveFreshnessWindow(IReadOnlyDictionary<string, string> config)
        {
            var raw = config.GetValueOrDefault(FieldFreshnessWindowMinutes, "");
            var minutes = !string.IsNullOrWhiteSpace(raw) && int.TryParse(raw, out var parsed) && parsed > 0 ? parsed : DefaultFreshnessWindowMinutes;
            return TimeSpan.FromMinutes(minutes);
        }

        /// <summary>Structural check only ("key=value" pairs separated by ';', no duplicate keys) - actual
        /// parsing/lookup is TelegramNormalizationRules.ParsePairs, which is deliberately tolerant (skips a
        /// malformed pair rather than throwing) since it also runs on every already-saved config at ingest
        /// time, not just here at save time.</summary>
        private static string? ValidatePairsFormat(string raw, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
                    return $"{fieldName}: '{pair}' is not a valid 'key=value' pair";
                if (!seenKeys.Add(parts[0].Trim()))
                    return $"{fieldName}: duplicate key '{parts[0].Trim()}'";
            }
            return null;
        }
    }
}
