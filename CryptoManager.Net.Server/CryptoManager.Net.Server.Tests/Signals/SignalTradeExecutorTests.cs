using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for SignalTradeExecutor (ST-4): sizing math for all three SignalLinkSizingMode
    /// values, the Open->Close chain, PartialClose, reject paths (blocklist, MinOrderSize, NoQty,
    /// AmbiguousQtySpec) and the engine-level idempotency guard (SignalTrade's own unique index).
    /// FakeChildTradingClient/FakeExchangeState (already Copytrading-agnostic) are reused verbatim.</summary>
    public class SignalTradeExecutorTests
    {
        private static async Task<(int UserId, int GroupId, int LinkId, int ChildAccountId)> SeedGroupWithLinkAsync(
            TrackerContext db, SignalLinkSizingMode sizingMode, decimal? sizingValue, int userId = 1)
        {
            var user = new User { Email = "trader@test.com", Password = "hash", EmailConfirmed = true, CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            userId = user.Id;

            var source = new SignalSource { UserId = userId, SourceType = SignalSourceType.Manual, Label = "S1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow };
            db.SignalSources.Add(source);
            var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.Add(child);
            await db.SaveChangesAsync();

            var group = new SignalGroup { UserId = userId, Name = "G", Status = SignalGroupStatus.Active, SignalSourceId = source.Id, CreatedAt = DateTime.UtcNow };
            db.SignalGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new SignalLink { SignalGroupId = group.Id, ChildApiKeyId = child.Id, Enabled = true, SizingMode = sizingMode, SizingValue = sizingValue };
            db.SignalLinks.Add(link);
            await db.SaveChangesAsync();

            return (userId, group.Id, link.Id, child.Id);
        }

        private static async Task<int> SeedOpenPositionAsync(TrackerContext db, int groupId, string symbol, SharedPositionSide side, string openSourceRef)
        {
            var position = new SignalPosition { SignalGroupId = groupId, OpenSourceRef = openSourceRef, Symbol = symbol, Side = side, Status = SignalPositionStatus.Open, OpenedAt = DateTime.UtcNow };
            db.SignalPositions.Add(position);
            await db.SaveChangesAsync();
            return position.Id;
        }

        private static SignalTradeExecutor BuildExecutor(TrackerContext db, FakeExchangeState state)
        {
            var configuration = new ConfigurationBuilder().Build();
            var accountResolver = new AccountResolver(db);
            var journal = new SignalJournal(db);
            var clientFactory = new FakeChildTradingClientFactory(state);
            var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
            var positionCloseNotifier = new PositionCloseNotifier(db, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance);
            return new SignalTradeExecutor(db, journal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<SignalTradeExecutor>.Instance, positionCloseNotifier);
        }

        private static FakeExchangeState BuildState() => new()
        {
            Rules = { new SymbolRules("BTC", "USDT", true, MinTradeQuantity: 0.001m, MinNotionalValue: 5m, QuantityStep: 0.001m, QuantityDecimals: 3, PriceStep: 0.01m, PriceDecimals: 2) }
        };

        [Test]
        public async Task HandleOpenAsync_FixedNotional_ComputesQtyFromNotionalOverReferencePrice()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (_, groupId, linkId, _) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.FixedNotional, sizingValue: 1000m);
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");

            var executor = BuildExecutor(db, BuildState());
            var signal = new Signal { SignalSourceId = 1, SourceRef = "open-1", Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, EntryPrice = 50000m };

            await executor.HandleOpenAsync(linkId, positionId, signal, CancellationToken.None);

            var trade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Copied));
            Assert.That(trade.ChildQty, Is.EqualTo(0.02m)); // 1000 / 50000
            Assert.That(trade.ChildEntryPrice, Is.EqualTo(50000m));
        }

        [Test]
        public async Task HandleOpenAsync_EquityPercent_ComputesQtyFromChildEquity()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (_, groupId, linkId, childAccountId) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.EquityPercent, sizingValue: 10m); // 10%
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");

            var state = BuildState();
            state.EquityByAccountId[childAccountId] = 5000m;
            var executor = BuildExecutor(db, state);
            var signal = new Signal { SignalSourceId = 1, SourceRef = "open-1", Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, EntryPrice = 100m };

            await executor.HandleOpenAsync(linkId, positionId, signal, CancellationToken.None);

            var trade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Copied));
            Assert.That(trade.ChildQty, Is.EqualTo(5m)); // (5000 * 0.10) / 100
        }

        [Test]
        public async Task HandleOpenAsync_FromSignalAbsolute_UsesSignalQtyDirectly()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (_, groupId, linkId, _) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.FromSignal, sizingValue: null);
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");

            var executor = BuildExecutor(db, BuildState());
            var signal = new Signal { SignalSourceId = 1, SourceRef = "open-1", Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, EntryPrice = 50000m, QtySpec = new QtySpec(QtySpecMode.Absolute, 0.05m) };

            await executor.HandleOpenAsync(linkId, positionId, signal, CancellationToken.None);

            var trade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Copied));
            Assert.That(trade.ChildQty, Is.EqualTo(0.05m));
        }

        [Test]
        public async Task HandleOpenAsync_FromSignalUnspecifiedQty_RejectsNoQty()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (_, groupId, linkId, _) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.FromSignal, sizingValue: null);
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");

            var executor = BuildExecutor(db, BuildState());
            var signal = new Signal { SignalSourceId = 1, SourceRef = "open-1", Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, EntryPrice = 50000m };

            await executor.HandleOpenAsync(linkId, positionId, signal, CancellationToken.None);

            var trade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Rejected));
            Assert.That(trade.RejectReasonCode, Is.EqualTo(nameof(SignalRejectReasonCode.NoQty)));
        }

        [Test]
        public async Task HandleOpenAsync_SymbolBlocked_RejectsSymbolCopyingStopped()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (_, groupId, linkId, _) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.FixedNotional, sizingValue: 1000m);
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");
            db.SignalLinkSymbolBlocks.Add(new SignalLinkSymbolBlock { SignalLinkId = linkId, Symbol = "BTCUSDT", PositionSide = SharedPositionSide.Long, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var executor = BuildExecutor(db, BuildState());
            var signal = new Signal { SignalSourceId = 1, SourceRef = "open-1", Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, EntryPrice = 50000m };

            await executor.HandleOpenAsync(linkId, positionId, signal, CancellationToken.None);

            var trade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Rejected));
            Assert.That(trade.RejectReasonCode, Is.EqualTo(nameof(SignalRejectReasonCode.SymbolCopyingStopped)));
        }

        [Test]
        public async Task HandleOpenAsync_BelowMinNotional_RejectsMinOrderSize()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            // 1 notional / 50000 price = 0.00002, far below MinTradeQuantity(0.001)/MinNotionalValue(5).
            var (_, groupId, linkId, _) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.FixedNotional, sizingValue: 1m);
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");

            var executor = BuildExecutor(db, BuildState());
            var signal = new Signal { SignalSourceId = 1, SourceRef = "open-1", Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, EntryPrice = 50000m };

            await executor.HandleOpenAsync(linkId, positionId, signal, CancellationToken.None);

            var trade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Rejected));
            Assert.That(trade.RejectReasonCode, Is.EqualTo(nameof(SignalRejectReasonCode.MinOrderSize)));
        }

        [Test]
        public async Task HandleOpenAsync_DuplicateSignal_LeavesExistingOpenTradeUntouched()
        {
            // Engine-guard regression: a re-delivered Open for an already-Copied (open) trade must never
            // overwrite its live Status/RejectReasonCode with "Duplicate" - this was a real bug found while
            // writing this test (RejectAsync originally mutated whatever trade it was handed).
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (_, groupId, linkId, _) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.FixedNotional, sizingValue: 1000m);
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");

            var executor = BuildExecutor(db, BuildState());
            var signal = new Signal { SignalSourceId = 1, SourceRef = "open-1", Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, EntryPrice = 50000m };
            await executor.HandleOpenAsync(linkId, positionId, signal, CancellationToken.None);

            var afterFirst = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(afterFirst.Status, Is.EqualTo(SignalTradeStatus.Copied));

            // Re-deliver the exact same Open signal against the same (link, position) pair.
            await executor.HandleOpenAsync(linkId, positionId, signal, CancellationToken.None);

            var afterSecond = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(afterSecond.Status, Is.EqualTo(SignalTradeStatus.Copied), "a re-delivered Open must never overwrite an already-open trade's status");
            Assert.That(afterSecond.Id, Is.EqualTo(afterFirst.Id), "must still be exactly one SignalTrade row - the unique index guard");
            Assert.That(await db.SignalTrades.CountAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId), Is.EqualTo(1));
        }

        [Test]
        public async Task OpenThenClose_FullChain_ClosesTradeWithRealizedPnl()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (_, groupId, linkId, _) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.FixedNotional, sizingValue: 1000m);
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");

            var state = BuildState();
            var executor = BuildExecutor(db, state);
            var openSignal = new Signal { SignalSourceId = 1, SourceRef = "open-1", Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, EntryPrice = 50000m };
            await executor.HandleOpenAsync(linkId, positionId, openSignal, CancellationToken.None);

            // The exit order's reference price comes from GetLastPriceAsync (no Master fill price to reuse
            // here, unlike Copytrading) - set it to simulate a higher exit price so a Long profits.
            state.LastPrice = 55000m;
            var closeSignal = new Signal { SignalSourceId = 1, SourceRef = "close-1", RefSourceRef = "open-1", Action = SignalAction.Close };
            await executor.HandleCloseAsync(linkId, positionId, closeSignal, CancellationToken.None);

            var trade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Closed));
            Assert.That(trade.ChildExitPrice, Is.EqualTo(55000m));
            Assert.That(trade.RealizedPnl, Is.EqualTo((55000m - 50000m) * 0.02m));
        }

        [Test]
        public async Task HandlePartialCloseAsync_PercentQty_ReducesChildQtyAndKeepsTradeOpen()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (_, groupId, linkId, _) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.FixedNotional, sizingValue: 1000m);
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");

            var state = BuildState();
            var executor = BuildExecutor(db, state);
            var openSignal = new Signal { SignalSourceId = 1, SourceRef = "open-1", Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, EntryPrice = 50000m };
            await executor.HandleOpenAsync(linkId, positionId, openSignal, CancellationToken.None); // ChildQty = 0.02

            state.LastPrice = 51000m;
            var partialSignal = new Signal { SignalSourceId = 1, SourceRef = "partial-1", RefSourceRef = "open-1", Action = SignalAction.PartialClose, QtySpec = new QtySpec(QtySpecMode.Percent, 50m) };
            await executor.HandlePartialCloseAsync(linkId, positionId, partialSignal, CancellationToken.None);

            var trade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Copied), "must stay open after only a 50% close");
            Assert.That(trade.ChildQty, Is.EqualTo(0.01m));
            Assert.That(trade.RealizedPnl, Is.EqualTo((51000m - 50000m) * 0.01m));
        }

        [Test]
        public async Task HandlePartialCloseAsync_AbsoluteQtySpec_RejectsWithoutTouchingOpenTradeStatus()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (_, groupId, linkId, _) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.FixedNotional, sizingValue: 1000m);
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");

            var state = BuildState();
            var executor = BuildExecutor(db, state);
            var openSignal = new Signal { SignalSourceId = 1, SourceRef = "open-1", Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, EntryPrice = 50000m };
            await executor.HandleOpenAsync(linkId, positionId, openSignal, CancellationToken.None);

            // Absolute isn't safely interpretable on a PartialClose (no Master-style reference qty to scale from).
            var partialSignal = new Signal { SignalSourceId = 1, SourceRef = "partial-1", RefSourceRef = "open-1", Action = SignalAction.PartialClose, QtySpec = new QtySpec(QtySpecMode.Absolute, 0.01m) };
            await executor.HandlePartialCloseAsync(linkId, positionId, partialSignal, CancellationToken.None);

            var trade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == positionId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Copied), "the real open trade must be untouched by a rejected PartialClose signal");
            Assert.That(trade.ChildQty, Is.EqualTo(0.02m), "quantity must be unchanged");
        }

        [Test]
        public async Task HandleCloseAsync_NoOpenTradeForLink_IsSilentNoOp()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (_, groupId, linkId, _) = await SeedGroupWithLinkAsync(db, SignalLinkSizingMode.FixedNotional, sizingValue: 1000m);
            var positionId = await SeedOpenPositionAsync(db, groupId, "BTCUSDT", SharedPositionSide.Long, "open-1");

            var executor = BuildExecutor(db, BuildState());
            var closeSignal = new Signal { SignalSourceId = 1, SourceRef = "close-1", RefSourceRef = "open-1", Action = SignalAction.Close };

            Assert.DoesNotThrowAsync(async () => await executor.HandleCloseAsync(linkId, positionId, closeSignal, CancellationToken.None));
            Assert.That(await db.SignalTrades.CountAsync(x => x.SignalLinkId == linkId), Is.EqualTo(0));
        }
    }
}
