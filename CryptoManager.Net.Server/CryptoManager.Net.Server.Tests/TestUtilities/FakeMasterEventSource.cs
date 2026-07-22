using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;

namespace CryptoManager.Net.Server.Tests.TestUtilities
{
    /// <summary>Test double for IMasterEventSource: raises the interface events synchronously so tests can
    /// feed recorded order/position sequences (including a simulated disconnect/reconnect) without any real
    /// socket/REST involvement.</summary>
    public class FakeMasterEventSource : IMasterEventSource
    {
        public bool StartResult { get; set; } = true;
        public string? StartError { get; set; }
        public int StopCallCount { get; private set; }
        public bool Started { get; private set; }

        public TradingMode TradingMode { get; }

        public event Action<bool>? ConnectedChanged;
        public event Func<SharedSpotOrder[], Task>? SpotOrdersUpdated;
        public event Func<SharedFuturesOrder[], Task>? FuturesOrdersUpdated;
        public event Func<SharedPosition[], Task>? PositionsUpdated;

        public FakeMasterEventSource(TradingMode tradingMode)
        {
            TradingMode = tradingMode;
        }

        public Task<(bool Success, string? Error)> StartAsync(CancellationToken ct)
        {
            Started = StartResult;
            return Task.FromResult((StartResult, StartResult ? null : StartError ?? "Simulated start failure"));
        }

        public Task StopAsync()
        {
            StopCallCount++;
            Started = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task EmitSpotOrdersAsync(params SharedSpotOrder[] orders) => SpotOrdersUpdated?.Invoke(orders) ?? Task.CompletedTask;

        public Task EmitFuturesOrdersAsync(params SharedFuturesOrder[] orders) => FuturesOrdersUpdated?.Invoke(orders) ?? Task.CompletedTask;

        public Task EmitPositionsAsync(params SharedPosition[] positions) => PositionsUpdated?.Invoke(positions) ?? Task.CompletedTask;

        public void EmitConnectedChange(bool connected) => ConnectedChanged?.Invoke(connected);
    }

    public class FakeMasterEventSourceFactory : IMasterEventSourceFactory
    {
        public List<FakeMasterEventSource> CreatedSources { get; } = new();
        public bool NextStartResult { get; set; } = true;

        public IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
        {
            var source = new FakeMasterEventSource(tradingMode) { StartResult = NextStartResult };
            CreatedSources.Add(source);
            return source;
        }
    }
}
