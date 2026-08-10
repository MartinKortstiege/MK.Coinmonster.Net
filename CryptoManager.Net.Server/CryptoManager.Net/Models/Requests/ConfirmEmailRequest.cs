using System.Text.Json.Serialization;

namespace CryptoManager.Net.ApiModels.Requests
{
    public class ConfirmEmailRequest
    {
        [JsonPropertyName("token")]
        public string Token { get; set; } = string.Empty;
    }
}
