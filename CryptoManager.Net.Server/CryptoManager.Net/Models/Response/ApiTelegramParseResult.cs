namespace CryptoManager.Net.Models.Response
{
    /// <summary>Wire shape of Signals.TelegramParseResult (TG-3) - flat (QtySpec's Mode/Value split into two
    /// properties) so it serializes without a nested discriminated union. Doubles as a request-side "expected
    /// result" shape for saving/running a regression test case (Models/Requests/AddTelegramParserTestCaseRequest),
    /// same "one DTO, both directions" convention as ApiSignalSource.Config.</summary>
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
