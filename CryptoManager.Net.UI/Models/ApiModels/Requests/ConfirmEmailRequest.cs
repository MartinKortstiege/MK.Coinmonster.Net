using System.Text.Json.Serialization;

namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class ConfirmEmailRequest
    {
        [JsonPropertyName("token")]
        public string Token { get; set; } = string.Empty;
    }
}
