using System.Text.Json.Serialization;

namespace CryptoManager.Net.ApiModels.Requests
{
    public class ResendConfirmationRequest
    {
        [JsonPropertyName("email")]
        public string Email { get; set; } = string.Empty;
    }
}
