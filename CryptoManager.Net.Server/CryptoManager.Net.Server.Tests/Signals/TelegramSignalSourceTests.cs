using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Threading.Channels;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for TelegramSignalSource (TG-2): dedupe via ProcessedSignalEvents, the freshness
    /// window, edit handling (never deduped, never Unparsed), and the poll-health-driven Status/journal
    /// transitions - all against a shared in-memory TrackerContext, no TelegramPollingCoordinator/real
    /// network involved (that seam is covered separately by TelegramPollingCoordinatorTests).</summary>
    public class TelegramSignalSourceTests
    {
        private sealed class FakeTelegramPollingCoordinator : ITelegramPollingCoordinator
        {
            public List<(string Token, long ChatId, ITelegramChatHandler Handler)> Registrations { get; } = new();
            private sealed class NoOpDisposable : IDisposable { public void Dispose() { } }

            public IDisposable RegisterChat(string token, long chatId, ITelegramChatHandler handler)
            {
                Registrations.Add((token, chatId, handler));
                return new NoOpDisposable();
            }
        }

        private sealed class Fixture : IDisposable
        {
            public TelegramSignalSource Source { get; }
            public TestDbContextFactory DbContextFactory { get; }
            public FakeTelegramBotApiClient ApiClient { get; }
            public FakeTelegramPollingCoordinator Coordinator { get; } = new();
            public Channel<PublishItem<Signal>> PublishChannel { get; } = Channel.CreateUnbounded<PublishItem<Signal>>();

            private readonly ServiceProvider _provider;

            public Fixture(int userId = 1, int signalSourceId = 1, long chatId = -100111, TimeSpan? freshnessWindow = null, string token = "tok", TelegramNormalizationRules? normalizationRules = null)
            {
                var dbName = Guid.NewGuid().ToString();
                DbContextFactory = new TestDbContextFactory(dbName);
                ApiClient = new FakeTelegramBotApiClient();

                var services = new ServiceCollection();
                services.AddLogging();
                services.AddDbContext<TrackerContext>(o => o.UseInMemoryDatabase(dbName));
                services.AddScoped<ISignalJournal, SignalJournal>();
                services.AddSingleton<IPublishOutput<Signal>>(new ChannelSignalPublishOutput(PublishChannel.Writer));
                services.AddScoped<SignalIngestGate>();
                _provider = services.BuildServiceProvider();

                Source = new TelegramSignalSource(
                    signalSourceId, userId, chatId, token, freshnessWindow ?? TimeSpan.FromMinutes(10), normalizationRules ?? TelegramNormalizationRules.None,
                    Coordinator, ApiClient, _provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<TelegramSignalSource>.Instance);
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public void Dispose() => _provider.Dispose();
        }

        private static async Task SeedSourceAsync(TrackerContext db, int id, int userId = 1)
        {
            db.Users.Add(new User { Id = userId, Email = $"u{userId}@test.com", Password = "x", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow });
            db.SignalSources.Add(new SignalSource { Id = id, UserId = userId, SourceType = SignalSourceType.Telegram, Label = "T", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow, Status = SignalSourceStatus.Ok });
            await db.SaveChangesAsync();
        }

        private static long NowUnix() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        [Test]
        public async Task HandleMessageAsync_FirstDelivery_JournalsUnparsedAndRecordsProcessedEvent()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            var message = new TelegramFlatMessage(-100111, 501, "buy BTC now", NowUnix(), false);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.ProcessedSignalEvents.CountAsync(x => x.SignalSourceId == 1 && x.SourceRef == "-100111:501"), Is.EqualTo(1));
            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalSourceId == 1);
            Assert.That(journal.EventType, Is.EqualTo(SignalJournalEventType.Unparsed));
            Assert.That(journal.MessageJson, Does.Contain("buy BTC now"));
        }

        [Test]
        public async Task HandleMessageAsync_SameMessageTwice_SecondDeliveryIsDeduped()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            var message = new TelegramFlatMessage(-100111, 501, "buy BTC now", NowUnix(), false);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.ProcessedSignalEvents.CountAsync(x => x.SignalSourceId == 1), Is.EqualTo(1));
            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(x => x.SignalSourceId == 1), Is.EqualTo(1), "a redelivered update must never be journaled twice");
        }

        [Test]
        public async Task HandleMessageAsync_OlderThanFreshnessWindow_JournalsStaleSignalOnly()
        {
            using var fixture = new Fixture(signalSourceId: 1, freshnessWindow: TimeSpan.FromMinutes(10));
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            var staleDate = DateTimeOffset.UtcNow.AddMinutes(-30).ToUnixTimeSeconds();
            var message = new TelegramFlatMessage(-100111, 501, "old signal", staleDate, false);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalSourceId == 1);
            Assert.That(journal.EventType, Is.EqualTo(SignalJournalEventType.StaleSignal));
            Assert.That(await verifyDb.ProcessedSignalEvents.CountAsync(), Is.EqualTo(0), "a stale message is never recorded as processed - never executed, never counted as handled");
        }

        [Test]
        public async Task HandleMessageAsync_WithinFreshnessWindow_NotStale()
        {
            using var fixture = new Fixture(signalSourceId: 1, freshnessWindow: TimeSpan.FromMinutes(10));
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            var recentDate = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds();
            var message = new TelegramFlatMessage(-100111, 501, "recent signal", recentDate, false);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalSourceId == 1);
            Assert.That(journal.EventType, Is.EqualTo(SignalJournalEventType.Unparsed));
        }

        [Test]
        public async Task HandleMessageAsync_Edit_JournalsEditedAndSkipsDedupeEntirely()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            var message = new TelegramFlatMessage(-100111, 501, "corrected text", NowUnix(), false);
            // Same (chatId, messageId) as an edit would carry in real Telegram - never gated by
            // ProcessedSignalEvents (see TelegramSignalSource's own doc comment).
            await fixture.Source.HandleMessageAsync(message, isEdit: true, CancellationToken.None);
            await fixture.Source.HandleMessageAsync(message, isEdit: true, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(x => x.EventType == SignalJournalEventType.Edited), Is.EqualTo(2), "edits are never deduped - each one is its own informational entry");
            Assert.That(await verifyDb.ProcessedSignalEvents.CountAsync(), Is.EqualTo(0), "an edit must never touch the dedupe table used for real ingest");
        }

        [Test]
        public async Task HandleMessageAsync_ChannelPost_CarriesIsChannelPostInThePayload()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            var message = new TelegramFlatMessage(-100111, 501, "channel signal", NowUnix(), IsChannelPost: true);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalSourceId == 1);
            Assert.That(journal.MessageJson, Does.Contain("IsChannelPost").And.Contain("true"));
        }

        [Test]
        public async Task HandleMessageAsync_MatchingEnabledTemplate_IngestsARealSignalInsteadOfUnparsed()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
            {
                await SeedSourceAsync(db, 1);
                db.TelegramParseTemplates.Add(new TelegramParseTemplate { SignalSourceId = 1, Order = 1, Name = "Open", Pattern = "{side} {symbol} Entry {entry}", Action = "Open", Enabled = true, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            var message = new TelegramFlatMessage(-100111, 501, "LONG BTCUSDT Entry 42000", NowUnix(), false);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.ProcessedSignalEvents.CountAsync(x => x.SignalSourceId == 1 && x.SourceRef == "-100111:501"), Is.EqualTo(1), "SignalIngestGate's own dedupe write must claim the SourceRef, not a second parallel write");
            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalSourceId == 1);
            Assert.That(journal.EventType, Is.EqualTo(SignalJournalEventType.Received));

            Assert.That(fixture.PublishChannel.Reader.TryRead(out var item), Is.True);
            var signal = item!.Data.Single();
            Assert.That(signal.Action, Is.EqualTo(SignalAction.Open));
            Assert.That(signal.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(signal.Side, Is.EqualTo(SharedPositionSide.Long));
            Assert.That(signal.EntryPrice, Is.EqualTo(42000m));
            Assert.That(signal.RawPayload, Is.EqualTo("LONG BTCUSDT Entry 42000"));
        }

        [Test]
        public async Task HandleMessageAsync_NoTemplateMatches_FallsBackToUnparsed()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
            {
                await SeedSourceAsync(db, 1);
                db.TelegramParseTemplates.Add(new TelegramParseTemplate { SignalSourceId = 1, Order = 1, Name = "Open", Pattern = "{side} {symbol} Entry {entry}", Action = "Open", Enabled = true, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            var message = new TelegramFlatMessage(-100111, 501, "just chatting, nothing to parse here", NowUnix(), false);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalSourceId == 1);
            Assert.That(journal.EventType, Is.EqualTo(SignalJournalEventType.Unparsed));
            Assert.That(fixture.PublishChannel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task HandleMessageAsync_DisabledTemplate_NeverMatchesFallsBackToUnparsed()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
            {
                await SeedSourceAsync(db, 1);
                db.TelegramParseTemplates.Add(new TelegramParseTemplate { SignalSourceId = 1, Order = 1, Name = "Open", Pattern = "{side} {symbol} Entry {entry}", Action = "Open", Enabled = false, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            var message = new TelegramFlatMessage(-100111, 501, "LONG BTCUSDT Entry 42000", NowUnix(), false);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalSourceId == 1);
            Assert.That(journal.EventType, Is.EqualTo(SignalJournalEventType.Unparsed));
        }

        [Test]
        public async Task HandleMessageAsync_SymbolAliasNormalizationRule_AppliedEndToEnd()
        {
            var rules = new TelegramNormalizationRules(new Dictionary<string, string> { ["BTC"] = "BTCUSDT" }, new Dictionary<string, string>(), false);
            using var fixture = new Fixture(signalSourceId: 1, normalizationRules: rules);
            using (var db = fixture.CreateDbContext())
            {
                await SeedSourceAsync(db, 1);
                db.TelegramParseTemplates.Add(new TelegramParseTemplate { SignalSourceId = 1, Order = 1, Name = "Open", Pattern = "{side} {symbol} Entry {entry}", Action = "Open", Enabled = true, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            var message = new TelegramFlatMessage(-100111, 501, "LONG BTC Entry 42000", NowUnix(), false);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            Assert.That(fixture.PublishChannel.Reader.TryRead(out var item), Is.True);
            Assert.That(item!.Data.Single().Symbol, Is.EqualTo("BTCUSDT"));
        }

        [Test]
        public async Task HandleMessageAsync_NativeReply_SetsRefSourceRefFromReply()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
            {
                await SeedSourceAsync(db, 1);
                db.TelegramParseTemplates.Add(new TelegramParseTemplate { SignalSourceId = 1, Order = 1, Name = "Close", Pattern = "Close {symbol}", Action = "Close", Enabled = true, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            var message = new TelegramFlatMessage(-100111, 501, "Close BTCUSDT", NowUnix(), false, ReplyToMessageId: 400);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            Assert.That(fixture.PublishChannel.Reader.TryRead(out var item), Is.True);
            Assert.That(item!.Data.Single().RefSourceRef, Is.EqualTo("-100111:400"));
        }

        [Test]
        public async Task HandleMessageAsync_NoReply_RefSourceRefComesFromTemplateRefPlaceholder()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
            {
                await SeedSourceAsync(db, 1);
                db.TelegramParseTemplates.Add(new TelegramParseTemplate { SignalSourceId = 1, Order = 1, Name = "Close", Pattern = "Close {symbol} ref:{ref}", Action = "Close", Enabled = true, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            var message = new TelegramFlatMessage(-100111, 501, "Close BTCUSDT ref:manual-ref-1", NowUnix(), false);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            Assert.That(fixture.PublishChannel.Reader.TryRead(out var item), Is.True);
            Assert.That(item!.Data.Single().RefSourceRef, Is.EqualTo("manual-ref-1"));
        }

        [Test]
        public async Task HandleMessageAsync_ReplyAndTemplateRefBothPresent_ReplyWins()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
            {
                await SeedSourceAsync(db, 1);
                db.TelegramParseTemplates.Add(new TelegramParseTemplate { SignalSourceId = 1, Order = 1, Name = "Close", Pattern = "Close {symbol} ref:{ref}", Action = "Close", Enabled = true, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            var message = new TelegramFlatMessage(-100111, 501, "Close BTCUSDT ref:manual-ref-1", NowUnix(), false, ReplyToMessageId: 400);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            Assert.That(fixture.PublishChannel.Reader.TryRead(out var item), Is.True);
            Assert.That(item!.Data.Single().RefSourceRef, Is.EqualTo("-100111:400"), "a native Telegram reply is the highest-priority correlation reference (TG-4 AC #1)");
        }

        [Test]
        public async Task HandleMessageAsync_ReplyToUnknownMessage_StillSetsRefSourceRef()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
            {
                await SeedSourceAsync(db, 1);
                db.TelegramParseTemplates.Add(new TelegramParseTemplate { SignalSourceId = 1, Order = 1, Name = "Close", Pattern = "Close {symbol}", Action = "Close", Enabled = true, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            // The replied-to message_id (999999) was never itself a resolved signal - TG-4 AC #1 says set it
            // anyway; the correlator is what turns a non-matching reference into a clean NoMatch, not this class.
            var message = new TelegramFlatMessage(-100111, 501, "Close BTCUSDT", NowUnix(), false, ReplyToMessageId: 999999);
            await fixture.Source.HandleMessageAsync(message, isEdit: false, CancellationToken.None);

            Assert.That(fixture.PublishChannel.Reader.TryRead(out var item), Is.True);
            Assert.That(item!.Data.Single().RefSourceRef, Is.EqualTo("-100111:999999"));
        }

        [Test]
        public async Task StartAsync_InvalidToken_ReturnsFailureAndNeverRegisters()
        {
            using var fixture = new Fixture();
            fixture.ApiClient.MeResult = new(false, null, "Unauthorized");

            var (success, error) = await fixture.Source.StartAsync(CancellationToken.None);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("Unauthorized"));
            Assert.That(fixture.Coordinator.Registrations, Is.Empty);
        }

        [Test]
        public async Task StartAsync_ValidToken_RegistersWithTheCoordinator()
        {
            using var fixture = new Fixture(chatId: -100111, token: "good-token");
            fixture.ApiClient.MeResult = new(true, new TelegramBotInfo(1, "bot"), null);

            var (success, _) = await fixture.Source.StartAsync(CancellationToken.None);

            Assert.That(success, Is.True);
            Assert.That(fixture.Coordinator.Registrations, Has.Count.EqualTo(1));
            Assert.That(fixture.Coordinator.Registrations[0].Token, Is.EqualTo("good-token"));
            Assert.That(fixture.Coordinator.Registrations[0].ChatId, Is.EqualTo(-100111));
        }

        [Test]
        public async Task OnPollHealthAsync_HardAuthError_SetsStatusErrorWithoutJournaling()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            await fixture.Source.OnPollHealthAsync(success: false, consecutiveFailures: 1, isHardAuthError: true, error: "bot removed", CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var source = await verifyDb.SignalSources.SingleAsync(x => x.Id == 1);
            Assert.That(source.Status, Is.EqualTo(SignalSourceStatus.Error));
            Assert.That(source.LastError, Is.EqualTo("bot removed"));
            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(), Is.EqualTo(0), "a raw connectivity error is surfaced via Status/LastError only, not journaled (would spam the feed on every flap)");
        }

        [Test]
        public async Task OnPollHealthAsync_TwoSoftFailures_DoesNotYetDegrade()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            await fixture.Source.OnPollHealthAsync(false, 1, false, "blip", CancellationToken.None);
            await fixture.Source.OnPollHealthAsync(false, 2, false, "blip", CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var source = await verifyDb.SignalSources.SingleAsync(x => x.Id == 1);
            Assert.That(source.Status, Is.EqualTo(SignalSourceStatus.Ok), "must not degrade before the 3rd consecutive failure");
        }

        [Test]
        public async Task OnPollHealthAsync_ThirdConsecutiveSoftFailure_DegradesAndJournalsOnce()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            await fixture.Source.OnPollHealthAsync(false, 1, false, "blip", CancellationToken.None);
            await fixture.Source.OnPollHealthAsync(false, 2, false, "blip", CancellationToken.None);
            await fixture.Source.OnPollHealthAsync(false, 3, false, "blip", CancellationToken.None);
            await fixture.Source.OnPollHealthAsync(false, 4, false, "blip", CancellationToken.None); // still failing - must not re-journal

            using var verifyDb = fixture.CreateDbContext();
            var source = await verifyDb.SignalSources.SingleAsync(x => x.Id == 1);
            Assert.That(source.Status, Is.EqualTo(SignalSourceStatus.Degraded));
            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(x => x.EventType == SignalJournalEventType.SourcePollDegraded), Is.EqualTo(1), "an ongoing degraded period must not re-journal every poll");
        }

        [Test]
        public async Task OnPollHealthAsync_RecoversAfterDegraded_SetsOkAndJournalsRecovered()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            await fixture.Source.OnPollHealthAsync(false, 1, false, "blip", CancellationToken.None);
            await fixture.Source.OnPollHealthAsync(false, 2, false, "blip", CancellationToken.None);
            await fixture.Source.OnPollHealthAsync(false, 3, false, "blip", CancellationToken.None);
            await fixture.Source.OnPollHealthAsync(true, 0, false, null, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var source = await verifyDb.SignalSources.SingleAsync(x => x.Id == 1);
            Assert.That(source.Status, Is.EqualTo(SignalSourceStatus.Ok));
            Assert.That(source.LastError, Is.Null);
            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(x => x.EventType == SignalJournalEventType.SourcePollRecovered), Is.EqualTo(1));
        }

        [Test]
        public async Task OnPollHealthAsync_AlreadyHealthy_DoesNotWriteOrJournalOnEverySuccess()
        {
            using var fixture = new Fixture(signalSourceId: 1);
            using (var db = fixture.CreateDbContext())
                await SeedSourceAsync(db, 1);

            await fixture.Source.OnPollHealthAsync(true, 0, false, null, CancellationToken.None);
            await fixture.Source.OnPollHealthAsync(true, 0, false, null, CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(), Is.EqualTo(0), "a source that was already Ok must not journal/write on every routine healthy poll");
        }
    }
}
