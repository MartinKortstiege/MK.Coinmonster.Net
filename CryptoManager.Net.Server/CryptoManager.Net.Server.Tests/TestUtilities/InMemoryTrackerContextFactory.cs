using CryptoManager.Net.Database;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Server.Tests.TestUtilities
{
    public static class InMemoryTrackerContextFactory
    {
        public static TrackerContext Create()
        {
            var options = new DbContextOptionsBuilder<TrackerContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;

            return new TrackerContext(options);
        }
    }
}
