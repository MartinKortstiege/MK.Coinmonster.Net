using System.Text;

namespace CryptoManager.Net.Signals.SignalSimulator
{
    public class CsvActionRow
    {
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        public string SlotId { get; set; } = "";
        public string Action { get; set; } = "";
        public string Symbol { get; set; } = "";
        public bool PostSuccess { get; set; }
        public string PostDetail { get; set; } = "";
        public string ExpectedChildState { get; set; } = "";
        public string ActualChildState { get; set; } = "";
        /// <summary>"OK" or "FAIL" - matches CopytradingMasterSimulator's own filterable-string convention.</summary>
        public string Result { get; set; } = "";
    }

    /// <summary>Hand-rolled CSV writer - same convention/reasoning as
    /// CryptoManager.Net.Copytrading.MasterSimulator.CsvActionLogger (small fixed row shape, not worth a
    /// CsvHelper dependency).</summary>
    public class CsvActionLogger : IDisposable
    {
        private static readonly string[] Header =
        [
            "Timestamp", "SlotId", "Action", "Symbol", "PostSuccess", "PostDetail", "ExpectedChildState", "ActualChildState", "Result"
        ];

        private readonly StreamWriter _writer;

        public CsvActionLogger(string path)
        {
            var isNewFile = !File.Exists(path);
            _writer = new StreamWriter(path, append: true, Encoding.UTF8) { AutoFlush = true };
            if (isNewFile)
                _writer.WriteLine(string.Join(",", Header));
        }

        public void Write(CsvActionRow row)
        {
            var fields = new[]
            {
                row.Timestamp.ToString("O"),
                row.SlotId,
                row.Action,
                row.Symbol,
                row.PostSuccess.ToString(),
                row.PostDetail,
                row.ExpectedChildState,
                row.ActualChildState,
                row.Result
            };
            _writer.WriteLine(string.Join(",", fields.Select(Escape)));
        }

        private static string Escape(string value)
        {
            if (value.IndexOfAny([',', '"', '\n', '\r']) < 0)
                return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        public void Dispose() => _writer.Dispose();
    }
}
