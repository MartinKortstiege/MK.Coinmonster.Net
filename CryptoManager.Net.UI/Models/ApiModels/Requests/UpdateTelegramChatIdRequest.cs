using System.Text.Json.Serialization;

namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class UpdateTelegramChatIdRequest
    {
        [JsonPropertyName("chatId")]
        public string ChatId { get; set; } = string.Empty;
    }
}
