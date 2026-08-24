namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiChildSymbolCandidate
    {
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;
    }

    public record ApiChildSymbolCandidates
    {
        public List<ApiChildSymbolCandidate> Candidates { get; set; } = new();
        public string? SuggestedBaseAsset { get; set; }
        public string? SuggestedQuoteAsset { get; set; }
    }
}
