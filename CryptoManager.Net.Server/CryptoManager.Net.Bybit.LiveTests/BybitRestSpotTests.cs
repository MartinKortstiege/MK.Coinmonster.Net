using CryptoExchange.Net.SharedApis;
using NUnit.Framework;

namespace CryptoManager.Net.Bybit.LiveTests;

[TestFixture]
[Explicit("Runs against live Bybit API and requires API credentials")]
public class BybitRestSpotTests
{
	private static readonly SharedSymbol SpotSymbol = new(TradingMode.Spot, "BTC", "USDT");

	private static void EnsureCredentials()
	{
		if (string.IsNullOrWhiteSpace(BybitLiveTestConfig.GetApiKey()) || string.IsNullOrWhiteSpace(BybitLiveTestConfig.GetApiSecret()))
			Assert.Inconclusive($"Set {BybitLiveTestConfig.ApiKeyEnv} and {BybitLiveTestConfig.ApiSecretEnv} to run live tests.");
	}

	[Test]
	public async Task Balances_ShouldReturnSuccessfully()
	{
		EnsureCredentials();

		var client = BybitLiveTestConfig.CreateRestClient();
		var result = await client.GetBalancesAsync(BybitLiveTestConfig.Exchange, new GetBalancesRequest());

		Assert.That(result.Success, Is.True, result.Error?.ToString());
		Assert.That(result.Data, Is.Not.Null);
	}

	[Test]
	public async Task Trades_ShouldReturnSuccessfully()
	{
		EnsureCredentials();

		var client = BybitLiveTestConfig.CreateRestClient();
		var result = await client.GetSpotUserTradesAsync(BybitLiveTestConfig.Exchange, new GetUserTradesRequest(SpotSymbol));

		Assert.That(result.Success, Is.True, result.Error?.ToString());
		Assert.That(result.Data, Is.Not.Null);
	}

	[Test]
	public async Task Orders_ShouldReturnSuccessfully()
	{
		EnsureCredentials();

		var client = BybitLiveTestConfig.CreateRestClient();
		var result = await client.GetSpotOpenOrdersAsync(BybitLiveTestConfig.Exchange, new GetOpenOrdersRequest(SpotSymbol));

		Assert.That(result.Success, Is.True, result.Error?.ToString());
		Assert.That(result.Data, Is.Not.Null);
	}
}
