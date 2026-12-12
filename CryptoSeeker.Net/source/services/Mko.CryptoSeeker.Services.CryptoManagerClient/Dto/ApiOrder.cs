namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Dto
{
    public class ApiOrder
    {
        public string Id { get; set; } = string.Empty;
        public string Exchange { get; set; } = string.Empty;
        public string SymbolId { get; set; } = string.Empty;
        public string OrderSide { get; set; } = string.Empty;
        public string OrderType { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public decimal? OrderPrice { get; set; }
        public decimal? OrderQuantityBase { get; set; }
        public decimal? OrderQuantityQuote { get; set; }
        public decimal? QuantityFilledBase { get; set; }
        public decimal? QuantityFilledQuote { get; set; }
        public decimal? AveragePrice { get; set; }
        public DateTime? CreateTime { get; set; }
    }
}
