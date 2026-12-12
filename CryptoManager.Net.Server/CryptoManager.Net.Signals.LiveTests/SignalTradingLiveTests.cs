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

namespace CryptoManager.Net.Signals.LiveTests;

/// <summary>
/// ST-4/ST-6/ST-7 "Durchstich mit der Manual-Quelle" smoke tests - places and manipulates a real (testnet)
/// SOLUSDT Futures position on a real Bybit testnet Child account (BYBIT_API_KEY_CHILD/
/// BYBIT_API_SECRET_CHILD - the same "Test02" account CopytradingLiveTests uses, hard-forced to
/// BybitEnvironment.Testnet/SignalLiveTestConfig.ExchangeEnvironment="testnet" - never mainnet), driven
/// through the real SignalTradeExecutor + SdkChildTradingClientFactory (not FakeChildTradingClient) against
/// real Manual Open/PartialClose/ModifyTpSl/Close Signals, bypassing only SignalEngineService's channel/
/// group-worker plumbing (calling the executor's Handle*Async methods directly, same "skip the engine, call
/// the executor" shape many of the non-live executor tests already use). This proves the DB model,
/// AccountResolver, VolumeCalculator and the real Bybit REST wiring work end-to-end for Signal-Trading. A
/// modest 20 USDT FixedNotional size is used to minimize exchange-side footprint while still exercising a
/// real order.
///
/// Originally a single Open-then-Close test living in CryptoManager.Net.Copytrading.LiveTests (ST-4) -
/// moved into its own project (ST-6/ST-7 plan's Design-Entscheidung #2) and extended with PartialClose and
/// ModifyTpSl scenarios, both added in ST-4/ST-5 but never exercised live until now.
/// </summary>
[TestFixture]
[Explicit("Runs against a real Bybit testnet account, places and manipulates a real futures position, requires API credentials")]
public class SignalTradingLiveTests
{
    private static readonly SharedSymbol Symbol = new(TradingMode.PerpetualLinear, SignalLiveTestConfig.BaseAsset, SignalLiveTestConfig.QuoteAsset);
    private static readonly TimeSpan ActionTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private sealed class Fixture : IAsyncDisposable
    {
        public required SignalTradeExecutor Executor { get; init; }
        public required NUnitDbContextFactory DbContextFactory { get; init; }
        public required SignalSource Source { get; init; }
        public required SignalGroup Group { get; init; }
        public required SignalLink Link { get; init; }
        public required ExchangeRestClient CheckClient { get; init; }
        public required ServiceProvider Provider { get; init; }

        public async ValueTask DisposeAsync()
        {
            await DbContextFactory.DisposeAsync();
            Provider.Dispose();
        }
    }

