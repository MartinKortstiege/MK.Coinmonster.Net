namespace CryptoManager.Net.Signals
{
    /// <summary>Per-source normalization applied to a template's raw captured strings before they become a
    /// Signal's typed fields (TG-3 AC #1) - resolved once from the source's decrypted config (see
    /// TelegramSignalSourceDescriptor's SymbolAliases/SideSynonyms/DecimalComma fields) and passed into
    /// TelegramSignalParser as a plain value, keeping the parser itself config/DB-free.</summary>
    public record TelegramNormalizationRules(IReadOnlyDictionary<string, string> SymbolAliases, IReadOnlyDictionary<string, string> SideSynonyms, bool DecimalComma)
    {
        public static readonly TelegramNormalizationRules None = new(new Dictionary<string, string>(), new Dictionary<string, string>(), false);

        /// <summary>Parses the "key=value;key=value" mini-DSL both SymbolAliases and SideSynonyms use - empty/
        /// blank input yields an empty dictionary, never an error (both fields are optional).</summary>
        public static IReadOnlyDictionary<string, string> ParsePairs(string? raw)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw))
                return result;

            foreach (var pair in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
                    continue;
                result[parts[0].Trim()] = parts[1].Trim();
            }
            return result;
        }

        public static TelegramNormalizationRules Parse(IReadOnlyDictionary<string, string> config)
        {
            var symbolAliases = ParsePairs(config.GetValueOrDefault(TelegramSignalSourceDescriptor.FieldSymbolAliases));
            var sideSynonyms = ParsePairs(config.GetValueOrDefault(TelegramSignalSourceDescriptor.FieldSideSynonyms));
            var decimalComma = config.GetValueOrDefault(TelegramSignalSourceDescriptor.FieldDecimalComma) == "true";
            return new TelegramNormalizationRules(symbolAliases, sideSynonyms, decimalComma);
        }
    }
}
