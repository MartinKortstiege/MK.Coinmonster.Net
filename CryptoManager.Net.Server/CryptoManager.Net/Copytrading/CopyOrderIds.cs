using System.Globalization;

namespace CryptoManager.Net.Copytrading
{
    public enum CopyOrderTag
    {
        Entry,
        TakeProfit,
        StopLoss,
        Exit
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

        public static string Build(int copyLinkId, CopyOrderTag tag, int n)
            => $"{Prefix}{copyLinkId:x8}-{TagText(tag)}{n}";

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

            if (!int.TryParse(tagAndN[tagLength..], NumberStyles.None, CultureInfo.InvariantCulture, out n))
                return false;

            return true;
        }

        public static bool IsOwnedBy(string? clientOrderId, int copyLinkId)
            => clientOrderId != null && clientOrderId.StartsWith($"{Prefix}{copyLinkId:x8}-", StringComparison.Ordinal);

        private static string TagText(CopyOrderTag tag) => tag switch
        {
            CopyOrderTag.Entry => "E",
            CopyOrderTag.TakeProfit => "TP",
            CopyOrderTag.StopLoss => "SL",
            CopyOrderTag.Exit => "X",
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
