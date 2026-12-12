namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiTelegramTestCaseResult
    {
        public int TestCaseId { get; set; }
        public string Text { get; set; } = string.Empty;
        public ApiTelegramParseResult Expected { get; set; } = new();
        public ApiTelegramParseResult Actual { get; set; } = new();
        public bool Passed { get; set; }
    }
}
