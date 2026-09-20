namespace CryptoManager.Net.Trading.Models;

public record TradingUser(int Id, string Email, string Jwt);

public record TradingLoginRequest(string Email, string Password);

/// <summary>
/// Own copies of CryptoManager.Net's response envelope shapes (Models/Response/ApiResult.cs) - same "own
/// copy, not a shared project reference" convention CoinMonsterMaui.Net.Models.ApiResult already follows for
/// the same reason (this library must stay buildable for a WASM/MAUI-agnostic consumer, not just the
/// ASP.NET-hosted server). "Server" prefix distinguishes these wire-shape DTOs from
/// CryptoManager.Net.Trading.Abstractions.TradingResult (this library's OWN result shape, used uniformly by
/// both ITradingClient implementations) - these Server* types exist only to deserialize what the
/// CryptoManager.Net server's JSON actually looks like on the wire.
/// </summary>
public class ServerApiError
{
    public string? Code { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class ServerApiResult
{
    public bool Success { get; set; }
    public IEnumerable<ServerApiError> Errors { get; set; } = [];
}

public class ServerApiResult<T> : ServerApiResult
{
    public T? Data { get; set; }
}

public class ServerApiResultPaged<T> : ServerApiResult<T>
{
    public int? Page { get; set; }
    public int? PageSize { get; set; }
    public int? Total { get; set; }
}
