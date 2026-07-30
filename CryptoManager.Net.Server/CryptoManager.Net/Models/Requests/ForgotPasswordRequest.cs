using System.Text.Json.Serialization;

namespace CryptoManager.Net.ApiModels.Requests
{
    public class ForgotPasswordRequest
    {
        [JsonPropertyName("email")]
        public string Email { get; set; } = string.Empty;
    }
}
