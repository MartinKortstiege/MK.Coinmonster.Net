using CryptoManager.Net.UI.Models.ApiModels.Response;

namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class UpdateSignalLinkRequest
    {
        public bool Enabled { get; set; }
        public SignalLinkSizingMode SizingMode { get; set; }
        public decimal? SizingValue { get; set; }
        public decimal? MaxSlDistancePct { get; set; }
        public int? DailyOpenLimit { get; set; }
        public bool ApprovalRequired { get; set; }
        public bool EquityGuardEnabled { get; set; }
        public decimal? EquityGuardMaxLossPct { get; set; }
        public decimal? EquityGuardMaxLossAbs { get; set; }
        public bool OpeningStopped { get; set; }
        public SignalLinkOrderType OrderType { get; set; }
        public SignalLinkLeverageMode LeverageMode { get; set; }
        public decimal? LeverageValue { get; set; }
    }
}
