namespace CryptoManager.Net.Models.Response
{
    /// <summary>TG-4: an ambiguous Close/PartialClose/ModifyTpSl correlation awaiting a human's candidate pick
    /// - Action/Symbol/RefSourceRef come from the frozen Signal (Symbol may be null - a bare-text Close has
    /// nothing to show until a candidate is picked).</summary>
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
