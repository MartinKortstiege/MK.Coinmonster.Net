using CryptoExchange.Net.Objects.Errors;
using CryptoManager.Net.Models.Response;

namespace CryptoManager.Net
{
    public static class ApiErrors
    {
        private const int _apiErrorCodeRangeStart = -10000;

        public static ApiError NoApiKeyConfigured { get; } = new ApiError(ErrorType.Unauthorized, (_apiErrorCodeRangeStart - 1).ToString(), "No API key configured for exchange");
        public static ApiError PassphraseRequired { get; } = new ApiError(ErrorType.Unauthorized, (_apiErrorCodeRangeStart - 2).ToString(), "Pass is required");
        public static ApiError RegistrationDisabled { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 3).ToString(), "Registration is not enabled");
        public static ApiError LoginFailed { get; } = new ApiError(ErrorType.Unauthorized, (_apiErrorCodeRangeStart - 4).ToString(), "Login failed");
        public static ApiError RefreshFailed { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 5).ToString(), "Refresh failed");
        public static ApiError CopyGroupNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 6).ToString(), "Copy group not found");
        public static ApiError CopyLinkNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 7).ToString(), "Copy link not found");
        public static ApiError AccountAlreadyMaster(string groupName) => new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 8).ToString(), $"Account is already Master in group '{groupName}'");
        public static ApiError AccountAlreadyChild(string groupName) => new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 9).ToString(), $"Account is already a Child in group '{groupName}'");
        public static ApiError MasterCannotBeChildOfOwnGroup { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 10).ToString(), "The Master account cannot also be a Child of its own group");
        public static ApiError InvalidFactor { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 11).ToString(), "Factor must be greater than 0");
        public static ApiError InvalidRuleValue { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 12).ToString(), "Rule values must be greater than 0 when set");
        public static ApiError ApiKeyInUse(string groupName) => new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 13).ToString(), $"Key is in use by copy group '{groupName}' and cannot be deleted");
        public static ApiError DuplicateChildInGroup { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 14).ToString(), "This account is already a child in this group");
        public static ApiError CopyGroupHasOpenTrades { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 15).ToString(), "Copy group has open copy trades and cannot be deleted");
        public static ApiError CopyLinkHasOpenTrades { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 16).ToString(), "Copy link has open copy trades and cannot be deleted");
        public static ApiError UnsupportedTradingMode { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 17).ToString(), "Master trading mode must be Spot or PerpetualLinear");
        public static ApiError CopyPositionNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 18).ToString(), "Neither the Master nor the Child has an open position for this symbol");
        public static ApiError CopyPositionAlreadyInSync { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 19).ToString(), "The Child position is already in sync with the Master");
        public static ApiError OrderPlacementFailed(string? message) => new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 20).ToString(), $"Order placement failed: {message}");
        public static ApiError CannotSyncWithoutMasterPosition { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 21).ToString(), "Master has no position for this symbol - use Close instead of Copy");
        public static ApiError EmailNotConfirmed { get; } = new ApiError(ErrorType.Unauthorized, (_apiErrorCodeRangeStart - 22).ToString(), "Email address not confirmed yet");
        public static ApiError InvalidOrExpiredToken { get; } = new ApiError(ErrorType.Unauthorized, (_apiErrorCodeRangeStart - 23).ToString(), "Invalid or expired link");
        public static ApiError ConfirmationEmailFailed { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 24).ToString(), "Account created, but the confirmation email could not be sent - contact the administrator");
        public static ApiError ApiKeyHasHistory { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 25).ToString(), "Key has recorded history (e.g. balances) and cannot be deleted");
        public static ApiError TelegramChatIdNotConfigured { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 26).ToString(), "No Telegram chat id configured yet - save one first");
        public static ApiError TelegramTestMessageFailed(string? reason) => new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 27).ToString(), $"Failed to send the test message: {reason ?? "unknown error"}");
        public static ApiError CopyTradeNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 28).ToString(), "Copy trade not found");
        public static ApiError CopyTradeNotForceCopyable { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 29).ToString(), "Only a trade rejected by a copy-rule (MinProfitRatePct/MinProfitAmount/MaxSlPct) can be force-copied");
        public static ApiError ApiKeyHasWithdrawPermission(string exchange) => new ApiError(ErrorType.Unauthorized, (_apiErrorCodeRangeStart - 30).ToString(), $"This {exchange} API key has withdraw permission - for security, create and use a key without withdraw rights instead");
        public static ApiError SignalSourceNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 31).ToString(), "Signal source not found");
        public static ApiError SignalSourceLabelInUse(string label) => new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 32).ToString(), $"A signal source named '{label}' already exists");
        public static ApiError SignalSourceInvalidConfig(string reason) => new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 33).ToString(), $"Invalid configuration: {reason}");
        public static ApiError SignalSourceInUse(string groupName) => new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 34).ToString(), $"Source is in use by signal group '{groupName}' and cannot be deleted");
        public static ApiError SignalSourceNotManual { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 35).ToString(), "Only a Manual source accepts signals posted directly through this endpoint");
        public static ApiError SignalSourceNotEnabled { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 36).ToString(), "Signal source is disabled");
        public static ApiError SignalInvalidAction(string action) => new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 37).ToString(), $"Unknown action '{action}' - expected Open, Close, PartialClose or ModifyTpSl");
        public static ApiError SignalInvalidSide(string side) => new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 38).ToString(), $"Unknown side '{side}' - expected Long or Short");
        public static ApiError SignalGroupNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 39).ToString(), "Signal group not found");
        public static ApiError SignalLinkNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 40).ToString(), "Signal link not found");
        public static ApiError DuplicateChildInSignalGroup { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 41).ToString(), "This account is already a child link in this signal group");
        public static ApiError SignalLinkSizingValueRequired { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 42).ToString(), "SizingValue is required unless SizingMode is FromSignal");
        public static ApiError InvalidSignalLinkRuleValue { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 43).ToString(), "Rule values must be greater than 0 when set");
        public static ApiError ApiKeyInUseBySignalLink(string groupName) => new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 44).ToString(), $"Key is in use by signal group '{groupName}' and cannot be deleted");
        public static ApiError SignalLinkSymbolBlockNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 45).ToString(), "Symbol block not found");
        public static ApiError SignalPendingApprovalNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 46).ToString(), "Pending approval not found");
        public static ApiError SignalPendingApprovalAlreadyAnswered { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 47).ToString(), "This pending approval was already answered or has expired");
        public static ApiError SignalPositionNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 48).ToString(), "No open position found for this symbol/side on this child link");
        public static ApiError SignalSourceDuplicateConfig(string label) => new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 49).ToString(), $"A signal source with the same connection already exists: '{label}'");
        public static ApiError SignalSourceNotTelegram { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 50).ToString(), "This action is only available for Telegram signal sources");
        public static ApiError TelegramTemplateNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 51).ToString(), "Parse template not found");
        public static ApiError TelegramTemplateInvalidPattern(string reason) => new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 52).ToString(), $"Invalid pattern: {reason}");
        public static ApiError TelegramTemplateInvalidAction(string action) => new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 53).ToString(), $"Unknown action '{action}' - expected Open, Close, PartialClose or ModifyTpSl");
        public static ApiError TelegramTestCaseNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 54).ToString(), "Test case not found");
        public static ApiError SignalCorrelationPendingApprovalNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 55).ToString(), "Correlation pending approval not found");
        public static ApiError SignalCorrelationPendingApprovalAlreadyAnswered { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 56).ToString(), "This correlation pending approval was already answered or has expired");
        public static ApiError SignalCorrelationPendingApprovalInvalidCandidate { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 57).ToString(), "The selected position is not one of this approval's candidates, or is no longer open");
        public static ApiError TelegramBotTokenNotConfigured { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 58).ToString(), "No Telegram bot token configured on the server");
        public static ApiError SignalLinkLeverageValueRequired { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 59).ToString(), "LeverageValue is required unless LeverageMode is None");
        public static ApiError TpSlNotApplicableToSpot { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 60).ToString(), "TP/SL is a Futures-only concept - this group's Master trading mode is Spot");
        public static ApiError TpSlRequiresAtLeastOneValue { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 61).ToString(), "At least one of tpPrice/slPrice must be provided");
        public static ApiError TelegramTopicIdMustBeNumeric { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 62).ToString(), "Telegram topic id must be the numeric message_thread_id (use the Discover button, not the group name or a topic link)");
        public static ApiError UnrecognizedSymbolFormat { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 63).ToString(), "Could not derive a base/quote asset from this symbol");
        public static ApiError PositionNotFound { get; } = new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 64).ToString(), "No open position found for this symbol/side");
        public static ApiError TrailingTpRequiresActivationPrice { get; } = new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 65).ToString(), "activationPrice is required when enabling Trailing TP");
        /// <summary>Bybit's own native trading-stop endpoint rejects an activePrice that isn't already past
        /// the current market for a Long ("greater than session_average_price ... and last_price") or Short
        /// (the mirror, "less than") - confirmed live (Bybit Demo, -10020) and via Bybit's own help center.
        /// Validated up front so the user gets this message instead of Bybit's own confusing raw error text.</summary>
        public static ApiError TrailingTpActivationPriceNotBeyondCurrentPrice(decimal threshold, bool isLong) => new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 66).ToString(),
            $"Activation price must be {(isLong ? "greater" : "less")} than the current entry/market price ({(isLong ? ">" : "<")} {threshold})");
        public static ApiError InvalidKlineInterval(string interval) => new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 67).ToString(), $"Unsupported interval '{interval}' - expected one of 1m, 5m, 15m, 1h, 4h, 1d");
        public static ApiError InvalidKlineLimit(int max) => new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 68).ToString(), $"limit must be between 1 and {max}");
        /// <summary>The TradingView bridge has no auth token, so only the legacy tv-basicstudies family
        /// would work - every Pine based indicator is refused by TradingView with "study_limit_exceeded".
        /// See doc/TradingView-Indikatoren-POC-Plan.md.</summary>
        public static ApiError TradingViewNotConfigured { get; } = new ApiError(ErrorType.InvalidOperation, (_apiErrorCodeRangeStart - 69).ToString(), "TradingView bridge is not configured - no auth token available");
        /// <summary>Either this account has no access to the invite-only script, or the recorded session
        /// expired. TradingView answers 404 in both cases, so the two cannot be told apart.</summary>
        public static ApiError TradingViewAccessDenied(string pineId) => new ApiError(ErrorType.Unauthorized, (_apiErrorCodeRangeStart - 70).ToString(), $"No access to TradingView script '{pineId}' - the account lacks access or the session expired");
        public static ApiError TradingViewRequestFailed(string message) => new ApiError(ErrorType.Unknown, (_apiErrorCodeRangeStart - 71).ToString(), message);
        public static ApiError InvalidTradingViewBarCount(int max) => new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 72).ToString(), $"bars must be between 1 and {max}");
        public static ApiError InvalidTradingViewHistoryBarCount(int max) => new ApiError(ErrorType.InvalidParameter, (_apiErrorCodeRangeStart - 73).ToString(), $"historyBars must be between 0 and {max}");
    }

}
