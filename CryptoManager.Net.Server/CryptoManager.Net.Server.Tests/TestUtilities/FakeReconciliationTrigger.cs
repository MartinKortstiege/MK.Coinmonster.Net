using CryptoManager.Net.Copytrading;

namespace CryptoManager.Net.Server.Tests.TestUtilities
{
    public class FakeReconciliationTrigger : IReconciliationTrigger
    {
        public int RequestCount { get; private set; }

        public void RequestReconciliation() => RequestCount++;
    }
}
