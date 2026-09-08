// See https://aka.ms/new-console-template for more information
using Binance.Net.Clients;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Services.TickerService;
using CryptoExchange.Net.Authentication;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.Extensions;
using System.Text;
using CryptoExchange.Net.Testing;
using Mko.CryptoSeeker.Test;
using System.Collections.Concurrent;
using CryptoExchange.Net.CommonObjects;
using Mko.CryptoSeeker.DomainModel.Indicators;
using Mko.CryptoSeeker.Console;
using System.Threading.Tasks;
using Mko.CryptoSeeker.Services.CryptoManagerClient;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;

var appConfig = AppConfiguration.LoadAppConfiguration();

var r = new RepositoryService(appConfig);
var w = new WatchListService(r);
var symbolService = await GetSymbolDataServiceAsync(appConfig);
var spotDataService = TestHelper.GetSpotDataService();
var wl = await w.LoadWatchlistAsync();
var sc = new SignalCheckService();
symbolService.IsOfflineMode = false;

//await TelegramNotifyService.SendMessageAsync("Hello from C#!");
//await TelegramNotifyService.RetrieveMessagesAsync();
do
{
    Console.WriteLine($"Data path: {appConfig.DataPath}");
    Console.Write($"{("Symbol                  ").Substring(0, 10)}\tRank");
    Console.WriteLine($"\tChanged\tGreen\tRed");

    await Task.WhenAll(wl.Where(x => x.AvailableOnExchanges.Contains(ExchangeEnum.Binance) && x.Rank <=300).OrderBy(x => x.Rank).Select(async we =>
    //foreach (var we in wl.Where(x => x.AvailableOnExchanges.Contains(ExchangeEnum.Binance)).OrderBy(x => x.Rank))
    {
        try
        {
            var interval = "Read File 30m";
            var kLines1m = (await symbolService.GetSymbolPriceAsync(we.Symbol, "1m".GetTimeSpan())).ToArray();
            var kLines5m = (await symbolService.GetSymbolPriceAsync(we.Symbol, "5m".GetTimeSpan())).ToArray();
            var kLines15m = (await symbolService.GetSymbolPriceAsync(we.Symbol, "15m".GetTimeSpan())).ToArray();
            var kLines30m = (await symbolService.GetSymbolPriceAsync(we.Symbol, TimeIntervals.ThirtyMinutes.GetTimeSpan())).ToArray();
            var kLines1h = (await symbolService.GetSymbolPriceAsync(we.Symbol, TimeIntervals.Hour.GetTimeSpan())).ToArray();
            var kLines4h = (await symbolService.GetSymbolPriceAsync(we.Symbol, "4h".GetTimeSpan())).ToArray();
            var kLines1d = (await symbolService.GetSymbolPriceAsync(we.Symbol, "1d".GetTimeSpan())).ToArray();

            we.LastCheckDate = kLines1h.Max(x => x.OpenTime);
            we.Checks = new();
            we.CheckResults = new();
            var lastRecord1 = kLines1h.Length - 1;
            var lastRecord4 = kLines4h.Length - 1;
            var lastRecord30 = kLines30m.Length - 1;
            var greenChecks1 = kLines1h[lastRecord1 - 1].GetSumCheckValues(1) + kLines4h[lastRecord4 - 1].GetSumCheckValues(1) + kLines30m[lastRecord30 - 1].GetSumCheckValues(1);
            var redChecks1 = Math.Abs(kLines1h[lastRecord1 - 1].GetSumCheckValues(-1) + kLines4h[lastRecord4 - 1].GetSumCheckValues(-1) + kLines30m[lastRecord30 - 1].GetSumCheckValues(1));
            var greenChecks2 = kLines1h[lastRecord1].GetSumCheckValues(1) + kLines4h[lastRecord4].GetSumCheckValues(1) + kLines30m[lastRecord30].GetSumCheckValues(1);
            var redChecks2 = Math.Abs(kLines1h[lastRecord1].GetSumCheckValues(-1) + kLines4h[lastRecord4].GetSumCheckValues(-1) + kLines30m[lastRecord30].GetSumCheckValues(1));
            var greenchange30 = kLines30m[lastRecord30].GetSumCheckValues(1) - kLines30m[lastRecord30 - 1].GetSumCheckValues(1);
            var redchange30 = kLines30m[lastRecord30 - 1].GetSumCheckValues(-1) - kLines30m[lastRecord30].GetSumCheckValues(-1);


            we.Checks.Add(WatchListCheckEnum.KlineChecksGreen, greenChecks2);
            we.Checks.Add(WatchListCheckEnum.KlineChecksRed, redChecks2);

            var checkschange = redChecks1 - redChecks2 + (greenChecks2 - greenChecks1);
            we.Checks.Add(WatchListCheckEnum.KlineChecksChangeRed, redChecks1 - redChecks2);
            we.Checks.Add(WatchListCheckEnum.KlineChecksChangeGreen, greenChecks2 - greenChecks1);

            we.CheckValue = greenChecks2 + greenchange30 + redchange30;

            await w.SaveWatchlistAsync(wl);
            Console.Write($"{(we.Symbol + "                  ").Substring(0, 12)}\t{we.Rank}");
            Console.WriteLine($"\t{checkschange}\t{greenChecks2}\t{redChecks2}\t{DateTime.Now}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error Symbol: {we.Symbol} \t{ex.Message}");
            var scErrors = new List<CheckResult> {
                        new CheckResult
                        {
                            CheckName = ex.Message,
                            IndicatorType =  "Error"
                        }
                    };
            we.CheckResults = scErrors;
            we.CheckValue = -99;
        }
    }

    ));

    w.SaveWatchlistAsync(wl.Where(x => x.Rank <=100 & x.Rank >0));
    Console.Clear();
    var sb = new StringBuilder();
    sb.AppendLine($"Symbol\tRank\tCheckValue\tGreen\tRed");
    foreach (var we in wl.OrderByDescending(x => x.CheckValue))
    {
        sb.AppendLine($"{we.Symbol}\t{we.Rank}\t{we.CheckValue}\t{we.Checks.GetValueOrDefault(WatchListCheckEnum.KlineChecksGreen, -99)}\t{we.Checks.GetValueOrDefault(WatchListCheckEnum.KlineChecksRed, -99)}");

    }
    File.WriteAllText(@"C:\dev\Out.csv", sb.ToString());
    var prices = new Dictionary<string, double>();
    var t = DateTime.Now.Minute * 60;
    do 
    {
        //Console.Clear();
        foreach (var we in wl.Where(x => x.AvailableOnExchanges.Contains(ExchangeEnum.Binance) && x.GridBotConfig != null)) // && x.Symbol == "AXLUSDT"))
        {
            var price = (double)(await spotDataService.GetPriceAsync(we.Symbol, we.GridBotConfig.Exchange == ExchangeEnum.None ? ExchangeEnum.Binance : we.GridBotConfig.Exchange));
            var c = we.GridBotConfig;
            var lastPrice = prices.GetValueOrDefault(we.Symbol, -1);
            //var kLines1m = (await symbolService.GetSymbolPriceAsync(we.Symbol, "1m".GetTimeSpan())).Where(x => x.OpenTime >= DateTime.UtcNow.AddMinutes(-20 * "1m".GetTimeSpanMinutes())).ToArray();
            var kLines5m = (await symbolService.GetSymbolPriceAsync(we.Symbol, "5m".GetTimeSpan())).Where(x => x.OpenTime >= DateTime.UtcNow.AddMinutes(-20 * "5m".GetTimeSpanMinutes())).ToArray();
            var kLines15m = (await symbolService.GetSymbolPriceAsync(we.Symbol, "15m".GetTimeSpan())).Where(x => x.OpenTime >= DateTime.UtcNow.AddMinutes(-20 *"15m".GetTimeSpanMinutes())).ToArray();
			var kLines1h = (await symbolService.GetSymbolPriceAsync(we.Symbol, "1h".GetTimeSpan())).Where(x => x.OpenTime >= DateTime.UtcNow.AddMinutes(-20 * "1h".GetTimeSpanMinutes())).ToArray();
			var kLines4h = (await symbolService.GetSymbolPriceAsync(we.Symbol, "4h".GetTimeSpan())).Where(x => x.OpenTime >= DateTime.UtcNow.AddMinutes(-20 * "4h".GetTimeSpanMinutes())).ToArray();
			ConsoleWriteInfo(we, price, c, lastPrice, kLines5m, kLines15m, kLines1h,kLines4h, IndicatorTypeEnum.HAMA_5);
            Console.WriteLine();
            Console.WriteLine("----------------------------------------------------------------------------------");
            prices[we.Symbol] = price;
           

        }
        Console.WriteLine($"Next execution in {(3600 - t) / 60} minutes.");
        var sleepIntervall = 60; //in seconds
        Thread.Sleep(sleepIntervall * 1000 );
        t += sleepIntervall;
        

    } while (t < 3600);
    

} while (true);





