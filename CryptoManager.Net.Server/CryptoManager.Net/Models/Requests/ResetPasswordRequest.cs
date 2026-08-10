using System.Text.Json.Serialization;

namespace CryptoManager.Net.ApiModels.Requests
{
    public class ResetPasswordRequest
    {
        [JsonPropertyName("token")]
        public string Token { get; set; } = string.Empty;
        [JsonPropertyName("newPassword")]
        public string NewPassword { get; set; } = string.Empty;
    }
}
