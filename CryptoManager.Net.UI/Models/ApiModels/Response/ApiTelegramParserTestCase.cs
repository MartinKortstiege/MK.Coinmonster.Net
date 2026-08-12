namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiTelegramParserTestCase
    {
        public int Id { get; set; }
        public string Text { get; set; } = string.Empty;
        public ApiTelegramParseResult Expected { get; set; } = new();
        public DateTime CreatedAt { get; set; }
    }
}
