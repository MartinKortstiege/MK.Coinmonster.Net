using CryptoClients.Net;
using CryptoExchange.Net.SharedApis;
using NUnit.Framework;

namespace CryptoManager.Net.Bybit.LiveTests;

[TestFixture]
[Explicit("Runs against live Bybit socket API and requires internet access")]
public class BybitSocketGeneralTests
{
	[Test]
	public async Task TradeSocket_ShouldReceiveUpdate()
	{
		var socketClient = new ExchangeSocketClient();
		var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

		var subResult = await socketClient.SubscribeToTradeUpdatesAsync(
			BybitLiveTestConfig.Exchange,
			new SubscribeTradeRequest(new SharedSymbol(TradingMode.Spot, "BTC", "USDT")),
			_ => tcs.TrySetResult(true));

		Assert.That(subResult.Success, Is.True, subResult.Error?.ToString());

		var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(20))) == tcs.Task;
		Assert.That(completed, Is.True, "No trade update received within timeout");
	}
}
