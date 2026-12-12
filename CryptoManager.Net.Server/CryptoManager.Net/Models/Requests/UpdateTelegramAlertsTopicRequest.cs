using System.Text.Json.Serialization;

namespace CryptoManager.Net.ApiModels.Requests
{
    public class UpdateTelegramAlertsTopicRequest
    {
        [JsonPropertyName("topicId")]
        public string TopicId { get; set; } = string.Empty;
    }
}
