using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopyGroupStatsTests
    {
        private sealed class Fixture
        {
            public CopyController Controller { get; }
            public FakeExchangeState ExchangeState { get; }

            public Fixture(TrackerContext dbContext, int userId)
            {
                ExchangeState = new FakeExchangeState();
                var configuration = new ConfigurationBuilder().Build();
                var accountResolver = new AccountResolver(dbContext);
                var copyJournal = new CopyJournal(dbContext);
                var clientFactory = new FakeChildTradingClientFactory(ExchangeState);
                var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
                var executor = new CopyTradeExecutor(dbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, new PositionCloseNotifier(dbContext, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance));

                Controller = new CopyController(
                    NullLogger<CopyController>.Instance,
                    dbContext,
                    accountResolver,
                    copyJournal,
                    clientFactory,
                    new FakeCopyFeeHistoryClient(),
                    volumeCalculator,
                    new FakeReconciliationTrigger(),
                    executor)
                {
                    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
                };
                Controller.ControllerContext.HttpContext.Items["userId"] = userId;
            }
        }

        private static SharedPosition Position(string baseAsset, string quoteAsset, decimal size, decimal unrealizedPnl, SharedPositionSide side = SharedPositionSide.Long)
            => new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset), $"{baseAsset}{quoteAsset}", size, DateTime.UtcNow) { PositionSide = side, UnrealizedPnl = unrealizedPnl };

        private static async Task<(int GroupId, int MasterAccountId, int[] ChildAccountIds)> SeedGroupAsync(TrackerContext db, int userId, params bool[] childEnabledFlags)
        {
            var master = new UserApiKey { UserId = userId, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            db.UserApiKeys.Add(master);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = userId, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var childIds = new List<int>();
            foreach (var enabled in childEnabledFlags)
            {
                var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = $"ck{childIds.Count}", Secret = "cs" };
                db.UserApiKeys.Add(child);
                await db.SaveChangesAsync();

                db.CopyLinks.Add(new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = enabled });
                await db.SaveChangesAsync();

                childIds.Add(child.Id);
            }

            return (group.Id, master.Id, childIds.ToArray());
        }

        [Test]
        public async Task GetTradesTodayAsync_CountsChildTradesTodayBySide_ExcludesOtherDays()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, childIds) = await SeedGroupAsync(db, userId: 1, true);
            var link = await db.CopyLinks.SingleAsync(x => x.CopyGroupId == groupId);

            db.CopyTrades.AddRange(
                new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "m1", Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Side = SharedOrderSide.Buy, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, Status = CopyTradeStatus.Copied, CreatedAt = DateTime.UtcNow },
                new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "m2", Symbol = "ETHUSDT", BaseAsset = "ETH", QuoteAsset = "USDT", Side = SharedOrderSide.Sell, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, Status = CopyTradeStatus.Copied, CreatedAt = DateTime.UtcNow },
                new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "m3", Symbol = "SOLUSDT", BaseAsset = "SOL", QuoteAsset = "USDT", Side = SharedOrderSide.Buy, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, Status = CopyTradeStatus.Copied, CreatedAt = DateTime.UtcNow.AddDays(-1) } // yesterday - must not count
            );
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1);
            var result = await fixture.Controller.GetTradesTodayAsync(groupId);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.ChildTotal, Is.EqualTo(2));
            Assert.That(result.Data!.ChildLong, Is.EqualTo(1));
            Assert.That(result.Data!.ChildShort, Is.EqualTo(1));
        }

        [Test]
        public async Task GetTradesTodayAsync_ParsesMasterJournalEntriesForLongShortSplit_SkipsMalformedRow()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, masterAccountId, _) = await SeedGroupAsync(db, userId: 1);

            var journal = new CopyJournal(db);
            await journal.LogAsync(1, groupId, null, CopyJournalLevel.Info, CopyJournalEventType.MasterEntryFilled, before: null,
                after: new MasterEvent { GroupId = groupId, MasterAccountId = masterAccountId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.EntryFilled, Qty = 1m, Price = 50000m, PositionSide = SharedPositionSide.Long, Timestamp = DateTime.UtcNow });
            await journal.LogAsync(1, groupId, null, CopyJournalLevel.Info, CopyJournalEventType.MasterEntryFilled, before: null,
                after: new MasterEvent { GroupId = groupId, MasterAccountId = masterAccountId, Symbol = "ETHUSDT", BaseAsset = "ETH", QuoteAsset = "USDT", Type = MasterEventType.EntryFilled, Qty = 1m, Price = 3000m, PositionSide = SharedPositionSide.Short, Timestamp = DateTime.UtcNow });
            // A different event type must not be counted as a trade.
            await journal.LogAsync(1, groupId, null, CopyJournalLevel.Info, CopyJournalEventType.MasterExitFilled, before: null,
                after: new MasterEvent { GroupId = groupId, MasterAccountId = masterAccountId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.ExitFilled, Qty = 1m, Price = 51000m, PositionSide = SharedPositionSide.Long, Timestamp = DateTime.UtcNow });

            db.CopyJournalEntries.Add(new CopyJournalEntry { UserId = 1, CopyGroupId = groupId, Timestamp = DateTime.UtcNow, Level = CopyJournalLevel.Info, EventType = CopyJournalEventType.MasterEntryFilled, MessageJson = "{not valid json" });
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1);
            var result = await fixture.Controller.GetTradesTodayAsync(groupId);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.MasterTotal, Is.EqualTo(2), "the malformed row must be skipped, not thrown, and the ExitFilled row must not count as a trade");
            Assert.That(result.Data!.MasterLong, Is.EqualTo(1));
            Assert.That(result.Data!.MasterShort, Is.EqualTo(1));
        }

        [Test]
        public async Task GetPnlAsync_SumsMasterOnceAndChildAcrossEnabledLinksOnly()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, masterAccountId, childIds) = await SeedGroupAsync(db, userId: 1, true, true, false); // 2 enabled, 1 disabled

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 100m));
            fixture.ExchangeState.PositionsFor(childIds[0]).Add(Position("BTC", "USDT", 1m, 40m));
            fixture.ExchangeState.PositionsFor(childIds[1]).Add(Position("BTC", "USDT", 1m, 25m));
            fixture.ExchangeState.PositionsFor(childIds[2]).Add(Position("BTC", "USDT", 1m, 9999m)); // disabled link - must be excluded

            var result = await fixture.Controller.GetPnlAsync(groupId);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.MasterUnrealizedPnl, Is.EqualTo(100m));
            Assert.That(result.Data!.ChildUnrealizedPnl, Is.EqualTo(65m));
            Assert.That(result.Data!.PartialFailure, Is.False);
        }

        [Test]
        public async Task GetPnlAsync_UnresolvableChildAccount_SetsPartialFailureButStillSumsResolvableChildren()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, masterAccountId, childIds) = await SeedGroupAsync(db, userId: 1, true);
            // A second enabled link pointing at an account id that was never seeded (simulates a deleted/unresolvable API key).
            db.CopyLinks.Add(new CopyLink { CopyGroupId = groupId, ChildAccountId = 999999, Factor = 1.0m, Enabled = true });
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 10m));
            fixture.ExchangeState.PositionsFor(childIds[0]).Add(Position("BTC", "USDT", 1m, 5m));

            var result = await fixture.Controller.GetPnlAsync(groupId);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.ChildUnrealizedPnl, Is.EqualTo(5m), "the resolvable child's PnL must still be summed");
            Assert.That(result.Data!.PartialFailure, Is.True);
        }
    }
}
