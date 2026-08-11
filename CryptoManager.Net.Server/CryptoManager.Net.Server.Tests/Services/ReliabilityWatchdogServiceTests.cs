using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Services
{
    public class ReliabilityWatchdogServiceTests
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
            public ReliabilityWatchdogService Service { get; }
            public ServiceHeartbeatTracker Tracker { get; } = new();
            public FakeTelegramNotifier TelegramNotifier { get; } = new();
            public ReliabilityMonitoringOptions Options { get; }

            private static readonly Dictionary<string, string> ConfigKeyByServiceName = new()
            {
                [ServiceHeartbeatNames.CopyEngine] = "Reliability:CopyEngineStalenessThresholdSeconds",
                [ServiceHeartbeatNames.PositionReconciliation] = "Reliability:PositionReconciliationStalenessThresholdSeconds",
                [ServiceHeartbeatNames.EquityGuard] = "Reliability:EquityGuardStalenessThresholdSeconds",
                [ServiceHeartbeatNames.MasterTracker] = "Reliability:MasterTrackerStalenessThresholdSeconds",
                [ServiceHeartbeatNames.SignalEngine] = "Reliability:SignalEngineStalenessThresholdSeconds",
                [ServiceHeartbeatNames.SignalGuard] = "Reliability:SignalGuardStalenessThresholdSeconds",
                [ServiceHeartbeatNames.SignalReconciliation] = "Reliability:SignalReconciliationStalenessThresholdSeconds",
            };

            /// <summary>Every service defaults to a 3600s (1h) threshold - large enough that a
            /// never-heartbeated service can never spuriously trip within a test's real runtime - so a test
            /// can isolate exactly the one service it cares about via thresholdOverridesSeconds without the
            /// other 3 (which never get an explicit RecordHeartbeat call) also going stale.</summary>
            public Fixture(Dictionary<string, int>? thresholdOverridesSeconds = null, DateTime? startedAtUtc = null)
            {
                var configValues = ConfigKeyByServiceName.Values.ToDictionary(key => key, _ => (string?)"3600");
                foreach (var (serviceName, seconds) in thresholdOverridesSeconds ?? new Dictionary<string, int>())
                    configValues[ConfigKeyByServiceName[serviceName]] = seconds.ToString();

                var configuration = new ConfigurationBuilder().AddInMemoryCollection(configValues).Build();
                Options = new ReliabilityMonitoringOptions(configuration, startedAtUtc ?? DateTime.UtcNow);
                Service = new ReliabilityWatchdogService(NullLogger<ReliabilityWatchdogService>.Instance, Tracker, Options, TelegramNotifier);
            }
        }

        [Test]
        public async Task CheckAllAsync_FreshHeartbeats_SendsNoAlert()
        {
            var fixture = new Fixture();
            foreach (var name in fixture.Options.StalenessThresholds.Keys)
                fixture.Tracker.RecordHeartbeat(name);

            await fixture.Service.CheckAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.AdminChatSent, Is.Empty);
        }

        [Test]
        public async Task CheckAllAsync_HeartbeatAgedPastThreshold_SendsExactlyOneAlert()
        {
            // thresholdSeconds=0 for CopyEngine only - the other 3 keep the safe 3600s default, so their
            // own never-heartbeated state can't spuriously trip within this test.
            var fixture = new Fixture(new Dictionary<string, int> { [ServiceHeartbeatNames.CopyEngine] = 0 });
            fixture.Tracker.RecordHeartbeat(ServiceHeartbeatNames.CopyEngine);
            await Task.Delay(10); // ensure strictly > 0s old

            await fixture.Service.CheckAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.AdminChatSent, Has.Count.EqualTo(1));
            Assert.That(fixture.TelegramNotifier.AdminChatSent[0], Does.Contain(ServiceHeartbeatNames.CopyEngine));
        }

        [Test]
        public async Task CheckAllAsync_StillStaleOnNextCheck_DoesNotSendADuplicateAlert()
        {
            var fixture = new Fixture(new Dictionary<string, int> { [ServiceHeartbeatNames.CopyEngine] = 0 });
            fixture.Tracker.RecordHeartbeat(ServiceHeartbeatNames.CopyEngine);
            await Task.Delay(10);

            await fixture.Service.CheckAllAsync(CancellationToken.None);
            await fixture.Service.CheckAllAsync(CancellationToken.None);
            await fixture.Service.CheckAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.AdminChatSent, Has.Count.EqualTo(1), "an ongoing stale period must not re-alert every tick");
        }

        [Test]
        public async Task CheckAllAsync_RecoversAfterBeingStale_SendsExactlyOneRecoveryAlertAndClearsStale()
        {
            // 1s threshold (the config's smallest whole-second granularity) - real but short delays, on the
            // same service instance throughout so its _currentlyStale bookkeeping genuinely carries across
            // the stale -> fresh transition (the actual behavior being tested).
            var fixture = new Fixture(new Dictionary<string, int> { [ServiceHeartbeatNames.CopyEngine] = 1 });
            fixture.Tracker.RecordHeartbeat(ServiceHeartbeatNames.CopyEngine);
            await Task.Delay(TimeSpan.FromSeconds(1.2));

            await fixture.Service.CheckAllAsync(CancellationToken.None);
            Assert.That(fixture.TelegramNotifier.AdminChatSent, Has.Count.EqualTo(1), "should have gone stale");

            fixture.Tracker.RecordHeartbeat(ServiceHeartbeatNames.CopyEngine); // heals it - fresh again, well under the 1s threshold
            await fixture.Service.CheckAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.AdminChatSent, Has.Count.EqualTo(2), "exactly one additional (recovery) alert");
            Assert.That(fixture.TelegramNotifier.AdminChatSent[1], Does.Contain(ServiceHeartbeatNames.CopyEngine));

            // Checking again while still fresh must not send anything further.
            await fixture.Service.CheckAllAsync(CancellationToken.None);
            Assert.That(fixture.TelegramNotifier.AdminChatSent, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task CheckAllAsync_NeverHeartbeatedYet_TreatedAsStaleFromWatchdogStartTime()
        {
            var startedAt = DateTime.UtcNow.AddSeconds(-120);
            var fixture = new Fixture(
                thresholdOverridesSeconds: new Dictionary<string, int>
                {
                    [ServiceHeartbeatNames.CopyEngine] = 60,
                    [ServiceHeartbeatNames.PositionReconciliation] = 60,
                    [ServiceHeartbeatNames.EquityGuard] = 60,
                    [ServiceHeartbeatNames.MasterTracker] = 60,
                    [ServiceHeartbeatNames.SignalEngine] = 60,
                    [ServiceHeartbeatNames.SignalGuard] = 60,
                    [ServiceHeartbeatNames.SignalReconciliation] = 60,
                },
                startedAtUtc: startedAt);
            // No RecordHeartbeat call at all for any service - watchdog "started" 120s ago, threshold is 60s.

            await fixture.Service.CheckAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.AdminChatSent, Has.Count.EqualTo(fixture.Options.StalenessThresholds.Count),
                "every tracked service with zero heartbeats, once older than the threshold relative to watchdog start, must alert exactly once each");
        }

        [Test]
        public async Task CheckAllAsync_NeverHeartbeatedYet_WithinGracePeriod_SendsNoAlert()
        {
            var fixture = new Fixture(startedAtUtc: DateTime.UtcNow);
            // Watchdog just started "now", well within every (default 3600s) threshold - no false positive at boot.

            await fixture.Service.CheckAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.AdminChatSent, Is.Empty);
        }

        [Test]
        public async Task CheckAllAsync_OneServiceStale_DoesNotAffectAnotherFreshService()
        {
            var fixture = new Fixture(new Dictionary<string, int> { [ServiceHeartbeatNames.CopyEngine] = 0 });
            fixture.Tracker.RecordHeartbeat(ServiceHeartbeatNames.CopyEngine);
            await Task.Delay(10);
            fixture.Tracker.RecordHeartbeat(ServiceHeartbeatNames.PositionReconciliation); // fresh, 3600s threshold - never stale here

            await fixture.Service.CheckAllAsync(CancellationToken.None);

            Assert.That(fixture.TelegramNotifier.AdminChatSent, Has.Count.EqualTo(1));
            Assert.That(fixture.TelegramNotifier.AdminChatSent[0], Does.Contain(ServiceHeartbeatNames.CopyEngine));
            Assert.That(fixture.TelegramNotifier.AdminChatSent[0], Does.Not.Contain(ServiceHeartbeatNames.PositionReconciliation));
        }
    }
}
