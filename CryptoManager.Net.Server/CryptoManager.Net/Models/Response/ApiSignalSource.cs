namespace CryptoManager.Net.Models.Response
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

        /// <summary>Type-specific config, masked - secret fields come back as a fixed placeholder when set
        /// (never plaintext/ciphertext), empty when never set. See SignalSourceConfigProtector.Mask.</summary>
        public Dictionary<string, string> Config { get; set; } = [];

        public DateTime CreatedAt { get; set; }
    }
}
