using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Email;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    /// <summary>
    /// Coverage for the Copytrading "position closed" Email/Telegram notification (Profile page's
    /// NotifyCloseEmail/NotifyCloseTelegram toggles, both default off) - fires from
    /// CopyTradeExecutor.HandleExitFilledAsync's full-close branch only, with a return-on-notional ROI%
    /// (CopyTrade has no Leverage field for a return-on-margin figure like FuturesController.Margin()).
    /// </summary>
    public class CopyCloseNotificationTests
    {
        private sealed class CapturingEmailSender : IEmailSender
        {
            public List<(string ToEmail, string Subject, string HtmlBody)> Sent { get; } = [];

            public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default)
            {
                Sent.Add((toEmail, subject, htmlBody));
                return Task.CompletedTask;
            }
        }

        private sealed class CapturingTelegramNotifier : ITelegramNotifier
        {
            public List<(string PhotoUrl, string Caption, string ChatId, string? TopicId)> PhotoSent { get; } = [];

            public Task NotifyAsync(string message, CancellationToken ct = default) => Task.CompletedTask;
            public Task NotifyAsync(string message, string chatId, CancellationToken ct = default) => Task.CompletedTask;
            public Task NotifyLinkAsync(string text, string url, string chatId, CancellationToken ct = default) => Task.CompletedTask;
            public Task<(bool Success, string? Error)> SendTestMessageAsync(string chatId, CancellationToken ct = default) => Task.FromResult<(bool, string?)>((true, null));

            public Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default)
                => NotifyWithPhotoAsync(photoUrl, caption, chatId, topicId: null, ct);

            public Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, string? topicId, CancellationToken ct = default)
            {
                PhotoSent.Add((photoUrl, caption, chatId, topicId));
                return Task.CompletedTask;
            }
        }

        private static async Task<(int UserId, int GroupId, int LinkId)> SeedUserGroupWithLinkAsync(TrackerContext db, bool notifyCloseEmail, bool notifyCloseTelegram, string? telegramTopicId = null)
        {
            var user = new User
            {
                Email = "trader@test.com",
                Password = "hash",
                EmailConfirmed = true,
                TelegramChatId = "12345",
                NotifyCloseEmail = notifyCloseEmail,
                NotifyCloseTelegram = notifyCloseTelegram,
                CreateTime = DateTime.UtcNow,
                UpdateTime = DateTime.UtcNow
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var master = new UserApiKey { UserId = user.Id, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = user.Id, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = user.Id, Name = "G", MasterAccountId = master.Id, TelegramTopicId = telegramTopicId, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = true };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (user.Id, group.Id, link.Id);
        }

        private static CopyTradeExecutor BuildExecutor(TrackerContext db, FakeExchangeState state, IEmailSender emailSender, ITelegramNotifier telegramNotifier)
        {
            var configuration = new ConfigurationBuilder().Build();
            var accountResolver = new AccountResolver(db);
            var copyJournal = new CopyJournal(db);
            var clientFactory = new FakeChildTradingClientFactory(state);
            var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
            var positionCloseNotifier = new PositionCloseNotifier(db, emailSender, telegramNotifier, NullLogger<PositionCloseNotifier>.Instance);
            return new CopyTradeExecutor(db, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, positionCloseNotifier);
        }

        [Test]
        public async Task HandleExitFilledAsync_FullClose_BothTogglesOn_SendsEmailAndTelegramWithCorrectFormat()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (userId, groupId, linkId) = await SeedUserGroupWithLinkAsync(db, notifyCloseEmail: true, notifyCloseTelegram: true);

            var trade = new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "m1",
                Symbol = "DOGEUSDT",
                BaseAsset = "DOGE",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 100m,
                MasterEntryPrice = 0.20m,
                ChildQty = 100m,
                ChildEntryPrice = 0.20m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            };
            db.CopyTrades.Add(trade);
            await db.SaveChangesAsync();

            var emailSender = new CapturingEmailSender();
            var telegramNotifier = new CapturingTelegramNotifier();
            var executor = BuildExecutor(db, new FakeExchangeState(), emailSender, telegramNotifier);

            // Exit at 0.206 -> realizedPnl = (0.206 - 0.20) * 100 = 0.60, notional = 0.20*100 = 20 -> ROI 3%
            await executor.HandleExitFilledAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId,
                Symbol = "DOGEUSDT",
                BaseAsset = "DOGE",
                QuoteAsset = "USDT",
                Type = MasterEventType.ExitFilled,
                Qty = 100m,
                Price = 0.206m,
                PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            Assert.That(emailSender.Sent, Has.Count.EqualTo(1));
            Assert.That(emailSender.Sent[0].ToEmail, Is.EqualTo("trader@test.com"));
            Assert.That(emailSender.Sent[0].HtmlBody, Does.Contain("DOGEUSDT wurde geschlossen"));
            Assert.That(emailSender.Sent[0].HtmlBody, Does.Contain("0,60$"));
            Assert.That(emailSender.Sent[0].HtmlBody, Does.Contain("3,0%"));
            Assert.That(emailSender.Sent[0].HtmlBody, Does.Contain("cryptocurrency-icons").And.Contain("/doge.png"));

            Assert.That(telegramNotifier.PhotoSent, Has.Count.EqualTo(1));
            Assert.That(telegramNotifier.PhotoSent[0].ChatId, Is.EqualTo("12345"));
            Assert.That(telegramNotifier.PhotoSent[0].Caption, Is.EqualTo("DOGEUSDT wurde geschlossen\nGewinn: 0,60$ / 3,0%"));
            Assert.That(telegramNotifier.PhotoSent[0].PhotoUrl, Does.Contain("/doge.png"));
        }

        [Test]
        public async Task HandleExitFilledAsync_FullClose_GroupHasTelegramTopicId_NotificationCarriesIt()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (userId, groupId, linkId) = await SeedUserGroupWithLinkAsync(db, notifyCloseEmail: false, notifyCloseTelegram: true, telegramTopicId: "555");

            var trade = new CopyTrade
            {
                CopyLinkId = linkId,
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
            };
            db.CopyTrades.Add(trade);
            await db.SaveChangesAsync();

            var telegramNotifier = new CapturingTelegramNotifier();
            var executor = BuildExecutor(db, new FakeExchangeState(), new CapturingEmailSender(), telegramNotifier);

            await executor.HandleExitFilledAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT",
                Type = MasterEventType.ExitFilled, Qty = 1m, Price = 55000m, PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            Assert.That(telegramNotifier.PhotoSent, Has.Count.EqualTo(1));
            Assert.That(telegramNotifier.PhotoSent[0].TopicId, Is.EqualTo("555"));
        }

        [Test]
        public async Task HandleExitFilledAsync_FullClose_TogglesOff_SendsNothing()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (userId, groupId, linkId) = await SeedUserGroupWithLinkAsync(db, notifyCloseEmail: false, notifyCloseTelegram: false);

            var trade = new CopyTrade
            {
                CopyLinkId = linkId,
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
            };
            db.CopyTrades.Add(trade);
            await db.SaveChangesAsync();

            var emailSender = new CapturingEmailSender();
            var telegramNotifier = new CapturingTelegramNotifier();
            var executor = BuildExecutor(db, new FakeExchangeState(), emailSender, telegramNotifier);

            await executor.HandleExitFilledAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT",
                Type = MasterEventType.ExitFilled, Qty = 1m, Price = 55000m, PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            Assert.That(emailSender.Sent, Is.Empty);
            Assert.That(telegramNotifier.PhotoSent, Is.Empty);
        }

        [Test]
        public async Task HandleExitFilledAsync_PartialClose_TogglesOn_SendsNothingYet()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (userId, groupId, linkId) = await SeedUserGroupWithLinkAsync(db, notifyCloseEmail: true, notifyCloseTelegram: true);

            var trade = new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "m1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 2m,
                MasterEntryPrice = 50000m,
                ChildQty = 2m,
                ChildEntryPrice = 50000m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            };
            db.CopyTrades.Add(trade);
            await db.SaveChangesAsync();

            var emailSender = new CapturingEmailSender();
            var telegramNotifier = new CapturingTelegramNotifier();
            var executor = BuildExecutor(db, new FakeExchangeState(), emailSender, telegramNotifier);

            // Closes only 1 of the 2 - a partial close, must not notify.
            await executor.HandleExitFilledAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT",
                Type = MasterEventType.ExitFilled, Qty = 1m, Price = 51000m, PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            Assert.That(emailSender.Sent, Is.Empty);
            Assert.That(telegramNotifier.PhotoSent, Is.Empty);
        }
    }
}
