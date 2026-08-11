namespace CryptoManager.Net.Signals
{
    /// <summary>Reasons a SignalTradeExecutor step can reject a signal for a given link - stored via
    /// ToString() into SignalTrade.RejectReasonCode, same convention CopyTrade.RejectReasonCode already uses
    /// for RuleCode/VolumeRejectCode.</summary>
    public enum SignalRejectReasonCode
    {
        /// <summary>A SignalLinkSymbolBlock row exists for this (link, symbol, side) - matches
        /// CopyLinkSymbolBlock's role in CopyTradeExecutor.</summary>
        SymbolCopyingStopped,
        /// <summary>Computed quantity/notional falls below the Child's exchange-reported minimum.</summary>
        MinOrderSize,
        /// <summary>SizingMode is FromSignal and the signal's own QtySpec.Mode is Unspecified.</summary>
        NoQty,
        /// <summary>SignalLink.ChildApiKeyId no longer resolves to a usable UserApiKey.</summary>
        NoChildAccount,
        /// <summary>A SignalTrade already exists for this (SignalLinkId, SignalPositionId) - the engine-level
        /// idempotency guard (SignalTrade's own unique index) caught a re-delivered Open.</summary>
        DuplicateSignal,
        /// <summary>The Child-side order placement call itself failed or was rejected by the exchange.</summary>
        OrderPlacementFailed,
        /// <summary>A Close/PartialClose/ModifyTpSl signal correlated to a SignalPosition that has no open
        /// SignalTrade on this particular link (e.g. this link never opened it, or already closed it).</summary>
        NoOpenPosition,
        /// <summary>A PartialClose signal's QtySpec.Mode is not Percent - not safely interpretable without a
        /// Master-style reference quantity to scale from (see SignalTradeExecutor's PartialClose handling).</summary>
        AmbiguousQtySpec,
        /// <summary>The Child account isn't in Hedge/One-Way mode as required to place this signal's order
        /// safely alongside any other open position on the same symbol - mirrors CopyTradeExecutor's own
        /// ChildAccountNotInHedgeMode check.</summary>
        ChildAccountNotInHedgeMode
    }
}
