using CryptoClients.Net;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Publish;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Copytrading.LiveTests;

/// <summary>
/// Wires up the real MasterTrackerService + CopyEngineService + PositionReconciliationService against real
/// Bybit testnet accounts, backed by an InMemory TrackerContext, mirroring Program.cs's DI wiring but
/// without the ASP.NET host. Uses the same static ChannelRegistrations.MasterEventChannel the production
/// app uses (a process-wide singleton), so this must be the only thing in the test process publishing
/// to/consuming from it.
/// </summary>
internal sealed class CopytradingLiveFixture : IAsyncDisposable
{
    public ServiceProvider Provider { get; }
    public IDbContextFactory<TrackerContext> DbContextFactory { get; }
    public MasterTrackerService MasterTracker { get; }
    public CopyEngineService CopyEngine { get; }
    public PositionReconciliationService Reconciliation { get; }

    public int GroupId { get; private set; }
    public int LinkId { get; private set; }
    public int MasterAccountId { get; private set; }
    public int ChildAccountId { get; private set; }

    private readonly CancellationTokenSource _cts = new();
    private Task? _masterTrackerTask;
    private Task? _copyEngineTask;
    private Task? _reconciliationTask;

    private CopytradingLiveFixture(ServiceProvider provider)
    {
        Provider = provider;
        DbContextFactory = provider.GetRequiredService<IDbContextFactory<TrackerContext>>();
        MasterTracker = provider.GetRequiredService<MasterTrackerService>();
        CopyEngine = provider.GetRequiredService<CopyEngineService>();
        Reconciliation = provider.GetRequiredService<PositionReconciliationService>();
    }

