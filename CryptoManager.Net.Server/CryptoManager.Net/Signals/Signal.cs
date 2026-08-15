using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Signals
{
    public enum SignalAction
    {
        Open,
        Close,
        PartialClose,
        ModifyTpSl
    }

    public enum QtySpecMode
    {
        /// <summary>No quantity carried on the signal at all - the executing SignalLink's own Sizing mode
        /// (ST-3) decides the quantity; a link configured FromSignal rejects a signal in this mode (ST-3
        /// acceptance criteria).</summary>
        Unspecified,
        Absolute,
        Percent
    }

    /// <summary>Quantity as carried by an incoming signal - Value is null when Mode is Unspecified.</summary>
    public record QtySpec(QtySpecMode Mode, decimal? Value);

    /// <summary>Normalized signal model, source-agnostic (ST-2) - every ISignalSource implementation
    /// (Manual, later Telegram/TradingView) translates its own source-specific payload into this shape before
    /// handing it to SignalIngestGate. Mirrors MasterEvent's role in Copytrading, but a signal is already a
    /// fully-formed intent (no separate classifier step) since sources do their own parsing/translation.</summary>
    public record Signal
    {
        public Guid SignalId { get; init; } = Guid.NewGuid();
        public int SignalSourceId { get; init; }

        /// <summary>Source-native id for this signal (e.g. "{ChatId}:{MessageId}", a TradingView orderId, or
        /// "manual:{Guid}") - the idempotency key alongside SignalSourceId (see ProcessedSignalEvent).</summary>
        public string SourceRef { get; init; } = string.Empty;

        /// <summary>References an earlier signal's SourceRef this one acts on (e.g. a Close referencing the
        /// Open it closes) - null when the source provides no such reference, in which case ST-4's
        /// SignalCorrelator fallback rule applies at execution time.</summary>
        public string? RefSourceRef { get; init; }

        public SignalAction Action { get; init; }

        /// <summary>Null when the source couldn't determine a symbol (e.g. a bare "Close" reply on Telegram) -
        /// execution-time correlation (ST-4) inherits it from the referenced position via RefSourceRef.</summary>
        public string? Symbol { get; init; }

        /// <summary>Long/Short - reuses Copytrading's own position-side convention (CryptoExchange.Net.SharedApis)
        /// rather than inventing a parallel enum. Null for the same "symbol inheritance" reason as Symbol.</summary>
        public SharedPositionSide? Side { get; init; }

        public decimal? EntryPrice { get; init; }
        public decimal? TpPrice { get; init; }
        public decimal? SlPrice { get; init; }

        /// <summary>Leverage suggested by the source itself (e.g. a parsed "{leverage}" placeholder) - null
        /// when the source never carries one. Consumed by SignalLinkLeverageMode.MaxCap (SignalTradeExecutor.
        /// TryApplyLeverageAsync); ignored entirely by Fixed/None.</summary>
        public decimal? Leverage { get; init; }

        public QtySpec QtySpec { get; init; } = new(QtySpecMode.Unspecified, null);

        public DateTime ReceivedAt { get; init; } = DateTime.UtcNow;

        /// <summary>Original, unparsed source payload (raw message text, webhook JSON, ...) - kept for journal/
        /// debug and for TG-3's "replay/take over as manual signal" flows, exactly like MasterEvent.RawJson.</summary>
        public string RawPayload { get; init; } = string.Empty;

        /// <summary>1.0 for a fully-structured signal (e.g. Manual, or a Telegram match with every field
        /// present); lower for a template match missing optional fields. Always 1.0 for sources that never
        /// "parse" free text (Manual, TradingView's structured JSON).</summary>
        public decimal ParseConfidence { get; init; } = 1.0m;
    }
}
