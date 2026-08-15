using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Signals
{
    /// <summary>Result of matching one message against one template (TelegramSignalParser.TryParseTemplate) or
    /// against a whole ordered template list (TryParse - the first Matched result wins). Error is set only
    /// when the template's own Pattern is structurally invalid (unbalanced [ ] or { }) - a broken template
    /// never throws, it just never matches (TG-3 AC #6's live-preview surfaces Error per template so the
    /// author can fix it).</summary>
    public record TelegramParseResult(
        bool Matched,
        string? TemplateName,
        SignalAction? Action,
        string? Symbol,
        SharedPositionSide? Side,
        decimal? Entry,
        decimal? Tp,
        decimal? Sl,
        QtySpec? Qty,
        string? Ref,
        decimal Confidence,
        string? Error = null,
        decimal? Leverage = null)
    {
        public static readonly TelegramParseResult NoMatch = new(false, null, null, null, null, null, null, null, null, null, 0m);
    }
}
