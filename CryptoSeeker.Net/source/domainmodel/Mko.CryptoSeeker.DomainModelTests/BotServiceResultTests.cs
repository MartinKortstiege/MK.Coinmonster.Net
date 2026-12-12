using Xunit;
using Mko.CryptoSeeker.DomainModel;
using Assert = Xunit.Assert;

namespace Mko.CryptoSeeker.DomainModelTests
{
	public class BotServiceResultTests
	{
		[Fact]
		public void Constructor()
		{
			var  result = new BotServiceResult();
			Assert.NotNull(result.Trades);
			Assert.NotNull(result.Orders);
			Assert.NotNull(result.Assets);
			Assert.Equal(0, result.Trades.Count());
			Assert.Equal(0, result.Orders.Count());
			Assert.Equal(0, result.Assets.Count());
			Assert.Equal(0, result.Profit);
		}
	}
}
