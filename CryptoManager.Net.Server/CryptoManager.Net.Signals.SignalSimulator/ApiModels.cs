namespace CryptoManager.Net.Signals.SignalSimulator
{
    // Minimal local mirrors of just the wire shapes this tool needs - deliberately not shared with the
    // server project (see the csproj's own doc comment). Property names match the server's camelCase JSON
    // output (System.Text.Json's default), read via case-insensitive deserialization.

    public record LoginRequest(string Email, string Password);
    public record LoginResponseData(string Jwt);
    public record ApiResult<T>(bool Success, T? Data);

    public record PostManualSignalRequest
    {
        public string Action { get; init; } = "Open";
        public string? RefSourceRef { get; init; }
        public string? Symbol { get; init; }
        public string? Side { get; init; }
        public decimal? EntryPrice { get; init; }
        public decimal? TpPrice { get; init; }
        public decimal? SlPrice { get; init; }
        public string QtySpecMode { get; init; } = "Unspecified";
        public decimal? QtySpecValue { get; init; }
    }

    /// <summary>Just the fields this tool needs from ApiSignalPosition for verification.</summary>
    public record ApiSignalPositionSlim(string Symbol, string PositionSide, decimal Qty, decimal? TpPrice, decimal? SlPrice);
}
