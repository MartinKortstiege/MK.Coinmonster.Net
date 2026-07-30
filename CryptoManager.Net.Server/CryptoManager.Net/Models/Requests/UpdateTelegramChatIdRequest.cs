using System.Text.Json.Serialization;

namespace CryptoManager.Net.ApiModels.Requests
{
    public class UpdateTelegramChatIdRequest
    {
        [JsonPropertyName("chatId")]
        public string ChatId { get; set; } = string.Empty;
    }
}
