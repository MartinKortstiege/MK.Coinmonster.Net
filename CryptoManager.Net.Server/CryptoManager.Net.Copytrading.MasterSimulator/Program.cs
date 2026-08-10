using Bybit.Net;
using Bybit.Net.Clients;
using Bybit.Net.Objects.Options;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading.MasterSimulator;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;

if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
{
    SimulatorOptions.PrintUsage();
    return 0;
}

SimulatorOptions options;
try
{
    options = SimulatorOptions.Parse(args);
}
catch (Exception ex)
{
    Console.WriteLine("Error: " + ex.Message);
    SimulatorOptions.PrintUsage();
    return 1;
}

var dbOptions = new DbContextOptionsBuilder<TrackerContext>().UseSqlServer(options.ConnectionString).Options;
await using var db = new TrackerContext(dbOptions);

CopyGroup? group;
if (int.TryParse(options.Group, out var groupId))
    group = await db.CopyGroups.Include(x => x.MasterAccount).Include(x => x.Links).ThenInclude(x => x.ChildAccount).FirstOrDefaultAsync(x => x.Id == groupId);
else
    group = await db.CopyGroups.Include(x => x.MasterAccount).Include(x => x.Links).ThenInclude(x => x.ChildAccount).FirstOrDefaultAsync(x => x.Name == options.Group);

if (group == null)
{
    Console.WriteLine($"Error: no CopyGroup found matching '{options.Group}' (by Id or exact Name).");
    return 1;
}

if (group.MasterTradingMode != TradingMode.PerpetualLinear)
{
    Console.WriteLine($"Error: group '{group.Name}' has MasterTradingMode={group.MasterTradingMode} - this tool only supports PerpetualLinear (Futures) groups.");
    return 1;
}

if (!string.Equals(group.MasterAccount.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine($"Error: group '{group.Name}''s Master account is on '{group.MasterAccount.Exchange}' - this tool only supports Bybit.");
    return 1;
}

BybitEnvironment masterEnvironment;
try
{
    masterEnvironment = ResolveEnvironment(group.MasterAccount.Environment);
}
catch (Exception ex)
{
    Console.WriteLine("Error: " + ex.Message);
    return 1;
}

if (masterEnvironment.Name == BybitEnvironment.Live.Name && !args.Contains("--confirm-live"))
{
    Console.WriteLine($"REFUSING TO RUN: Master account '{group.MasterAccount.Name}' is configured for Bybit LIVE (real funds).");
    Console.WriteLine("This tool places random real trades on whatever environment the account is configured for.");
    Console.WriteLine("If this is really intended, re-run with --confirm-live.");
    return 1;
}

var masterClient = new BybitRestClient(o =>
{
    o.Environment = masterEnvironment;
    o.ApiCredentials = new BybitCredentials(group.MasterAccount.Key, group.MasterAccount.Secret);
    // Standalone client, not built through the main app's AddCryptoClients DI registration - doesn't
    // inherit that fix, needs it set here too (see bybit-autotimestamp-fix memory / IMPROVEMENTS.md).
    o.AutoTimestamp = true;
});

var enabledLinks = group.Links.Where(x => x.Enabled).ToList();
if (enabledLinks.Count == 0)
    Console.WriteLine("Warning: no enabled Child links on this group - actions will be logged with zero verification rows.");

var children = new List<(int ChildAccountId, BybitRestClient Client, decimal Factor)>();
foreach (var link in enabledLinks)
{
    if (!string.Equals(link.ChildAccount.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine($"Skipping Child '{link.ChildAccount.Name}' - not Bybit ({link.ChildAccount.Exchange}), this tool only verifies Bybit children.");
        continue;
    }

    BybitEnvironment childEnvironment;
    try
    {
        childEnvironment = ResolveEnvironment(link.ChildAccount.Environment);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Skipping Child '{link.ChildAccount.Name}': {ex.Message}");
        continue;
    }

    var childClient = new BybitRestClient(o =>
    {
        o.Environment = childEnvironment;
        o.ApiCredentials = new BybitCredentials(link.ChildAccount.Key, link.ChildAccount.Secret);
        o.AutoTimestamp = true;
    });
    children.Add((link.ChildAccountId, childClient, link.Factor));
}

Console.WriteLine("=== CryptoManager.Net Copytrading Master Simulator ===");
Console.WriteLine($"Group:          {group.Name} (Id={group.Id})");
Console.WriteLine($"Master account: {group.MasterAccount.Name} [{maskedKey(group.MasterAccount.Key)}] env={masterEnvironment.Name}");
Console.WriteLine($"Children:       {string.Join(", ", children.Select(x => $"#{x.ChildAccountId} (factor {x.Factor})"))}");
Console.WriteLine($"Mode:           {options.Mode}");
Console.WriteLine($"Concurrent coins: {options.ConcurrentCoins}");
Console.WriteLine($"Order size:     {options.OrderSizeUsdt} USDT");
Console.WriteLine($"Interval:       {options.IntervalSeconds}s");
Console.WriteLine($"Verify timeout: {options.VerifyTimeoutSeconds}s");
Console.WriteLine($"CSV output:     {Path.GetFullPath(options.CsvPath)}");
Console.WriteLine();

using var csv = new CsvActionLogger(options.CsvPath);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var runner = new MasterSimulatorRunner(options, masterClient, children, csv);
await runner.RunAsync(cts.Token);

masterClient.Dispose();
foreach (var (_, client, _) in children)
    client.Dispose();

return 0;

static string maskedKey(string key) => key.Length <= 4 ? "****" : $"{key[..2]}****{key[^2..]}";

static BybitEnvironment ResolveEnvironment(string? name)
{
    // Matches ApiKeysController's own null -> Live convention (a key created without an explicit
    // environment is treated as Live everywhere else in this app).
    if (string.IsNullOrEmpty(name))
        return BybitEnvironment.Live;

    var candidates = new[] { BybitEnvironment.Live, BybitEnvironment.Testnet, BybitEnvironment.DemoTrading };
    var match = candidates.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
    if (match == null)
        // Deliberately hard-fails rather than defaulting to something - silently guessing wrong here could
        // mean accidentally trading Live with real funds instead of the intended Testnet/Demo account.
        throw new InvalidOperationException($"Unrecognized Bybit environment '{name}' - expected one of: live, testnet, demo.");
    return match;
}
