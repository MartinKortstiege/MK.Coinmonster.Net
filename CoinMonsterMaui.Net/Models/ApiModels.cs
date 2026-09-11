namespace CoinMonsterMaui.Net.Models
{
    /// <summary>
    /// Own copies of CryptoManager.Net.UI's response envelope shapes (Models/ApiModels/Response/ApiResult.cs,
    /// Models/Page.cs) - trimmed for v1's anonymous-only endpoints. ApiError deliberately drops the
    /// CryptoExchange.Net-typed "type" field CryptoManager.Net.UI carries: this app does no error-type
    /// branching (no token-refresh/unauthorized-retry logic exists here at all), so Code+Message is enough,
    /// and it avoids a dependency on CryptoExchange.Net just for an enum nobody reads yet.
    /// </summary>
    public class ApiResult
    {
        public bool Success { get; set; }
        public IEnumerable<ApiError> Errors { get; set; } = [];
    }

    public class ApiResult<T> : ApiResult
    {
        public T? Data { get; set; }
    }

    public class ApiResultPaged<T> : ApiResult<T>
    {
        public int? Page { get; set; }
        public int? PageSize { get; set; }
        public int? Total { get; set; }
    }

    public class ApiError
    {
        public string? Code { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public class Page<T>
    {
        public int TotalResults { get; set; }
        public IEnumerable<T> Items { get; set; } = [];

        public Page(IEnumerable<T> items, int totalResults)
        {
            Items = items;
            TotalResults = totalResults;
        }
    }

    /// <summary>Client-side mirror of CryptoManager.Net.Server's ApiSymbol, trimmed to what v1 uses.</summary>
    public class ApiSymbol
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Exchange { get; set; } = string.Empty;
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;
        public decimal? LastPrice { get; set; }
        public decimal Volume { get; set; }
        public decimal? QuoteVolume { get; set; }
        public decimal? UsdVolume { get; set; }
        public decimal? ChangePercentage { get; set; }
    }

    /// <summary>Client-side mirror of CryptoManager.Net.Server's ApiKline (Models/Response/ApiKline.cs).</summary>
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
