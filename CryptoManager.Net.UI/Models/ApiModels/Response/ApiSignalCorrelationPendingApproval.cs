namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiSignalCorrelationPendingApproval
    {
        public int Id { get; set; }
        public int SignalGroupId { get; set; }
        public string Action { get; set; } = string.Empty;
        public string? Symbol { get; set; }
        public string? RefSourceRef { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public List<ApiSignalPositionCandidate> Candidates { get; set; } = [];
    }
}
