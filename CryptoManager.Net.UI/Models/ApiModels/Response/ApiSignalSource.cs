namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiSignalSource
    {
        public int Id { get; set; }
        public string SourceType { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public bool Enabled { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? LastError { get; set; }
        public DateTime? LastActivityAt { get; set; }
        public Dictionary<string, string> Config { get; set; } = [];
        public DateTime CreatedAt { get; set; }
    }
}
