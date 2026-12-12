namespace CryptoManager.Net.Signals.LiveTests;

/// <summary>
/// Credentials for a real Bybit testnet Child account - the exact same "Test02" account
/// CryptoManager.Net.Copytrading.LiveTests.CopytradingLiveTestConfig already uses (same env vars, same
/// symbol), following that project's own env-var pattern. Kept as its own copy rather than referencing the
/// Copytrading.LiveTests project - this project stays fully standalone, same "duplicate rather than couple
/// unrelated live-test projects" posture as CryptoManager.Net.Signals.SignalSimulator's own csproj comment.
/// </summary>
internal static class SignalLiveTestConfig
{
    public const string Exchange = "Bybit";
    // Not named "Environment" - that would shadow System.Environment within this class and break the
    // System.Environment.GetEnvironmentVariable calls below.
    public const string ExchangeEnvironment = "testnet";
    public const string Symbol = "SOLUSDT";
    public const string BaseAsset = "SOL";
    public const string QuoteAsset = "USDT";

    public const string ChildApiKeyEnv = "BYBIT_API_KEY_CHILD";
    public const string ChildApiSecretEnv = "BYBIT_API_SECRET_CHILD";

    public static string? ChildApiKey => Environment.GetEnvironmentVariable(ChildApiKeyEnv);
    public static string? ChildApiSecret => Environment.GetEnvironmentVariable(ChildApiSecretEnv);

    public static bool HasCredentials => !string.IsNullOrWhiteSpace(ChildApiKey) && !string.IsNullOrWhiteSpace(ChildApiSecret);
}
