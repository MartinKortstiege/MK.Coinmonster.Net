namespace CryptoManager.Net.Database.Models
{
    public enum SignalCorrelationPendingApprovalAnswer
    {
        Pending,
        /// <summary>A human picked one of the stored candidate SignalPositions - the signal was then dispatched
        /// to every enabled SignalLink in the group against that position, same as an unambiguous match.</summary>
        Resolved,
        /// <summary>A human dismissed the ambiguity outright - never executed, the SignalPosition(s) stay open.</summary>
        Rejected,
        /// <summary>SignalApprovalTimeoutService found this still Pending past ExpiresAt and expired it -
        /// never executed, same as an unresolved Ambiguous outcome without approval mode.</summary>
        Expired
    }

    /// <summary>TG-4: a frozen ambiguous Close/PartialClose/ModifyTpSl correlation (SignalCorrelator returned
    /// Ambiguous - 2+ open SignalPositions matched the fallback (Symbol, Side) search, no RefSourceRef to
    /// disambiguate) awaiting a human's candidate pick, created only when the group has at least one enabled
    /// SignalLink with ApprovalRequired=true (see SignalEngineService.ProcessSignalAsync's Ambiguous branch) -
    /// without such a link, an ambiguous correlation stays the plain CorrelationAmbiguous journal warning it
    /// always was. Deliberately its own table rather than an extension of SignalPendingApproval: that model's
    /// SignalTradeId is required and unique-indexed, but an ambiguous correlation has no SignalTrade yet (one
    /// only ever gets created per-link inside SignalTradeExecutor.HandleOpenAsync, never for Close/Modify).
    /// SignalJson/CandidatePositionIdsJson use the same "structured data as JSON column" convention as
    /// SignalPendingApproval.SignalJson.</summary>
    public class SignalCorrelationPendingApproval
    {
        public int Id { get; set; }

        public int SignalGroupId { get; set; }
        public virtual SignalGroup SignalGroup { get; set; } = default!;

        public string SignalJson { get; set; } = "{}";
        public string CandidatePositionIdsJson { get; set; } = "[]";
        public int? SelectedSignalPositionId { get; set; }

        public SignalCorrelationPendingApprovalAnswer Answer { get; set; } = SignalCorrelationPendingApprovalAnswer.Pending;

        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? AnsweredAt { get; set; }
    }
}
