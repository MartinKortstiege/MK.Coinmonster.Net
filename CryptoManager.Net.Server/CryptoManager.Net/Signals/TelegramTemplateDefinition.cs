namespace CryptoManager.Net.Signals
{
    /// <summary>In-memory shape of a parse template - deliberately not the EF entity (TelegramParseTemplate)
    /// so TelegramSignalParser stays completely free of any DB dependency (TG-3 AC #5) and is trivially
    /// fixture-testable. The web/data layer maps DB rows to/from this record.</summary>
    public record TelegramTemplateDefinition(string Name, string Pattern, SignalAction Action, bool Enabled, int Order);
}
