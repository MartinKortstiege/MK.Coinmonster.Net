using CryptoManager.Net.Database;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Server.Tests.TestUtilities
{
    /// <summary>IDbContextFactory<TrackerContext> backed by a named InMemory database, so it shares
    /// storage with a TrackerContext resolved via DI for the same dbName (e.g. via AddDbContext).</summary>
    public class TestDbContextFactory : IDbContextFactory<TrackerContext>
    {
        private readonly DbContextOptions<TrackerContext> _options;

        public TestDbContextFactory(string dbName)
        {
            _options = new DbContextOptionsBuilder<TrackerContext>().UseInMemoryDatabase(dbName).Options;
        }

        public TrackerContext CreateDbContext() => new TrackerContext(_options);
    }
}
