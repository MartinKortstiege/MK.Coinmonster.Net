using CryptoExchange.Net.SharedApis;
using NUnit.Framework;

namespace CryptoManager.Net.Bybit.LiveTests;

[TestFixture]
[Explicit("Runs against live Bybit API and requires API credentials")]
public class BybitRestFuturesTests
{
	private static readonly SharedSymbol FuturesSymbol = new(TradingMode.PerpetualLinear, "DOGE", "USDT");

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
		var balanceClient = client.GetBalancesClient(TradingMode.PerpetualLinear, BybitLiveTestConfig.Exchange);

		Assert.That(balanceClient, Is.Not.Null, "Futures balance client not available");

		var result = await balanceClient!.GetBalancesAsync(new GetBalancesRequest());
		Assert.That(result.Success, Is.True, result.Error?.ToString());
		Assert.That(result.Data, Is.Not.Null);
	}

	[Test]
	public async Task Trades_ShouldReturnSuccessfully()
	{
		EnsureCredentials();

		var client = BybitLiveTestConfig.CreateRestClient();
		var result = await client.GetFuturesUserTradesAsync(BybitLiveTestConfig.Exchange, new GetUserTradesRequest(FuturesSymbol));

		Assert.That(result.Success, Is.True, result.Error?.ToString());
		Assert.That(result.Data, Is.Not.Null);
	}

	[Test]
	public async Task Orders_ShouldReturnSuccessfully()
	{
		EnsureCredentials();

		var client = BybitLiveTestConfig.CreateRestClient();
		var result = await client.GetFuturesOpenOrdersAsync(BybitLiveTestConfig.Exchange, new GetOpenOrdersRequest(FuturesSymbol));

		Assert.That(result.Success, Is.True, result.Error?.ToString());
		Assert.That(result.Data, Is.Not.Null);
	}
}
