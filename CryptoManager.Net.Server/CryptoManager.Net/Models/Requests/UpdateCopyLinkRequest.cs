using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Models.Requests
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
        /// <summary>Manual "stop copying" toggle for the whole link - the same CopyLink.CopyingStopped flag
        /// EquityGuardService sets automatically, now also settable/clearable directly here. Unlike the
        /// dedicated reactivate endpoint (which only ever clears it), this can set OR clear it in one request
        /// alongside every other link setting, matching how every other field on this link already saves.</summary>
        public bool CopyingStopped { get; set; }
    }
}
