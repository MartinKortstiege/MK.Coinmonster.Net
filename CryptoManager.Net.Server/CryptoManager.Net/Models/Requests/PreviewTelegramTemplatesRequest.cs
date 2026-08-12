namespace CryptoManager.Net.Models.Requests
{
    /// <summary>TG-3 AC #2's live preview: SampleText tried against every template in Templates, in the exact
    /// order given, one independent result per template (unlike real ingest, this never stops at the first
    /// match) - Templates are whatever the editor currently holds, saved or not, so a draft can be previewed
    /// before committing it.</summary>
    public class PreviewTelegramTemplatesRequest
    {
        public string SampleText { get; set; } = string.Empty;
        public List<SaveTelegramParseTemplateRequest> Templates { get; set; } = [];
    }
}
