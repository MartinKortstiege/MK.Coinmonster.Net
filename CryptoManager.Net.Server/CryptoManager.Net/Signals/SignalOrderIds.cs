namespace CryptoManager.Net.Signals
{
    public enum SignalOrderTag
    {
        Entry,
        Exit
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

        private static string TagText(SignalOrderTag tag) => tag switch
        {
            SignalOrderTag.Entry => "E",
            SignalOrderTag.Exit => "X",
            _ => throw new ArgumentOutOfRangeException(nameof(tag))
        };
    }
}
