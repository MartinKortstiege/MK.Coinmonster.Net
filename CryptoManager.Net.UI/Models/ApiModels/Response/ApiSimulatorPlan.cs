namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public class ApiSimulatorPlanImportResult
    {
        public int PlanId { get; set; }
        public int EntryCount { get; set; }
    }

    public class ApiSimulatorPlanSummary
    {
        public int PlanId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string SourceFileName { get; set; } = string.Empty;
        public int EntryCount { get; set; }
        public DateTime ImportedAt { get; set; }
    }
}
