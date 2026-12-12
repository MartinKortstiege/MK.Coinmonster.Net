using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Threading.Channels;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for the Signal-Trading ST-2 ingest pipeline: SignalIngestGate's idempotency gate
    /// (survives a "restart" - a fresh gate instance against the same DB), SignalJournalTelegramDecorator's
    /// level-gated forwarding (mirrors CopyJournalTelegramDecorator's own tests), SignalSourceHostService's
    /// enable/disable lifecycle, and the Manual endpoint's validation.</summary>
    public class SignalIngestTests
    {
        private sealed class FakeSignalJournal : ISignalJournal
        {
            public List<SignalJournalLevel> LoggedLevels { get; } = [];

            public Task LogAsync(int userId, int? signalSourceId, int? signalGroupId, SignalJournalLevel level, SignalJournalEventType eventType, object? before, object? after, CancellationToken ct = default, int? signalTradeId = null)
            {
                LoggedLevels.Add(level);
                return Task.CompletedTask;
            }
        }

        private sealed class FakeTelegramNotifier : ITelegramNotifier
        {
            public List<string> Messages { get; } = [];

            public Task NotifyAsync(string message, CancellationToken ct = default)
            {
                Messages.Add(message);
                return Task.CompletedTask;
            }

            public Task NotifyAsync(string message, string chatId, CancellationToken ct = default) => Task.CompletedTask;
            public Task NotifyLinkAsync(string text, string url, string chatId, CancellationToken ct = default) => Task.CompletedTask;
            public Task<(bool Success, string? Error)> SendTestMessageAsync(string chatId, CancellationToken ct = default) => Task.FromResult<(bool, string?)>((true, null));
            public Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default) => Task.CompletedTask;
        }

        private static (SignalIngestGate Gate, Channel<PublishItem<Signal>> Channel) BuildGate(TrackerContext db)
        {
            var channel = Channel.CreateUnbounded<PublishItem<Signal>>();
            var publishOutput = new ChannelSignalPublishOutput(channel.Writer);
            var journal = new SignalJournal(db);
            return (new SignalIngestGate(db, publishOutput, journal), channel);
        }

        [Test]
        public async Task TryIngestAsync_FirstTime_PublishesAndJournalsReceived()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (gate, channel) = BuildGate(db);

            var signal = new Signal { SignalSourceId = 1, SourceRef = "manual:abc", Action = SignalAction.Open, Symbol = "BTCUSDT" };
            var ingested = await gate.TryIngestAsync(userId: 1, signal);

            Assert.That(ingested, Is.True);
            Assert.That(await db.ProcessedSignalEvents.CountAsync(), Is.EqualTo(1));
            Assert.That(await db.SignalJournalEntries.CountAsync(x => x.EventType == SignalJournalEventType.Received), Is.EqualTo(1));

            Assert.That(channel.Reader.TryRead(out var item), Is.True);
            Assert.That(item!.Data.Single().SourceRef, Is.EqualTo("manual:abc"));
        }

        [Test]
        public async Task TryIngestAsync_FirstTime_JournalsRawPayloadForTheSignalFeed()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (gate, _) = BuildGate(db);

            var signal = new Signal { SignalSourceId = 1, SourceRef = "manual:raw", Action = SignalAction.Open, Symbol = "BTCUSDT", RawPayload = """{"action":"Open","symbol":"BTCUSDT"}""" };
            await gate.TryIngestAsync(userId: 1, signal);

            var entry = await db.SignalJournalEntries.SingleAsync(x => x.EventType == SignalJournalEventType.Received);
            Assert.That(entry.MessageJson, Does.Contain("RawPayload"));
            Assert.That(entry.MessageJson, Does.Contain("BTCUSDT"));
        }

        [Test]
        public async Task TryIngestAsync_DuplicateSourceRef_EvenAfterRestartSimulation_Rejected()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var signal = new Signal { SignalSourceId = 1, SourceRef = "manual:dup", Action = SignalAction.Open, Symbol = "BTCUSDT" };

            var (gate1, _) = BuildGate(db);
            Assert.That(await gate1.TryIngestAsync(userId: 1, signal), Is.True);

            // "Restart simulation" - a brand new gate/journal/channel instance, nothing carried over in
            // process memory, only the same underlying DB - ProcessedSignalEvents is what must actually
            // prevent the repeat, not any in-memory dedup state.
            var (gate2, channel2) = BuildGate(db);
            var second = await gate2.TryIngestAsync(userId: 1, signal);

            Assert.That(second, Is.False);
            Assert.That(await db.ProcessedSignalEvents.CountAsync(), Is.EqualTo(1), "still only one dedup row");
            Assert.That(await db.SignalJournalEntries.CountAsync(x => x.EventType == SignalJournalEventType.Duplicate), Is.EqualTo(1));
            Assert.That(channel2.Reader.TryRead(out _), Is.False, "a duplicate must never reach the channel");
        }

        [Test]
        public async Task SignalJournalTelegramDecorator_InfoLevel_WritesJournalButDoesNotNotify()
        {
            var journal = new FakeSignalJournal();
            var notifier = new FakeTelegramNotifier();
            var decorator = new SignalJournalTelegramDecorator(journal, notifier);

            await decorator.LogAsync(1, 1, null, SignalJournalLevel.Info, SignalJournalEventType.Received, null, null);

            Assert.That(journal.LoggedLevels, Has.Count.EqualTo(1));
            Assert.That(notifier.Messages, Is.Empty);
        }

        [Test]
        public async Task SignalJournalTelegramDecorator_DebugLevel_WritesJournalButDoesNotNotify()
        {
            var journal = new FakeSignalJournal();
            var notifier = new FakeTelegramNotifier();
            var decorator = new SignalJournalTelegramDecorator(journal, notifier);

            await decorator.LogAsync(1, 1, null, SignalJournalLevel.Debug, SignalJournalEventType.Duplicate, null, null);

            Assert.That(journal.LoggedLevels, Has.Count.EqualTo(1));
            Assert.That(notifier.Messages, Is.Empty);
        }

        [TestCase(SignalJournalLevel.Warning)]
        [TestCase(SignalJournalLevel.Error)]
        public async Task SignalJournalTelegramDecorator_WarningOrError_WritesJournalAndNotifies(SignalJournalLevel level)
        {
            var journal = new FakeSignalJournal();
            var notifier = new FakeTelegramNotifier();
            var decorator = new SignalJournalTelegramDecorator(journal, notifier);

            await decorator.LogAsync(1, 1, null, level, SignalJournalEventType.Rejected, null, null);

            Assert.That(journal.LoggedLevels, Has.Count.EqualTo(1));
            Assert.That(notifier.Messages, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task SignalSourceHostService_ManualSource_StartsOnEnable_StopsOnDisable()
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            using (var db = factory.CreateDbContext())
            {
                db.SignalSources.Add(new SignalSource { UserId = 1, SourceType = SignalSourceType.Manual, Label = "M1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }

            var configuration = new ConfigurationBuilder().Build();
            var telegramApiClient = new FakeTelegramBotApiClient();
            // Never actually resolved by this test (the Manual path doesn't touch IServiceScopeFactory at
            // all - only TelegramSignalSource does) - a throwaway DB name is fine here.
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<TrackerContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
            services.AddScoped<ISignalJournal, SignalJournal>();
            var provider = services.BuildServiceProvider();
            var descriptorRegistry = new SignalSourceDescriptorRegistry(new ISignalSourceDescriptor[]
            {
                new ManualSignalSourceDescriptor(),
                new TelegramSignalSourceDescriptor(configuration, telegramApiClient),
                new TradingViewSignalSourceDescriptor()
            });

            var host = new SignalSourceHostService(NullLogger<SignalSourceHostService>.Instance, factory, configuration,
                new TelegramPollingCoordinator(NullLogger<TelegramPollingCoordinator>.Instance, configuration, factory, telegramApiClient),
                telegramApiClient, descriptorRegistry, new SignalSourceConfigProtector(new EphemeralDataProtectionProvider()),
                provider.GetRequiredService<IServiceScopeFactory>(), NullLoggerFactory.Instance);

            await host.ReconcileAsync(CancellationToken.None);

            int sourceId;
            using (var db = factory.CreateDbContext())
            {
                var source = await db.SignalSources.SingleAsync();
                sourceId = source.Id;
                Assert.That(source.Status, Is.EqualTo(SignalSourceStatus.Ok));
            }
            Assert.That(host.IsRunning(sourceId), Is.True, "an enabled Manual source must be started on reconcile");

            using (var db = factory.CreateDbContext())
            {
                var source = await db.SignalSources.SingleAsync(x => x.Id == sourceId);
                source.Enabled = false;
                await db.SaveChangesAsync();
            }

            await host.ReconcileAsync(CancellationToken.None);
            Assert.That(host.IsRunning(sourceId), Is.False, "disabling the source must stop its running instance");
        }

        private static SignalsController CreateSignalsController(TrackerContext db, out Channel<PublishItem<Signal>> channel, int userId = 1)
        {
            var (gate, ch) = BuildGate(db);
            channel = ch;
            var controller = new SignalsController(NullLogger<SignalsController>.Instance, db, gate)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return controller;
        }

        [Test]
        public async Task PostManualSignalAsync_ValidRequest_IngestsSignal()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            db.SignalSources.Add(new SignalSource { Id = 1, UserId = 1, SourceType = SignalSourceType.Manual, Label = "M1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var controller = CreateSignalsController(db, out var channel);
            var result = await controller.PostManualSignalAsync(1, new PostManualSignalRequest { Action = "Open", Symbol = "BTCUSDT", Side = "Long" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            Assert.That(channel.Reader.TryRead(out var item), Is.True);
            var signal = item!.Data.Single();
            Assert.That(signal.SourceRef, Does.StartWith("manual:"));
            Assert.That(signal.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(signal.Side, Is.EqualTo(CryptoExchange.Net.SharedApis.SharedPositionSide.Long));
        }

        [Test]
        public async Task PostManualSignalAsync_SourceNotManual_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            db.SignalSources.Add(new SignalSource { Id = 1, UserId = 1, SourceType = SignalSourceType.Telegram, Label = "T1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var controller = CreateSignalsController(db, out _);
            var result = await controller.PostManualSignalAsync(1, new PostManualSignalRequest { Action = "Open" }, CancellationToken.None);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task PostManualSignalAsync_SourceDisabled_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            db.SignalSources.Add(new SignalSource { Id = 1, UserId = 1, SourceType = SignalSourceType.Manual, Label = "M1", Enabled = false, ConfigJson = "{}", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var controller = CreateSignalsController(db, out _);
            var result = await controller.PostManualSignalAsync(1, new PostManualSignalRequest { Action = "Open" }, CancellationToken.None);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task PostManualSignalAsync_InvalidAction_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            db.SignalSources.Add(new SignalSource { Id = 1, UserId = 1, SourceType = SignalSourceType.Manual, Label = "M1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var controller = CreateSignalsController(db, out _);
            var result = await controller.PostManualSignalAsync(1, new PostManualSignalRequest { Action = "NotARealAction" }, CancellationToken.None);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task PostManualSignalAsync_OtherUsersSource_NotFound()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            db.SignalSources.Add(new SignalSource { Id = 1, UserId = 2, SourceType = SignalSourceType.Manual, Label = "M1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var controller = CreateSignalsController(db, out _, userId: 1);
            var result = await controller.PostManualSignalAsync(1, new PostManualSignalRequest { Action = "Open" }, CancellationToken.None);

            Assert.That(result.Success, Is.False);
        }
    }
}
