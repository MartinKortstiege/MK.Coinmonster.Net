using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Signals
{
    /// <summary>One implementation per SignalSourceType - describes its config shape and how to validate/
    /// test a connection with it. Resolved at runtime via ISignalSourceDescriptorRegistry (DI-registered
    /// individually, looked up by SourceType), mirroring the DispatchingChildTradingClientFactory pattern
    /// Copytrading already uses for per-exchange dispatch (Copytrading/Simulator/DispatchingFactories.cs).</summary>
    public interface ISignalSourceDescriptor
    {
        SignalSourceType SourceType { get; }
        string DisplayName { get; }
        IReadOnlyList<SignalSourceConfigField> ConfigFields { get; }

        /// <summary>Structural validation only (required fields present, correct type) - not a live check,
        /// see TestConnectionAsync for that.</summary>
        (bool Valid, string? Error) ValidateConfig(IReadOnlyDictionary<string, string> config);

        Task<(bool Success, string? Error)> TestConnectionAsync(IReadOnlyDictionary<string, string> config, CancellationToken ct);

        /// <summary>Whether newConfig would be a duplicate of an existing source's already-decrypted config
        /// (same underlying external identity - e.g. Telegram's (bot, chat) pair) - checked by
        /// SignalSourcesController against every other source of the same user/SourceType before Add/Update.
        /// Default false: most source types (Manual, TradingView today) have no natural duplicate concept
        /// beyond the already-enforced unique Label.</summary>
        bool ConflictsWith(IReadOnlyDictionary<string, string> newConfig, IReadOnlyDictionary<string, string> existingConfig) => false;
    }
}
