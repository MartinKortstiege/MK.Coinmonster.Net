using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Signals
{
    public enum CorrelationOutcome
    {
        /// <summary>An Open signal - always starts a brand-new SignalPosition, never matched against
        /// anything existing.</summary>
        NewPosition,
        /// <summary>Exactly one open SignalPosition matched, either via Signal.RefSourceRef or the
        /// fallback (Symbol, Side) search finding exactly one candidate.</summary>
        MatchedPosition,
        /// <summary>The fallback (Symbol, Side) search found 2+ open SignalPositions - never auto-resolved
        /// (see SignalCorrelator.Correlate's doc comment for why). Candidates is populated for the journal
        /// warning.</summary>
        Ambiguous,
        /// <summary>Neither Signal.RefSourceRef nor the fallback search found any open SignalPosition to act
        /// on - the signal is dropped.</summary>
        NoMatch
    }

    public record CorrelationResult(CorrelationOutcome Outcome, SignalPosition? Position, IReadOnlyList<SignalPosition>? Candidates = null);

    /// <summary>Matches a Close/PartialClose/ModifyTpSl signal back to the open SignalPosition its Open
    /// created - pure function, no DB access itself (SignalEngineService's group worker queries the open
    /// positions once and passes them in). See ST-4 plan's Design-Entscheidung #2 for the full reasoning
    /// behind the outcome split below.</summary>
    public static class SignalCorrelator
    {
        /// <param name="openPositionsInGroup">Every currently-Open SignalPosition in the signal's
        /// SignalGroup (caller's responsibility to pre-filter by Status - this method trusts that contract
        /// and doesn't re-check it).</param>
        public static CorrelationResult Correlate(Signal signal, IReadOnlyList<SignalPosition> openPositionsInGroup)
        {
            if (signal.Action == SignalAction.Open)
                return new CorrelationResult(CorrelationOutcome.NewPosition, null);

            // An explicit reference always wins and never falls back to fuzzy matching - a reference to a
            // position that isn't (or is no longer) open is a real NoMatch, not an invitation to guess.
            if (!string.IsNullOrEmpty(signal.RefSourceRef))
            {
                var byRef = openPositionsInGroup.FirstOrDefault(p => p.OpenSourceRef == signal.RefSourceRef);
                return byRef != null
                    ? new CorrelationResult(CorrelationOutcome.MatchedPosition, byRef)
                    : new CorrelationResult(CorrelationOutcome.NoMatch, null);
            }

            // No reference at all (e.g. a bare "Close BTCUSDT" with no reply-to) - fall back to matching on
            // (Symbol, Side). Without even a Symbol/Side to search on there is nothing left to try.
            if (signal.Symbol == null || signal.Side == null)
                return new CorrelationResult(CorrelationOutcome.NoMatch, null);

            var candidates = openPositionsInGroup
                .Where(p => p.Symbol == signal.Symbol && p.Side == signal.Side)
                .ToList();

            // Exactly one candidate is the common case where "youngest open position" and "only open
            // position" coincide - anything else (0 or 2+) is never silently guessed, per the epic's own
            // "signals are never executed best-effort" principle.
            return candidates.Count switch
            {
                0 => new CorrelationResult(CorrelationOutcome.NoMatch, null),
                1 => new CorrelationResult(CorrelationOutcome.MatchedPosition, candidates[0]),
                _ => new CorrelationResult(CorrelationOutcome.Ambiguous, null, candidates)
            };
        }
    }
}
