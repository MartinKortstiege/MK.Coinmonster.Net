using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Signals
{
    /// <summary>The built-in "Manual" source: no config, always connectable - lets a user post test signals
    /// directly (via API/UI, added in ST-2) without any external system involved. Also the basis for the
    /// Signal-Trading test infrastructure (SignalSimulator, ST-7).</summary>
    public class ManualSignalSourceDescriptor : ISignalSourceDescriptor
    {
        public SignalSourceType SourceType => SignalSourceType.Manual;
        public string DisplayName => "Manual";
        public IReadOnlyList<SignalSourceConfigField> ConfigFields => [];

        public (bool Valid, string? Error) ValidateConfig(IReadOnlyDictionary<string, string> config) => (true, null);

        public Task<(bool Success, string? Error)> TestConnectionAsync(IReadOnlyDictionary<string, string> config, CancellationToken ct)
            => Task.FromResult<(bool, string?)>((true, null));
    }
}
