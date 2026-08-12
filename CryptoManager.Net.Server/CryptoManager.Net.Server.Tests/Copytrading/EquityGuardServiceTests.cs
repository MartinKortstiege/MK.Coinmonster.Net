using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Email;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class EquityGuardServiceTests
    {
        private class FakeEmailSender : IEmailSender
        {
            public List<(string ToEmail, string Subject, string HtmlBody)> Sent { get; } = new();

            public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default)
            {
                Sent.Add((toEmail, subject, htmlBody));
                return Task.CompletedTask;
            }
        }

        private class FakeTelegramNotifier : ITelegramNotifier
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
            public EquityGuardService Service { get; }
            public FakeExchangeState ExchangeState { get; }
            public TestDbContextFactory DbContextFactory { get; }
            public FakeEmailSender EmailSender { get; } = new();
            public FakeTelegramNotifier TelegramNotifier { get; } = new();
            public IServiceHeartbeatTracker HeartbeatTracker { get; } = new ServiceHeartbeatTracker();

            private readonly ServiceProvider _provider;

            public Fixture(string? dbName = null)
            {
                dbName ??= Guid.NewGuid().ToString();
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddDbContext<TrackerContext>(o => o.UseInMemoryDatabase(dbName));
                services.AddScoped<ICopyJournal, CopyJournal>();
                _provider = services.BuildServiceProvider();

                DbContextFactory = new TestDbContextFactory(dbName);
                ExchangeState = new FakeExchangeState();

                var configuration = new ConfigurationBuilder().Build();

                Service = new EquityGuardService(
                    NullLogger<EquityGuardService>.Instance,
                    configuration,
                    DbContextFactory,
                    new FakeChildTradingClientFactory(ExchangeState),
                    _provider.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(),
                    TelegramNotifier,
                    EmailSender,
                    HeartbeatTracker);
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public void Dispose() => _provider.Dispose();
        }

        private static async Task<(int GroupId, int LinkId, int ChildAccountId, int UserId)> SeedGroupWithLinkAsync(
            TrackerContext db, bool equityGuardEnabled = true, decimal? maxLossPct = null, decimal? maxLossAbs = null,
            bool copyingStopped = false, int? lastWarnedTier = null,
            bool notifyAlertEmail = true, bool notifyAlertTelegram = true, string? telegramChatId = "chat-1", string? telegramAlertsTopicId = null)
        {
            var user = new User { Email = "user@test.com", Password = "x", NotifyAlertEmail = notifyAlertEmail, NotifyAlertTelegram = notifyAlertTelegram, TelegramChatId = telegramChatId, TelegramAlertsTopicId = telegramAlertsTopicId };
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var master = new UserApiKey { UserId = user.Id, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = user.Id, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = user.Id, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink
            {
                CopyGroupId = group.Id,
                ChildAccountId = child.Id,
                Factor = 1.0m,
                Enabled = true,
                EquityGuardEnabled = equityGuardEnabled,
                EquityGuardMaxLossPct = maxLossPct,
                EquityGuardMaxLossAbs = maxLossAbs,
                CopyingStopped = copyingStopped,
                EquityGuardLastWarnedTier = lastWarnedTier
            };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, child.Id, user.Id);
        }

        private static SharedPosition Position(string baseAsset, string quoteAsset, decimal size, SharedPositionSide side, decimal unrealizedPnl, decimal entryPrice = 100m)
            => new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset), $"{baseAsset}{quoteAsset}", size, DateTime.UtcNow)
            { PositionSide = side, UnrealizedPnl = unrealizedPnl, AverageOpenPrice = entryPrice };

        [Test]
        public async Task SweepAllAsync_LossPctBreach_ClosesPositionsAndStopsCopying()
        {
            using var fixture = new Fixture();
            int groupId, linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, childAccountId, _) = await SeedGroupWithLinkAsync(db, maxLossPct: 10m);

            fixture.ExchangeState.EquityByAccountId[childAccountId] = 1000m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, unrealizedPnl: -150m)); // 15% of 1000 > 10%

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.CopyingStopped, Is.True);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1));
            var order = fixture.ExchangeState.Orders[0];
            Assert.That(order.Side, Is.EqualTo(SharedOrderSide.Sell)); // closing a Long
            Assert.That(order.Quantity, Is.EqualTo(1m));

            var journal = await verifyDb.CopyJournalEntries.SingleAsync(x => x.CopyGroupId == groupId);
            Assert.That(journal.EventType, Is.EqualTo(CopyJournalEventType.EquityGuardTriggered));
            Assert.That(journal.Level, Is.EqualTo(CopyJournalLevel.Error));

            Assert.That(fixture.EmailSender.Sent, Has.Count.EqualTo(1));
            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(1));
            Assert.That(fixture.TelegramNotifier.Sent[0].TopicId, Is.Null, "no Alerts topic configured - message goes to the chat's default/General thread");
        }

        [Test]
        public async Task SweepAllAsync_AlertsTopicConfigured_TelegramSendCarriesItRegardlessOfGroup()
        {
            // TG "Telegram-Themen": the Alert category is deliberately group-independent - every CopyGroup's
            // Equityguard alerts share the one User.TelegramAlertsTopicId, unlike CopyGroup.TelegramTopicId's
            // per-group Close-category routing.
            using var fixture = new Fixture();
            int childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, childAccountId, _) = await SeedGroupWithLinkAsync(db, maxLossPct: 10m, telegramAlertsTopicId: "999");

            fixture.ExchangeState.EquityByAccountId[childAccountId] = 1000m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, unrealizedPnl: -150m));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.Sent, Has.Count.EqualTo(1));
            Assert.That(fixture.TelegramNotifier.Sent[0].TopicId, Is.EqualTo("999"));
        }

        [Test]
        public async Task SweepAllAsync_LossAbsBreach_TriggersEvenWithoutPctThreshold()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, childAccountId, _) = await SeedGroupWithLinkAsync(db, maxLossAbs: 100m);

            // No equity configured - the abs trigger must not depend on GetTotalEquityAsync at all.
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Short, unrealizedPnl: -120m));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.CopyingStopped, Is.True);
            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1));
            Assert.That(fixture.ExchangeState.Orders[0].Side, Is.EqualTo(SharedOrderSide.Buy)); // closing a Short
        }

        [Test]
        public async Task SweepAllAsync_LossBelowThreshold_DoesNotTrigger()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, childAccountId, _) = await SeedGroupWithLinkAsync(db, maxLossPct: 10m);

            fixture.ExchangeState.EquityByAccountId[childAccountId] = 1000m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, unrealizedPnl: -20m)); // 2%

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.CopyingStopped, Is.False);
            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
        }

        [Test]
        public async Task SweepAllAsync_WithinWarningBand_SendsWarningWithoutClosingOrStopping()
        {
            using var fixture = new Fixture();
            int groupId, linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, childAccountId, _) = await SeedGroupWithLinkAsync(db, maxLossPct: 10m);

            fixture.ExchangeState.EquityByAccountId[childAccountId] = 1000m;
            // Loss = 95 -> 9.5% of 1000 -> 5% headroom left before the 10% threshold -> tier 5.
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, unrealizedPnl: -95m));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.CopyingStopped, Is.False);
            Assert.That(link.EquityGuardLastWarnedTier, Is.EqualTo(5));
            Assert.That(fixture.ExchangeState.Orders, Is.Empty);

            var journal = await verifyDb.CopyJournalEntries.SingleAsync(x => x.CopyGroupId == groupId);
            Assert.That(journal.EventType, Is.EqualTo(CopyJournalEventType.EquityGuardWarning));
            Assert.That(fixture.EmailSender.Sent, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task SweepAllAsync_WarningAlreadySentForSameTier_DoesNotResendOnNextSweep()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, childAccountId, _) = await SeedGroupWithLinkAsync(db, maxLossPct: 10m, lastWarnedTier: 5);

            fixture.ExchangeState.EquityByAccountId[childAccountId] = 1000m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, unrealizedPnl: -95m));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.CopyJournalEntries.CountAsync(), Is.EqualTo(0));
            Assert.That(fixture.EmailSender.Sent, Is.Empty);
        }

        [Test]
        public async Task SweepAllAsync_LossRecoversAwayFromThreshold_ClearsWarningTier()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, childAccountId, _) = await SeedGroupWithLinkAsync(db, maxLossPct: 10m, lastWarnedTier: 5);

            fixture.ExchangeState.EquityByAccountId[childAccountId] = 1000m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, unrealizedPnl: 50m)); // now profitable

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.EquityGuardLastWarnedTier, Is.Null);
        }

        [Test]
        public async Task SweepAllAsync_EquityGuardDisabled_SkipsLinkEntirely()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, childAccountId, _) = await SeedGroupWithLinkAsync(db, equityGuardEnabled: false, maxLossPct: 1m);

            fixture.ExchangeState.EquityByAccountId[childAccountId] = 1000m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, unrealizedPnl: -900m));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.CopyingStopped, Is.False);
            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
        }

        [Test]
        public async Task SweepAllAsync_AlreadyCopyingStopped_SkipsLinkEntirely()
        {
            using var fixture = new Fixture();
            int linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, childAccountId, _) = await SeedGroupWithLinkAsync(db, maxLossPct: 1m, copyingStopped: true);

            fixture.ExchangeState.EquityByAccountId[childAccountId] = 1000m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, unrealizedPnl: -900m));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            // No new close orders placed a second time - already stopped, nothing left for the guard to do.
            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
        }

        [Test]
        public async Task SweepAllAsync_UserOptedOutOfAlerts_DoesNotSendEitherChannel()
        {
            using var fixture = new Fixture();
            int childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, childAccountId, _) = await SeedGroupWithLinkAsync(db, maxLossPct: 10m, notifyAlertEmail: false, notifyAlertTelegram: false);

            fixture.ExchangeState.EquityByAccountId[childAccountId] = 1000m;
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, unrealizedPnl: -150m));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            Assert.That(fixture.EmailSender.Sent, Is.Empty);
            Assert.That(fixture.TelegramNotifier.Sent, Is.Empty);
        }

        [Test]
        public async Task ExecuteAsync_RecordsAHeartbeatEachLoopIteration()
        {
            // Regression guard for the reliability watchdog (doc/Feature Reliability Monitoring/IMPROVEMENTS.md) -
            // every ExecuteAsync loop iteration, successful or not, must record that this service is alive.
            // Runs the real ExecuteAsync loop briefly (not SweepAllAsync directly) since the heartbeat is
            // recorded in the loop itself, after the sweep's own try/catch, so it fires regardless of whether
            // the sweep succeeded.
            using var fixture = new Fixture();
            using var cts = new CancellationTokenSource();
            var task = fixture.Service.ExecuteAsync(cts.Token);

            await Task.Delay(TimeSpan.FromMilliseconds(200));
            cts.Cancel();
            await task;

            Assert.That(fixture.HeartbeatTracker.GetHeartbeats(), Contains.Key(ServiceHeartbeatNames.EquityGuard));
        }
    }
}