/// <summary>
/// Logs into the CryptoManager server using CRYPTOMANAGER_EMAIL/CRYPTOMANAGER_PASSWORD and returns a
/// ready-to-use API client.
/// </summary>
/// <param name="appConfig">The application configuration containing the server URL.</param>
/// <returns>A logged-in <see cref="CryptoManagerRestClient"/>.</returns>
static async Task<CryptoManagerRestClient> GetLoggedInApiClientAsync(AppConfiguration appConfig)
{
    var authStore = new EnvironmentVariableAuthStore();
    var httpClient = new HttpClient { BaseAddress = new Uri(appConfig.ServerUrl) };
    var apiClient = new CryptoManagerRestClient(httpClient, authStore);

    var credentials = await authStore.GetCredentialsAsync()
        ?? throw new InvalidOperationException("CRYPTOMANAGER_EMAIL/CRYPTOMANAGER_PASSWORD must be set.");

    var login = await apiClient.LoginAsync(credentials.Email, credentials.Password);
    if (!login.Success)
        throw new InvalidOperationException($"CryptoManager login failed: {login.Errors.FirstOrDefault()?.Message}");

    return apiClient;
}
/// <summary>
/// Retrieves a configured SymbolDataService instance.
/// </summary>
/// <param name="appConfig">The application configuration containing settings for data paths and the server URL.</param>
/// <returns>A new instance of <see cref="SymbolDataService"/> initialized with the CryptoManager API client and repository service.</returns>
static async Task<SymbolDataService> GetSymbolDataServiceAsync(AppConfiguration appConfig)
{
    IRepositoryService repository = new RepositoryService(new Mko.CryptoSeeker.DomainModel.AppConfiguration { DataPath = appConfig.DataPath });
    var apiClient = await GetLoggedInApiClientAsync(appConfig);
    return new SymbolDataService(apiClient, repository, appConfig);
}

