namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiTelegramParseResult
    {
        public bool Matched { get; set; }
        public string? TemplateName { get; set; }
        public string? Action { get; set; }
        public string? Symbol { get; set; }
        public string? Side { get; set; }
        public decimal? Entry { get; set; }
        public decimal? Tp { get; set; }
        public decimal? Sl { get; set; }
        public string? QtyMode { get; set; }
        public decimal? QtyValue { get; set; }
        public string? Ref { get; set; }
        public decimal Confidence { get; set; }
        public string? Error { get; set; }
        public decimal? Leverage { get; set; }
    }
}
