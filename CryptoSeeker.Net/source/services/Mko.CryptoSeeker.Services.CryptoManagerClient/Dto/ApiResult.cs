namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Dto
{
    public enum ErrorType
    {
        Unknown = 0,
        Unauthorized = 1,
        InvalidParameter = 2,
        InvalidOperation = 3,
        UnknownSymbol = 4,
        UnknownOrder = 5,
    }

    public class ApiError
    {
        public ErrorType Type { get; set; }
        public string? Code { get; set; }
        public string? Message { get; set; }
    }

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
}
