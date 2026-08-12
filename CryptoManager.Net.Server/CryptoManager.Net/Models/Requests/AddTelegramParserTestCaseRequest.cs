using CryptoManager.Net.Models.Response;

namespace CryptoManager.Net.Models.Requests
{
    public class AddTelegramParserTestCaseRequest
    {
        public string Text { get; set; } = string.Empty;
        public ApiTelegramParseResult Expected { get; set; } = new();
    }
}
