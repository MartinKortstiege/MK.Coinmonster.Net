using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopyJournalTests
    {
        [Test]
        public async Task LogAsync_PersistsEntryWithTimestampAndSerializedBeforeAfter()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var journal = new CopyJournal(dbContext);
            var before = DateTime.UtcNow;

            await journal.LogAsync(1, 2, null, CopyJournalLevel.Info, CopyJournalEventType.GroupCreated,
                before: null,
                after: new { Name = "My Group" });

            var entry = await dbContext.CopyJournalEntries.SingleAsync();
            Assert.That(entry.UserId, Is.EqualTo(1));
            Assert.That(entry.CopyGroupId, Is.EqualTo(2));
            Assert.That(entry.EventType, Is.EqualTo(CopyJournalEventType.GroupCreated));
            Assert.That(entry.Timestamp, Is.GreaterThanOrEqualTo(before));
            Assert.That(entry.MessageJson, Does.Contain("My Group"));
        }

        [Test]
        public async Task LogAsync_NullBeforeOnCreate_SerializesNullBefore()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var journal = new CopyJournal(dbContext);

            await journal.LogAsync(1, 2, null, CopyJournalLevel.Info, CopyJournalEventType.LinkCreated, before: null, after: new { Factor = 1.0m });

            var entry = await dbContext.CopyJournalEntries.SingleAsync();
            Assert.That(entry.MessageJson, Does.Contain("\"Before\":null"));
        }

        [Test]
        public async Task LogAsync_CopyTradeIdNull_Allowed()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var journal = new CopyJournal(dbContext);

            await journal.LogAsync(1, 2, null, CopyJournalLevel.Info, CopyJournalEventType.GroupPaused, before: null, after: null);

            var entry = await dbContext.CopyJournalEntries.SingleAsync();
            Assert.That(entry.CopyTradeId, Is.Null);
        }
    }
}
