using CryptoClients.Net;
using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Signals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace CryptoManager.Net.Copytrading.LiveTests;

/// <summary>
/// ST-4 "Durchstich mit der Manual-Quelle" smoke test - places and closes a real (testnet) SOLUSDT Futures
/// position on the same real Bybit testnet Child account CopytradingLiveTests already uses
/// (BYBIT_API_KEY_CHILD/BYBIT_API_SECRET_CHILD, hard-forced to BybitEnvironment.Testnet/
/// CopytradingLiveTestConfig.ExchangeEnvironment="testnet" - never mainnet), driven through the real
/// SignalTradeExecutor + SdkChildTradingClientFactory (not FakeChildTradingClient) against a real Manual
/// Open/Close Signal, bypassing only SignalEngineService's channel/group-worker plumbing (calling the
/// executor's HandleOpenAsync/HandleCloseAsync directly, same "skip the engine, call the executor" shape
/// many of the non-live executor tests already use) - this proves the DB model, AccountResolver,
/// VolumeCalculator and the real Bybit REST wiring work end-to-end for Signal-Trading, which is what this
/// smoke test exists to verify. A modest 20 USDT FixedNotional size is used to minimize exchange-side
/// footprint while still exercising a real order.
/// </summary>
[TestFixture]
[Explicit("Runs against a real Bybit testnet account, places and closes a real futures position, requires API credentials")]
public class SignalTradingLiveTests
{
    private static readonly SharedSymbol Symbol = new(TradingMode.PerpetualLinear, CopytradingLiveTestConfig.BaseAsset, CopytradingLiveTestConfig.QuoteAsset);
    private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    [Test]
    public async Task ManualOpenThenClose_PlacesAndClosesARealTestnetPosition()
    {
        if (string.IsNullOrWhiteSpace(CopytradingLiveTestConfig.ChildApiKey) || string.IsNullOrWhiteSpace(CopytradingLiveTestConfig.ChildApiSecret))
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        ExchangeParameters.SetStaticParameter("Bybit", "SettleAsset", "USDT");

        var checkClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);
        var preExisting = await GetOpenPositionAsync(checkClient);
        if (preExisting != null)
            Assert.Inconclusive($"{CopytradingLiveTestConfig.Symbol} already has an open position on the Child account - close it manually first.");

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCryptoClients(o => o.CachingEnabled = false);
        services.AddSingleton<IChildTradingClientFactory, SdkChildTradingClientFactory>();
        services.AddSingleton<VolumeCalculator>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        var provider = services.BuildServiceProvider();

        var dbName = $"signal-live-{Guid.NewGuid()}";
        await using var dbContextFactory = new NUnitDbContextFactory(dbName);
        await using var db = dbContextFactory.CreateDbContext();

        var user = new User { Email = "signal-livetest@local", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
        db.Users.Add(user);
        var source = new SignalSource { SourceType = SignalSourceType.Manual, Label = "LiveTest", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow, User = user };
        db.SignalSources.Add(source);
        var child = new UserApiKey
        {
            Name = "LiveTest Child (Test02)",
            Exchange = CopytradingLiveTestConfig.Exchange,
            Environment = CopytradingLiveTestConfig.ExchangeEnvironment,
            Key = CopytradingLiveTestConfig.ChildApiKey!,
            Secret = CopytradingLiveTestConfig.ChildApiSecret!,
            User = user
        };
        db.UserApiKeys.Add(child);
        var group = new SignalGroup { Name = "LiveTest Signal Group", Status = SignalGroupStatus.Active, CreatedAt = DateTime.UtcNow, User = user, SignalSource = source };
        db.SignalGroups.Add(group);
        var link = new SignalLink { SignalGroup = group, ChildApiKey = child, Enabled = true, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 20m };
        db.SignalLinks.Add(link);
        await db.SaveChangesAsync();

        var executor = new SignalTradeExecutor(
            db,
            new SignalJournal(db),
            new AccountResolver(db),
            provider.GetRequiredService<IChildTradingClientFactory>(),
            provider.GetRequiredService<VolumeCalculator>(),
            provider.GetRequiredService<IConfiguration>(),
            provider.GetRequiredService<ILogger<SignalTradeExecutor>>(),
            new PositionCloseNotifier(db, new NoOpEmailSender(), new NoOpTelegramNotifier(), provider.GetRequiredService<ILogger<PositionCloseNotifier>>()));

        var position = new SignalPosition { SignalGroupId = group.Id, OpenSourceRef = "manual:livetest-open", Symbol = CopytradingLiveTestConfig.Symbol, Side = SharedPositionSide.Long, Status = SignalPositionStatus.Open, OpenedAt = DateTime.UtcNow };
        db.SignalPositions.Add(position);
        await db.SaveChangesAsync();

        var positionOpened = false;
        try
        {
            var openSignal = new Signal { SignalSourceId = source.Id, SourceRef = "manual:livetest-open", Action = SignalAction.Open, Symbol = CopytradingLiveTestConfig.Symbol, Side = SharedPositionSide.Long };
            await executor.HandleOpenAsync(link.Id, position.Id, openSignal, CancellationToken.None);

            var openedTrade = await PollForTradeAsync(dbContextFactory, link.Id, t => t.Status is SignalTradeStatus.Copied or SignalTradeStatus.Rejected or SignalTradeStatus.Error,
                CopyTimeout, "Timed out waiting for the Open signal to reach a terminal SignalTrade status.");
            Assert.That(openedTrade.Status, Is.EqualTo(SignalTradeStatus.Copied), $"Open was not executed: Status={openedTrade.Status}, RejectReasonCode={openedTrade.RejectReasonCode}");
            positionOpened = true;
            TestContext.Progress.WriteLine($"[SignalLive] Opened {openedTrade.ChildQty} {CopytradingLiveTestConfig.Symbol} @ {openedTrade.ChildEntryPrice}.");

            var childPosition = await PollUntilAsync(() => GetOpenPositionAsync(checkClient), p => p != null,
                CopyTimeout, PollInterval, "Timed out waiting for the opened position to appear on the exchange.");
            Assert.That(childPosition!.PositionSize, Is.GreaterThan(0m));

            var closeSignal = new Signal { SignalSourceId = source.Id, SourceRef = "manual:livetest-close", RefSourceRef = "manual:livetest-open", Action = SignalAction.Close };
            await executor.HandleCloseAsync(link.Id, position.Id, closeSignal, CancellationToken.None);

            var closedTrade = await PollForTradeAsync(dbContextFactory, link.Id, t => t.Status == SignalTradeStatus.Closed,
                CloseTimeout, "Timed out waiting for the Close signal to close the SignalTrade.");
            Assert.That(closedTrade.Status, Is.EqualTo(SignalTradeStatus.Closed));
            TestContext.Progress.WriteLine($"[SignalLive] Closed at {closedTrade.ChildExitPrice}, RealizedPnl={closedTrade.RealizedPnl}.");

            await PollUntilAsync(() => GetOpenPositionAsync(checkClient), p => p == null,
                CloseTimeout, PollInterval, "Timed out waiting for the position to actually close on the exchange.");
            positionOpened = false;
        }
        finally
        {
            if (positionOpened)
                await TryCloseLeftoverPositionAsync(checkClient);
        }
    }

