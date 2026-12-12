namespace CryptoManager.Net.Signals
{
    public enum SignalSourceConfigFieldType
    {
        Text,
        Number,
        Bool,
        /// <summary>A fixed set of string values, rendered as a dropdown (see Options) - added for TG-1's
        /// BotTokenMode (OwnBot|SystemBot) rather than repurposing Bool, so the field keeps its real
        /// (non-boolean) values and the renderer gains a reusable capability for future descriptors.</summary>
        Enum
    }

    /// <summary>Describes one entry of a SignalSource's type-specific ConfigJson dictionary - the UI's
    /// Signal Sources dialog renders its form purely from a list of these (fetched via
    /// GET /signal-sources/descriptors), no per-type client-side logic. Options is only meaningful (and
    /// non-empty) when Type is Enum - the exact values persisted into ConfigJson, not display labels.</summary>
    public record SignalSourceConfigField(string Key, string Label, SignalSourceConfigFieldType Type, bool Required, bool IsSecret, IReadOnlyList<string>? Options = null);
}
