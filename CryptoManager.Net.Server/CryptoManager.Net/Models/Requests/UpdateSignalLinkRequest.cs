using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Models.Requests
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
        /// <summary>Manual "stop opening" toggle for the link - the same SignalLink.OpeningStopped flag
        /// SignalGuardService/CheckAndApplyDailyOpenLimitAsync set automatically, now also settable/clearable
        /// directly here - mirrors UpdateCopyLinkRequest.CopyingStopped exactly.</summary>
        public bool OpeningStopped { get; set; }
        public SignalLinkOrderType OrderType { get; set; }
        public SignalLinkLeverageMode LeverageMode { get; set; }
        public decimal? LeverageValue { get; set; }
    }
}
