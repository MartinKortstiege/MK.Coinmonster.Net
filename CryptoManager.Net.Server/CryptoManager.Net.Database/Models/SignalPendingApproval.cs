using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    public enum SignalPendingApprovalAnswer
    {
        Pending,
        Approved,
        Rejected,
        /// <summary>SignalApprovalTimeoutService found this still Pending past ExpiresAt (default 15 minutes -
        /// see ST-5 acceptance criteria) and expired it - the matching SignalTrade is marked Rejected the
        /// same way an explicit human Reject would.</summary>
        Expired
    }

    /// <summary>ST-5 approval-mode: a frozen Open-signal intent awaiting a human decision, created by
    /// SignalTradeExecutor.HandleOpenAsync when the target SignalLink has ApprovalRequired=true, instead of
    /// executing immediately. SignalJson is the full Signal record (System.Text.Json, same convention as
    /// Signal.RawPayload/SignalJournalEntry.MessageJson) - re-deserialized by SignalTradeExecutor.ApproveAsync
    /// to re-enter the normal execution path against the SAME SignalTrade row (still Id-stable) rather than
    /// creating a new one. One row per SignalTrade at a time (unique index) - a trade only ever sits in
    /// PendingApproval once before moving to a terminal status.</summary>
    [Index(nameof(SignalTradeId), IsUnique = true)]
    public class SignalPendingApproval
    {
        public int Id { get; set; }

        public int SignalTradeId { get; set; }
        public virtual SignalTrade SignalTrade { get; set; } = default!;

        public string SignalJson { get; set; } = "{}";

        public SignalPendingApprovalAnswer Answer { get; set; } = SignalPendingApprovalAnswer.Pending;

        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? AnsweredAt { get; set; }
    }
}
