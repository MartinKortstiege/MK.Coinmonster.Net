using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    /// <summary>
    /// Regression coverage for the live incident (doc/Feature Copytrading/IMPROVEMENTS.md, "DailyLinkTradeLimit
    /// safety brake silently paused the whole group") - a real, profitable Master close went unmirrored
    /// because CheckAndApplyDailyLimitBrakeAsync used to pause the whole CopyGroup on trip, which stopped
    /// MasterTrackerService from observing ANY further Master events for that group, including exits. Fixed:
    /// the brake now only rejects the individual over-limit entry and leaves the group Active.
    /// </summary>
    public class DailyLimitBrakeTests
    {
        private class FakeTelegramNotifier : ITelegramNotifier
        {
            public List<string> AdminChatSent { get; } = new();

            public Task NotifyAsync(string message, CancellationToken ct = default)
            {
                AdminChatSent.Add(message);
                return Task.CompletedTask;
            }

            public Task NotifyAsync(string message, string chatId, CancellationToken ct = default) => Task.CompletedTask;

            public Task NotifyLinkAsync(string text, string url, string chatId, CancellationToken ct = default) => Task.CompletedTask;

            public Task<(bool Success, string? Error)> SendTestMessageAsync(string chatId, CancellationToken ct = default) => Task.FromResult<(bool, string?)>((true, null));

            public Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default) => Task.CompletedTask;
        }

        private sealed class Fixture
        {
            public CopyTradeExecutor Executor { get; }
            public TrackerContext DbContext { get; }
            public FakeExchangeState ExchangeState { get; }
            public FakeTelegramNotifier TelegramNotifier { get; } = new();

            public Fixture(TrackerContext dbContext, int dailyLinkTradeLimit)
            {
                DbContext = dbContext;
                ExchangeState = new FakeExchangeState();
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Copytrading:DailyLinkTradeLimit"] = dailyLinkTradeLimit.ToString()
                }).Build();
                var accountResolver = new AccountResolver(dbContext);
                // Real CopyJournal wrapped by the same Telegram-forwarding decorator Program.cs wires up for
                // every ICopyJournal consumer - proves the DailyLimitExceeded alert actually reaches Telegram
                // end-to-end, not just that CopyJournalTelegramDecorator forwards Warning entries in isolation
                // (already covered by TelegramAlertingTests.cs).
                var copyJournal = new CopyJournalTelegramDecorator(new CopyJournal(dbContext), TelegramNotifier);
                var clientFactory = new FakeChildTradingClientFactory(ExchangeState);
                var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
                Executor = new CopyTradeExecutor(dbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, new PositionCloseNotifier(dbContext, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance));
            }
        }

        private static async Task<(int GroupId, int LinkId, int MasterAccountId, int ChildAccountId)> SeedGroupWithLinkAsync(TrackerContext db)
        {
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = true, RequiresManualSync = false, OutOfSyncRecoveryMode = CopyLinkRecoveryMode.Manual };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, master.Id, child.Id);
        }

        private static MasterEvent EntryEvent(int groupId, int masterAccountId, string orderId, string symbol = "BTCUSDT")
            => new MasterEvent { GroupId = groupId, MasterAccountId = masterAccountId, Symbol = symbol, BaseAsset = symbol[..^4], QuoteAsset = "USDT", Type = MasterEventType.EntryFilled, Qty = 1.0m, Price = 50000m, ExchangeOrderId = orderId, Timestamp = DateTime.UtcNow, PositionSide = SharedPositionSide.Long };

        [Test]
        public async Task DailyLimitTripped_GroupStaysActive_NotPaused()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db);
            var fixture = new Fixture(db, dailyLinkTradeLimit: 2);

            // 3 distinct entries against a limit of 2 - the 3rd must trip the brake.
            for (var i = 1; i <= 3; i++)
                await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, EntryEvent(groupId, masterAccountId, $"order-{i}", symbol: $"SYM{i}USDT"), isFollowupBuildout: false, CancellationToken.None);

            var trippedTrade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == "order-3");
            Assert.That(trippedTrade.Status, Is.EqualTo(CopyTradeStatus.Rejected));
            Assert.That(trippedTrade.RejectReasonCode, Is.EqualTo("DailyLimit"));

            var group = await db.CopyGroups.SingleAsync(x => x.Id == groupId);
            Assert.That(group.Status, Is.EqualTo(CopyGroupStatus.Active),
                "the group must stay Active so MasterTrackerService keeps mirroring future Master events (including exits) for this group - this is the exact incident being regression-tested");
        }

        [Test]
        public async Task DailyLimitTripped_SendsATelegramAlertMentioningDailyLimitExceeded()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db);
            var fixture = new Fixture(db, dailyLinkTradeLimit: 1);

            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, EntryEvent(groupId, masterAccountId, "order-1", symbol: "SYM1USDT"), isFollowupBuildout: false, CancellationToken.None);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, EntryEvent(groupId, masterAccountId, "order-2", symbol: "SYM2USDT"), isFollowupBuildout: false, CancellationToken.None);

            // Two Warning-level journal entries are logged for one trip (the individual trade's own
            // "Rejected" entry, then "DailyLimitExceeded") - CopyJournalTelegramDecorator forwards both to
            // Telegram, same as it already did before this fix (unrelated pre-existing behavior, not
            // something this change is responsible for consolidating).
            Assert.That(fixture.TelegramNotifier.AdminChatSent, Has.Some.Contains("DailyLimitExceeded"));
        }

        [Test]
        public async Task DailyLimitTripped_AlreadyOpenPosition_StillClosesNormallyOnMasterExit()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db);
            var fixture = new Fixture(db, dailyLinkTradeLimit: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            // Open a real BTCUSDT position (within the limit)...
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, EntryEvent(groupId, masterAccountId, "btc-entry"), isFollowupBuildout: false, CancellationToken.None);
            var openTrade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == "btc-entry");
            Assert.That(openTrade.Status, Is.EqualTo(CopyTradeStatus.Copied));

            // ...then trip the brake with unrelated entries.
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, EntryEvent(groupId, masterAccountId, "order-2", symbol: "SYM2USDT"), isFollowupBuildout: false, CancellationToken.None);

            // A real, profitable Master close on BTCUSDT must still be mirrored - exactly the incident scenario.
            var exitEvent = new MasterEvent { GroupId = groupId, MasterAccountId = masterAccountId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.ExitFilled, Qty = 1.0m, Price = 51000m, ExchangeOrderId = "btc-exit", Timestamp = DateTime.UtcNow, PositionSide = SharedPositionSide.Long };
            await fixture.Executor.HandleExitFilledAsync(groupId, linkId, exitEvent, CancellationToken.None);

            var closedTrade = await db.CopyTrades.SingleAsync(x => x.Id == openTrade.Id);
            Assert.That(closedTrade.Status, Is.EqualTo(CopyTradeStatus.Closed));
        }
    }
}
