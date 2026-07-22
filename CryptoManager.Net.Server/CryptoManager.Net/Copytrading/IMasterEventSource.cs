using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Seam between the real CryptoExchange.Net user-data trackers and MasterOrderClassifier, so tests can
    /// feed recorded order/position sequences without touching real sockets/REST. Exposed purely in terms of
    /// CryptoExchange.Net.SharedApis types, which have no socket/REST dependency themselves.
    /// </summary>
    public interface IMasterEventSource : IAsyncDisposable
    {
        TradingMode TradingMode { get; }

        event Action<bool>? ConnectedChanged;
        /// <summary>Spot only.</summary>
        event Func<SharedSpotOrder[], Task>? SpotOrdersUpdated;
        /// <summary>Futures only.</summary>
        event Func<SharedFuturesOrder[], Task>? FuturesOrdersUpdated;
        /// <summary>Futures only.</summary>
        event Func<SharedPosition[], Task>? PositionsUpdated;

        /// <summary>Error is populated with the underlying failure reason (tracker creation failed, or the
        /// exchange rejected the connection/authentication) whenever Success is false — surfaced so callers
        /// can log something more actionable than a bare "failed to start".</summary>
        Task<(bool Success, string? Error)> StartAsync(CancellationToken ct);
        Task StopAsync();
    }

    public interface IMasterEventSourceFactory
    {
        IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment);
    }
}