/// <summary>
/// Writes detailed information about a cryptocurrency symbol to the console, including price, grid bot configuration,
/// and HAMA indicator states across various timeframes.
/// </summary>
/// <param name="we">The <see cref="WatchListEntry"/> containing symbol details and configuration.</param>
/// <param name="price">The current price of the symbol.</param>
/// <param name="c">The <see cref="GridBotConfig"/> associated with the symbol.</param>
/// <param name="lastPrice">The previously recorded price of the symbol, used for price change indication (color).</param>
/// <param name="klines1m">An array of 1-minute candlestick data for the symbol.</param>
/// <param name="klines5m">An array of 5-minute candlestick data for the symbol.</param>
/// <param name="klines15m">An array of 15-minute candlestick data for the symbol.</param>
/// <param name="klines4h">An array of 4-hour candlestick data for the symbol.</param>
/// <param name="indicatorType">The type of indicator to display for the candlesticks (e.g., HAMA).</param>
static void ConsoleWriteInfo(WatchListEntry? we, double price, GridBotConfig c, double lastPrice, Candle[] klines1m, Candle[] klines5m, Candle[] klines15m, Candle[] klines4h, IndicatorTypeEnum indicatorType)
{
    var color = lastPrice == -1 ? ConsoleColor.White : price > lastPrice ? ConsoleColor.Green : ConsoleColor.Red;
    var symbol = we.Symbol + "          ".Substring(we.Symbol.Length);

    Console.Write($"{symbol}\tPrice: ");
    Console.ForegroundColor = color;
    Console.Write($"{price}\t");
    Console.ResetColor();
    Console.Write($"Low: {c.Low}\tHigh: {c.High}\t");
    Console.WriteLine($"Green: {klines1m.Last().GetSumCheckValues(1)} / {klines5m.Last().GetSumCheckValues(1)} / {klines15m.Last().GetSumCheckValues(1)}/ {klines4h.Last().GetSumCheckValues(1)}\t \t");
    Console.Write($"1m: ");
    foreach (var k in klines1m)
    {
        var hama = k.GetValue<Hama>(indicatorType);
        var color1 = hama.Close > hama.Open ? ConsoleColor.Green : ConsoleColor.Red;
        Console.ForegroundColor = color1;
        Console.Write($"|");
        Console.ResetColor();
    }
    Console.Write($"  5m: ");
    foreach (var k in klines5m)
    {
        var hama = k.GetValue<Hama>(indicatorType);
        var color1 = hama.Close > hama.Open ? ConsoleColor.Green : ConsoleColor.Red;
        Console.ForegroundColor = color1;
        Console.Write($"|");
        Console.ResetColor();
    }
    Console.Write($"  15m: ");
    foreach (var k in klines15m)
    {
        var hama = k.GetValue<Hama>(indicatorType);
        var color1 = hama.Close > hama.Open ? ConsoleColor.Green : ConsoleColor.Red;
        Console.ForegroundColor = color1;
        Console.Write($"|");
        Console.ResetColor();
    }
	Console.Write($"  4h: ");
	foreach (var k in klines4h)
	{
		var hama = k.GetValue<Hama>(indicatorType);
		var color1 = hama.Close > hama.Open ? ConsoleColor.Green : ConsoleColor.Red;
		Console.ForegroundColor = color1;
		Console.Write($"|");
		Console.ResetColor();
	}
	Console.WriteLine();


    var delta = (c.High - c.Low) / 100;
    var overLow = (c.Low + delta) > price & c.Low <= price;
    var belowLow = (c.Low - delta) < price & c.Low > price;
    var overHigh = (c.High + delta) > price & c.High <= price;
    var belowHigh = (c.High - delta) < price & c.High > price;
    if (overLow) { Console.WriteLine($"{we.Symbol} is over low price. Low: {c.Low} Price: {price}"); }
    if (belowLow) { Console.WriteLine($"{we.Symbol} is below low price. High: {c.High} Price: {price}"); }
    if (overHigh) { Console.WriteLine($"{we.Symbol} is over high price. Low: {c.Low} Price: {price}"); }
    if (belowHigh) { Console.WriteLine($"{we.Symbol} is below high price. High {c.High} Price: {price}"); }

}
