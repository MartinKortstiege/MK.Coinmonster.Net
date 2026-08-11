namespace CryptoManager.Net.Signals
{
    /// <summary>Runtime contract for a running signal-source instance - one per enabled SignalSource row,
    /// managed by SignalSourceHostService. Unlike Copytrading's IMasterEventSource (which emits raw
    /// order/position data for a separate classifier to interpret), an ISignalSource does its own
    /// parsing/translation internally and publishes fully-normalized Signal objects directly via
    /// IPublishOutput&lt;Signal&gt; - there's no separate classification step here.</summary>
    public interface ISignalSource : IAsyncDisposable
    {
        int SignalSourceId { get; }

        /// <summary>Error is populated with the underlying failure reason whenever Success is false, mirroring
        /// IMasterEventSource.StartAsync's contract.</summary>
        Task<(bool Success, string? Error)> StartAsync(CancellationToken ct);
        Task StopAsync();
    }
}
