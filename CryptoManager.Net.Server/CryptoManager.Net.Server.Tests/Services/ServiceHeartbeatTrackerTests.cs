using CryptoManager.Net.Services;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Services
{
    public class ServiceHeartbeatTrackerTests
    {
        [Test]
        public void RecordHeartbeat_ThenGetHeartbeats_ContainsTheServiceWithARecentTimestamp()
        {
            var tracker = new ServiceHeartbeatTracker();
            var before = DateTime.UtcNow;

            tracker.RecordHeartbeat("Foo");

            var after = DateTime.UtcNow;
            var heartbeats = tracker.GetHeartbeats();
            Assert.That(heartbeats, Contains.Key("Foo"));
            Assert.That(heartbeats["Foo"], Is.InRange(before, after));
        }

        [Test]
        public void GetHeartbeats_ServiceNeverRecorded_IsAbsentFromTheSnapshot()
        {
            var tracker = new ServiceHeartbeatTracker();
            tracker.RecordHeartbeat("Foo");

            Assert.That(tracker.GetHeartbeats(), Does.Not.ContainKey("Bar"));
        }

        [Test]
        public void RecordHeartbeat_TwoDifferentServices_TrackedIndependently()
        {
            var tracker = new ServiceHeartbeatTracker();

            tracker.RecordHeartbeat("Foo");
            tracker.RecordHeartbeat("Bar");

            var heartbeats = tracker.GetHeartbeats();
            Assert.That(heartbeats, Contains.Key("Foo"));
            Assert.That(heartbeats, Contains.Key("Bar"));
        }

        [Test]
        public async Task RecordHeartbeat_CalledTwice_LaterCallWins()
        {
            var tracker = new ServiceHeartbeatTracker();

            tracker.RecordHeartbeat("Foo");
            var first = tracker.GetHeartbeats()["Foo"];

            await Task.Delay(20);
            tracker.RecordHeartbeat("Foo");
            var second = tracker.GetHeartbeats()["Foo"];

            Assert.That(second, Is.GreaterThan(first));
        }
    }
}
