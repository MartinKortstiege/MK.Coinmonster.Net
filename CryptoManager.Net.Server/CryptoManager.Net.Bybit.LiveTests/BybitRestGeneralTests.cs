using CryptoExchange.Net.SharedApis;
using NUnit.Framework;

namespace CryptoManager.Net.Bybit.LiveTests;

[TestFixture]
[Explicit("Runs against live Bybit API and requires API credentials")]
public class BybitRestGeneralTests
{
	[Test]
	public void Credentials_ShouldBeConfigured()
	{
		var apiKey = BybitLiveTestConfig.GetApiKey();
		var apiSecret = BybitLiveTestConfig.GetApiSecret();

		if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiSecret))
			Assert.Inconclusive($"Set {BybitLiveTestConfig.ApiKeyEnv} and {BybitLiveTestConfig.ApiSecretEnv} to run live tests.");

		Assert.That(apiKey, Is.Not.Null.And.Not.Empty);
		Assert.That(apiSecret, Is.Not.Null.And.Not.Empty);
	}

	[Test]
	public async Task Spot_BalancesClient_ShouldBeAvailable()
	{
		var apiKey = BybitLiveTestConfig.GetApiKey();
		var apiSecret = BybitLiveTestConfig.GetApiSecret();

		if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiSecret))
			Assert.Inconclusive($"Set {BybitLiveTestConfig.ApiKeyEnv} and {BybitLiveTestConfig.ApiSecretEnv} to run live tests.");

		var client = BybitLiveTestConfig.CreateRestClient();
		var balanceClient = client.GetBalancesClient(TradingMode.Spot, BybitLiveTestConfig.Exchange);

		Assert.That(balanceClient, Is.Not.Null);

		var result = await balanceClient!.GetBalancesAsync(new GetBalancesRequest());
		Assert.That(result.Success, Is.True, result.Error?.ToString());
	}
}
