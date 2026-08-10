namespace CryptoManager.Net.Signals
{
    public enum SignalSourceConfigFieldType
    {
        Text,
        Number,
        Bool
    }

    /// <summary>Describes one entry of a SignalSource's type-specific ConfigJson dictionary - the UI's
    /// Signal Sources dialog renders its form purely from a list of these (fetched via
    /// GET /signal-sources/descriptors), no per-type client-side logic.</summary>
    public record SignalSourceConfigField(string Key, string Label, SignalSourceConfigFieldType Type, bool Required, bool IsSecret);
}
