using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Diagnostics;
using System.Threading.Channels;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class PositionReconciliationServiceTests
    {
        /// <summary>Mirrors EquityGuardServiceTests' own nested fake - records every send so a test can
        /// assert on (Message, ChatId, TopicId) without a real HTTP call.</summary>
        private sealed class FakeTelegramNotifier : ITelegramNotifier
        {
            public List<(string Message, string ChatId, string? TopicId)> Sent { get; } = new();

            public Task NotifyAsync(string message, CancellationToken ct = default) => Task.CompletedTask;

            public Task NotifyAsync(string message, string chatId, CancellationToken ct = default)
            {
                Sent.Add((message, chatId, null));
                return Task.CompletedTask;
            }

            public Task NotifyAsync(string message, string chatId, string? topicId, CancellationToken ct = default)
            {
                Sent.Add((message, chatId, topicId));
                return Task.CompletedTask;
            }

            public Task<(bool Success, string? Error)> SendTestMessageAsync(string chatId, CancellationToken ct = default) => Task.FromResult<(bool, string?)>((true, null));

            public Task NotifyLinkAsync(string text, string url, string chatId, CancellationToken ct = default)
            {
                Sent.Add(($"{text} {url}", chatId, null));
                return Task.CompletedTask;
            }

            public Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default) => Task.CompletedTask;
        }

        private sealed class Fixture : IDisposable
        {
            public PositionReconciliationService Service { get; }
            public FakeExchangeState ExchangeState { get; }
            public TestDbContextFactory DbContextFactory { get; }
            public Channel<PublishItem<MasterEvent>> Channel { get; }
            public IServiceHeartbeatTracker HeartbeatTracker { get; } = new ServiceHeartbeatTracker();
            public FakeTelegramNotifier TelegramNotifier { get; } = new();

            public Fixture(int? reconciliationIntervalSeconds = null)
            {
                var dbName = Guid.NewGuid().ToString();
                DbContextFactory = new TestDbContextFactory(dbName);
                ExchangeState = new FakeExchangeState();
                Channel = System.Threading.Channels.Channel.CreateUnbounded<PublishItem<MasterEvent>>();
                var publishOutput = new ChannelMasterEventPublishOutput(Channel.Writer);

                var configValues = new Dictionary<string, string?>();
                if (reconciliationIntervalSeconds != null)
                    configValues["Copytrading:ReconciliationIntervalSeconds"] = reconciliationIntervalSeconds.Value.ToString();
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(configValues).Build();

                Service = new PositionReconciliationService(
                    NullLogger<PositionReconciliationService>.Instance,
                    configuration,
                    DbContextFactory,
                    new FakeChildTradingClientFactory(ExchangeState),
                    publishOutput,
                    TelegramNotifier,
                    HeartbeatTracker,
                    new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance));
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public void Dispose() { }
        }

        private static async Task<(int GroupId, int LinkId, int MasterAccountId)> SeedGroupWithLinkAsync(
            TrackerContext db, bool linkEnabled = true, CopyGroupStatus groupStatus = CopyGroupStatus.Active, TradingMode mode = TradingMode.PerpetualLinear,
            CopyLinkRecoveryMode recoveryMode = CopyLinkRecoveryMode.Manual, decimal factor = 1.0m)
        {
            // A real Users row keyed Id=1, matching every UserId=1 literal used below - needed since
            // ReconcileAllAsync now .Include()s CopyGroup.User for the orphan safety net's Telegram alert
            // (group.User would otherwise be null and throw). NotifyAlertTelegram defaults true on the model
            // itself; TelegramChatId is set here so alert-sending tests don't need their own setup.
            if (!await db.Users.AnyAsync(x => x.Id == 1))
            {
                db.Users.Add(new User { Id = 1, Email = "test@test.com", TelegramChatId = "tg-chat-1" });
                await db.SaveChangesAsync();
            }

            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = mode, Status = groupStatus, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = factor, Enabled = linkEnabled, OutOfSyncRecoveryMode = recoveryMode };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, master.Id);
        }

        private static CopyTrade OpenTrade(int linkId, string symbol, string masterOrderId, string baseAsset = "BTC", string quoteAsset = "USDT")
            => new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = masterOrderId,
                Symbol = symbol,
                BaseAsset = baseAsset,
                QuoteAsset = quoteAsset,
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                MasterEntryPrice = 100m,
                ChildQty = 1m,
                ChildEntryPrice = 100m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            };

        private static SharedPosition Position(string baseAsset, string quoteAsset, decimal size, SharedPositionSide side, decimal? averageOpenPrice = null, decimal? tp = null, decimal? sl = null)
            => new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset), $"{baseAsset}{quoteAsset}", size, DateTime.UtcNow) { PositionSide = side, AverageOpenPrice = averageOpenPrice, TakeProfitPrice = tp, StopLossPrice = sl };

        private static CopyTrade PendingEntryOrderTrade(int linkId, string masterOrderId, string childOrderId, decimal masterEntryPrice, decimal masterQty)
            => new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = masterOrderId,
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = masterQty,
                MasterEntryPrice = masterEntryPrice,
                ChildQty = masterQty,
                ChildEntryOrderId = childOrderId,
                Status = CopyTradeStatus.Pending,
                CreatedAt = DateTime.UtcNow
            };

        [Test]
        public async Task ReconcileAllAsync_ChildOpenButMasterFlat_DoesNotAutoCloseLeavesOpenForManualReview()
        {
            // Reversed product decision (was: auto-close via a synthesized ExitFilled): a real incident
            // showed this firing incorrectly right after a server restart, closing a Child position that
            // should have stayed open pending manual review. "Master appears empty" turned out to be a
            // signal that was wrong more than once this session (see IMPROVEMENTS.md - the account-mixup
            // and empty-BaseAsset bugs), so acting on it unilaterally/irreversibly is exactly the wrong
            // failure mode now. The live positions dashboard shows this row directly (Master empty, Child
            // populated, Copy disabled, only Close enabled) from the same REST reads - no DB/event action here.
            using var fixture = new Fixture();
            int groupId, linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (groupId, linkId, _) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }
            // No position seeded on the "exchange" for the Master at all - fully flat. Child genuinely
            // still holds its real position (unlike a stale/already-flat row - see the cleanup test below).
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Copied));
        }

        [Test]
        public async Task ReconcileAllAsync_LiquidationOrAdlWithNoOrderFillOrPositionUpdateAtAll_NoLongerAutoCloses()
        {
            // Prompt 2.2, bullet 3 originally modeled a liquidation/ADL close here and asserted an automatic
            // close - reversed (see the test above): even this case now only surfaces on the dashboard for
            // manual confirmation, never acts unilaterally.
            using var fixture = new Fixture();
            int groupId, linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (groupId, linkId, _) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }
            // Master account's position snapshot for BTCUSDT is simply absent - no zero-size entry, nothing.
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Copied));
        }

        [Test]
        public async Task ReconcileAllAsync_BothMasterAndChildGenuinelyFlat_MarksStaleCopyTradeClosedWithoutPublishing()
        {
            // Distinct from the two tests above: here the Child's REAL exchange position is also already
            // gone (e.g. closed via the dashboard's Close button, or independently) - nothing left on either
            // side to close, so this is pure DB bookkeeping cleanup (no order placement, no event needed).
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }
            // Master flat (nothing seeded) AND Child flat (nothing seeded either) - genuinely nothing open.

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Closed));
        }

        [Test]
        public async Task ReconcileAllAsync_ChildOpenAndMasterStillLong_NoEventPublished()
        {
            using var fixture = new Fixture();
            int masterAccountId;
            using (var db = fixture.CreateDbContext())
            {
                int linkId;
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_MasterHasOnlyShortForSymbol_ChildLongCopyStillTreatedAsFlat_NoAutoClose()
        {
            // v1 copytrading only ever opens Long child positions (see CopyTradeExecutor.HandleEntryFilledAsync) -
            // a Master Short on the same symbol must not mask a closed Long from reconciliation's perspective
            // (still correctly treated as "Master doesn't hold the Long") - but per the reversed decision
            // above, this no longer auto-closes either; it's left open for manual review same as the rest.
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 2m, SharedPositionSide.Short));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Copied));
        }

        [Test]
        public async Task ReconcileAllAsync_DisabledLink_NoEventPublished()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
            {
                var (_, linkId, _) = await SeedGroupWithLinkAsync(db, linkEnabled: false);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_PausedGroup_NoEventPublished()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
            {
                var (_, linkId, _) = await SeedGroupWithLinkAsync(db, groupStatus: CopyGroupStatus.Paused);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_SpotGroup_NeverConsidered()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
            {
                var (_, linkId, _) = await SeedGroupWithLinkAsync(db, mode: TradingMode.Spot);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_ChildManuallyClosedBetweenSweeps_NextSweepMarksRowClosed()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }
            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long);
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            using (var db1 = fixture.CreateDbContext())
                Assert.That((await db1.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).Status, Is.EqualTo(CopyTradeStatus.Copied)); // still genuinely open - left alone

            // Simulate the user manually closing it via the dashboard's Close button (or independently) -
            // the real exchange position is gone, but the DB row hasn't been told yet.
            fixture.ExchangeState.PositionsFor(childAccountId).Remove(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False); // pure DB cleanup, never publishes an event
            using var db2 = fixture.CreateDbContext();
            Assert.That((await db2.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).Status, Is.EqualTo(CopyTradeStatus.Closed));
        }

        // --- Orphaned-position safety net (Master flat, Child still genuinely open) ---

        private static async Task<(int LinkId, int ChildAccountId)> SeedOrphanScenarioAsync(TrackerContext db)
        {
            var (_, linkId, _) = await SeedGroupWithLinkAsync(db);
            var childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
            db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
            await db.SaveChangesAsync();
            return (linkId, childAccountId);
        }

        [Test]
        public async Task ReconcileAllAsync_OrphanConfirmedThreeTimesAndProfitable_AutoClosesAndAlerts()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (linkId, childAccountId) = await SeedOrphanScenarioAsync(db);

            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 50000m);
            childPosition.UnrealizedPnl = 100m; // profitable
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);
            // Master is deliberately never seeded a position - stays flat every sweep.

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False, "must not act before the 3rd confirmation");

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True, "3rd confirmation, profitable - should publish a synthetic close");
            Assert.That(published!.Data!.First().Type, Is.EqualTo(MasterEventType.ExitFilled));
            Assert.That(published.Data.First().Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(published.Data.First().PositionSide, Is.EqualTo(SharedPositionSide.Long));

            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(1));
            Assert.That(fixture.TelegramNotifier.Sent[0].ChatId, Is.EqualTo("tg-chat-1"));

            using var verifyDb = fixture.CreateDbContext();
            var entries = await verifyDb.CopyJournalEntries.Where(x => x.CopyGroupId != 0).OrderBy(x => x.Timestamp).ToListAsync();
            Assert.That(entries.Select(x => x.EventType), Does.Contain(CopyJournalEventType.OrphanedPositionDetected));
            Assert.That(entries.Select(x => x.EventType), Does.Contain(CopyJournalEventType.OrphanedPositionAutoClosed));
        }

        [Test]
        public async Task ReconcileAllAsync_OrphanConfirmedLessThanThreeTimes_NoActionYet()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (linkId, childAccountId) = await SeedOrphanScenarioAsync(db);

            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 50000m);
            childPosition.UnrealizedPnl = 100m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
            Assert.That(fixture.TelegramNotifier.Sent, Is.Empty);
            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.CopyJournalEntries.AnyAsync(x => x.EventType == CopyJournalEventType.OrphanedPositionDetected), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_OrphanConfirmedThreeTimesButAtALoss_DoesNotCloseButAlertsOnce()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (linkId, childAccountId) = await SeedOrphanScenarioAsync(db);

            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 50000m);
            childPosition.UnrealizedPnl = -50m; // at a loss
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False, "never force-realizes a loss automatically");
            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(1), "still alerted once so the user knows manual review is needed");
            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.CopyJournalEntries.AnyAsync(x => x.EventType == CopyJournalEventType.OrphanedPositionDetected), Is.True);
            Assert.That(await verifyDb.CopyJournalEntries.AnyAsync(x => x.EventType == CopyJournalEventType.OrphanedPositionAutoClosed), Is.False);

            // A 4th sweep still at a loss must not alert again.
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ReconcileAllAsync_OrphanBecomesProfitableOnLaterSweep_ClosesThenWithoutRepeatAlert()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (linkId, childAccountId) = await SeedOrphanScenarioAsync(db);

            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 50000m);
            childPosition.UnrealizedPnl = -50m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // 3rd confirmation, at a loss - alerts once, doesn't close
            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(1));
            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);

            childPosition.UnrealizedPnl = 25m; // now turns profitable
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True, "should close the first sweep it becomes profitable");
            Assert.That(published!.Data!.First().Type, Is.EqualTo(MasterEventType.ExitFilled));
            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(1), "no second alert for the same case");
        }

        [Test]
        public async Task ReconcileAllAsync_SymbolPaused_NeverCountsOrAlerts()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (linkId, childAccountId) = await SeedOrphanScenarioAsync(db);
                db.CopyLinkSymbolBlocks.Add(new CopyLinkSymbolBlock { CopyLinkId = linkId, Symbol = "BTCUSDT", PositionSide = SharedPositionSide.Long, Mode = CopySymbolStopMode.Paused, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 50000m);
            childPosition.UnrealizedPnl = 100m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            for (var i = 0; i < 5; i++)
                await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
            Assert.That(fixture.TelegramNotifier.Sent, Is.Empty);
            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.CopyJournalEntries.AnyAsync(x => x.EventType == CopyJournalEventType.OrphanedPositionDetected), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_MasterPositionReappearsBeforeThreshold_ResetsCounter()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId, masterAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }

            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 50000m);
            childPosition.UnrealizedPnl = 100m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // 2 confirmations

            // Master reappears for one sweep - the divergence resolves, counter must reset.
            var masterPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 50000m);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(masterPosition);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            // Master goes flat again - if the counter had NOT reset, this plus the 2 earlier sweeps would
            // already total 3 and incorrectly auto-close on the very next sweep.
            fixture.ExchangeState.PositionsFor(masterAccountId).Remove(masterPosition);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False, "counter should have restarted from 0, only 2 fresh confirmations so far");
        }

        [Test]
        public async Task ExecuteAsync_RunsAnImmediateSweepBeforeWaitingOnTheTimer()
        {
            // Interval deliberately far longer than the test timeout - only the startup pass could produce
            // this. Uses the open-order safety net (EntryOrderMoved) as the event source for this scheduling
            // test, since the exit-divergence pass no longer publishes anything on its own (see the tests
            // above) - any other event source that a sweep can produce works equally well here.
            using var fixture = new Fixture(reconciliationIntervalSeconds: 3600);
            using (var db = fixture.CreateDbContext())
            {
                var (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(PendingEntryOrderTrade(linkId, "master-order-1", "child-order-1", masterEntryPrice: 50000m, masterQty: 1m));
                await db.SaveChangesAsync();
            }
            fixture.ExchangeState.Orders.Add(new FakeOrder { OrderId = "master-order-1", BaseAsset = "BTC", QuoteAsset = "USDT", Quantity = 1m, Price = 51000m, Type = SharedOrderType.Limit, Status = SharedOrderStatus.Open });

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && !fixture.Channel.Reader.TryPeek(out _))
                await Task.Delay(25);

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            Assert.That(published!.Data.Single().Type, Is.EqualTo(MasterEventType.EntryOrderMoved));
        }

        [Test]
        public async Task RequestReconciliation_WakesLoopBeforeTimerIntervalElapses()
        {
            using var fixture = new Fixture(reconciliationIntervalSeconds: 3600);
            int linkId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);
            await Task.Delay(200); // let the (no-op — nothing seeded yet) startup sweep complete and enter the wait

            using (var db = fixture.CreateDbContext())
            {
                db.CopyTrades.Add(PendingEntryOrderTrade(linkId, "master-order-1", "child-order-1", masterEntryPrice: 50000m, masterQty: 1m));
                await db.SaveChangesAsync();
            }
            fixture.ExchangeState.Orders.Add(new FakeOrder { OrderId = "master-order-1", BaseAsset = "BTC", QuoteAsset = "USDT", Quantity = 1m, Price = 51000m, Type = SharedOrderType.Limit, Status = SharedOrderStatus.Open });

            fixture.Service.RequestReconciliation();

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && !fixture.Channel.Reader.TryPeek(out _))
                await Task.Delay(25);

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            Assert.That(published!.Data.Single().Type, Is.EqualTo(MasterEventType.EntryOrderMoved));
        }

        // --- TP/SL safety net (Prompt 2.3, widened - see IMPROVEMENTS.md) ---
        //
        // Desired Child TP/SL is now derived every sweep straight from the Master's own LIVE position
        // (AverageOpenPrice + TakeProfitPrice/StopLossPrice), translated via the same ratio math
        // CopyTradeExecutor.HandleTpSlEventAsync uses, NOT read from CopyTrade.TpPrice/SlPrice - so these
        // tests seed the Master's position with real entry/TP/SL values instead of pre-setting
        // CopyTrade.TpPrice directly. OpenTrade's MasterEntryPrice/ChildEntryPrice both default to 100m,
        // so Master AverageOpenPrice=100 keeps the ratio translation an identity (desired Child price ==
        // Master's own price) - simplest to reason about without changing what's actually being exercised.

        private static async Task<(int GroupId, int LinkId, int MasterAccountId, int ChildAccountId)> SeedGroupWithLinkAndOpenPositionsAsync(TrackerContext db)
        {
            var (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
            var childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;

            db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
            await db.SaveChangesAsync();

            return (groupId, linkId, masterAccountId, childAccountId);
        }

        [Test]
        public async Task ReconcileAllAsync_DesiredTpMissingOnChild_SetsIt()
        {
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m, tp: 112m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long)); // no TP set yet

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            var childPosition = fixture.ExchangeState.PositionsFor(childAccountId).Single();
            Assert.That(childPosition.TakeProfitPrice, Is.EqualTo(112m));
        }

        [Test]
        public async Task ReconcileAllAsync_MasterTpNeverRecordedOnCopyTrade_StillDerivesAndSetsFromLiveMasterPosition()
        {
            // Regression for the confirmed live bug: a Master position observed with its TP/SL already set
            // on the very first poll after a fresh entry fires TpSet/SlSet before HandleEntryFilledAsync has
            // necessarily created the matching CopyTrade row yet (Order tracker and Position tracker
            // poll/push independently, no ordering guarantee) - HandleTpSlEventAsync then finds nothing open
            // to attach it to and silently no-ops, and since the event only fires once (deduped, no
            // timestamp in the key), CopyTrade.TpPrice/SlPrice stay permanently null. Confirmed live via
            // Trade 72/74 (SOLUSDT) - the Master genuinely had TP/SL set, but it was never copied and never
            // recovered. This must now self-heal from the Master's live position regardless.
            using var fixture = new Fixture();
            int masterAccountId, childAccountId, linkId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            using (var db = fixture.CreateDbContext())
            {
                var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
                Assert.That(trade.TpPrice, Is.Null, "sanity check: simulating the exact 'never recorded' state");
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m, tp: 112m, sl: 90m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            var childPosition = fixture.ExchangeState.PositionsFor(childAccountId).Single();
            Assert.That(childPosition.TakeProfitPrice, Is.EqualTo(112m));
            Assert.That(childPosition.StopLossPrice, Is.EqualTo(90m));

            using var verifyDb = fixture.CreateDbContext();
            var updatedTrade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(updatedTrade.TpPrice, Is.EqualTo(112m), "DB bookkeeping must also be repaired, not just the exchange side");
            Assert.That(updatedTrade.SlPrice, Is.EqualTo(90m));
        }

        [Test]
        public async Task ReconcileAllAsync_ChildTpDriftedFromDesired_CorrectsIt()
        {
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m, tp: 112m));
            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long);
            childPosition.TakeProfitPrice = 50000m; // stale/manually changed - well outside tolerance of desired 112
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.EqualTo(112m));
        }

        [Test]
        public async Task ReconcileAllAsync_ChildTpWithinTolerance_NotTouched()
        {
            // Absorbs exchange tick-size rounding of a submitted trigger price - a successful set shouldn't
            // immediately look like drift on the very next sweep.
            using var fixture = new Fixture();
            int masterAccountId, childAccountId, linkId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m, tp: 112m));
            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long);
            childPosition.TakeProfitPrice = 112.01m; // within the 0.1% tolerance
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(0)); // no correction attempted
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.EqualTo(112.01m));

            // DB bookkeeping is still kept truthful even though nothing needed correcting on the exchange.
            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.TpPrice, Is.EqualTo(112m));
        }

        [Test]
        public async Task ReconcileAllAsync_DesiredNullButChildStillHasTp_CancelsIt()
        {
            // Models a previously-failed CancelPositionTpSlAsync call in HandleTpSlEventAsync: the Master
            // itself has no TP set, but the exchange-side cancel on the Child never actually took effect -
            // only reconciliation retries it.
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m)); // no TP set on the Master
            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long);
            childPosition.TakeProfitPrice = 56000m; // still live on the exchange despite Master having cancelled it
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.CancelPositionTpSlCallCount, Is.EqualTo(1));
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.Null);
        }

        [Test]
        public async Task ReconcileAllAsync_SymbolBlocked_LeavesManuallySetTpUntouched()
        {
            // Regression guard for the live-found gap: this sweep (unlike CopyTradeExecutor.HandleTpSlEventAsync,
            // which already skips both SoftStop and Paused) had no CopyLinkSymbolBlock awareness at all - a
            // manually-set Child TP with no Master TP to match kept getting cancelled every sweep even with
            // the symbol Hardstopped/Paused, confirmed live on CoinTech03/Copy03 JTOUSDT.
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);
                db.CopyLinkSymbolBlocks.Add(new CopyLinkSymbolBlock { CopyLinkId = linkId, Symbol = "BTCUSDT", PositionSide = SharedPositionSide.Long, Mode = CopySymbolStopMode.Paused, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m)); // no TP set on the Master
            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long);
            childPosition.TakeProfitPrice = 56000m; // manually set by the user while the symbol is blocked
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.CancelPositionTpSlCallCount, Is.EqualTo(0));
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.EqualTo(56000m));
        }

        [Test]
        public async Task ReconcileAllAsync_CancelFails_DbKeepsReflectingTheStillLivePrice_NotErasedPrematurely()
        {
            // Regression for the bug reported live on LaptopMK (CoinTech02/Copy02): ReconcileOneSideAsync used
            // to write CopyTrade.TpPrice/SlPrice = desiredPrice (here: null, "should be cancelled")
            // UNCONDITIONALLY, before ever attempting/confirming the exchange-side cancel - so a failed
            // CancelPositionTpSlAsync call (network blip, exchange rejection) still left the DB showing "no
            // SL" while a real SL order remained live on the exchange. Deleting the link's DefaultSlPct made
            // the DB show no SL immediately, even though nothing was ever actually cancelled on Bybit.
            using var fixture = new Fixture();
            int masterAccountId, childAccountId, linkId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            // First sweep establishes a legitimate, confirmed baseline: Master and Child both show TP=112,
            // already in sync, so the DB is truthfully populated with the real live price.
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m, tp: 112m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, tp: 112m));
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using (var db = fixture.CreateDbContext())
                Assert.That((await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).TpPrice, Is.EqualTo(112m), "sanity check: baseline must be established first");

            // Now the Master cancels its TP (desired becomes null), but the exchange-side cancel on the Child fails.
            fixture.ExchangeState.PositionsFor(masterAccountId).Single().TakeProfitPrice = null;
            fixture.ExchangeState.NextCancelTpSlShouldFail = true;
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.CancelPositionTpSlCallCount, Is.EqualTo(1));
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.EqualTo(112m), "the failed cancel must not have touched the real, still-live exchange price");

            using (var verifyDb = fixture.CreateDbContext())
            {
                var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
                Assert.That(trade.TpPrice, Is.EqualTo(112m), "DB must keep reflecting the real, still-live price after a failed cancel - not the unconfirmed 'cancelled' state");
            }

            // A later sweep, once the exchange call actually succeeds, must still be able to complete the
            // cancel and finally update the DB - proving this is a deferred confirmation, not a permanent stall.
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.Null);
            using var finalDb = fixture.CreateDbContext();
            Assert.That((await finalDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).TpPrice, Is.Null);
        }

        [Test]
        public async Task ReconcileAllAsync_SetFails_DbDoesNotShowTheUnconfirmedDesiredPrice()
        {
            // Symmetric regression to the cancel-fails case above: a failed SetPositionTpSlAsync call must
            // not leave the DB showing the new desired price as if it had actually been applied.
            using var fixture = new Fixture();
            int masterAccountId, childAccountId, linkId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m, tp: 112m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long)); // no TP set yet
            fixture.ExchangeState.NextTpSlSetShouldFail = true;

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(1));
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.Null, "the failed set must not have touched the exchange");

            using (var verifyDb = fixture.CreateDbContext())
            {
                var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
                Assert.That(trade.TpPrice, Is.Null, "DB must not show the unconfirmed desired price after a failed set");
            }

            // A later sweep, once the exchange call actually succeeds, must still apply and persist it.
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.EqualTo(112m));
            using var finalDb = fixture.CreateDbContext();
            Assert.That((await finalDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).TpPrice, Is.EqualTo(112m));
        }

        [Test]
        public async Task ReconcileAllAsync_ChildPositionSharedSymbolNull_FallsBackToSplittingSymbolString_StillCorrectsTp()
        {
            // Confirmed live on a real account: Bybit's GetPositionsAsync doesn't always populate SharedSymbol
            // on the CHILD side either (the Master-side equivalent is covered by
            // ReconcileAllAsync_MasterHoldsUntrackedPosition_SharedSymbolNull_FallsBackToSplittingSymbolString
            // above) - CopySyncCalculator.SplitUsdtQuotedSymbol's raw-Symbol-string fallback must still let a
            // real correction go through, not just avoid crashing.
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m, tp: 112m));
            var childPosition = new SharedPosition(null!, "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long };
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.EqualTo(112m));
        }

        [Test]
        public async Task ReconcileAllAsync_MasterFlatForSymbol_DoesNotTouchOrphanedChildTpSl()
        {
            // Safety: an orphaned Child (Master doesn't hold this symbol at all - possibly left open on
            // purpose per the exit-divergence pass's "manual review" decision elsewhere in this class) must
            // keep its own TP/SL intact. Must NOT be reinterpreted as "Master has no TP, cancel the Child's".
            using var fixture = new Fixture();
            int childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, _, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            // No Master position seeded at all for BTCUSDT - genuinely flat/untracked.
            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long);
            childPosition.TakeProfitPrice = 112m;
            childPosition.StopLossPrice = 90m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.CancelPositionTpSlCallCount, Is.EqualTo(0));
            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(0));
            var untouched = fixture.ExchangeState.PositionsFor(childAccountId).Single();
            Assert.That(untouched.TakeProfitPrice, Is.EqualTo(112m));
            Assert.That(untouched.StopLossPrice, Is.EqualTo(90m));
        }

        [Test]
        public async Task ReconcileAllAsync_ChildEntryPriceNotYetConfirmed_SkipsTpSlThisSweep()
        {
            // Can't translate a ratio without the Child's own confirmed entry fill price - must not
            // misinterpret "unknown yet" as "Master has no TP" and cancel a legitimately-desired one.
            using var fixture = new Fixture();
            int masterAccountId, childAccountId, linkId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);
            using (var db = fixture.CreateDbContext())
            {
                var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
                trade.ChildEntryPrice = null;
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m, tp: 112m));
            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long);
            childPosition.TakeProfitPrice = 200m; // arbitrary pre-existing value - must be left alone this sweep
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.CancelPositionTpSlCallCount, Is.EqualTo(0));
            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(0));
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.EqualTo(200m));
        }

        // --- Trailing SL (opt-in via CopyLink.TrailingSlPct) ---
        //
        // Sits inside the same ReconcileTpSlAsync sweep, right after the master-ratio/DefaultSlPct
        // "desired" SL is computed - the trailing candidate only ever tightens that value (Math.Max for
        // Long, Math.Min for Short), never loosens it, and the monotonic high-water-mark lives on
        // CopyTrade.TrailingHighWatermark so a later pullback can't undo an already-earned tighter SL.

        [Test]
        public async Task ReconcileAllAsync_TrailingSlNotConfigured_WatermarkStaysNullAndSlUntouched()
        {
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.LastPrice = 110m; // would be a favorable move if trailing were configured

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().StopLossPrice, Is.Null);
            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.Symbol == "BTCUSDT");
            Assert.That(trade.TrailingHighWatermark, Is.Null);
            Assert.That(trade.SlMode, Is.EqualTo(CopyTradeSlMode.Native));
        }

        [Test]
        public async Task ReconcileAllAsync_TrailingSlConfigured_LongFavorableMove_SeedsWatermarkAndSetsSl()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);
            using (var db = fixture.CreateDbContext())
            {
                (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).TrailingSlPct = 5m;
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.LastPrice = 110m; // Child entry was 100 - a favorable move for a Long

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            // watermark = max(entry 100, live 110) = 110; SL = 110 * (1 - 5%) = 104.5
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().StopLossPrice, Is.EqualTo(104.5m));

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.Symbol == "BTCUSDT");
            Assert.That(trade.TrailingHighWatermark, Is.EqualTo(110m));
            Assert.That(trade.SlMode, Is.EqualTo(CopyTradeSlMode.EngineManaged));
            Assert.That(trade.SlPrice, Is.EqualTo(104.5m));
        }

        [Test]
        public async Task ReconcileAllAsync_TrailingSlWatermark_PullbackDoesNotLoosenSl()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);
            using (var db = fixture.CreateDbContext())
            {
                (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).TrailingSlPct = 5m;
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            fixture.ExchangeState.LastPrice = 110m;
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().StopLossPrice, Is.EqualTo(104.5m));

            fixture.ExchangeState.LastPrice = 105m; // pulled back - watermark and SL must not loosen
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().StopLossPrice, Is.EqualTo(104.5m));
            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.CopyTrades.SingleAsync(x => x.Symbol == "BTCUSDT")).TrailingHighWatermark, Is.EqualTo(110m));
        }

        [Test]
        public async Task ReconcileAllAsync_TrailingSl_MasterRatioTighter_MasterWins()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);
            using (var db = fixture.CreateDbContext())
            {
                (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).TrailingSlPct = 5m;
                await db.SaveChangesAsync();
            }

            // Master SL translates 1:1 to 108 (Child entry also 100) - tighter than the 104.5 trailing would give.
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m, sl: 108m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.LastPrice = 110m;

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().StopLossPrice, Is.EqualTo(108m));
        }

        [Test]
        public async Task ReconcileAllAsync_TrailingSl_TighterThanMasterRatio_TrailingWins()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);
            using (var db = fixture.CreateDbContext())
            {
                (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).TrailingSlPct = 5m;
                await db.SaveChangesAsync();
            }

            // Master SL translates 1:1 to 90 - looser than the 104.5 trailing SL, which must win instead.
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m, sl: 90m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.LastPrice = 110m;

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().StopLossPrice, Is.EqualTo(104.5m));
        }

        [Test]
        public async Task ReconcileAllAsync_TrailingSl_LivePriceUnavailable_SkipsTrailingThisSweep()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);
            using (var db = fixture.CreateDbContext())
            {
                (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).TrailingSlPct = 5m;
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            // ExchangeState.LastPrice left at its default null - live price unreadable this sweep

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().StopLossPrice, Is.Null);
            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.Symbol == "BTCUSDT");
            Assert.That(trade.TrailingHighWatermark, Is.Null);
            Assert.That(trade.SlMode, Is.EqualTo(CopyTradeSlMode.Native));
        }

        [Test]
        public async Task ReconcileAllAsync_TrailingSl_SymbolBlocked_NotApplied()
        {
            // Regression guard: trailing must inherit the same SoftStop/Paused skip as the rest of
            // ReconcileTpSlAsync (it sits after the existing block check, so this should already hold "for
            // free" - but an explicit test pins the behavior down).
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db);
                db.CopyLinkSymbolBlocks.Add(new CopyLinkSymbolBlock { CopyLinkId = linkId, Symbol = "BTCUSDT", PositionSide = SharedPositionSide.Long, Mode = CopySymbolStopMode.SoftStop, CreatedAt = DateTime.UtcNow });
                (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).TrailingSlPct = 5m;
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.LastPrice = 110m;

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().StopLossPrice, Is.Null);
            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.CopyTrades.SingleAsync(x => x.Symbol == "BTCUSDT")).TrailingHighWatermark, Is.Null);
        }

        [Test]
        public async Task ReconcileAllAsync_TrailingSl_ShortFavorableMove_SeedsWatermarkAndSetsSl()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
                var trade = OpenTrade(linkId, "BTCUSDT", "m-1");
                trade.Side = SharedOrderSide.Sell;
                db.CopyTrades.Add(trade);
                (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).TrailingSlPct = 5m;
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Short, averageOpenPrice: 100m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Short));
            fixture.ExchangeState.LastPrice = 90m; // Child entry was 100 - a favorable move for a Short

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            // watermark = min(entry 100, live 90) = 90; SL = 90 * (1 + 5%) = 94.5
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().StopLossPrice, Is.EqualTo(94.5m));

            using var verifyDb = fixture.CreateDbContext();
            var updatedTrade = await verifyDb.CopyTrades.SingleAsync(x => x.Symbol == "BTCUSDT");
            Assert.That(updatedTrade.TrailingHighWatermark, Is.EqualTo(90m));
            Assert.That(updatedTrade.SlMode, Is.EqualTo(CopyTradeSlMode.EngineManaged));
        }

        // --- Child closed independently while Master still open (LaptopMK/Copy02 live gap) ---
        //
        // Distinct from the exit-divergence pass's own "both sides genuinely flat" cleanup above (which only
        // ever looks at (symbol,side) pairs where the MASTER doesn't hold the position) - this covers the
        // opposite case: the Master still holds it, but the Child was closed independently on the exchange
        // (e.g. a native TP/SL/Trailing-stop set directly there, or a manual close). Lives inside
        // ReconcileTpSlAsync, right where it already fetches both masterPositions and childPositions for the
        // symbol/side.

        [Test]
        public async Task ReconcileAllAsync_ChildClosedIndependentlyWhileMasterStillOpen_MarksTradeClosedAndFlagged()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId, _) = await SeedGroupWithLinkAndOpenPositionsAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            // Child deliberately left flat - nothing seeded - simulating a close that happened directly on
            // the exchange (e.g. a native Trailing TP), independent of the app.

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Closed));
            Assert.That(trade.ClosedIndependentlyOfMaster, Is.True);
            Assert.That(trade.ClosedAt, Is.Not.Null);

            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(0), "pure DB bookkeeping - nothing left to close, no order should be attempted");

            var journalEntry = await verifyDb.CopyJournalEntries.SingleAsync(x => x.CopyTradeId == trade.Id);
            Assert.That(journalEntry.EventType, Is.EqualTo(CopyJournalEventType.Closed));
            Assert.That(journalEntry.Level, Is.EqualTo(CopyJournalLevel.Warning));
        }

        [Test]
        public async Task ReconcileAllAsync_BothMasterAndChildFlat_NewIndependentCloseCheckDoesNotFire()
        {
            // The "both flat" case stays owned by the exit-divergence pass's existing cleanup (asserted
            // elsewhere in this file) - the new check added to ReconcileTpSlAsync must never also touch it or
            // double-flag it, since that pass runs first and this trade is no longer "Copied" (and therefore
            // not even in ReconcileTpSlAsync's openTrades query) by the time ReconcileTpSlAsync runs.
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, _, _) = await SeedGroupWithLinkAndOpenPositionsAsync(db);
            // Neither Master nor Child seeded - both genuinely flat.

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Closed)); // still closed - via the pre-existing "both flat" path
            Assert.That(trade.ClosedIndependentlyOfMaster, Is.False); // but NOT flagged as independently closed - a different code path handled it
        }

        // --- Open-order safety net (Prompt 2.4) ---

        [Test]
        public async Task ReconcileAllAsync_MasterEntryOrderStillOpenWithDifferentPrice_PublishesSyntheticEntryOrderMoved()
        {
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(PendingEntryOrderTrade(linkId, "master-order-1", "child-order-1", masterEntryPrice: 50000m, masterQty: 1m));
                await db.SaveChangesAsync();
            }

            // Missed EntryOrderMoved event: Master's own order is still open on the exchange, but at a
            // different price than what CopyTrade last recorded.
            fixture.ExchangeState.Orders.Add(new FakeOrder { OrderId = "master-order-1", BaseAsset = "BTC", QuoteAsset = "USDT", Quantity = 1m, Price = 51000m, Type = SharedOrderType.Limit, Status = SharedOrderStatus.Open });

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            var evt = published!.Data.Single();
            Assert.That(evt.Type, Is.EqualTo(MasterEventType.EntryOrderMoved));
            Assert.That(evt.Price, Is.EqualTo(51000m));
            Assert.That(evt.ExchangeOrderId, Is.EqualTo("master-order-1")); // must be the real Master order id, not a synthetic one - CopyTradeExecutor looks the row up by it
        }

        [Test]
        public async Task ReconcileAllAsync_MasterEntryOrderUnchanged_NoEventPublished()
        {
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(PendingEntryOrderTrade(linkId, "master-order-1", "child-order-1", masterEntryPrice: 50000m, masterQty: 1m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.Orders.Add(new FakeOrder { OrderId = "master-order-1", BaseAsset = "BTC", QuoteAsset = "USDT", Quantity = 1m, Price = 50000m, Type = SharedOrderType.Limit, Status = SharedOrderStatus.Open });

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_MasterEntryOrderGoneAndFilled_PublishesSyntheticEntryFilled()
        {
            // Missed EntryFilled event (the race condition from the prompt): the Master's order filled and
            // dropped out of the open-orders list, but the Child's mirrored order is still recorded Pending.
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(PendingEntryOrderTrade(linkId, "master-order-1", "child-order-1", masterEntryPrice: 50000m, masterQty: 1m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.Orders.Add(new FakeOrder { OrderId = "master-order-1", BaseAsset = "BTC", QuoteAsset = "USDT", Quantity = 1m, Price = 50000m, Type = SharedOrderType.Limit, Status = SharedOrderStatus.Filled, AveragePrice = 50000m });

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            var evt = published!.Data.Single();
            Assert.That(evt.Type, Is.EqualTo(MasterEventType.EntryFilled));
            Assert.That(evt.ExchangeOrderId, Is.EqualTo("master-order-1"));
        }

        [Test]
        public async Task ReconcileAllAsync_MasterEntryOrderGoneAndCancelled_PublishesSyntheticEntryOrderCancelled()
        {
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(PendingEntryOrderTrade(linkId, "master-order-1", "child-order-1", masterEntryPrice: 50000m, masterQty: 1m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.Orders.Add(new FakeOrder { OrderId = "master-order-1", BaseAsset = "BTC", QuoteAsset = "USDT", Quantity = 1m, Price = 50000m, Type = SharedOrderType.Limit, Status = SharedOrderStatus.Canceled });

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            Assert.That(published!.Data.Single().Type, Is.EqualTo(MasterEventType.EntryOrderCancelled));
        }

        // --- Untracked Master position bootstrap ---

        [Test]
        public async Task ReconcileAllAsync_MasterHoldsUntrackedPosition_FirstSweepOnlyNotesCandidate_DoesNotBootstrapYet()
        {
            // Deferred by one sweep on purpose (see the bootstrap loop's doc comment in
            // ReconcileGroupAsync): bootstrapping on the very first sighting could race a real,
            // still-in-flight EntryFilled event for the same position and create a duplicate CopyTrade row
            // - confirmed live (Trade 68/69, Trade 71/72 - see IMPROVEMENTS.md).
            using var fixture = new Fixture();
            int linkId, masterAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.CopyTrades.CountAsync(x => x.CopyLinkId == linkId), Is.EqualTo(0));
        }

        [Test]
        public async Task ReconcileAllAsync_MasterHoldsUntrackedPosition_StillUntrackedOnSecondSweep_BootstrapsCopyTradeReflectingRealState()
        {
            // The "state after restart" gap: a Master position that predates tracking (or a missed
            // EntryFilled event) previously only produced a log line, forever - nothing ever became
            // trackable, so a later Master close would never be noticed either. Now it must bootstrap a
            // real CopyTrade row instead, reflecting the Child's actual (here: still flat) state at the
            // moment of bootstrap - not silently place a Child order itself. Bootstrapping only happens on
            // the sweep AFTER first observing the symbol untracked (see the one-sweep deferral test above).
            // The bootstrapped divergence is then only ever flagged (RequiresManualSync), never
            // auto-corrected by placing an order - see ReconcileSyncStatusAsync's doc comment and
            // IMPROVEMENTS.md (Trade 84): an orphaned position discovered after a restart must wait for the
            // human to confirm via the dashboard's "Copy" button, since a stale REST snapshot after an
            // unknown-length outage is not a safe basis for an unattended re-entry.
            using var fixture = new Fixture();
            int linkId, masterAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            // Child left with no seeded position - genuinely flat, matching the live-reported symptom.

            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // sweep 1: only notes the candidate
            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // sweep 2: still untracked - bootstraps, flags out-of-sync

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Copied));
            Assert.That(trade.MasterQty, Is.EqualTo(1m));
            Assert.That(trade.ChildQty, Is.EqualTo(0m)); // reflects the Child's real (flat) state - never auto-placed an order
            Assert.That(fixture.ExchangeState.Orders, Is.Empty);

            var link = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.RequiresManualSync, Is.True); // flagged for the dashboard's red dot / manual "Copy" button
            Assert.That(trade.BaseAsset, Is.EqualTo("BTC"));
            Assert.That(trade.QuoteAsset, Is.EqualTo("USDT"));

            // Linked to a real MasterTrade row (see PLAN_MasterChild_Row_Linking.md), not orphaned under just
            // the human-readable BOOTSTRAP-... MasterOrderId marker - this is what lets the P&L/Order history
            // reconciliation view merge this bootstrapped Child row with its Master position into one line.
            Assert.That(trade.MasterTradeId, Is.Not.Null);
            var masterTrade = await verifyDb.MasterTrades.SingleAsync(x => x.Id == trade.MasterTradeId);
            Assert.That(masterTrade.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(masterTrade.PositionSide, Is.EqualTo(SharedPositionSide.Long));
            Assert.That(masterTrade.Status, Is.EqualTo(MasterTradeStatus.Open));
        }

        [Test]
        public async Task ReconcileAllAsync_MasterHoldsUntrackedPosition_RealEntryEventWinsRaceBeforeSecondSweep_NoBootstrapDuplicate()
        {
            // The actual race the one-sweep deferral protects against: a real EntryFilled event, processed
            // independently by CopyEngineService/CopyTradeExecutor (not through this service at all),
            // creates the CopyTrade row in between sweeps - the second sweep must recognize the symbol is
            // no longer untracked and must NOT also bootstrap a duplicate alongside it.
            using var fixture = new Fixture();
            int linkId, masterAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // sweep 1: notes the candidate

            using (var db = fixture.CreateDbContext())
            {
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "real-order-1"));
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // sweep 2: real row already exists

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT"), Is.EqualTo(1));
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.MasterOrderId, Is.EqualTo("real-order-1")); // the real row, not a bootstrap placeholder
        }

        [Test]
        public async Task ReconcileAllAsync_MasterHoldsUntrackedPosition_SharedSymbolNull_FallsBackToSplittingSymbolString()
        {
            // Confirmed live against Bybit testnet: GetPositionsAsync doesn't always populate SharedSymbol.
            // A bootstrap that trusted it blindly recorded BaseAsset/QuoteAsset as empty strings, which then
            // made every downstream Bybit call for that CopyTrade fail ("symbol invalid"/"missing settleCoin").
            using var fixture = new Fixture();
            int linkId, masterAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);

            var positionWithoutSharedSymbol = new SharedPosition(null, "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long };
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(positionWithoutSharedSymbol);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.BaseAsset, Is.EqualTo("BTC"));
            Assert.That(trade.QuoteAsset, Is.EqualTo("USDT"));
        }

        [Test]
        public async Task ReconcileAllAsync_MasterHoldsUntrackedPosition_RunThreeTimes_DoesNotDuplicateBootstrap()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.CopyTrades.CountAsync(x => x.CopyLinkId == linkId), Is.EqualTo(1));
        }

        // --- Sync-status flag (RequiresManualSync) ---

        [Test]
        public async Task ReconcileAllAsync_ChildQtyDivergesMoreThan2PctFromMasterTimesFactor_SetsRequiresManualSync()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 0.5m, SharedPositionSide.Long)); // 50% short of Master*Factor(1.0)

            var beforeCall = DateTime.UtcNow;
            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.RequiresManualSync, Is.True);
            Assert.That(link.RequiresManualSyncSince, Is.Not.Null.And.GreaterThanOrEqualTo(beforeCall), "Since must be stamped the moment the flag is set, feeding ComputeAutoRecoveryTolerancePct");
        }

        [Test]
        public async Task ReconcileAllAsync_ChildQtyWithinTolerance_DoesNotSetRequiresManualSync()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1.005m, SharedPositionSide.Long)); // 0.5% off, within the 2% threshold

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.RequiresManualSync, Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_PreviouslyFlaggedButNowBackInSync_ClearsRequiresManualSync()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                var seededLink = await db.CopyLinks.SingleAsync(x => x.Id == linkId);
                childAccountId = seededLink.ChildAccountId;
                seededLink.RequiresManualSync = true;
                seededLink.RequiresManualSyncSince = DateTime.UtcNow.AddHours(-5);
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long)); // exact match now

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.RequiresManualSync, Is.False);
            Assert.That(link.RequiresManualSyncSince, Is.Null, "clearing the flag must also clear Since, so a future re-flag starts the tolerance ramp fresh");
        }

        // --- Group-wide Telegram sync-severity alert (Green/Yellow/Red), transition-only ---
        //
        // Replaces the old behavior where every single "Rejected" journal entry (one per blocked Master
        // attempt, not just the first) forwarded straight to Telegram - confirmed live as the actual spam
        // source. CopyGroup.LastTelegramSyncSeverity now gates this: an alert only goes out when the group's
        // aggregate severity actually differs from last time.

        [Test]
        public async Task ReconcileAllAsync_GroupBecomesOutOfSyncAutomatic_SendsYellowAlertOnceNotEverySweep()
        {
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                var seed = await SeedGroupWithLinkAsync(db, recoveryMode: CopyLinkRecoveryMode.Automatic);
                masterAccountId = seed.MasterAccountId;
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == seed.LinkId)).ChildAccountId;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 0.5m, SharedPositionSide.Long)); // far out of tolerance

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // still out of sync - must not re-alert

            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(1));
            Assert.That(fixture.TelegramNotifier.Sent[0].Message, Does.Contain("🟡"));
            Assert.That(fixture.TelegramNotifier.Sent[0].ChatId, Is.EqualTo("tg-chat-1"));

            using var verifyDb = fixture.CreateDbContext();
            var group = await verifyDb.CopyGroups.SingleAsync();
            Assert.That(group.LastTelegramSyncSeverity, Is.EqualTo(CopyGroupTelegramSyncSeverity.Yellow));
        }

        [Test]
        public async Task ReconcileAllAsync_GroupBecomesOutOfSyncManual_SendsRedAlert()
        {
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                var seed = await SeedGroupWithLinkAsync(db, recoveryMode: CopyLinkRecoveryMode.Manual);
                masterAccountId = seed.MasterAccountId;
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == seed.LinkId)).ChildAccountId;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 0.5m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(1));
            Assert.That(fixture.TelegramNotifier.Sent[0].Message, Does.Contain("🔴"));
        }

        [Test]
        public async Task ReconcileAllAsync_GroupRecoversFromOutOfSync_SendsGreenAlert()
        {
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                var seed = await SeedGroupWithLinkAsync(db, recoveryMode: CopyLinkRecoveryMode.Automatic);
                masterAccountId = seed.MasterAccountId;
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == seed.LinkId)).ChildAccountId;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            var childPosition = Position("BTC", "USDT", 0.5m, SharedPositionSide.Long);
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);
            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // Green -> Yellow

            childPosition.PositionSize = 1m; // now matches Master*Factor
            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // Yellow -> Green

            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(2));
            Assert.That(fixture.TelegramNotifier.Sent[1].Message, Does.Contain("🟢"));

            using var verifyDb = fixture.CreateDbContext();
            var group = await verifyDb.CopyGroups.SingleAsync();
            Assert.That(group.LastTelegramSyncSeverity, Is.EqualTo(CopyGroupTelegramSyncSeverity.Green));
        }

        [Test]
        public async Task ReconcileAllAsync_OneAutomaticOneManualLinkBothOutOfSync_SendsRedNotYellow()
        {
            using var fixture = new Fixture();
            int groupId, masterAccountId, automaticChildAccountId, manualChildAccountId;
            using (var db = fixture.CreateDbContext())
            {
                var seed = await SeedGroupWithLinkAsync(db, recoveryMode: CopyLinkRecoveryMode.Automatic);
                groupId = seed.GroupId;
                masterAccountId = seed.MasterAccountId;
                automaticChildAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == seed.LinkId)).ChildAccountId;

                var manualChild = new UserApiKey { UserId = 1, Name = "ManualChild", Exchange = "Bybit", Key = "ck2", Secret = "cs2" };
                db.UserApiKeys.Add(manualChild);
                await db.SaveChangesAsync();
                db.CopyLinks.Add(new CopyLink { CopyGroupId = groupId, ChildAccountId = manualChild.Id, Factor = 1m, Enabled = true, OutOfSyncRecoveryMode = CopyLinkRecoveryMode.Manual });
                await db.SaveChangesAsync();
                manualChildAccountId = manualChild.Id;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(automaticChildAccountId).Add(Position("BTC", "USDT", 0.5m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(manualChildAccountId).Add(Position("BTC", "USDT", 0.5m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(1));
            Assert.That(fixture.TelegramNotifier.Sent[0].Message, Does.Contain("🔴"), "one Manual out-of-sync link makes the whole group Red, even though the other link is only Yellow-worthy");
        }

        [Test]
        public async Task ReconcileAllAsync_UserOptedOutOfTelegramAlerts_SeverityStillPersistedButNoMessageSent()
        {
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                var seed = await SeedGroupWithLinkAsync(db, recoveryMode: CopyLinkRecoveryMode.Automatic);
                masterAccountId = seed.MasterAccountId;
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == seed.LinkId)).ChildAccountId;
                (await db.Users.SingleAsync(x => x.Id == 1)).NotifyAlertTelegram = false;
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 0.5m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.Sent, Is.Empty);
            using var verifyDb = fixture.CreateDbContext();
            var group = await verifyDb.CopyGroups.SingleAsync();
            Assert.That(group.LastTelegramSyncSeverity, Is.EqualTo(CopyGroupTelegramSyncSeverity.Yellow), "severity is still tracked even when opted out, so re-enabling later doesn't immediately fire a stale transition");
        }

        [Test]
        public async Task ReconcileAllAsync_SimulatorMasterGroup_NeverFlagsRequiresManualSync_EvenWhenChildDiverges()
        {
            // Regression: a fast (Simulator-Child) Ablaufplan replay fires every entry back-to-back with no
            // delay, and MasterTrackerService.StartSessionAsync triggers an immediate reconciliation sweep on
            // every session start - confirmed live, that sweep can land mid-replay, see the Master already
            // holding a position the event-driven Child copy hasn't caught up to yet, and permanently flag
            // RequiresManualSync=true before a single entry ever gets copied. A Simulator-Master group can
            // never have a position "predating tracking" or a missed websocket event - SimulatorMasterEventSource
            // IS the only source of truth for it - so ReconcileGroupAsync must skip it entirely, same reasoning
            // as CheckAndApplyDailyLimitBrakeAsync's identical Simulator-Master exemption.
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                var master = new UserApiKey { UserId = 1, Name = "SimMaster", Exchange = "Simulator", Key = "n/a", Secret = "n/a" };
                var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
                db.UserApiKeys.AddRange(master, child);
                await db.SaveChangesAsync();

                var group = new CopyGroup { UserId = 1, Name = "SimG", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
                db.CopyGroups.Add(group);
                await db.SaveChangesAsync();

                var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1m, Enabled = true };
                db.CopyLinks.Add(link);
                await db.SaveChangesAsync();

                linkId = link.Id;
                masterAccountId = master.Id;
                childAccountId = child.Id;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 0.5m, SharedPositionSide.Long)); // would normally trip the 2% threshold

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link2 = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link2.RequiresManualSync, Is.False);
        }

        // --- Never auto-corrects (see PositionReconciliationService.ReconcileSyncStatusAsync's doc comment
        // and IMPROVEMENTS.md - Trade 84): a Master position enlarged/reduced directly on the exchange, or a
        // position orphaned by a server outage, bypasses the normal order-fill classification pipeline
        // entirely (confirmed live - no EntryFilled/ExitFilled event ever appeared for it either way), but
        // this service must never place an order on its own to fix it - only flag RequiresManualSync and let
        // the dashboard's red/green dot + "Copy" button drive the actual re-sync, since a stale REST snapshot
        // taken after an unknown-length outage or a fast market move is not a safe basis for an unattended
        // re-entry at whatever price happens to be current. ---

        [Test]
        public async Task ReconcileAllAsync_OutOfSync_OnlyFlags_NeverPlacesOrder_EvenAcrossManySweeps()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
            }
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 0.5m, SharedPositionSide.Long));

            for (var i = 0; i < 5; i++)
                await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty); // observe-only, forever - no automatic correction
            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId)).RequiresManualSync, Is.True);
        }

        // --- Short-side support (regression: opening a Short on the Master used to be invisible to
        // reconciliation entirely - every position lookup here filtered PositionSide == Long only) ---

        [Test]
        public async Task ReconcileAllAsync_MasterHoldsUntrackedShortPosition_BootstrapsCopyTradeWithSellSide()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Short));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // sweep 1: only notes the candidate
            await fixture.Service.ReconcileAllAsync(CancellationToken.None); // sweep 2: still untracked - bootstraps

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.Side, Is.EqualTo(SharedOrderSide.Sell));
            Assert.That(trade.MasterQty, Is.EqualTo(1m));
        }

        [Test]
        public async Task ReconcileAllAsync_ChildWronglyLongWhileMasterShort_FlagsRequiresManualSyncDespiteMatchingMagnitude()
        {
            // Exactly the reported bug's live symptom: same magnitude on both sides, but the Child is Long
            // while the Master is Short. A magnitude-only comparison would have called this "in sync" -
            // IsInSync must catch it via signed quantities (positive = Long, negative = Short).
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
            }
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Short));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId)).RequiresManualSync, Is.True);
        }

        [Test]
        public async Task ReconcileAllAsync_ChildWronglyLongWhileMasterShort_StaysFlaggedNeverAutoFlips_EvenAcrossManySweeps()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
            }
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Short));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            for (var i = 0; i < 5; i++)
                await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty); // never auto-flips - the dashboard's manual "Copy" button is required
            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId)).RequiresManualSync, Is.True);
        }

        // --- CopyLinkRecoveryMode.Automatic's second trigger: TryOpportunisticAutomaticRecoveryAsync
        // (reported live: SUSHIUSDT's Short grew during a server outage - RequiresManualSync flagged
        // correctly, but nothing ever re-synced it, because MasterOrderClassifier.ClassifyPositionDiff never
        // synthesizes an EntryFilled from a pure position-poll diff, only ExitFilled - Automatic mode's
        // event-driven trigger (CopyTradeExecutor.EvaluateAutomaticRecoveryAsync) never got anything to
        // react to). This publishes a synthetic MasterEntryFilled event onto the same channel
        // CopyEngineService consumes, but only when a live-price pre-check already finds it favorable -
        // never for the "still waiting" case, so a slow market can't spam Rejected CopyTrade rows every
        // sweep (risking CheckAndApplyDailyLimitBrakeAsync's 24h counter). ---

        [Test]
        public async Task ReconcileAllAsync_AutomaticModeChildUndersizedAtFavorablePrice_PublishesSyntheticEntryEvent()
        {
            using var fixture = new Fixture();
            int groupId, linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, recoveryMode: CopyLinkRecoveryMode.Automatic);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 2.0m, SharedPositionSide.Long, averageOpenPrice: 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1.0m, SharedPositionSide.Long, averageOpenPrice: 52000m));
            // gap = 1.0 @ live price 48000 -> blended = (1.0*52000 + 1.0*48000) / 2.0 = 50000, better than 52000 for a Long.
            fixture.ExchangeState.LastPrice = 48000m;

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var item), Is.True);
            var evt = item!.Data.Single();
            Assert.That(evt.Type, Is.EqualTo(MasterEventType.EntryFilled));
            Assert.That(evt.GroupId, Is.EqualTo(groupId));
            Assert.That(evt.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(evt.PositionSide, Is.EqualTo(SharedPositionSide.Long));
            Assert.That(evt.Price, Is.EqualTo(48000m));
            Assert.That(evt.Qty, Is.EqualTo(2.0m)); // Master's current full position size
            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False); // exactly one
        }

        [Test]
        public async Task ReconcileAllAsync_AutomaticModeChildUndersizedAtUnfavorablePrice_PublishesNothing()
        {
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, recoveryMode: CopyLinkRecoveryMode.Automatic);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 2.0m, SharedPositionSide.Long, averageOpenPrice: 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1.0m, SharedPositionSide.Long, averageOpenPrice: 52000m));
            // gap = 1.0 @ live price 60000 -> blended = (1.0*52000 + 1.0*60000) / 2.0 = 56000, worse than 52000 for a Long.
            fixture.ExchangeState.LastPrice = 60000m;

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId)).RequiresManualSync, Is.True); // still flagged, just no event published
        }

        [Test]
        public async Task ReconcileAllAsync_AutomaticModeOldGap_PriceWithinAgeBasedTolerance_PublishesSyntheticEntryEvent()
        {
            // Same shape as ...AtUnfavorablePrice_PublishesNothing above, except this link has already been
            // stuck at RequiresManualSync for well past the default 24h ramp - full default tolerance (2%)
            // applies, and a live price only slightly worse than the Child's own current average must now be
            // accepted instead of waiting indefinitely for a price that may never come back (the exact
            // JTOUSDT/NOTUSDT live symptom this feature exists for).
            using var fixture = new Fixture();
            int groupId, linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, recoveryMode: CopyLinkRecoveryMode.Automatic);
                var seededLink = await db.CopyLinks.SingleAsync(x => x.Id == linkId);
                childAccountId = seededLink.ChildAccountId;
                seededLink.RequiresManualSync = true;
                seededLink.RequiresManualSyncSince = DateTime.UtcNow.AddHours(-30);
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 2.0m, SharedPositionSide.Long, averageOpenPrice: 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1.0m, SharedPositionSide.Long, averageOpenPrice: 52000m));
            // gap = 1.0 @ live price 53500 -> blended = (1.0*52000 + 1.0*53500) / 2.0 = 52750, ~1.44% worse
            // than 52000 - would be rejected at 0% tolerance (see the sibling unfavorable-price test), but is
            // within the fully-ramped 2% default tolerance for a link stuck this long.
            fixture.ExchangeState.LastPrice = 53500m;

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var item), Is.True);
            var evt = item!.Data.Single();
            Assert.That(evt.Type, Is.EqualTo(MasterEventType.EntryFilled));
            Assert.That(evt.GroupId, Is.EqualTo(groupId));
            Assert.That(evt.Price, Is.EqualTo(53500m));
        }

        [Test]
        public async Task ReconcileAllAsync_ManualModeEvenAtFavorablePrice_PublishesNothing()
        {
            // Regression guard: this new mechanism must only ever fire for Automatic - Manual's behavior
            // (flag-only, human clicks Copy) must stay completely unaffected.
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, recoveryMode: CopyLinkRecoveryMode.Manual);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 2.0m, SharedPositionSide.Long, averageOpenPrice: 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1.0m, SharedPositionSide.Long, averageOpenPrice: 52000m));
            fixture.ExchangeState.LastPrice = 40000m; // clearly favorable - must not matter for Manual

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_AutomaticModeChildOversized_PublishesNothing()
        {
            // A Child that needs to SHRINK (not grow) is left for the exit-divergence pass/manual review -
            // this mechanism only ever handles the "undersized/flat, needs to grow" case.
            using var fixture = new Fixture();
            int linkId, masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, recoveryMode: CopyLinkRecoveryMode.Automatic);
                childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;
            }

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1.0m, SharedPositionSide.Long, averageOpenPrice: 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 2.0m, SharedPositionSide.Long, averageOpenPrice: 50000m)); // already double the target
            fixture.ExchangeState.LastPrice = 40000m;

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ExecuteAsync_RecordsAHeartbeatEachLoopIteration()
        {
            // Regression guard for the reliability watchdog (doc/Feature Reliability Monitoring/IMPROVEMENTS.md) -
            // every ExecuteAsync loop iteration, successful or not, must record that this service is alive.
            using var fixture = new Fixture();
            using var cts = new CancellationTokenSource();
            var task = fixture.Service.ExecuteAsync(cts.Token);

            await Task.Delay(TimeSpan.FromMilliseconds(200));
            cts.Cancel();
            await task;

            Assert.That(fixture.HeartbeatTracker.GetHeartbeats(), Contains.Key(ServiceHeartbeatNames.PositionReconciliation));
        }
    }
}
