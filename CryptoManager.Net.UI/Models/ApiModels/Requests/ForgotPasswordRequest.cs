using System.Text.Json.Serialization;

namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class ForgotPasswordRequest
    {
        [JsonPropertyName("email")]
        public string Email { get; set; } = string.Empty;
    }
}
