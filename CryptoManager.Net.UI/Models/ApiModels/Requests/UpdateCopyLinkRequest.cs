using CryptoManager.Net.UI.Models.ApiModels.Response;

namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class UpdateCopyLinkRequest
    {
        public decimal Factor { get; set; } = 1.0m;
        public decimal? MinProfitRatePct { get; set; }
        public decimal? MinProfitAmount { get; set; }
        public decimal? MaxSlPct { get; set; }
        public decimal? TrailingSlPct { get; set; }
        public bool Enabled { get; set; } = true;
        public CopyLinkRecoveryMode OutOfSyncRecoveryMode { get; set; } = CopyLinkRecoveryMode.Manual;
        public bool EquityGuardEnabled { get; set; }
        public decimal? EquityGuardMaxLossPct { get; set; }
        public decimal? EquityGuardMaxLossAbs { get; set; }
        public decimal? DefaultTpPct { get; set; }
        public decimal? DefaultSlPct { get; set; }
        public decimal? MaxLeverage { get; set; }
        public bool CopyingStopped { get; set; }
    }
}
