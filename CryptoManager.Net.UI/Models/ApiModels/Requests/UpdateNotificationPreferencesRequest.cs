using System.Text.Json.Serialization;

namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class UpdateNotificationPreferencesRequest
    {
        [JsonPropertyName("notifyInfoEmail")]
        public bool NotifyInfoEmail { get; set; }

        [JsonPropertyName("notifyInfoTelegram")]
        public bool NotifyInfoTelegram { get; set; }

        [JsonPropertyName("notifyAlertEmail")]
        public bool NotifyAlertEmail { get; set; }

        [JsonPropertyName("notifyAlertTelegram")]
        public bool NotifyAlertTelegram { get; set; }

        [JsonPropertyName("notifyCloseEmail")]
        public bool NotifyCloseEmail { get; set; }

        [JsonPropertyName("notifyCloseTelegram")]
        public bool NotifyCloseTelegram { get; set; }
    }
}