    private static async Task<SignalTrade> PollForTradeAsync(IDbContextFactory<TrackerContext> dbContextFactory, int linkId, Func<SignalTrade, bool> isDone, TimeSpan timeout, string timeoutMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        SignalTrade? last = null;
        while (DateTime.UtcNow < deadline)
        {
            await using var db = dbContextFactory.CreateDbContext();
            last = await db.SignalTrades.AsNoTracking().Where(x => x.SignalLinkId == linkId).OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (last != null && isDone(last))
                return last;

            await Task.Delay(PollInterval);
        }

        Assert.Fail(last == null ? timeoutMessage + " No SignalTrade row was ever created." : $"{timeoutMessage} Last seen status: {last.Status}, RejectReasonCode: {last.RejectReasonCode}");
        throw new InvalidOperationException("unreachable");
    }

    private static async Task<T> PollUntilAsync<T>(Func<Task<T?>> probe, Func<T?, bool> isDone, TimeSpan timeout, TimeSpan interval, string timeoutMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        T? last = default;
        while (DateTime.UtcNow < deadline)
        {
            last = await probe();
            if (isDone(last))
                return last!;

            await Task.Delay(interval);
        }

        Assert.Fail(timeoutMessage);
        throw new InvalidOperationException("unreachable");
    }

    private static async Task<SharedPosition?> GetOpenPositionAsync(ExchangeRestClient client)
    {
        var result = await client.GetPositionsAsync(CopytradingLiveTestConfig.Exchange, new GetPositionsRequest(Symbol));
        if (!result.Success)
            return null;

        return result.Data.FirstOrDefault(x => x.PositionSize != 0);
    }

    private static async Task TryCloseLeftoverPositionAsync(ExchangeRestClient client)
    {
        try
        {
            var position = await GetOpenPositionAsync(client);
            if (position == null)
                return;

            var side = position.PositionSide == SharedPositionSide.Long ? SharedOrderSide.Sell : SharedOrderSide.Buy;
            var qty = Math.Abs(position.PositionSize);
            var result = await client.PlaceFuturesOrderAsync(CopytradingLiveTestConfig.Exchange,
                new PlaceFuturesOrderRequest(Symbol, side, SharedOrderType.Market, SharedQuantity.Base(qty), reduceOnly: true));

            TestContext.Progress.WriteLine(result.Success
                ? $"[Cleanup] Closed leftover position ({qty} {CopytradingLiveTestConfig.BaseAsset})."
                : $"[Cleanup] FAILED to close leftover position ({qty} {CopytradingLiveTestConfig.BaseAsset}): {result.Error?.Message}. Close it manually.");
        }
        catch (Exception ex)
        {
            TestContext.Progress.WriteLine($"[Cleanup] Exception while trying to close leftover position: {ex.Message}. Close it manually.");
        }
    }

    private static ExchangeRestClient CreateRestClient(string apiKey, string apiSecret)
    {
        var client = new ExchangeRestClient(o => o.ApiEnvironments = new Dictionary<string, string?> { { CopytradingLiveTestConfig.Exchange, CopytradingLiveTestConfig.ExchangeEnvironment } });
        client.SetApiCredentials(CopytradingLiveTestConfig.Exchange, apiKey, apiSecret);
        return client;
    }
}

/// <summary>Minimal IDbContextFactory<TrackerContext>, disposable so the test can `await using` it - mirrors
/// TestUtilities.TestDbContextFactory (not referenced here to avoid pulling the whole Server.Tests project
/// in as a dependency for one live test project).</summary>
internal sealed class NUnitDbContextFactory : IDbContextFactory<TrackerContext>, IAsyncDisposable
{
    private readonly Microsoft.EntityFrameworkCore.DbContextOptions<TrackerContext> _options;

    public NUnitDbContextFactory(string dbName)
    {
        _options = new DbContextOptionsBuilder<TrackerContext>().UseInMemoryDatabase(dbName).Options;
    }

    public TrackerContext CreateDbContext() => new(_options);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
