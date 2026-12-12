namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Dto
{
    public class ApiBalance
    {
        public string Id { get; set; } = string.Empty;
        public string Asset { get; set; } = string.Empty;
        public string? Exchange { get; set; }
        public decimal? Available { get; set; }
        public decimal Total { get; set; }
        public decimal? UsdValue { get; set; }
        public int? ApiKeyId { get; set; }
        public string? ApiKeyName { get; set; }
    }
}
