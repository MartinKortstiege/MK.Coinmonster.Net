using BlazorApplicationInsights;
using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.UI;
using CryptoManager.Net.UI.Authorization;
using CryptoManager.Net.UI.Services;
using CryptoManager.Net.UI.Services.ChartAdapters;
using CryptoManager.Net.UI.Services.Rest;
using CryptoManager.Net.UI.Services.Stream;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MudBlazor;
using MudBlazor.Services;

var configFileName = Environment.GetEnvironmentVariable("environment") == "Local" ? "appsettings.Local.json" : "appsettings.json";
var fileConfiguration = new ConfigurationBuilder().AddJsonFile(configFileName).Build();

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// DeployUi.Runtime.ps1 writes this sentinel instead of a fixed "https://localhost:7300/" for the local
// Runtime deployment: a browser reaching this UI from another device on the LAN (e.g. https://laptopmk:7301,
// not "localhost") would otherwise still call back to ITS OWN loopback on port 7300 - which has nothing
// listening - instead of the Runtime server actually serving this page (confirmed live: Dashboard/server
// version stayed empty, no visible error, because the HttpClient silently failed against the requesting
// browser's own machine). Deriving from WebAssemblyHostBuilder's own BaseAddress (the exact origin the
// browser used to load this page) keeps this correct however the page was reached - localhost, a hostname,
// or a LAN IP - since the Runtime's server and UI are always the same machine, just different ports.
const string sameHostSentinel = "SAME_HOST";
var configuration = fileConfiguration["ApiAddress"] == sameHostSentinel
    ? BuildSameHostConfiguration(fileConfiguration, builder.HostEnvironment.BaseAddress)
    : fileConfiguration;

builder.Services.AddSingleton<IConfiguration>(configuration);

builder.Services.AddScoped(sp => new HttpClient(new CookieHandler()) {
    BaseAddress = new Uri(configuration["ApiAddress"]!),
    // Copy/close-position requests can chain several sequential exchange REST calls plus a multi-second
    // fill-confirmation poll (CopyTradeExecutor.PollForFillAsync) - 15s was cutting it close enough that a
    // genuinely successful sync could still show as a client-side timeout (server has since been decoupled
    // from this timeout for the actual order-placement work, but a needlessly tight timeout here still
    // produces a confusing false-failure toast for the user). 45s still wasn't enough: reported live as
    // "started several Copy syncs right after each other, all showed as timeouts" - confirmed via the DB
    // journal that both underlying syncs actually completed successfully (CopyTrade rows landed at
    // Status=Copied with ChildQty matching the target) a few seconds after the UI had already given up.
    // Firing several manual syncs back-to-back means their sequential exchange calls (position mode lookup,
    // max-qty lookup, order placement, fill-confirmation poll - possibly repeated per chunk for a
    // split order) queue up against the same account's REST connection/rate limit instead of running in
    // isolation, so worst-case latency grows with how many are in flight, not just a single request's own cost.
    Timeout = TimeSpan.FromSeconds(90)
});

builder.Services.AddScoped<SymbolService>();
builder.Services.AddScoped<ExchangeService>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<BalanceService>();
builder.Services.AddScoped<ApiKeyService>();
builder.Services.AddScoped<QuickViewService>();
builder.Services.AddScoped<CopyService>();
builder.Services.AddScoped<FuturesService>();
builder.Services.AddScoped<SimulatorService>();
builder.Services.AddScoped<SystemService>();
builder.Services.AddScoped<SignalSourceService>();
builder.Services.AddScoped<SignalService>();
builder.Services.AddScoped<KlineService>();

builder.Services.AddScoped<StreamService>();

// TradingChartPage (CryptoManager.Net.Charts, shared with CryptoSeeker.Net) - candles + watchlist only,
// no IIndicatorDataProvider registration: this server doesn't compute DEMA/MACD/RSI/checks, so
// TradingChartPage hides that UI entirely rather than showing broken/empty panes for it.
builder.Services.AddScoped<IChartDataProvider, UiChartDataProvider>();
builder.Services.AddScoped<IWatchlistProvider, UiWatchlistProvider>();

builder.Services.AddScoped<LoginService>();
builder.Services.AddScoped<AuthStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(sp => sp.GetRequiredService<AuthStateProvider>());
builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();

#if !DEBUG
builder.Services.AddBlazorApplicationInsights(x =>
{
    x.ConnectionString = configuration["AppInsights"]!;
});
#endif

builder.Services.AddMudServices(config => {

    config.SnackbarConfiguration.PositionClass = Defaults.Classes.Position.BottomLeft;
    config.SnackbarConfiguration.MaxDisplayedSnackbars = 5;
});

await builder.Build().RunAsync();

// Rewrites ApiAddress/WSAddress to point at the same host (scheme + hostname) the browser used to load this
// page, on the Runtime server's fixed port 7300 - see the SAME_HOST sentinel's own comment above for why.
// Wrapped as a new IConfiguration (in-memory overlay on top of the file-loaded one) rather than mutating
// individual values so every other setting/consumer (AppInsights, etc.) is unaffected.
static IConfiguration BuildSameHostConfiguration(IConfiguration fileConfiguration, string pageBaseAddress)
{
    var pageUri = new Uri(pageBaseAddress);
    var wsScheme = pageUri.Scheme == "https" ? "wss" : "ws";
    var overrides = new Dictionary<string, string?>
    {
        ["ApiAddress"] = new UriBuilder(pageUri.Scheme, pageUri.Host, 7300, "/").Uri.ToString(),
        ["WSAddress"] = $"{wsScheme}://{pageUri.Host}:7300",
    };

    return new ConfigurationBuilder().AddConfiguration(fileConfiguration).AddInMemoryCollection(overrides).Build();
}
