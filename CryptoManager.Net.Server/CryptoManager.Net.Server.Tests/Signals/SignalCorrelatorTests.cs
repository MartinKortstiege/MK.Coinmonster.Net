using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Signals;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for SignalCorrelator.Correlate - the pure matching logic behind ST-4's
    /// Close/PartialClose/ModifyTpSl-to-SignalPosition resolution. See the ST-4 plan's Design-Entscheidung #2
    /// for the exact outcome rules this exercises (RefSourceRef never falls back, exactly-one-candidate is
    /// the only auto-resolved fallback case, 2+ is always Ambiguous and never guessed).</summary>
    public class SignalCorrelatorTests
    {
        private static SignalPosition MakePosition(int id, string symbol, SharedPositionSide side, string openSourceRef)
            => new() { Id = id, SignalGroupId = 1, Symbol = symbol, Side = side, OpenSourceRef = openSourceRef, Status = SignalPositionStatus.Open, OpenedAt = DateTime.UtcNow };

        [Test]
        public void Correlate_OpenAction_AlwaysReturnsNewPosition()
        {
            var openPositions = new List<SignalPosition> { MakePosition(1, "BTCUSDT", SharedPositionSide.Long, "ref-1") };
            var signal = new Signal { Action = SignalAction.Open, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, SourceRef = "ref-2" };

            var result = SignalCorrelator.Correlate(signal, openPositions);

            Assert.That(result.Outcome, Is.EqualTo(CorrelationOutcome.NewPosition));
            Assert.That(result.Position, Is.Null);
        }

        [Test]
        public void Correlate_CloseWithMatchingRefSourceRef_ReturnsMatchedPosition()
        {
            var position = MakePosition(1, "BTCUSDT", SharedPositionSide.Long, "ref-1");
            var openPositions = new List<SignalPosition> { position, MakePosition(2, "BTCUSDT", SharedPositionSide.Long, "ref-2") };
            var signal = new Signal { Action = SignalAction.Close, RefSourceRef = "ref-1", SourceRef = "ref-3" };

            var result = SignalCorrelator.Correlate(signal, openPositions);

            Assert.That(result.Outcome, Is.EqualTo(CorrelationOutcome.MatchedPosition));
            Assert.That(result.Position, Is.SameAs(position));
        }

        [Test]
        public void Correlate_CloseWithNonMatchingRefSourceRef_ReturnsNoMatch_EvenWithFallbackCandidateAvailable()
        {
            // The explicit RefSourceRef doesn't match anything, but a fallback (Symbol, Side) candidate DOES
            // exist - must still be NoMatch, never silently falling back to fuzzy matching (Design-Entscheidung #2).
            var openPositions = new List<SignalPosition> { MakePosition(1, "BTCUSDT", SharedPositionSide.Long, "ref-1") };
            var signal = new Signal { Action = SignalAction.Close, RefSourceRef = "does-not-exist", Symbol = "BTCUSDT", Side = SharedPositionSide.Long, SourceRef = "ref-3" };

            var result = SignalCorrelator.Correlate(signal, openPositions);

            Assert.That(result.Outcome, Is.EqualTo(CorrelationOutcome.NoMatch));
            Assert.That(result.Position, Is.Null);
        }

        [Test]
        public void Correlate_CloseNoRefSourceRef_ExactlyOneCandidate_ReturnsMatchedPosition()
        {
            var position = MakePosition(1, "ETHUSDT", SharedPositionSide.Short, "ref-1");
            var openPositions = new List<SignalPosition> { position, MakePosition(2, "BTCUSDT", SharedPositionSide.Long, "ref-2") };
            var signal = new Signal { Action = SignalAction.Close, Symbol = "ETHUSDT", Side = SharedPositionSide.Short, SourceRef = "ref-3" };

            var result = SignalCorrelator.Correlate(signal, openPositions);

            Assert.That(result.Outcome, Is.EqualTo(CorrelationOutcome.MatchedPosition));
            Assert.That(result.Position, Is.SameAs(position));
        }

        [Test]
        public void Correlate_CloseNoRefSourceRef_NoCandidates_ReturnsNoMatch()
        {
            var openPositions = new List<SignalPosition> { MakePosition(1, "BTCUSDT", SharedPositionSide.Long, "ref-1") };
            var signal = new Signal { Action = SignalAction.Close, Symbol = "ETHUSDT", Side = SharedPositionSide.Short, SourceRef = "ref-3" };

            var result = SignalCorrelator.Correlate(signal, openPositions);

            Assert.That(result.Outcome, Is.EqualTo(CorrelationOutcome.NoMatch));
        }

        [Test]
        public void Correlate_CloseNoRefSourceRef_TwoOrMoreCandidates_ReturnsAmbiguousWithCandidates()
        {
            var position1 = MakePosition(1, "BTCUSDT", SharedPositionSide.Long, "ref-1");
            var position2 = MakePosition(2, "BTCUSDT", SharedPositionSide.Long, "ref-2");
            var openPositions = new List<SignalPosition> { position1, position2 };
            var signal = new Signal { Action = SignalAction.Close, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, SourceRef = "ref-3" };

            var result = SignalCorrelator.Correlate(signal, openPositions);

            Assert.That(result.Outcome, Is.EqualTo(CorrelationOutcome.Ambiguous));
            Assert.That(result.Position, Is.Null);
            Assert.That(result.Candidates, Is.EquivalentTo(new[] { position1, position2 }));
        }

        [Test]
        public void Correlate_CloseNoRefSourceRefNoSymbolOrSide_ReturnsNoMatch()
        {
            var openPositions = new List<SignalPosition> { MakePosition(1, "BTCUSDT", SharedPositionSide.Long, "ref-1") };
            var signal = new Signal { Action = SignalAction.Close, SourceRef = "ref-3" };

            var result = SignalCorrelator.Correlate(signal, openPositions);

            Assert.That(result.Outcome, Is.EqualTo(CorrelationOutcome.NoMatch));
        }

        [Test]
        public void Correlate_PartialCloseAndModifyTpSl_UseSameFallbackRuleAsClose()
        {
            var position = MakePosition(1, "BTCUSDT", SharedPositionSide.Long, "ref-1");
            var openPositions = new List<SignalPosition> { position };

            var partialClose = SignalCorrelator.Correlate(new Signal { Action = SignalAction.PartialClose, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, SourceRef = "ref-2" }, openPositions);
            var modifyTpSl = SignalCorrelator.Correlate(new Signal { Action = SignalAction.ModifyTpSl, Symbol = "BTCUSDT", Side = SharedPositionSide.Long, SourceRef = "ref-3" }, openPositions);

            Assert.That(partialClose.Outcome, Is.EqualTo(CorrelationOutcome.MatchedPosition));
            Assert.That(modifyTpSl.Outcome, Is.EqualTo(CorrelationOutcome.MatchedPosition));
        }
    }
}
