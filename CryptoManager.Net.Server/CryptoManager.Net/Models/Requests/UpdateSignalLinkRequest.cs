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
    }
}
