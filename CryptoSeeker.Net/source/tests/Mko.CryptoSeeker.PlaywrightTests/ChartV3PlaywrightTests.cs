using Microsoft.Playwright;
using Xunit;

namespace Mko.CryptoSeeker.PlaywrightTests
{
	public class ChartV3PlaywrightTests : IAsyncLifetime
	{
		private const string Username = "MartinKortstiege@web.de";
		private const string Password = "level42XY";

		private IPlaywright? playwright;
		private IBrowser? browser;

		private static string BaseUrl => Environment.GetEnvironmentVariable("CRYPTOSEEKER_BASEURL") ?? "https://localhost:7301";

		public async Task InitializeAsync()
		{
			playwright = await Playwright.CreateAsync();
			browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
			{
				Headless = true
			});
		}

		public async Task DisposeAsync()
		{
			if (browser != null)
			{
				await browser.DisposeAsync();
			}

			playwright?.Dispose();
		}

		[Fact]
		public async Task ChartV3_AllCoreFunctions_Work()
		{
			Assert.NotNull(browser);
			var context = await browser!.NewContextAsync(new BrowserNewContextOptions
			{
				IgnoreHTTPSErrors = true
			});
			var page = await context.NewPageAsync();

			await page.GotoAsync($"{BaseUrl}/login");
			await ExpectVisible(page, "input[name='Email']");
			await page.Locator("input[name='Email']").FillAsync(Username);
			await page.Locator("input[name='Password']").FillAsync(Password);
			await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();

			await page.GotoAsync($"{BaseUrl}/chartv3");
			await ExpectVisible(page, "text=Symbol");
			await ExpectVisible(page, "text=Timespan");
			await ExpectVisible(page, "text=Only running Bots");
			await ExpectVisible(page, "text=Bollinger");

			await page.Locator("[name='RunningSwitchV3']").First.ClickAsync();
			await page.Locator("[name='Top100SwitchV3']").First.ClickAsync();

			var watchlistCard = page.Locator(".rz-card").First;
			if (await watchlistCard.IsVisibleAsync())
			{
				await watchlistCard.ClickAsync();
			}

			await ExpectVisible(page, ".apexcharts-canvas");
			var chartCount = await page.Locator(".apexcharts-canvas").CountAsync();
			Assert.True(chartCount >= 1, "No ApexChart was rendered.");

			await context.CloseAsync();
		}

		private static async Task ExpectVisible(IPage page, string selector)
		{
			await page.Locator(selector).First.WaitForAsync(new LocatorWaitForOptions
			{
				State = WaitForSelectorState.Visible,
				Timeout = 15000
			});
		}
	}
}
