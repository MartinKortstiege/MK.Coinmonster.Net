namespace CryptoManager.Net.Copytrading.LiveTests;

/// <summary>
/// Credentials for two real Bybit testnet accounts (Master="Test01", Child="Test02"), following the
/// same env-var pattern as CryptoManager.Net.Bybit.LiveTests.BybitLiveTestConfig, but needing two
/// separate credential sets since this exercises the full Master-&gt;Child copy pipeline.
/// </summary>
internal static class CopytradingLiveTestConfig
{
    public const string Exchange = "Bybit";
    // Not named "Environment" - that would shadow System.Environment within this class and break the
    // System.Environment.GetEnvironmentVariable calls below.
    public const string ExchangeEnvironment = "testnet";
    public const string Symbol = "SOLUSDT";
    public const string BaseAsset = "SOL";
    public const string QuoteAsset = "USDT";

    public const string MasterApiKeyEnv = "BYBIT_API_KEY_MASTER";
    public const string MasterApiSecretEnv = "BYBIT_API_SECRET_MASTER";
    public const string ChildApiKeyEnv = "BYBIT_API_KEY_CHILD";
    public const string ChildApiSecretEnv = "BYBIT_API_SECRET_CHILD";

    public static string? MasterApiKey => Environment.GetEnvironmentVariable(MasterApiKeyEnv);
    public static string? MasterApiSecret => Environment.GetEnvironmentVariable(MasterApiSecretEnv);
    public static string? ChildApiKey => Environment.GetEnvironmentVariable(ChildApiKeyEnv);
    public static string? ChildApiSecret => Environment.GetEnvironmentVariable(ChildApiSecretEnv);

    public static bool HasCredentials =>
        !string.IsNullOrWhiteSpace(MasterApiKey) && !string.IsNullOrWhiteSpace(MasterApiSecret) &&
        !string.IsNullOrWhiteSpace(ChildApiKey) && !string.IsNullOrWhiteSpace(ChildApiSecret);
}
