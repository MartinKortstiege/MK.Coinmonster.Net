namespace CryptoManager.Net.Models.Response
{
    public class ApiReliabilityStatus
    {
        public bool Healthy { get; set; }
        public DateTime CheckedAtUtc { get; set; }
        public List<ApiServiceHeartbeat> Services { get; set; } = new();
    }

    public class ApiServiceHeartbeat
    {
        public string Name { get; set; } = string.Empty;
        public DateTime? LastHeartbeatUtc { get; set; }
        public double? AgeSeconds { get; set; }
        public double ThresholdSeconds { get; set; }
        public bool Stale { get; set; }
    }
}
