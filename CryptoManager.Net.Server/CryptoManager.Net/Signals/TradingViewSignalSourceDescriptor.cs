using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Signals
{
    /// <summary>Placeholder for the TradingView source type (real Passphrase/IpAllowlist config fields, the
    /// webhook endpoint, and the actual ingest land in the Signal-Trading epic's V1/V2 stories - see
    /// doc/Feature Signaltrading/FEATURE_Signalquelle_TradingView_Userstories.md). Registered now purely so
    /// SourceType.TradingView is selectable in the type dropdown (ST-1 scope) without pretending it's
    /// functional yet - TestConnectionAsync always reports "not implemented".</summary>
    public class TradingViewSignalSourceDescriptor : ISignalSourceDescriptor
    {
        public SignalSourceType SourceType => SignalSourceType.TradingView;
        public string DisplayName => "TradingView";
        public IReadOnlyList<SignalSourceConfigField> ConfigFields => [];

        public (bool Valid, string? Error) ValidateConfig(IReadOnlyDictionary<string, string> config) => (true, null);

        public Task<(bool Success, string? Error)> TestConnectionAsync(IReadOnlyDictionary<string, string> config, CancellationToken ct)
            => Task.FromResult<(bool, string?)>((false, "TradingView source not yet implemented - coming in a future update"));
    }
}
