namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiCopyGroupPerformance
    {
        public int GroupId { get; set; }
        public decimal MasterSinceStartAbs { get; set; }
        public decimal? MasterSinceStartPct { get; set; }
        public decimal MasterTodayAbs { get; set; }
        public decimal? MasterTodayPct { get; set; }
        public decimal MasterAvgDailyProfit { get; set; }
        public decimal ChildSinceStartAbs { get; set; }
        public decimal? ChildSinceStartPct { get; set; }
        public decimal ChildTodayAbs { get; set; }
        public decimal? ChildTodayPct { get; set; }
        public decimal ChildAvgDailyProfit { get; set; }
    }
}
