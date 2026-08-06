namespace CryptoManager.Net.Database.Models
{
    /// <summary>
    /// An imported "Ablaufplan" (replay run-plan) - the ordered list of historical Entry/Exit events a
    /// Simulator-exchange UserApiKey replays as its Master, driving the real Copytrading engine unchanged.
    /// See SimulatorMasterEventSource.
    /// </summary>
    public class SimulatorPlan
    {
        public int Id { get; set; }

        public int UserApiKeyId { get; set; }
        public virtual UserApiKey UserApiKey { get; set; } = default!;

        public string Name { get; set; } = string.Empty;
        public string SourceFileName { get; set; } = string.Empty;
        public DateTime ImportedAt { get; set; }

        public virtual List<SimulatorPlanEntry> Entries { get; set; } = new();
    }
}
