using BlazorApplicationInsights;
using CryptoManager.Net.UI;
using CryptoManager.Net.UI.Authorization;
using CryptoManager.Net.UI.Services;
using CryptoManager.Net.UI.Services.Rest;
using CryptoManager.Net.UI.Services.Stream;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MudBlazor;
using MudBlazor.Services;

var configFileName = Environment.GetEnvironmentVariable("environment") == "Local" ? "appsettings.Local.json" : "appsettings.json";
var configuration = new ConfigurationBuilder().AddJsonFile(configFileName).Build();

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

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
builder.Services.AddScoped<SystemService>();

builder.Services.AddScoped<StreamService>();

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