    private static async Task<Fixture> CreateFixtureAsync()
    {
        ExchangeParameters.SetStaticParameter("Bybit", "SettleAsset", "USDT");

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCryptoClients(o => o.CachingEnabled = false);
        services.AddSingleton<IChildTradingClientFactory, SdkChildTradingClientFactory>();
        services.AddSingleton<VolumeCalculator>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        var provider = services.BuildServiceProvider();

        var dbName = $"signal-live-{Guid.NewGuid()}";
        var dbContextFactory = new NUnitDbContextFactory(dbName);
        await using var db = dbContextFactory.CreateDbContext();

        var user = new User { Email = "signal-livetest@local", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
        db.Users.Add(user);
        var source = new SignalSource { SourceType = SignalSourceType.Manual, Label = "LiveTest", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow, User = user };
        db.SignalSources.Add(source);
        var child = new UserApiKey
        {
            Name = "LiveTest Child (Test02)",
            Exchange = SignalLiveTestConfig.Exchange,
            Environment = SignalLiveTestConfig.ExchangeEnvironment,
            Key = SignalLiveTestConfig.ChildApiKey!,
            Secret = SignalLiveTestConfig.ChildApiSecret!,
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

        return new Fixture
        {
            Executor = executor,
            DbContextFactory = dbContextFactory,
            Source = source,
            Group = group,
            Link = link,
            CheckClient = CreateRestClient(SignalLiveTestConfig.ChildApiKey!, SignalLiveTestConfig.ChildApiSecret!),
            Provider = provider
        };
    }

    /// <summary>Opens the shared test position (OpenSourceRef "manual:livetest-open" throughout this file, so
    /// every scenario's follow-up signal can RefSourceRef it) and asserts it actually landed Copied on the
    /// exchange before returning.</summary>
    private static async Task<SignalPosition> OpenTestPositionAsync(Fixture fixture)
    {
        await using var db = fixture.DbContextFactory.CreateDbContext();
        var position = new SignalPosition { SignalGroupId = fixture.Group.Id, OpenSourceRef = "manual:livetest-open", Symbol = SignalLiveTestConfig.Symbol, Side = SharedPositionSide.Long, Status = SignalPositionStatus.Open, OpenedAt = DateTime.UtcNow };
        db.SignalPositions.Add(position);
        await db.SaveChangesAsync();

        var openSignal = new Signal { SignalSourceId = fixture.Source.Id, SourceRef = "manual:livetest-open", Action = SignalAction.Open, Symbol = SignalLiveTestConfig.Symbol, Side = SharedPositionSide.Long };
        await fixture.Executor.HandleOpenAsync(fixture.Link.Id, position.Id, openSignal, CancellationToken.None);

        var openedTrade = await PollForTradeAsync(fixture.DbContextFactory, fixture.Link.Id, t => t.Status is SignalTradeStatus.Copied or SignalTradeStatus.Rejected or SignalTradeStatus.Error,
            ActionTimeout, "Timed out waiting for the Open signal to reach a terminal SignalTrade status.");
        Assert.That(openedTrade.Status, Is.EqualTo(SignalTradeStatus.Copied), $"Open was not executed: Status={openedTrade.Status}, RejectReasonCode={openedTrade.RejectReasonCode}");
        TestContext.Progress.WriteLine($"[SignalLive] Opened {openedTrade.ChildQty} {SignalLiveTestConfig.Symbol} @ {openedTrade.ChildEntryPrice}.");

        await PollUntilAsync(() => GetOpenPositionAsync(fixture.CheckClient), p => p != null,
            ActionTimeout, PollInterval, "Timed out waiting for the opened position to appear on the exchange.");

        return position;
    }

    private static async Task CloseTestPositionAsync(Fixture fixture, SignalPosition position)
    {
        var closeSignal = new Signal { SignalSourceId = fixture.Source.Id, SourceRef = "manual:livetest-close", RefSourceRef = "manual:livetest-open", Action = SignalAction.Close };
        await fixture.Executor.HandleCloseAsync(fixture.Link.Id, position.Id, closeSignal, CancellationToken.None);

        var closedTrade = await PollForTradeAsync(fixture.DbContextFactory, fixture.Link.Id, t => t.Status == SignalTradeStatus.Closed,
            ActionTimeout, "Timed out waiting for the Close signal to close the SignalTrade.");
        Assert.That(closedTrade.Status, Is.EqualTo(SignalTradeStatus.Closed));
        TestContext.Progress.WriteLine($"[SignalLive] Closed at {closedTrade.ChildExitPrice}, RealizedPnl={closedTrade.RealizedPnl}.");

        await PollUntilAsync(() => GetOpenPositionAsync(fixture.CheckClient), p => p == null,
            ActionTimeout, PollInterval, "Timed out waiting for the position to actually close on the exchange.");
    }

    [Test]
    public async Task ManualOpenThenClose_PlacesAndClosesARealTestnetPosition()
    {
        if (!SignalLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {SignalLiveTestConfig.ChildApiKeyEnv}/{SignalLiveTestConfig.ChildApiSecretEnv} to run this test.");

        await using var fixture = await CreateFixtureAsync();
        var preExisting = await GetOpenPositionAsync(fixture.CheckClient);
        if (preExisting != null)
            Assert.Inconclusive($"{SignalLiveTestConfig.Symbol} already has an open position on the Child account - close it manually first.");

        var positionOpened = false;
        try
        {
            var position = await OpenTestPositionAsync(fixture);
            positionOpened = true;

            var childPosition = await GetOpenPositionAsync(fixture.CheckClient);
            Assert.That(childPosition!.PositionSize, Is.GreaterThan(0m));

            await CloseTestPositionAsync(fixture, position);
            positionOpened = false;
        }
        finally
        {
            if (positionOpened)
                await TryCloseLeftoverPositionAsync(fixture.CheckClient);
        }
    }

    [Test]
    public async Task ManualPartialClose_ReducesTheRealTestnetPosition()
    {
        if (!SignalLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {SignalLiveTestConfig.ChildApiKeyEnv}/{SignalLiveTestConfig.ChildApiSecretEnv} to run this test.");

        await using var fixture = await CreateFixtureAsync();
        var preExisting = await GetOpenPositionAsync(fixture.CheckClient);
        if (preExisting != null)
            Assert.Inconclusive($"{SignalLiveTestConfig.Symbol} already has an open position on the Child account - close it manually first.");

        var positionOpened = false;
        try
        {
            var position = await OpenTestPositionAsync(fixture);
            positionOpened = true;

            var beforeQty = (await GetOpenPositionAsync(fixture.CheckClient))!.PositionSize;

            var partialCloseSignal = new Signal { SignalSourceId = fixture.Source.Id, SourceRef = "manual:livetest-partial", RefSourceRef = "manual:livetest-open", Action = SignalAction.PartialClose, QtySpec = new QtySpec(QtySpecMode.Percent, 50m) };
            await fixture.Executor.HandlePartialCloseAsync(fixture.Link.Id, position.Id, partialCloseSignal, CancellationToken.None);

            var partiallyClosedTrade = await PollForTradeAsync(fixture.DbContextFactory, fixture.Link.Id, t => t.ExitAttemptCount > 0,
                ActionTimeout, "Timed out waiting for the PartialClose signal to reduce the SignalTrade.");
            Assert.That(partiallyClosedTrade.Status, Is.EqualTo(SignalTradeStatus.Copied), "a 50% PartialClose must leave the trade open, not fully close it");
            TestContext.Progress.WriteLine($"[SignalLive] PartialClosed - remaining ChildQty={partiallyClosedTrade.ChildQty}.");

            await PollUntilAsync(() => GetOpenPositionAsync(fixture.CheckClient), p => p != null && p.PositionSize < beforeQty,
                ActionTimeout, PollInterval, "Timed out waiting for the reduced position size to appear on the exchange.");

            var position2 = position;
            await CloseTestPositionAsync(fixture, position2);
            positionOpened = false;
        }
        finally
        {
            if (positionOpened)
                await TryCloseLeftoverPositionAsync(fixture.CheckClient);
        }
    }

    [Test]
    public async Task ManualModifyTpSl_SetsRealTpSlOnTheTestnetPosition()
    {
        if (!SignalLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {SignalLiveTestConfig.ChildApiKeyEnv}/{SignalLiveTestConfig.ChildApiSecretEnv} to run this test.");

        await using var fixture = await CreateFixtureAsync();
        var preExisting = await GetOpenPositionAsync(fixture.CheckClient);
        if (preExisting != null)
            Assert.Inconclusive($"{SignalLiveTestConfig.Symbol} already has an open position on the Child account - close it manually first.");

        var positionOpened = false;
        try
        {
            var position = await OpenTestPositionAsync(fixture);
            positionOpened = true;

            var entryPrice = (await GetOpenPositionAsync(fixture.CheckClient))!.AverageOpenPrice!.Value;
            var tpPrice = Math.Round(entryPrice * 1.05m, 2);
            var slPrice = Math.Round(entryPrice * 0.95m, 2);

            var modifySignal = new Signal { SignalSourceId = fixture.Source.Id, SourceRef = "manual:livetest-modify", RefSourceRef = "manual:livetest-open", Action = SignalAction.ModifyTpSl, TpPrice = tpPrice, SlPrice = slPrice };
            await fixture.Executor.HandleModifyTpSlAsync(fixture.Link.Id, position.Id, modifySignal, CancellationToken.None);

            var modifiedTrade = await PollForTradeAsync(fixture.DbContextFactory, fixture.Link.Id, t => t.TpPrice != null || t.SlPrice != null,
                ActionTimeout, "Timed out waiting for the ModifyTpSl signal to be applied to the SignalTrade.");
            TestContext.Progress.WriteLine($"[SignalLive] ModifyTpSl applied - TpPrice={modifiedTrade.TpPrice}, SlPrice={modifiedTrade.SlPrice}.");

            var childPosition = await PollUntilAsync(() => GetOpenPositionAsync(fixture.CheckClient), p => p?.TakeProfitPrice is > 0 || p?.StopLossPrice is > 0,
                ActionTimeout, PollInterval, "Timed out waiting for the TP/SL to appear on the exchange position.");
            Assert.That(childPosition!.TakeProfitPrice is > 0 || childPosition.StopLossPrice is > 0, Is.True, "expected at least one of TP/SL to be set on the real position");

            await CloseTestPositionAsync(fixture, position);
            positionOpened = false;
        }
        finally
        {
            if (positionOpened)
                await TryCloseLeftoverPositionAsync(fixture.CheckClient);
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
        var result = await client.GetPositionsAsync(SignalLiveTestConfig.Exchange, new GetPositionsRequest(Symbol));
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
            var result = await client.PlaceFuturesOrderAsync(SignalLiveTestConfig.Exchange,
                new PlaceFuturesOrderRequest(Symbol, side, SharedOrderType.Market, SharedQuantity.Base(qty), reduceOnly: true));

            TestContext.Progress.WriteLine(result.Success
                ? $"[Cleanup] Closed leftover position ({qty} {SignalLiveTestConfig.BaseAsset})."
                : $"[Cleanup] FAILED to close leftover position ({qty} {SignalLiveTestConfig.BaseAsset}): {result.Error?.Message}. Close it manually.");
        }
        catch (Exception ex)
        {
            TestContext.Progress.WriteLine($"[Cleanup] Exception while trying to close leftover position: {ex.Message}. Close it manually.");
        }
    }

    private static ExchangeRestClient CreateRestClient(string apiKey, string apiSecret)
    {
        var client = new ExchangeRestClient(o => o.ApiEnvironments = new Dictionary<string, string?> { { SignalLiveTestConfig.Exchange, SignalLiveTestConfig.ExchangeEnvironment } });
        client.SetApiCredentials(SignalLiveTestConfig.Exchange, apiKey, apiSecret);
        return client;
    }
}

/// <summary>Minimal IDbContextFactory&lt;TrackerContext&gt;, disposable so the test can `await using` it -
/// mirrors TestUtilities.TestDbContextFactory (not referenced here to avoid pulling the whole Server.Tests
/// project in as a dependency for one live test project).</summary>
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
