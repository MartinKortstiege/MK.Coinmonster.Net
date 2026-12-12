namespace CryptoManager.Net.Models.Response
{
    public record ApiSignalSourceConfigField
    {
        public string Key { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public bool Required { get; set; }
        public bool IsSecret { get; set; }
        /// <summary>Only meaningful (and non-empty) when Type == "Enum" - the exact values to submit back,
        /// not display labels.</summary>
        public List<string> Options { get; set; } = [];
    }

    /// <summary>Field metadata for one SourceType - GET /signal-sources/descriptors returns one of these per
    /// type so the UI's create/edit dialog can render its form generically, no per-type client code.</summary>
    public record ApiSignalSourceDescriptor
    {
        public string SourceType { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public List<ApiSignalSourceConfigField> ConfigFields { get; set; } = [];
    }
}
