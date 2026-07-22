using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Per-group tracking session: owns the group's IMasterEventSource and its MasterTrackingState.
    /// The semaphore serializes all state mutation for the group — IUserDataTracker.OnUpdate can fire from
    /// multiple internal threads (websocket delivery vs. the tracker's own backup poll) even for a single
    /// group, and MasterTrackingState mutation isn't thread-safe. This also establishes the per-group event
    /// ordering the future CopyEngine (US-4) needs ("verarbeitet Master-Events sequenziell pro Gruppe").
    /// </summary>
    public class MasterGroupSession : IAsyncDisposable
    {
        private readonly SemaphoreSlim _semaphore = new(1, 1);
        private MasterTrackingState _state = MasterTrackingState.Empty;
        private volatile bool _stopped;

        public int GroupId { get; }
        public int MasterAccountId { get; }
        public int UserId { get; }
        public IMasterEventSource Source { get; }

        public MasterGroupSession(int groupId, int masterAccountId, int userId, IMasterEventSource source)
        {
            GroupId = groupId;
            MasterAccountId = masterAccountId;
            UserId = userId;
            Source = source;
        }

        public async Task HandleSpotOrdersAsync(SharedSpotOrder[] orders, Func<MasterEvent, Task> onEvent)
        {
            if (_stopped)
                return;

            await _semaphore.WaitAsync();
            try
            {
                foreach (var order in orders)
                {
                    var (evt, newState) = MasterOrderClassifier.ClassifySpotOrder(GroupId, MasterAccountId, order, _state, DateTime.UtcNow);
                    _state = newState;
                    if (evt != null)
                        await onEvent(evt);
                }
            }
            finally
            {
                _semaphore.Release();
            }
        }

        public async Task HandleFuturesOrdersAsync(SharedFuturesOrder[] orders, Func<MasterEvent, Task> onEvent)
        {
            if (_stopped)
                return;

            await _semaphore.WaitAsync();
            try
            {
                foreach (var order in orders)
                {
                    var (evt, newState) = MasterOrderClassifier.ClassifyFuturesOrder(GroupId, MasterAccountId, order, _state, DateTime.UtcNow);
                    _state = newState;
                    if (evt != null)
                        await onEvent(evt);
                }
            }
            finally
            {
                _semaphore.Release();
            }
        }

        public async Task HandlePositionsAsync(SharedPosition[] positions, Func<MasterEvent, Task> onEvent)
        {
            if (_stopped)
                return;

            await _semaphore.WaitAsync();
            try
            {
                foreach (var position in positions)
                {
                    var (events, newState) = MasterOrderClassifier.ClassifyPositionDiff(GroupId, MasterAccountId, position, _state, DateTime.UtcNow);
                    _state = newState;
                    foreach (var evt in events)
                        await onEvent(evt);
                }
            }
            finally
            {
                _semaphore.Release();
            }
        }

        public Task StopAsync()
        {
            _stopped = true;
            return Source.StopAsync();
        }

        public ValueTask DisposeAsync() => Source.DisposeAsync();
    }
}
