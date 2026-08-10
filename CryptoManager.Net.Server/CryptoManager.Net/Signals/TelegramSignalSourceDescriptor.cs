using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Signals
{
    /// <summary>Placeholder for the Telegram source type (real BotToken/ChatId config fields, connection
    /// test against getMe/getChat, and the actual ingest land in the Signal-Trading epic's T1/T2 stories -
    /// see doc/Feature Signaltrading/FEATURE_Signalquelle_Telegram_Userstories.md). Registered now purely so
    /// SourceType.Telegram is selectable in the type dropdown (ST-1 scope) without pretending it's
    /// functional yet - TestConnectionAsync always reports "not implemented".</summary>
    public class TelegramSignalSourceDescriptor : ISignalSourceDescriptor
    {
        public SignalSourceType SourceType => SignalSourceType.Telegram;
        public string DisplayName => "Telegram";
        public IReadOnlyList<SignalSourceConfigField> ConfigFields => [];

        public (bool Valid, string? Error) ValidateConfig(IReadOnlyDictionary<string, string> config) => (true, null);

        public Task<(bool Success, string? Error)> TestConnectionAsync(IReadOnlyDictionary<string, string> config, CancellationToken ct)
            => Task.FromResult<(bool, string?)>((false, "Telegram source not yet implemented - coming in a future update"));
    }
}
