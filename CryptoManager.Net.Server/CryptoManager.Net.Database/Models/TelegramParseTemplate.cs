namespace CryptoManager.Net.Database.Models
{
    /// <summary>TG-3: one user-authored parse template for a Telegram source - the DB-backed counterpart of
    /// Signals.TelegramTemplateDefinition (that record is what TelegramSignalParser actually consumes; the web
    /// layer maps rows of this table to it). Order decides match priority within a source - the first Enabled
    /// template (by ascending Order) whose Pattern matches wins (TelegramSignalParser.TryParse).</summary>
    public class TelegramParseTemplate
    {
        public int Id { get; set; }

        public int SignalSourceId { get; set; }
        public virtual SignalSource SignalSource { get; set; } = default!;

        public int Order { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Pattern { get; set; } = string.Empty;

        /// <summary>SignalAction.ToString() (Signals.SignalAction lives in the main project, which the
        /// Database project can't reference - same free-form-string convention as SignalTrade.RejectReasonCode)
        /// - parsed back with Enum.Parse by the web layer.</summary>
        public string Action { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public DateTime CreatedAt { get; set; }
    }
}
