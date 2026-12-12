using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Signals.SignalSimulator;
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

SignalGroup? group;
if (int.TryParse(options.Group, out var groupId))
    group = await db.SignalGroups.Include(x => x.SignalSource).Include(x => x.Links).ThenInclude(x => x.ChildApiKey).FirstOrDefaultAsync(x => x.Id == groupId);
else
    group = await db.SignalGroups.Include(x => x.SignalSource).Include(x => x.Links).ThenInclude(x => x.ChildApiKey).FirstOrDefaultAsync(x => x.Name == options.Group);

if (group == null)
{
    Console.WriteLine($"Error: no SignalGroup found matching '{options.Group}' (by Id or exact Name).");
    return 1;
}

if (group.SignalSource.SourceType != SignalSourceType.Manual)
{
    Console.WriteLine($"Error: group '{group.Name}''s SignalSource is of type {group.SignalSource.SourceType}, not Manual - this tool only drives Manual sources.");
    return 1;
}

var enabledLinks = group.Links.Where(x => x.Enabled).ToList();
if (enabledLinks.Count == 0)
{
    Console.WriteLine($"Error: group '{group.Name}' has no enabled Child links.");
    return 1;
}

// Same null/empty -> Live convention as ApiKeysController/CopytradingMasterSimulator's own ResolveEnvironment.
var isAnyLinkLive = enabledLinks.Any(x => string.IsNullOrEmpty(x.ChildApiKey.Environment) || string.Equals(x.ChildApiKey.Environment, "live", StringComparison.OrdinalIgnoreCase));
if (isAnyLinkLive && !args.Contains("--confirm-live"))
{
    Console.WriteLine($"REFUSING TO RUN: at least one enabled Child link on group '{group.Name}' is configured for LIVE (real funds).");
    Console.WriteLine("This tool sends real signals that get executed as real orders on whatever environment each Child account is configured for.");
    Console.WriteLine("If this is really intended, re-run with --confirm-live.");
    return 1;
}

// Only the first enabled link is polled for verification - a Manual signal still fans out to every enabled
// link in the group either way, this is purely a scope simplification on the verification side.
var verifyLink = enabledLinks[0];
if (enabledLinks.Count > 1)
    Console.WriteLine($"Note: group has {enabledLinks.Count} enabled links - verifying against '{verifyLink.ChildApiKey.Name}' only (Id={verifyLink.ChildApiKeyId}); signals still fan out to all of them.");

Console.WriteLine("=== CryptoManager.Net Signal-Trading Simulator ===");
Console.WriteLine($"Group:            {group.Name} (Id={group.Id})");
Console.WriteLine($"SignalSource:     {group.SignalSource.Label} (Id={group.SignalSource.Id})");
Console.WriteLine($"Verifying against: {verifyLink.ChildApiKey.Name} [Id={verifyLink.ChildApiKeyId}] env={verifyLink.ChildApiKey.Environment ?? "live"}");
Console.WriteLine($"Concurrent coins: {options.ConcurrentCoins}");
Console.WriteLine($"Interval:         {options.IntervalSeconds}s");
Console.WriteLine($"Chaos rate:       {options.ChaosRatePct}%");
Console.WriteLine($"Verify timeout:   {options.VerifyTimeoutSeconds}s");
Console.WriteLine($"CSV output:       {Path.GetFullPath(options.CsvPath)}");
Console.WriteLine();

var api = new SignalApiClient(options.BaseUrl);
try
{
    await api.LoginAsync(options.Email, options.Password, CancellationToken.None);
}
catch (Exception ex)
{
    Console.WriteLine("Error: " + ex.Message);
    return 1;
}
Console.WriteLine("Login successful.\n");

using var csv = new CsvActionLogger(options.CsvPath);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var runner = new SignalSimulatorRunner(options, api, group.Id, group.SignalSourceId, verifyLink.ChildApiKeyId, csv);
await runner.RunAsync(cts.Token);

return 0;
