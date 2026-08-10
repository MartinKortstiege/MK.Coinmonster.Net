using System.Globalization;

namespace CryptoManager.Net.Copytrading
{
    public enum CopyOrderTag
    {
        Entry,
        TakeProfit,
        StopLoss,
        Exit,

        /// <summary>User-triggered Close/Copy dashboard buttons (CopyController) - not tied to a CopyTrade.Id
        /// and not idempotency/resume-tracked like the event-driven tags above, since they're a direct,
        /// synchronous, one-shot user action rather than a background retry loop. See BuildManual.</summary>
        ManualClose,
        ManualSync,

        /// <summary>EquityGuardService's automated force-close of every open Child position for a link once
        /// its loss threshold is breached - same one-shot BuildManual shape as ManualClose, distinct tag so
        /// it's identifiable as an automated safety action, not a user click, from the order id alone.</summary>
        EquityGuardClose
    }

    /// <summary>
    /// ClientOrderId scheme for orders placed by the copy engine: "CPY-{linkId8}-{tag}{n}".
    /// linkId8 is the CopyLink's int Id itself, zero-padded lowercase hex (a bijection, not a hash —
    /// collision-free by construction). n is the CopyTrade.Id the order belongs to (not a fill-sequence
    /// counter), which makes the ClientOrderId deterministically reproducible across a crash/restart as
    /// long as the same CopyTrade row is reused — this is what the executor's restart-idempotency relies on.
    /// </summary>
    public static class CopyOrderIds
    {
        public const string Prefix = "CPY-";

        /// <summary>
        /// revision is 0 for a normal placement (format identical to before this parameter existed - every
        /// pre-existing caller/test is unaffected), or the CopyTrade.EntryAmendCount at the time of a
        /// cancel+replace (Prompt 2.4): reusing the exact same id a just-cancelled order already used risks
        /// the exchange (confirmed: Bybit) rejecting the replacement as a duplicate ClientOrderId, since it
        /// remembers ids even after cancel/fill.
        /// </summary>
        public static string Build(int copyLinkId, CopyOrderTag tag, int n, int revision = 0)
            => revision == 0
                ? $"{Prefix}{copyLinkId:x8}-{TagText(tag)}{n}"
                : $"{Prefix}{copyLinkId:x8}-{TagText(tag)}{n}r{revision}";

        public static bool TryParse(string? clientOrderId, out int copyLinkId, out CopyOrderTag tag, out int n)
        {
            copyLinkId = 0;
            tag = default;
            n = 0;

            if (clientOrderId == null || !clientOrderId.StartsWith(Prefix, StringComparison.Ordinal))
                return false;

            var rest = clientOrderId.AsSpan(Prefix.Length);
            var dashIndex = rest.IndexOf('-');
            if (dashIndex != 8)
                return false;

            if (!int.TryParse(rest[..dashIndex], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out copyLinkId))
                return false;

            var tagAndN = rest[(dashIndex + 1)..];
            if (!TryParseTag(tagAndN, out tag, out var tagLength))
                return false;

            // A revision suffix ("r{n}", see Build) may follow the number - not exposed via an out-param
            // here (nothing in production code needs it, only Build's tests do), just excluded from n.
            var numberPart = tagAndN[tagLength..];
            var revisionIndex = numberPart.IndexOf('r');
            var nSpan = revisionIndex >= 0 ? numberPart[..revisionIndex] : numberPart;

            if (!int.TryParse(nSpan, NumberStyles.None, CultureInfo.InvariantCulture, out n))
                return false;

            return true;
        }

        public static bool IsOwnedBy(string? clientOrderId, int copyLinkId)
            => clientOrderId != null && clientOrderId.StartsWith($"{Prefix}{copyLinkId:x8}-", StringComparison.Ordinal);

        /// <summary>
        /// ClientOrderId for a manually-triggered dashboard action (Close/Copy buttons) - unlike Build, not
        /// keyed to any CopyTrade.Id (there may not be one, e.g. a first-time manual sync onto a Child that
        /// never had a tracked entry) and not meant to be reproducible/resumable across a crash - fine for a
        /// synchronous, directly user-triggered action: if it fails, the user sees the error and can just
        /// click again, unlike the event pipeline's unattended background retries. Uses a random suffix, not
        /// DateTime.UtcNow.Ticks - Windows' clock resolution (~15ms) means two calls in quick succession (a
        /// double-click, or the same request closing both Master and Child) could otherwise produce the
        /// exact same id, which Bybit rejects as a duplicate ClientOrderId (it remembers ids even after
        /// cancel/fill).
        /// </summary>
        public static string BuildManual(int copyLinkId, CopyOrderTag tag)
            => $"{Prefix}{copyLinkId:x8}-{TagText(tag)}{Guid.NewGuid().ToString("N")[..16]}";

        private static string TagText(CopyOrderTag tag) => tag switch
        {
            CopyOrderTag.Entry => "E",
            CopyOrderTag.TakeProfit => "TP",
            CopyOrderTag.StopLoss => "SL",
            CopyOrderTag.Exit => "X",
            CopyOrderTag.ManualClose => "MC",
            CopyOrderTag.ManualSync => "MS",
            CopyOrderTag.EquityGuardClose => "EG",
            _ => throw new ArgumentOutOfRangeException(nameof(tag))
        };

        private static bool TryParseTag(ReadOnlySpan<char> value, out CopyOrderTag tag, out int length)
        {
            // Longest prefixes first ("TP"/"SL" before "E"/"X" isn't ambiguous here since they don't overlap,
            // but check 2-char tags first for clarity).
            if (value.StartsWith("TP"))
            {
                tag = CopyOrderTag.TakeProfit;
                length = 2;
                return true;
            }
            if (value.StartsWith("SL"))
            {
                tag = CopyOrderTag.StopLoss;
                length = 2;
                return true;
            }
            if (value.StartsWith("E"))
            {
                tag = CopyOrderTag.Entry;
                length = 1;
                return true;
            }
            if (value.StartsWith("X"))
            {
                tag = CopyOrderTag.Exit;
                length = 1;
                return true;
            }

            tag = default;
            length = 0;
            return false;
        }
    }
}