    /// <summary>
    /// dbName/existing*Id let a caller attach a *second* fixture instance to the exact same seeded
    /// group/link/accounts backed by the same InMemory database (Prompt 2.5's "clean restart" scenario) -
    /// disposing the first fixture stops all its background loops, and the second one's DI container/
    /// services are entirely fresh, while the underlying data (CopyGroup/CopyLink/CopyTrade rows) persists,
    /// the same "process restarted, state reloaded from the DB" simulation CopyEngineServiceTests already
    /// uses for its own restart test. Omit all four to seed a brand-new group/link (the normal case).
    /// </summary>
    public static async Task<CopytradingLiveFixture> CreateAsync(string? dbName = null, int? existingGroupId = null, int? existingLinkId = null, int? existingMasterAccountId = null, int? existingChildAccountId = null)
    {
        // This test bypasses Program.cs entirely, so the same process-wide static default it sets there
        // (required for Bybit's V5 API when listing futures orders/positions/symbols without a specific
        // symbol filter) must be set here too.
        ExchangeParameters.SetStaticParameter("Bybit", "SettleAsset", "USDT");

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddSimpleConsole(o => o.TimestampFormat = "HH:mm:ss.fff ").SetMinimumLevel(LogLevel.Information));
        services.AddCryptoClients(o => o.CachingEnabled = false);

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            // Sped up from the 30s production default: the test deterministically calls
            // MasterTracker.ReconcileSessionsAsync once itself before placing any order, so this only
            // matters for background reconciliation (e.g. picking up the group again if a session drops).
            ["Copytrading:ConfigWatchIntervalSeconds"] = "3",
            // Real exchange fills can take longer than the 2.5s production default (5 x 500ms) to be
            // reflected on a GetOrder call, especially on testnet.
            ["Copytrading:FillPollAttempts"] = "15",
            ["Copytrading:FillPollDelayMs"] = "1000",
            // Sped up from the 15s production default so the "reconciliation catches it" scenarios
            // (Prompt 2.1/2.4/2.6) don't need multi-minute waits to observe the effect.
            ["Copytrading:ReconciliationIntervalSeconds"] = "5",
        }).Build();
        services.AddSingleton<IConfiguration>(config);

        services.AddSingleton<IPublishOutput<MasterEvent>>(_ => new ChannelMasterEventPublishOutput(ChannelRegistrations.MasterEventChannel.Writer));
        services.AddSingleton<IProcessInput<MasterEvent>>(x => new ChannelMasterEventProcessInput(ChannelRegistrations.MasterEventChannel.Reader, x.GetRequiredService<ILogger<ChannelMasterEventProcessInput>>()));
        services.AddSingleton<IMasterEventSourceFactory, SdkMasterEventSourceFactory>();
        services.AddSingleton<IChildTradingClientFactory, SdkChildTradingClientFactory>();
        services.AddSingleton<VolumeCalculator>();
        services.AddSingleton<CryptoManager.Net.Email.IEmailSender, NoOpEmailSender>();
        services.AddSingleton<ITelegramNotifier, NoOpTelegramNotifier>();
        services.AddScoped<PositionCloseNotifier>();
        services.AddScoped<CopyTradeExecutor>();
        services.AddScoped<IAccountResolver, AccountResolver>();
        services.AddScoped<ICopyJournal, CopyJournal>();
        services.AddSingleton<PositionReconciliationService>();
        services.AddSingleton<IReconciliationTrigger>(x => x.GetRequiredService<PositionReconciliationService>());
        services.AddSingleton<MasterTrackerService>();
        services.AddSingleton<CopyEngineService>();

        dbName ??= $"copytrading-live-{Guid.NewGuid()}";
        services.AddDbContextFactory<TrackerContext>(o => o.UseInMemoryDatabase(dbName));

        var provider = services.BuildServiceProvider();
        var fixture = new CopytradingLiveFixture(provider);

        if (existingGroupId != null)
        {
            fixture.GroupId = existingGroupId.Value;
            fixture.LinkId = existingLinkId!.Value;
            fixture.MasterAccountId = existingMasterAccountId!.Value;
            fixture.ChildAccountId = existingChildAccountId!.Value;
        }
        else
        {
            await fixture.SeedAsync();
        }

        return fixture;
    }

    private async Task SeedAsync()
    {
        await using var db = await DbContextFactory.CreateDbContextAsync();

        var user = new User { Email = "copytrading-livetest@local", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
        db.Users.Add(user);

        var master = new UserApiKey
        {
            Name = "LiveTest Master (Test01)",
            Exchange = CopytradingLiveTestConfig.Exchange,
            Environment = CopytradingLiveTestConfig.ExchangeEnvironment,
            Key = CopytradingLiveTestConfig.MasterApiKey!,
            Secret = CopytradingLiveTestConfig.MasterApiSecret!,
            User = user
        };
        var child = new UserApiKey
        {
            Name = "LiveTest Child (Test02)",
            Exchange = CopytradingLiveTestConfig.Exchange,
            Environment = CopytradingLiveTestConfig.ExchangeEnvironment,
            Key = CopytradingLiveTestConfig.ChildApiKey!,
            Secret = CopytradingLiveTestConfig.ChildApiSecret!,
            User = user
        };
        db.UserApiKeys.AddRange(master, child);

        var group = new CopyGroup
        {
            Name = "LiveTest Group",
            Status = CopyGroupStatus.Active,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            User = user,
            MasterAccount = master,
            MasterTradingMode = TradingMode.PerpetualLinear
        };
        db.CopyGroups.Add(group);

        var link = new CopyLink
        {
            // CopyOrderIds derives the exchange ClientOrderId from (CopyLink.Id, CopyTrade.Id). Each test
            // run gets a fresh InMemory database, so both would restart at 1 - producing the exact same
            // ClientOrderId as a previous run. Bybit remembers ClientOrderIds even after the order is
            // filled/closed (they don't show up in GetOpenOrdersAsync's restart-idempotency check either),
            // so a repeat run would get rejected with DuplicateClientOrderId. Explicit non-zero Id here
            // makes EF Core use this value instead of generating one, keeping it unique per run.
            Id = Random.Shared.Next(1, int.MaxValue),
            CopyGroup = group,
            ChildAccount = child,
            Factor = 1.0m,
            Enabled = true
        };
        db.CopyLinks.Add(link);

        await db.SaveChangesAsync();

        MasterAccountId = master.Id;
        ChildAccountId = child.Id;
        GroupId = group.Id;
        LinkId = link.Id;
    }

    /// <summary>
    /// Deterministically starts the Master tracking session (calling ReconcileSessionsAsync directly,
    /// once, before the background config-watch loop) so the caller can safely place an order immediately
    /// afterwards without racing the session's own startup. Also runs one deterministic
    /// PositionReconciliationService sweep up front (covers a position/order already open before this
    /// fixture instance started - Prompt 2.5's "clean restart" scenario) before starting its background loop.
    /// </summary>
    public async Task StartAsync()
    {
        await MasterTracker.ReconcileSessionsAsync(_cts.Token);
        await Reconciliation.ReconcileAllAsync(_cts.Token);
        _masterTrackerTask = MasterTracker.ExecuteAsync(_cts.Token);
        _copyEngineTask = CopyEngine.ExecuteAsync(_cts.Token);
        _reconciliationTask = Reconciliation.ExecuteAsync(_cts.Token);
    }

    /// <summary>
    /// Pauses (or resumes) the seeded CopyGroup - pausing stops MasterTrackerService's session on its next
    /// config-watch pass (same mechanism MasterTrackerServiceTests.
    /// ReconcileSessionsAsync_GroupPausedBetweenPasses_StopsSessionAndIgnoresFurtherEmissions exercises),
    /// which is Prompt 2.5's way of deterministically making the Master-tracking pipeline miss an event
    /// entirely - a controlled stand-in for "the websocket connection dropped and an update was lost", far
    /// more reliable in a black-box live test than actually interfering with network traffic.
    /// </summary>
    public async Task SetGroupPausedAsync(bool paused)
    {
        await using var db = await DbContextFactory.CreateDbContextAsync();
        var group = await db.CopyGroups.SingleAsync(x => x.Id == GroupId);
        group.Status = paused ? CopyGroupStatus.Paused : CopyGroupStatus.Active;
        group.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        // Force MasterTrackerService's own config-watch loop to notice the change immediately rather than
        // waiting up to Copytrading:ConfigWatchIntervalSeconds (3s here, but still non-deterministic timing).
        await MasterTracker.ReconcileSessionsAsync(CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            if (_masterTrackerTask != null)
                await _masterTrackerTask;
        }
        catch (OperationCanceledException) { }

        try
        {
            if (_copyEngineTask != null)
                await _copyEngineTask;
        }
        catch (OperationCanceledException) { }

        try
        {
            if (_reconciliationTask != null)
                await _reconciliationTask;
        }
        catch (OperationCanceledException) { }

        await Provider.DisposeAsync();
        _cts.Dispose();
    }
}
