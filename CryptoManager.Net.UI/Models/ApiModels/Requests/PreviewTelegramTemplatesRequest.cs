namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class PreviewTelegramTemplatesRequest
    {
        public string SampleText { get; set; } = string.Empty;
        public List<SaveTelegramParseTemplateRequest> Templates { get; set; } = [];
    }
}
