namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiChildAccountBalance
    {
        public bool Available { get; set; }
        public decimal? Equity { get; set; }
        public decimal? WalletBalance { get; set; }
        public decimal? AvailableMargin { get; set; }
        public decimal? UnrealizedPnl { get; set; }
        public int ActivatedCoins { get; set; }
    }
}
