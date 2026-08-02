namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiCopyChildCalendarDay
    {
        public DateTime Date { get; set; }
        public decimal RealizedPnl { get; set; }
    }
}
