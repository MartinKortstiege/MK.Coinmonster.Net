using CryptoExchange.Net.SharedApis;
using System.Collections.Immutable;

namespace CryptoManager.Net.Copytrading
{
    public sealed record SpotPositionState(decimal EntryPrice, decimal Qty);
    public sealed record TrackedTriggerOrder(bool IsTp, decimal TriggerPrice);

    /// <summary>
    /// Immutable state carried between MasterOrderClassifier calls for a single Copy-Gruppe's tracking session.
    /// </summary>
    public sealed record MasterTrackingState
    {
        /// <summary>Key: Symbol. Populated by observed spot EntryFilled events (spot has no "position" API to bootstrap from).</summary>
        public ImmutableDictionary<string, SpotPositionState> SpotPositions { get; init; } = ImmutableDictionary<string, SpotPositionState>.Empty;

        /// <summary>Key: OrderId. Tracks currently-open spot trigger orders classified as TP or SL.</summary>
        public ImmutableDictionary<string, TrackedTriggerOrder> TrackedTriggerOrders { get; init; } = ImmutableDictionary<string, TrackedTriggerOrder>.Empty;

        /// <summary>Key: "{Symbol}|{PositionSide}", supports hedge-mode accounts. Last seen futures position snapshot, for TP/SL diffing.</summary>
        public ImmutableDictionary<string, SharedPosition> LastKnownPositions { get; init; } = ImmutableDictionary<string, SharedPosition>.Empty;

        public static MasterTrackingState Empty { get; } = new();
    }
}
