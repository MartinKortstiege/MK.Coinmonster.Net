using CryptoClients.Net;
using CryptoClients.Net.Models;
using CryptoExchange.Net.Authentication;
using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Bybit.LiveTests;

internal static class BybitLiveTestConfig
{
	public const string Exchange = "Bybit";
	public const string ApiKeyEnv = "BYBIT_API_KEY_COPYTRADER";
	public const string ApiSecretEnv = "BYBIT_API_SECRET_COPYTRADER";
	public const string ApiPassEnv = "BYBIT_API_PASS";

	public static string? GetApiKey() => Environment.GetEnvironmentVariable(ApiKeyEnv);
	public static string? GetApiSecret() => Environment.GetEnvironmentVariable(ApiSecretEnv);
	public static string? GetApiPass() => Environment.GetEnvironmentVariable(ApiPassEnv);

	public static ExchangeRestClient CreateRestClient()
	{
		var apiKey = GetApiKey()!;
		var apiSecret = GetApiSecret()!;
		var apiPass = GetApiPass();

		var client = new ExchangeRestClient();
		// CryptoClients.Net 5.1.0 dropped the SetApiCredentials(string, string, string, string?) overload -
		// same migration ApiKeysController already went through, this project was missed at the time.
		client.SetApiCredentials(Exchange, new DynamicCredentials(TradingMode.Spot, apiKey, apiSecret, apiPass));
		return client;
	}
}
