using Mko.CryptoSeeker.Services.CryptoManagerClient;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;
using Xunit;

namespace Mko.CryptoSeeker.Services.CryptoManagerClientTests
{
	public class LocalhostCryptoManagerIntegrationTests
	{
		private const string Username = "MartinKortstiege@web.de";
		private const string Password = "level42XY";

		[Fact]
		public async Task LoginAsync_WithLocalhostServer_ReturnsJwt()
		{
			using var client = CreateClient();

			var result = await client.LoginAsync(Username, Password);

			Assert.True(result.Success, result.Errors.FirstOrDefault()?.Message ?? "Login failed.");
			Assert.NotNull(result.Data);
			Assert.False(string.IsNullOrWhiteSpace(result.Data!.Jwt));
		}

		[Fact]
		public async Task GetKlinesAsync_BtcUsdt4h_ReturnsData()
		{
			using var client = CreateClient();
			var login = await client.LoginAsync(Username, Password);
			Assert.True(login.Success, login.Errors.FirstOrDefault()?.Message ?? "Login failed.");

			var start = DateTime.UtcNow.AddDays(-30);
			var result = await client.GetKlinesAsync("Binance-BTC-USDT", "4h", startTime: start, limit: 300);

			Assert.True(result.Success, result.Errors.FirstOrDefault()?.Message ?? "Klines request failed.");
			Assert.NotNull(result.Data);
			Assert.NotEmpty(result.Data!);
		}

		private static CryptoManagerRestClient CreateClient()
		{
			var authStore = new InMemoryAuthStore();
			var handler = new HttpClientHandler
			{
				ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
			};

			var httpClient = new HttpClient(handler)
			{
				BaseAddress = new Uri("https://localhost:7300/")
			};

			return new CryptoManagerRestClient(httpClient, authStore);
		}

		private sealed class InMemoryAuthStore : ICryptoManagerAuthStore
		{
			private string? jwt;

			public Task<string?> GetJwtAsync() => Task.FromResult(jwt);

			public Task SetJwtAsync(string? jwt)
			{
				this.jwt = jwt;
				return Task.CompletedTask;
			}

			public Task<(string Email, string Password)?> GetCredentialsAsync() => Task.FromResult<(string, string)?>(null);

			public bool SupportsRefreshCookie => false;
		}
	}
}
