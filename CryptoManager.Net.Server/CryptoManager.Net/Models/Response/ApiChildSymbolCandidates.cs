namespace CryptoManager.Net.Models.Response
{
    /// <summary>One tradable symbol on the Child exchange, as a candidate for a manual CopySymbolMapping.</summary>
    public record ApiChildSymbolCandidate
    {
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;
    }

    /// <summary>Candidates for CopyController's symbol-mapping search dialog, plus - if any other user already
    /// mapped this exact (ChildExchange, MasterBaseAsset, MasterQuoteAsset) combination - that mapping's Child
    /// asset pair as a search suggestion (never applied automatically to this user's own mapping).</summary>
    public record ApiChildSymbolCandidates
    {
        public List<ApiChildSymbolCandidate> Candidates { get; set; } = new();
        public string? SuggestedBaseAsset { get; set; }
        public string? SuggestedQuoteAsset { get; set; }
    }
}
