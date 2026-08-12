using CryptoManager.Net.UI.Models.ApiModels.Response;

namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class AddTelegramParserTestCaseRequest
    {
        public string Text { get; set; } = string.Empty;
        public ApiTelegramParseResult Expected { get; set; } = new();
    }
}
