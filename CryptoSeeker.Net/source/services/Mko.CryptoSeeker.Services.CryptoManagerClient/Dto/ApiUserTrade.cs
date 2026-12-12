namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Dto
{
    public class ApiUserTrade
    {
        public string Id { get; set; } = string.Empty;
        public string Exchange { get; set; } = string.Empty;
        public string SymbolId { get; set; } = string.Empty;
        public string? OrderSide { get; set; }
        public decimal? Price { get; set; }
        public decimal? Quantity { get; set; }
        public string? FeeAsset { get; set; }
        public decimal? Fee { get; set; }
        public string? Role { get; set; }
        public DateTime? CreateTime { get; set; }
    }
}
