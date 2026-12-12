using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Email;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Services;
using CryptoManager.Net.Signals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Diagnostics;
using System.Threading.Channels;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>End-to-end coverage for SignalEngineService (ST-4): a real Channel&lt;Signal&gt; through the
    /// full group-worker/correlation/link-fan-out pipeline, mirroring CopyEngineServiceTests' fixture shape
    /// (DI-built ServiceProvider + real ChannelSignalProcessInput, verified via polling on DB state).</summary>
    public class SignalEngineServiceTests
    {
        private sealed class Fixture : IDisposable
        {
            public SignalEngineService Service { get; }
            public FakeExchangeState ExchangeState { get; }
            public TestDbContextFactory DbContextFactory { get; }
            public IServiceHeartbeatTracker HeartbeatTracker { get; } = new ServiceHeartbeatTracker();

            private readonly ServiceProvider _provider;
            private readonly Channel<PublishItem<Signal>> _channel;

            public Fixture(string? dbName = null, FakeExchangeState? exchangeState = null, Dictionary<string, string?>? configOverrides = null)
            {
                dbName ??= Guid.NewGuid().ToString();
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddDbContext<TrackerContext>(o => o.UseInMemoryDatabase(dbName));
                services.AddScoped<ISignalJournal, SignalJournal>();
                services.AddScoped<IAccountResolver, AccountResolver>();
                services.AddSingleton<VolumeCalculator>();
                services.AddSingleton<IEmailSender, NoOpEmailSender>();
                services.AddSingleton<ITelegramNotifier, NoOpTelegramNotifier>();
                services.AddScoped<PositionCloseNotifier>();
                services.AddScoped<SignalTradeExecutor>();

                // TG-6: OrderType.Market (the default) now always sources its reference price from
                // GetLastPriceAsync, never from signal.EntryPrice - matches OpenSignal()'s own 50000m default.
                ExchangeState = exchangeState ?? new FakeExchangeState { LastPrice = 50000m };
                services.AddSingleton<IChildTradingClientFactory>(new FakeChildTradingClientFactory(ExchangeState));

                var configuration = new ConfigurationBuilder().AddInMemoryCollection(configOverrides ?? new Dictionary<string, string?>()).Build();
                services.AddSingleton<IConfiguration>(configuration);

                _provider = services.BuildServiceProvider();

                DbContextFactory = new TestDbContextFactory(dbName);
                _channel = Channel.CreateUnbounded<PublishItem<Signal>>();
                var processInput = new ChannelSignalProcessInput(_channel.Reader, NullLogger<ChannelSignalProcessInput>.Instance);

                Service = new SignalEngineService(
                    NullLogger<SignalEngineService>.Instance,
                    configuration,
                    DbContextFactory,
                    processInput,
                    _provider.GetRequiredService<IServiceScopeFactory>(),
                    HeartbeatTracker);
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public Task PublishAsync(Signal signal) => _channel.Writer.WriteAsync(new PublishItem<Signal>(signal.Symbol) { Data = [signal] }).AsTask();

            public void Dispose() => _provider.Dispose();
        }

        private static async Task WaitForAsync(Func<Task<bool>> condition, int timeoutMs = 5000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (await condition())
                    return;
                await Task.Delay(25);
            }
            Assert.Fail("Condition not met within timeout");
        }

        private static async Task<(int SourceId, int GroupId, int LinkId)> SeedGroupWithOneLinkAsync(TrackerContext db, decimal sizingValue = 1000m, SignalGroupPositionMode positionMode = SignalGroupPositionMode.Hedge)
        {
            var user = new User { Email = "trader@test.com", Password = "hash", EmailConfirmed = true, CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var source = new SignalSource { UserId = user.Id, SourceType = SignalSourceType.Manual, Label = "S1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow };
            db.SignalSources.Add(source);
            var child = new UserApiKey { UserId = user.Id, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.Add(child);
            await db.SaveChangesAsync();

            var group = new SignalGroup { UserId = user.Id, Name = "G", Status = SignalGroupStatus.Active, PositionMode = positionMode, SignalSourceId = source.Id, CreatedAt = DateTime.UtcNow };
            db.SignalGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new SignalLink { SignalGroupId = group.Id, ChildApiKeyId = child.Id, Enabled = true, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = sizingValue };
            db.SignalLinks.Add(link);
            await db.SaveChangesAsync();

            return (source.Id, group.Id, link.Id);
        }

        private static async Task<(int SourceId, int GroupId, int Link1Id, int Link2Id)> SeedGroupWithTwoLinksAsync(TrackerContext db, decimal sizingValue = 1000m)
        {
            var user = new User { Email = "trader@test.com", Password = "hash", EmailConfirmed = true, CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var source = new SignalSource { UserId = user.Id, SourceType = SignalSourceType.Manual, Label = "S1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow };
            db.SignalSources.Add(source);
            var child1 = new UserApiKey { UserId = user.Id, Name = "Child1", Exchange = "Bybit", Key = "c1k", Secret = "c1s" };
            var child2 = new UserApiKey { UserId = user.Id, Name = "Child2", Exchange = "Bybit", Key = "c2k", Secret = "c2s" };
            db.UserApiKeys.AddRange(child1, child2);
            await db.SaveChangesAsync();

            var group = new SignalGroup { UserId = user.Id, Name = "G", Status = SignalGroupStatus.Active, SignalSourceId = source.Id, CreatedAt = DateTime.UtcNow };
            db.SignalGroups.Add(group);
            await db.SaveChangesAsync();

            var link1 = new SignalLink { SignalGroupId = group.Id, ChildApiKeyId = child1.Id, Enabled = true, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = sizingValue };
            var link2 = new SignalLink { SignalGroupId = group.Id, ChildApiKeyId = child2.Id, Enabled = true, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = sizingValue };
            db.SignalLinks.AddRange(link1, link2);
            await db.SaveChangesAsync();

            return (source.Id, group.Id, link1.Id, link2.Id);
        }

        private static Signal OpenSignal(int sourceId, string sourceRef, string symbol = "BTCUSDT", SharedPositionSide side = SharedPositionSide.Long, decimal entryPrice = 50000m)
            => new() { SignalSourceId = sourceId, SourceRef = sourceRef, Action = SignalAction.Open, Symbol = symbol, Side = side, EntryPrice = entryPrice };

        private static Signal CloseSignal(int sourceId, string sourceRef, string? refSourceRef = null, string? symbol = null, SharedPositionSide? side = null)
            => new() { SignalSourceId = sourceId, SourceRef = sourceRef, RefSourceRef = refSourceRef, Action = SignalAction.Close, Symbol = symbol, Side = side };

        [Test]
        public async Task Open_SingleLink_CreatesPositionAndCopiesTrade()
        {
            using var fixture = new Fixture();
            int sourceId, groupId, linkId;
            using (var db = fixture.CreateDbContext())
                (sourceId, groupId, linkId) = await SeedGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.001m, 5m, 0.001m, 3, 0.01m, 2));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(OpenSignal(sourceId, "open-1"));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalTrades.CountAsync(x => x.SignalLinkId == linkId && x.Status == SignalTradeStatus.Copied) == 1;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.SignalPositions.CountAsync(x => x.SignalGroupId == groupId && x.Status == SignalPositionStatus.Open), Is.EqualTo(1));
            var trade = await verifyDb.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId);
            Assert.That(trade.ChildQty, Is.EqualTo(0.02m)); // 1000 / 50000
        }

        [Test]
        public async Task Open_TwoLinksInSameGroup_BothCopied()
        {
            using var fixture = new Fixture();
            int sourceId, groupId, link1Id, link2Id;
            using (var db = fixture.CreateDbContext())
                (sourceId, groupId, link1Id, link2Id) = await SeedGroupWithTwoLinksAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.001m, 5m, 0.001m, 3, 0.01m, 2));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(OpenSignal(sourceId, "open-1"));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalTrades.CountAsync(x => x.Status == SignalTradeStatus.Copied) == 2;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            // Exactly one SignalPosition even though it fanned out to two links - resolved once, group-level.
            Assert.That(await verifyDb.SignalPositions.CountAsync(x => x.SignalGroupId == groupId), Is.EqualTo(1));
            Assert.That(await verifyDb.SignalTrades.CountAsync(x => x.SignalLinkId == link1Id), Is.EqualTo(1));
            Assert.That(await verifyDb.SignalTrades.CountAsync(x => x.SignalLinkId == link2Id), Is.EqualTo(1));
        }

        [Test]
        public async Task OpenThenClose_ViaRefSourceRef_ClosesTradeAndPosition()
        {
            using var fixture = new Fixture();
            int sourceId, groupId, linkId;
            using (var db = fixture.CreateDbContext())
                (sourceId, groupId, linkId) = await SeedGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.001m, 5m, 0.001m, 3, 0.01m, 2));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(OpenSignal(sourceId, "open-1"));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalTrades.CountAsync(x => x.SignalLinkId == linkId && x.Status == SignalTradeStatus.Copied) == 1;
            });

            fixture.ExchangeState.LastPrice = 55000m; // exit reference price - a Long should profit
            await fixture.PublishAsync(CloseSignal(sourceId, "close-1", refSourceRef: "open-1"));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalTrades.CountAsync(x => x.SignalLinkId == linkId && x.Status == SignalTradeStatus.Closed) == 1;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            var position = await verifyDb.SignalPositions.SingleAsync(x => x.SignalGroupId == groupId);
            Assert.That(position.Status, Is.EqualTo(SignalPositionStatus.Closed));
            var trade = await verifyDb.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId);
            Assert.That(trade.RealizedPnl, Is.GreaterThan(0m));
        }

        [Test]
        public async Task OpenThenClose_OneWayModeNoRefSourceRefNoSide_ClosesTradeAndPosition()
        {
            // Real-world case this feature exists for: a Telegram channel whose Close messages ("Ich
            // SCHLIESSE Bitcoin") never state Long/Short and never reply - only works end-to-end when the
            // group is configured OneWay, since Hedge would leave this stuck at NoMatch forever (see
            // SignalCorrelatorTests' own coverage of the pure matching rule).
            using var fixture = new Fixture();
            int sourceId, groupId, linkId;
            using (var db = fixture.CreateDbContext())
                (sourceId, groupId, linkId) = await SeedGroupWithOneLinkAsync(db, positionMode: SignalGroupPositionMode.OneWay);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.001m, 5m, 0.001m, 3, 0.01m, 2));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(OpenSignal(sourceId, "open-1"));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalTrades.CountAsync(x => x.SignalLinkId == linkId && x.Status == SignalTradeStatus.Copied) == 1;
            });

            fixture.ExchangeState.LastPrice = 55000m;
            await fixture.PublishAsync(CloseSignal(sourceId, "close-1", symbol: "BTCUSDT")); // no refSourceRef, no side

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalTrades.CountAsync(x => x.SignalLinkId == linkId && x.Status == SignalTradeStatus.Closed) == 1;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            var position = await verifyDb.SignalPositions.SingleAsync(x => x.SignalGroupId == groupId);
            Assert.That(position.Status, Is.EqualTo(SignalPositionStatus.Closed));
        }

        [Test]
        public async Task Close_AmbiguousFallback_NeitherPositionTouchedNorAnyTradeClosed()
        {
            // Two independent Open signals for the same (symbol, side) in one group - a Close with no
            // RefSourceRef must never guess which one it means (ST-4 plan's Design-Entscheidung #2).
            using var fixture = new Fixture();
            int sourceId, groupId, linkId;
            using (var db = fixture.CreateDbContext())
                (sourceId, groupId, linkId) = await SeedGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.001m, 5m, 0.001m, 3, 0.01m, 2));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(OpenSignal(sourceId, "open-1"));
            await fixture.PublishAsync(OpenSignal(sourceId, "open-2"));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalTrades.CountAsync(x => x.SignalLinkId == linkId && x.Status == SignalTradeStatus.Copied) == 2;
            });

            await fixture.PublishAsync(CloseSignal(sourceId, "close-1", refSourceRef: null, symbol: "BTCUSDT", side: SharedPositionSide.Long));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalJournalEntries.CountAsync(x => x.SignalGroupId == groupId && x.EventType == SignalJournalEventType.CorrelationAmbiguous) == 1;
            });

            // Give a possible (wrongly-executed) close time to happen before asserting it didn't.
            await Task.Delay(200);

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.SignalPositions.CountAsync(x => x.SignalGroupId == groupId && x.Status == SignalPositionStatus.Open), Is.EqualTo(2), "neither candidate position may be auto-closed");
            Assert.That(await verifyDb.SignalTrades.CountAsync(x => x.SignalLinkId == linkId && x.Status == SignalTradeStatus.Closed), Is.EqualTo(0));
            Assert.That(await verifyDb.SignalCorrelationPendingApprovals.CountAsync(), Is.EqualTo(0), "no enabled link requires approval - stays the plain journal-only path (TG-4)");
        }

        [Test]
        public async Task OpenThenClose_RefSourceRefWithNoSymbolInText_InheritsSymbolAndStillCloses()
        {
            // TG-4 Symbol-Erbschaft, exercised end-to-end: a bare reply-style Close (RefSourceRef only, no
            // Symbol/Side of its own - mirrors a Telegram "Close" reply with no details in the text) must
            // still resolve unambiguously via RefSourceRef and close the trade, exactly like a fully-detailed
            // Close would.
            using var fixture = new Fixture();
            int sourceId, groupId, linkId;
            using (var db = fixture.CreateDbContext())
                (sourceId, groupId, linkId) = await SeedGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.001m, 5m, 0.001m, 3, 0.01m, 2));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(OpenSignal(sourceId, "open-1"));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalTrades.CountAsync(x => x.SignalLinkId == linkId && x.Status == SignalTradeStatus.Copied) == 1;
            });

            await fixture.PublishAsync(CloseSignal(sourceId, "close-1", refSourceRef: "open-1", symbol: null, side: null));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalTrades.CountAsync(x => x.SignalLinkId == linkId && x.Status == SignalTradeStatus.Closed) == 1;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            var position = await verifyDb.SignalPositions.SingleAsync(x => x.SignalGroupId == groupId);
            Assert.That(position.Status, Is.EqualTo(SignalPositionStatus.Closed));
        }

        [Test]
        public async Task Close_AmbiguousWithApprovalRequiredLink_CreatesPendingApprovalAndNeverExecutes()
        {
            using var fixture = new Fixture();
            int sourceId, groupId, linkId;
            using (var db = fixture.CreateDbContext())
            {
                (sourceId, groupId, linkId) = await SeedGroupWithOneLinkAsync(db);
                var link = await db.SignalLinks.SingleAsync(x => x.Id == linkId);
                link.ApprovalRequired = true;
                await db.SaveChangesAsync();
            }

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            // Opens still create their SignalPosition rows regardless of ApprovalRequired (that gate only
            // defers per-link trade COPYING, not group-level position bookkeeping - see
            // SignalEngineService.ProcessSignalAsync's NewPosition branch running before any link fan-out).
            await fixture.PublishAsync(OpenSignal(sourceId, "open-1"));
            await fixture.PublishAsync(OpenSignal(sourceId, "open-2"));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalPositions.CountAsync(x => x.SignalGroupId == groupId && x.Status == SignalPositionStatus.Open) == 2;
            });

            await fixture.PublishAsync(CloseSignal(sourceId, "close-1", refSourceRef: null, symbol: "BTCUSDT", side: SharedPositionSide.Long));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.SignalCorrelationPendingApprovals.CountAsync(x => x.SignalGroupId == groupId) == 1;
            });

            // Give a possible (wrongly-executed) close time to happen before asserting it didn't.
            await Task.Delay(200);

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.SignalPositions.CountAsync(x => x.SignalGroupId == groupId && x.Status == SignalPositionStatus.Open), Is.EqualTo(2), "neither candidate may be auto-closed while awaiting a human's pick");
            var pending = await verifyDb.SignalCorrelationPendingApprovals.SingleAsync(x => x.SignalGroupId == groupId);
            Assert.That(pending.Answer, Is.EqualTo(SignalCorrelationPendingApprovalAnswer.Pending));
            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(x => x.SignalGroupId == groupId && x.EventType == SignalJournalEventType.CorrelationApprovalPending), Is.EqualTo(1));
            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(x => x.SignalGroupId == groupId && x.EventType == SignalJournalEventType.CorrelationAmbiguous), Is.EqualTo(0), "the plain-journal-only path must not ALSO fire when deferred to approval");
        }

        [Test]
        public async Task ExecuteAsync_RecordsAHeartbeatViaTheIndependentHeartbeatLoop()
        {
            using var fixture = new Fixture();
            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await Task.Delay(TimeSpan.FromMilliseconds(200));
            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            Assert.That(fixture.HeartbeatTracker.GetHeartbeats(), Contains.Key(ServiceHeartbeatNames.SignalEngine));
        }
    }
}
