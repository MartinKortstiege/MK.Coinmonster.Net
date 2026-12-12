namespace CryptoManager.Net.Signals
{
    /// <summary>The Manual source has nothing to connect to - signals arrive via direct API POST
    /// (SignalsController.PostManualSignalAsync), not a background poll/connection this instance would
    /// maintain. Start/Stop are trivial no-ops that still exercise SignalSourceHostService's real lifecycle
    /// management (used to prove/test that mechanism ahead of Telegram's real long-polling implementation,
    /// T2, which does need a genuine running connection).</summary>
    public class ManualSignalSource : ISignalSource
    {
        public int SignalSourceId { get; }

        public ManualSignalSource(int signalSourceId)
        {
            SignalSourceId = signalSourceId;
        }

        public Task<(bool Success, string? Error)> StartAsync(CancellationToken ct) => Task.FromResult<(bool, string?)>((true, null));
        public Task StopAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
