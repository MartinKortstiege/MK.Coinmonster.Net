namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public enum SignalLinkSizingMode
    {
        FixedNotional,
        EquityPercent,
        FromSignal
    }

    public record ApiSignalLink
    {
        public int Id { get; set; }
        public int SignalGroupId { get; set; }
        public int ChildApiKeyId { get; set; }
        public string ChildApiKeyLabel { get; set; } = string.Empty;
        public string ChildApiKeyExchange { get; set; } = string.Empty;
        public string? ChildApiKeyEnvironment { get; set; }
        public bool Enabled { get; set; }
        public SignalLinkSizingMode SizingMode { get; set; }
        public decimal? SizingValue { get; set; }
        public decimal? MaxSlDistancePct { get; set; }
        public int? DailyOpenLimit { get; set; }
        public bool ApprovalRequired { get; set; }
        public bool RequiresManualSync { get; set; }
        public bool EquityGuardEnabled { get; set; }
        public decimal? EquityGuardMaxLossPct { get; set; }
        public decimal? EquityGuardMaxLossAbs { get; set; }
        public bool OpeningStopped { get; set; }
        public List<ApiSignalLinkSymbolBlock> SymbolBlocks { get; set; } = new();
    }
}
