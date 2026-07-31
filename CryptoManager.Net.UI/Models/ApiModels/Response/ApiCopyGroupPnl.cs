namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiCopyGroupPnl
    {
        public int GroupId { get; set; }
        public decimal? MasterUnrealizedPnl { get; set; }
        public decimal? ChildUnrealizedPnl { get; set; }
        public bool PartialFailure { get; set; }
    }
}
