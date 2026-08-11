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

    /// <summary>EffectiveSignal (TG-4) is `signal` itself unless MatchedPosition's Symbol/Side inheritance
    /// applied (see Correlate's doc comment) - callers should use THIS, not the original signal, once
    /// correlation has run.</summary>
    public record CorrelationResult(CorrelationOutcome Outcome, SignalPosition? Position, Signal EffectiveSignal, IReadOnlyList<SignalPosition>? Candidates = null);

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
                return new CorrelationResult(CorrelationOutcome.NewPosition, null, signal);

            // An explicit reference always wins and never falls back to fuzzy matching - a reference to a
            // position that isn't (or is no longer) open is a real NoMatch, not an invitation to guess.
            if (!string.IsNullOrEmpty(signal.RefSourceRef))
            {
                var byRef = openPositionsInGroup.FirstOrDefault(p => p.OpenSourceRef == signal.RefSourceRef);
                return byRef != null
                    ? new CorrelationResult(CorrelationOutcome.MatchedPosition, byRef, InheritSymbolAndSide(signal, byRef))
                    : new CorrelationResult(CorrelationOutcome.NoMatch, null, signal);
            }

            // No reference at all (e.g. a bare "Close BTCUSDT" with no reply-to) - fall back to matching on
            // (Symbol, Side). Without even a Symbol/Side to search on there is nothing left to try.
            if (signal.Symbol == null || signal.Side == null)
                return new CorrelationResult(CorrelationOutcome.NoMatch, null, signal);

            var candidates = openPositionsInGroup
                .Where(p => p.Symbol == signal.Symbol && p.Side == signal.Side)
                .ToList();

            // Exactly one candidate is the common case where "youngest open position" and "only open
            // position" coincide - anything else (0 or 2+) is never silently guessed, per the epic's own
            // "signals are never executed best-effort" principle.
            return candidates.Count switch
            {
                0 => new CorrelationResult(CorrelationOutcome.NoMatch, null, signal),
                // Signal.Symbol/Side are already non-null here (checked above) - InheritSymbolAndSide is a
                // no-op, but reused anyway so every MatchedPosition branch goes through the same path.
                1 => new CorrelationResult(CorrelationOutcome.MatchedPosition, candidates[0], InheritSymbolAndSide(signal, candidates[0])),
                _ => new CorrelationResult(CorrelationOutcome.Ambiguous, null, signal, candidates)
            };
        }

        /// <summary>TG-4 "Symbol-Erbschaft": a Close/Modify signal with no Symbol/Side in its own text (e.g. a
        /// bare "Close" Telegram reply) inherits both from the SignalPosition its RefSourceRef/fallback match
        /// already resolved to - source-neutral (any ISignalSource that sets RefSourceRef without a Symbol
        /// benefits, not just Telegram). Purely a consistency measure for the Signal object itself (journal
        /// entries, future consumers) - execution never needed this, since SignalTradeExecutor's Close/
        /// PartialClose/ModifyTpSl handlers already resolve everything from the matched SignalPosition/
        /// SignalTrade, never from signal.Symbol/Side.</summary>
        private static Signal InheritSymbolAndSide(Signal signal, SignalPosition position)
            => signal.Symbol != null && signal.Side != null
                ? signal
                : signal with { Symbol = signal.Symbol ?? position.Symbol, Side = signal.Side ?? position.Side };
    }
}
