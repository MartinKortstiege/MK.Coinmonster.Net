namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiSignalSourceConfigField
    {
        public string Key { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public bool Required { get; set; }
        public bool IsSecret { get; set; }
    }

    public record ApiSignalSourceDescriptor
    {
        public string SourceType { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public List<ApiSignalSourceConfigField> ConfigFields { get; set; } = [];
    }
}
