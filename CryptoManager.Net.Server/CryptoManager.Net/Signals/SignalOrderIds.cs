namespace CryptoManager.Net.Signals
{
    public enum SignalOrderTag
    {
        Entry,
        Exit,
        /// <summary>SignalGuardService's automated force-close of every open Child position for a link once
        /// its loss threshold is breached - same one-shot BuildManual shape as CopyOrderTag.EquityGuardClose,
        /// distinct tag so it's identifiable as an automated safety action, not a normal Exit, from the
        /// order id alone.</summary>
        GuardClose
    }

    /// <summary>
    /// ClientOrderId scheme for orders placed by the signal engine: "SIG-{linkId8}-{tag}{n}" - mirrors
    /// CopyOrderIds' scheme exactly (see its own doc comment for the full reasoning), just with a distinct
    /// prefix so Signal-Trading and Copytrading orders on the same Child account are never confused for one
    /// another. n is the SignalTrade.Id the order belongs to (not a fill-sequence counter), making the id
    /// deterministically reproducible across a crash/restart as long as the same SignalTrade row is reused.
    /// </summary>
    public static class SignalOrderIds
    {
        public const string Prefix = "SIG-";

        /// <summary>revision is 0 for a normal placement, or SignalTrade.EntryAmendCount/ExitAttemptCount at
        /// the time of a retry/replace - same purpose as CopyOrderIds.Build's own revision parameter (an
        /// exchange like Bybit remembers ClientOrderIds even after cancel/fill and rejects a repeat).</summary>
        public static string Build(int signalLinkId, SignalOrderTag tag, int n, int revision = 0)
            => revision == 0
                ? $"{Prefix}{signalLinkId:x8}-{TagText(tag)}{n}"
                : $"{Prefix}{signalLinkId:x8}-{TagText(tag)}{n}r{revision}";

        /// <summary>ClientOrderId for a one-shot automated action not tied to any SignalTrade.Id (e.g.
        /// SignalGuardService's force-close) - mirrors CopyOrderIds.BuildManual's own reasoning: a random
        /// suffix rather than a timestamp, since two calls in quick succession (closing several symbols in
        /// the same TriggerAsync sweep) could otherwise collide on Windows' ~15ms clock resolution, and
        /// Bybit rejects a repeat ClientOrderId even after cancel/fill.</summary>
        public static string BuildManual(int signalLinkId, SignalOrderTag tag)
            => $"{Prefix}{signalLinkId:x8}-{TagText(tag)}{Guid.NewGuid().ToString("N")[..16]}";

        private static string TagText(SignalOrderTag tag) => tag switch
        {
            SignalOrderTag.Entry => "E",
            SignalOrderTag.Exit => "X",
            SignalOrderTag.GuardClose => "GC",
            _ => throw new ArgumentOutOfRangeException(nameof(tag))
        };
    }
}
