using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Models.Response
{
    public record ApiCopyLink
    {
        public int Id { get; set; }
        public int CopyGroupId { get; set; }
        public int ChildAccountId { get; set; }
        public string ChildAccountLabel { get; set; } = string.Empty;
        public string ChildAccountExchange { get; set; } = string.Empty;
        public decimal Factor { get; set; }
        public decimal? MinProfitRatePct { get; set; }
        public decimal? MinProfitAmount { get; set; }
        public decimal? MaxSlPct { get; set; }
        public decimal? TrailingSlPct { get; set; }
        public bool Enabled { get; set; }
        public bool RequiresManualSync { get; set; }
        public CopyLinkRecoveryMode OutOfSyncRecoveryMode { get; set; }
        public bool CopyingStopped { get; set; }
        public bool EquityGuardEnabled { get; set; }
        public decimal? EquityGuardMaxLossPct { get; set; }
        public decimal? EquityGuardMaxLossAbs { get; set; }
        public decimal? DefaultTpPct { get; set; }
        public decimal? DefaultSlPct { get; set; }
        public decimal? MaxLeverage { get; set; }
        public bool HideNonTradableSymbols { get; set; }
    }
}
