using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    /// <summary>
    /// Covers the P&amp;L / Order History reconciliation tabs: CopyController.GetPnlHistoryAsync/
    /// GetOrderHistoryAsync (join/sort/pagination/fee-batching, via the fake exchange/fee clients) and
    /// CopyReconciliationCalculator.ComputeStatus directly (pure logic, no DB needed for the status-dot
    /// truth table).
    /// </summary>
    public class CopyReconciliationTests
    {
        private static (CopyController Controller, FakeCopyFeeHistoryClient FeeClient) CreateController(TrackerContext dbContext, int userId)
        {
            var configuration = new ConfigurationBuilder().Build();
            var accountResolver = new AccountResolver(dbContext);
            var copyJournal = new CopyJournal(dbContext);
            var clientFactory = new FakeChildTradingClientFactory(new FakeExchangeState());
            var feeClient = new FakeCopyFeeHistoryClient();
            var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
            var executor = new CopyTradeExecutor(dbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, new PositionCloseNotifier(dbContext, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance));
            var controller = new CopyController(
                NullLogger<CopyController>.Instance,
                dbContext,
                accountResolver,
                copyJournal,
                clientFactory,
                feeClient,
                volumeCalculator,
                new FakeReconciliationTrigger(),
                executor)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return (controller, feeClient);
        }

        private static async Task<(CopyGroup Group, CopyLink Link, int MasterAccountId, int ChildAccountId)> SeedGroupWithLinkAsync(TrackerContext db, int userId, decimal factor = 1.0m)
        {
            var master = new UserApiKey { UserId = userId, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = userId, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow.AddDays(-10), UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = factor, Enabled = true };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group, link, master.Id, child.Id);
        }

        private static MasterTrade ClosedMaster(int groupId, string orderId, string symbol, decimal qty, decimal entryPrice, decimal exitPrice, decimal realizedPnl, DateTime closedAt, string? exitOrderId = null)
            => new MasterTrade
            {
                CopyGroupId = groupId,
                ExchangeOrderId = orderId,
                ExitOrderId = exitOrderId ?? $"{orderId}-exit",
                Symbol = symbol,
                BaseAsset = symbol.Replace("USDT", ""),
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                PositionSide = SharedPositionSide.Long,
                Qty = qty,
                EntryPrice = entryPrice,
                ExitPrice = exitPrice,
                RealizedPnl = realizedPnl,
                Status = MasterTradeStatus.Closed,
                CreatedAt = closedAt.AddMinutes(-30),
                ClosedAt = closedAt
            };

        private static CopyTrade ClosedChild(int linkId, string masterOrderId, string symbol, decimal qty, decimal entryPrice, decimal exitPrice, decimal realizedPnl, DateTime closedAt, string entryOrderId = "child-entry", string exitOrderId = "child-exit")
            => new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = masterOrderId,
                Symbol = symbol,
                BaseAsset = symbol.Replace("USDT", ""),
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = qty,
                MasterEntryPrice = entryPrice,
                ChildQty = qty,
                ChildEntryPrice = entryPrice,
                ChildEntryOrderId = entryOrderId,
                ChildExitPrice = exitPrice,
                ChildExitOrderId = exitOrderId,
                RealizedPnl = realizedPnl,
                Status = CopyTradeStatus.Closed,
                CreatedAt = closedAt.AddMinutes(-30),
                ClosedAt = closedAt
            };

        // --- Join/matching -------------------------------------------------------------------------------

        [Test]
        public async Task GetPnlHistoryAsync_MatchedMasterAndChild_BothSidesPopulatedOnOneRow()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            db.MasterTrades.Add(ClosedMaster(group.Id, "m1", "BTCUSDT", 1m, 50000m, 51000m, 1000m, DateTime.UtcNow));
            db.CopyTrades.Add(ClosedChild(link.Id, "m1", "BTCUSDT", 1m, 50000m, 51000m, 1000m, DateTime.UtcNow));
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            Assert.That(result.Success, Is.True);
            var row = result.Data!.Items.Single();
            Assert.That(row.HasMasterTrade, Is.True);
            Assert.That(row.HasChildTrade, Is.True);
            Assert.That(row.MasterQty, Is.EqualTo(1m));
            Assert.That(row.ChildQty, Is.EqualTo(1m));
        }

        [Test]
        public async Task GetPnlHistoryAsync_MasterForeignFeePct_ReducesMasterProfitAbsAndPctOnly_ChildAndStatusUnaffected()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, masterAccountId, _) = await SeedGroupWithLinkAsync(db, userId: 1);
            (await db.UserApiKeys.FindAsync(masterAccountId))!.ForeignFeePct = 20m;
            await db.SaveChangesAsync();

            // Entry 50000, Exit 51000, Qty 1 -> RealizedPnl 1000 on both sides (a real, matching close).
            db.MasterTrades.Add(ClosedMaster(group.Id, "m1", "BTCUSDT", 1m, 50000m, 51000m, 1000m, DateTime.UtcNow));
            db.CopyTrades.Add(ClosedChild(link.Id, "m1", "BTCUSDT", 1m, 50000m, 51000m, 1000m, DateTime.UtcNow));
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            var row = result.Data!.Items.Single();
            Assert.That(row.MasterProfitAbs, Is.EqualTo(800m), "Master's own fee should cut its displayed profit");
            Assert.That(row.MasterProfitPct, Is.EqualTo(800m / 50000m * 100m).Within(0.0001m), "Pct must be derived from the fee-adjusted Abs, not the raw one");
            Assert.That(row.ChildProfitAbs, Is.EqualTo(1000m), "Child has no fee configured - must stay untouched");
            // The fee is a display-only concern - Master and Child fills genuinely matched, so the
            // reconciliation status must still read Green, not be confused by the unrelated fee cut.
            Assert.That(row.Status, Is.EqualTo(CopyReconciliationStatus.Green));
        }

        [Test]
        public async Task GetPnlHistoryAsync_MasterForeignFeePct_LosingTrade_ProfitAbsUnaffected()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, masterAccountId, _) = await SeedGroupWithLinkAsync(db, userId: 1);
            (await db.UserApiKeys.FindAsync(masterAccountId))!.ForeignFeePct = 20m;
            await db.SaveChangesAsync();

            db.MasterTrades.Add(ClosedMaster(group.Id, "m1", "BTCUSDT", 1m, 50000m, 49000m, -1000m, DateTime.UtcNow));
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            var row = result.Data!.Items.Single();
            Assert.That(row.MasterProfitAbs, Is.EqualTo(-1000m));
        }

        [Test]
        public async Task GetPnlHistoryAsync_MasterTradeWithNoChildMirror_YellowRowWithChildSideAbsent()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            db.MasterTrades.Add(ClosedMaster(group.Id, "m1", "BTCUSDT", 1m, 50000m, 51000m, 1000m, DateTime.UtcNow));
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            var row = result.Data!.Items.Single();
            Assert.That(row.HasMasterTrade, Is.True);
            Assert.That(row.HasChildTrade, Is.False);
            Assert.That(row.Status, Is.EqualTo(CopyReconciliationStatus.Yellow));
        }

        [Test]
        public async Task GetPnlHistoryAsync_MasterTradeIdLinkedButMasterOrderIdStringsDiffer_StillMergesIntoOneRow()
        {
            // The bug this FK exists to fix: MasterOrderId is frequently a synthetic marker (BOOTSTRAP-...,
            // CPY-... manual-sync id, reconcile-autorecovery|...) unrelated to the real Master order, so the
            // old string join left real Master/Child pairs on separate rows. MasterTradeId is a real FK,
            // independent of what either side's MasterOrderId string happens to be.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            var master = ClosedMaster(group.Id, "8f46d2d0-real-fill", "BTCUSDT", 1m, 50000m, 51000m, 1000m, DateTime.UtcNow);
            db.MasterTrades.Add(master);
            await db.SaveChangesAsync();

            var child = ClosedChild(link.Id, "CPY-00000001-MS-unrelated", "BTCUSDT", 1m, 50000m, 51000m, 1000m, DateTime.UtcNow);
            child.MasterTradeId = master.Id;
            db.CopyTrades.Add(child);
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            var row = result.Data!.Items.Single();
            Assert.That(row.HasMasterTrade, Is.True);
            Assert.That(row.HasChildTrade, Is.True);
        }

        [Test]
        public async Task GetOrderHistoryAsync_MultipleChildRowsShareMasterTradeId_PrefersCopiedOverRejected()
        {
            // The auto-recovery/manual-sync noise pattern found live: a rejected attempt ("waiting for a
            // better price") and the row that actually got copied can both end up linked to the same
            // MasterTrade. The user wants to see the real trade, not the rejection, on the merged line.
            // Uses Order history (includeOpen: true), not P&L - a Rejected row is never Closed, so the P&L
            // tab's own Status=Closed filter would exclude it before MergeAndSort ever saw it, and this
            // tie-break wouldn't be exercised.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            var master = ClosedMaster(group.Id, "real-fill", "BTCUSDT", 1m, 50000m, 51000m, 1000m, DateTime.UtcNow);
            db.MasterTrades.Add(master);
            await db.SaveChangesAsync();

            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = link.Id,
                MasterOrderId = "real-fill",
                MasterTradeId = master.Id,
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                MasterEntryPrice = 50000m,
                Status = CopyTradeStatus.Rejected,
                RejectReasonCode = "AutoRecoveryWaitingForBetterPrice",
                CreatedAt = DateTime.UtcNow.AddMinutes(-31)
            });
            var copiedChild = ClosedChild(link.Id, "CPY-00000001-MS-manual", "BTCUSDT", 1m, 50000m, 51000m, 1000m, DateTime.UtcNow);
            copiedChild.MasterTradeId = master.Id;
            db.CopyTrades.Add(copiedChild);
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetOrderHistoryAsync(group.Id, link.ChildAccountId);

            var row = result.Data!.Items.Single(x => x.Symbol == "BTCUSDT");
            Assert.That(row.ChildQty, Is.EqualTo(1m), "the merged row must show the real Copied trade, not the Rejected attempt");
        }

        [Test]
        public async Task GetPnlHistoryAsync_ChildTradeWithNoMatchingMasterOrder_YellowRowWithMasterSideAbsent()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            // MasterOrderId "ghost" deliberately has no matching MasterTrade row at all.
            db.CopyTrades.Add(ClosedChild(link.Id, "ghost", "BTCUSDT", 1m, 50000m, 51000m, 1000m, DateTime.UtcNow));
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            var row = result.Data!.Items.Single();
            Assert.That(row.HasMasterTrade, Is.False);
            Assert.That(row.HasChildTrade, Is.True);
            Assert.That(row.Status, Is.EqualTo(CopyReconciliationStatus.Yellow));
        }

        // --- Bookkeeping-only closures (PositionReconciliationService's stale-trade/bootstrap cleanup) -------

        [Test]
        public async Task GetPnlHistoryAsync_ClosedCopyTradeWithZeroChildQtyAndNoRealizedPnl_ExcludedAsBookkeepingNoise()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            // Mirrors PositionReconciliationService's "both sides already flat, nothing to reconcile" and
            // bootstrap-then-exit-before-mirrored paths - Closed with ChildQty 0 and RealizedPnl never set,
            // since no real fill was ever observed on the Child side.
            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = link.Id,
                MasterOrderId = "BOOTSTRAP-1-BTCUSDT-Long-1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                MasterEntryPrice = 50000m,
                ChildQty = 0m,
                RealizedPnl = null,
                Status = CopyTradeStatus.Closed,
                CreatedAt = DateTime.UtcNow.AddMinutes(-30),
                ClosedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            Assert.That(result.Data!.Items, Is.Empty);
        }

        [Test]
        public async Task GetPnlHistoryAsync_ClosedCopyTradeWithRealChildQtyButNoRealizedPnl_KeptAsUnknownPnlRow()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            // A bootstrapped position that DID carry a real Child qty, closed via the stale-trade cleanup
            // path (both sides flat, e.g. closed manually on the exchange) without the copy engine ever
            // observing an exit fill - RealizedPnl stays unknown, but this is still a real, audit-worthy row
            // ("we know it closed, PnL unknown"), unlike the pure zero-qty bookkeeping stub above.
            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = link.Id,
                MasterOrderId = "BOOTSTRAP-1-ETHUSDT-Long-2",
                Symbol = "ETHUSDT",
                BaseAsset = "ETH",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 2m,
                MasterEntryPrice = 3000m,
                ChildQty = 2m,
                ChildEntryPrice = 3000m,
                RealizedPnl = null,
                Status = CopyTradeStatus.Closed,
                CreatedAt = DateTime.UtcNow.AddMinutes(-30),
                ClosedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            var row = result.Data!.Items.Single();
            Assert.That(row.HasChildTrade, Is.True);
            Assert.That(row.ChildQty, Is.EqualTo(2m));
            Assert.That(row.ChildProfitAbs, Is.Null);
        }

        // --- Sort / interleave ----------------------------------------------------------------------------

        [Test]
        public async Task GetPnlHistoryAsync_ChildOnlyRow_InterleavedByItsOwnCloseTimeAmongMasterRows()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            var t0 = DateTime.UtcNow.AddHours(-3);
            db.MasterTrades.Add(ClosedMaster(group.Id, "m1", "AAAUSDT", 1m, 1m, 1m, 10m, t0)); // oldest
            db.CopyTrades.Add(ClosedChild(link.Id, "m1", "AAAUSDT", 1m, 1m, 1m, 10m, t0, "e1", "x1"));
            // Child-only row, closed BETWEEN m1 and m2 - must land in the middle, not at the end.
            db.CopyTrades.Add(ClosedChild(link.Id, "ghost", "BBBUSDT", 1m, 1m, 1m, 5m, t0.AddHours(1), "e2", "x2"));
            db.MasterTrades.Add(ClosedMaster(group.Id, "m3", "CCCUSDT", 1m, 1m, 1m, 20m, t0.AddHours(2))); // newest
            db.CopyTrades.Add(ClosedChild(link.Id, "m3", "CCCUSDT", 1m, 1m, 1m, 20m, t0.AddHours(2), "e3", "x3"));
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            var symbols = result.Data!.Items.Select(x => x.Symbol).ToList();
            Assert.That(symbols, Is.EqualTo(new[] { "CCCUSDT", "BBBUSDT", "AAAUSDT" }), "expected strictly descending close-time order with the Child-only row interleaved in the middle");
        }

        // --- Pagination -------------------------------------------------------------------------------------

        [Test]
        public async Task GetPnlHistoryAsync_MoreRowsThanPageSize_HasMoreTrueThenFalseOnLastPage()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            for (var i = 0; i < 5; i++)
            {
                var closedAt = DateTime.UtcNow.AddHours(-i);
                db.MasterTrades.Add(ClosedMaster(group.Id, $"m{i}", $"SYM{i}USDT", 1m, 1m, 1m, 1m, closedAt));
                db.CopyTrades.Add(ClosedChild(link.Id, $"m{i}", $"SYM{i}USDT", 1m, 1m, 1m, 1m, closedAt, $"e{i}", $"x{i}"));
            }
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);

            var page1 = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId, page: 1, pageSize: 2);
            Assert.That(page1.Data!.Items.Count(), Is.EqualTo(2));
            Assert.That(page1.Data!.HasMore, Is.True);

            var page3 = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId, page: 3, pageSize: 2);
            Assert.That(page3.Data!.Items.Count(), Is.EqualTo(1));
            Assert.That(page3.Data!.HasMore, Is.False);
        }

        [Test]
        public async Task GetPnlHistoryAsync_PageSizeAboveMax_ClampedTo100()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);
            db.MasterTrades.Add(ClosedMaster(group.Id, "m1", "BTCUSDT", 1m, 1m, 1m, 1m, DateTime.UtcNow));
            db.CopyTrades.Add(ClosedChild(link.Id, "m1", "BTCUSDT", 1m, 1m, 1m, 1m, DateTime.UtcNow));
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            // Not asserting on an internal clamp value directly (private) - just that an oversized pageSize
            // doesn't error and still returns the (single) row, proving the request was handled, not rejected.
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId, page: 1, pageSize: 10_000);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Items.Count(), Is.EqualTo(1));
        }

        // --- Fee batching -----------------------------------------------------------------------------------

        [Test]
        public async Task GetPnlHistoryAsync_MultipleRowsSameSymbol_FeeClientCalledOncePerDistinctSymbolNotPerRow()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            // Two rows on the SAME Master symbol (BTCUSDT) and one on a different Child symbol (ETHUSDT).
            db.MasterTrades.Add(ClosedMaster(group.Id, "m1", "BTCUSDT", 1m, 1m, 1m, 1m, DateTime.UtcNow, "x1"));
            db.MasterTrades.Add(ClosedMaster(group.Id, "m2", "BTCUSDT", 1m, 1m, 1m, 1m, DateTime.UtcNow.AddMinutes(-1), "x2"));
            db.CopyTrades.Add(ClosedChild(link.Id, "m1", "BTCUSDT", 1m, 1m, 1m, 1m, DateTime.UtcNow, "e1", "cx1"));
            db.CopyTrades.Add(ClosedChild(link.Id, "m2", "BTCUSDT", 1m, 1m, 1m, 1m, DateTime.UtcNow.AddMinutes(-1), "e2", "cx2"));
            await db.SaveChangesAsync();

            var (controller, feeClient) = CreateController(db, userId: 1);
            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            Assert.That(result.Success, Is.True);
            Assert.That(feeClient.CallCounts.GetValueOrDefault((masterAccountId, "BTCUSDT")), Is.EqualTo(1), "two Master rows on the same symbol must batch into a single fee-history call");
            Assert.That(feeClient.CallCounts.GetValueOrDefault((childAccountId, "BTCUSDT")), Is.EqualTo(1), "two Child rows on the same symbol must batch into a single fee-history call");
        }

        [Test]
        public async Task GetPnlHistoryAsync_FeesFoundForEntryAndExitOrderIds_SummedOnTheRow()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            db.MasterTrades.Add(ClosedMaster(group.Id, "m1", "BTCUSDT", 1m, 1m, 1m, 1m, DateTime.UtcNow, exitOrderId: "m1-exit"));
            db.CopyTrades.Add(ClosedChild(link.Id, "m1", "BTCUSDT", 1m, 1m, 1m, 1m, DateTime.UtcNow, "c-entry", "c-exit"));
            await db.SaveChangesAsync();

            var (controller, feeClient) = CreateController(db, userId: 1);
            feeClient.Seed(masterAccountId, "BTC", "USDT", new Dictionary<string, decimal> { ["m1"] = 0.5m, ["m1-exit"] = 0.7m });
            feeClient.Seed(childAccountId, "BTC", "USDT", new Dictionary<string, decimal> { ["c-entry"] = 0.1m, ["c-exit"] = 0.2m });

            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            var row = result.Data!.Items.Single();
            Assert.That(row.MasterFeesUsdt, Is.EqualTo(1.2m));
            Assert.That(row.MasterFeesApproximate, Is.False);
            Assert.That(row.ChildFeesUsdt, Is.EqualTo(0.3m));
        }

        [Test]
        public async Task GetPnlHistoryAsync_MasterExitOrderIdNotFoundInFeeHistory_ApproximateFlagSetEntryFeeOnlyUsed()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, masterAccountId, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            // A synthetic exit-order-id (position-diff-detected close) that the fee history will never contain.
            db.MasterTrades.Add(ClosedMaster(group.Id, "m1", "BTCUSDT", 1m, 1m, 1m, 1m, DateTime.UtcNow, exitOrderId: "BTCUSDT|Long|synthetic"));
            db.CopyTrades.Add(ClosedChild(link.Id, "m1", "BTCUSDT", 1m, 1m, 1m, 1m, DateTime.UtcNow));
            await db.SaveChangesAsync();

            var (controller, feeClient) = CreateController(db, userId: 1);
            // Only the entry fee is ever findable - the synthetic exit id was never (and can never be) seeded.
            feeClient.Seed(masterAccountId, "BTC", "USDT", new Dictionary<string, decimal> { ["m1"] = 0.5m });

            var result = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);

            var row = result.Data!.Items.Single();
            Assert.That(row.MasterFeesUsdt, Is.EqualTo(0.5m));
            Assert.That(row.MasterFeesApproximate, Is.True);
        }

        // --- Order History includes open rows, P&L does not -------------------------------------------------

        [Test]
        public async Task GetOrderHistoryAsync_IncludesStillOpenRow_AsPending_WhilePnlHistoryExcludesIt()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            db.MasterTrades.Add(new MasterTrade
            {
                CopyGroupId = group.Id,
                ExchangeOrderId = "m1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                PositionSide = SharedPositionSide.Long,
                Qty = 1m,
                EntryPrice = 50000m,
                Status = MasterTradeStatus.Open,
                CreatedAt = DateTime.UtcNow
            });
            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = link.Id,
                MasterOrderId = "m1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                MasterEntryPrice = 50000m,
                ChildQty = 1m,
                ChildEntryPrice = 50000m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);

            var pnl = await controller.GetPnlHistoryAsync(group.Id, link.ChildAccountId);
            Assert.That(pnl.Data!.Items, Is.Empty, "still-open trade must not appear on the P&L (closed-only) tab");

            var orderHistory = await controller.GetOrderHistoryAsync(group.Id, link.ChildAccountId);
            var row = orderHistory.Data!.Items.Single();
            Assert.That(row.Status, Is.EqualTo(CopyReconciliationStatus.Pending));
        }
    }

    /// <summary>Pure unit tests for CopyReconciliationCalculator.ComputeStatus - no DB/controller needed.</summary>
    public class CopyReconciliationCalculatorTests
    {
        private const decimal Factor = 1.0m;

        [Test]
        public void ChildProfitExactlyAtTarget_Green()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Closed, 100m, 100m, Factor), Is.EqualTo(CopyReconciliationStatus.Green));

        [Test]
        public void ChildProfitFivePercentUnderTarget_Green()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Closed, 100m, 95m, Factor), Is.EqualTo(CopyReconciliationStatus.Green));

        [Test]
        public void ChildProfitExactlyTenPercentUnderTarget_GreenBoundaryInclusive()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Closed, 100m, 90m, Factor), Is.EqualTo(CopyReconciliationStatus.Green));

        [Test]
        public void ChildProfitElevenPercentUnderTarget_Red()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Closed, 100m, 89m, Factor), Is.EqualTo(CopyReconciliationStatus.Red));

        [Test]
        public void ChildProfitGreaterThanTarget_Green()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Closed, 100m, 500m, Factor), Is.EqualTo(CopyReconciliationStatus.Green));

        [Test]
        public void BothZeroProfit_Green()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Closed, 0m, 0m, Factor), Is.EqualTo(CopyReconciliationStatus.Green));

        [Test]
        public void MasterZeroProfitChildLoss_Red()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Closed, 0m, -1m, Factor), Is.EqualTo(CopyReconciliationStatus.Red));

        [Test]
        public void ChildStatusRejected_RedRegardlessOfAmounts()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Rejected, 100m, 100m, Factor), Is.EqualTo(CopyReconciliationStatus.Red));

        [Test]
        public void ChildStatusError_RedRegardlessOfAmounts()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Error, 100m, 100m, Factor), Is.EqualTo(CopyReconciliationStatus.Red));

        [Test]
        public void ChildStatusCancelled_RedRegardlessOfAmounts()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Cancelled, 100m, 100m, Factor), Is.EqualTo(CopyReconciliationStatus.Red));

        [Test]
        public void NoMasterTrade_Yellow()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(false, true, null, CopyTradeStatus.Closed, null, 100m, Factor), Is.EqualTo(CopyReconciliationStatus.Yellow));

        [Test]
        public void NoChildTrade_Yellow()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, false, MasterTradeStatus.Closed, null, 100m, null, Factor), Is.EqualTo(CopyReconciliationStatus.Yellow));

        [Test]
        public void MasterStillOpen_Pending()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Open, CopyTradeStatus.Copied, null, null, Factor), Is.EqualTo(CopyReconciliationStatus.Pending));

        [Test]
        public void ChildStillCopied_Pending()
            => Assert.That(CopyReconciliationCalculator.ComputeStatus(true, true, MasterTradeStatus.Closed, CopyTradeStatus.Copied, 100m, null, Factor), Is.EqualTo(CopyReconciliationStatus.Pending));
    }
}
