namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    /// <summary>
    /// Client-side mirror of CryptoManager.Net.Server's ApiKline (Models/Response/ApiKline.cs) - the WASM
    /// client doesn't reference the server project, so response DTOs are duplicated 1:1 here, same as
    /// ApiSymbol/ApiTicker.
    /// </summary>
    public class ApiKline
    {
        public DateTime OpenTime { get; set; }
        public decimal OpenPrice { get; set; }
        public decimal HighPrice { get; set; }
        public decimal LowPrice { get; set; }
        public decimal ClosePrice { get; set; }
        public decimal Volume { get; set; }
    }
}
