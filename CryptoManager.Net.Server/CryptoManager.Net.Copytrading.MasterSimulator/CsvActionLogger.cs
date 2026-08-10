using System.Text;

namespace CryptoManager.Net.Copytrading.MasterSimulator
{
    public class CsvActionRow
    {
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        public string TradeId { get; set; } = "";
        public string Action { get; set; } = "";
        public string Symbol { get; set; } = "";
        public string Side { get; set; } = "";
        public bool MasterOrderSuccess { get; set; }
        public string MasterDetail { get; set; } = "";
        public int ChildAccountId { get; set; }
        public string ExpectedChildState { get; set; } = "";
        public string ActualChildState { get; set; } = "";
        /// <summary>"OK" or "FAIL" - a plain, filterable string rather than a bool column, per the explicit ask ("Extra Spalte ok oder fail zum einfachen filtern").</summary>
        public string Result { get; set; } = "";
        public string ErrorMessage { get; set; } = "";
    }

    /// <summary>
    /// Hand-rolled rather than a CsvHelper dependency - the row shape is small and fixed, and this avoids
    /// pulling in a NuGet package for a nine-column flat file. Quotes any field containing a comma, quote,
    /// or newline per RFC 4180 (doubling embedded quotes) - MasterDetail/ErrorMessage can contain either
    /// (a Bybit error message, or a comma-separated qty/price summary).
    /// </summary>
    public class CsvActionLogger : IDisposable
    {
        private static readonly string[] Header =
        [
            "Timestamp", "TradeId", "Action", "Symbol", "Side", "MasterOrderSuccess", "MasterDetail",
            "ChildAccountId", "ExpectedChildState", "ActualChildState", "Result", "ErrorMessage"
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
                row.TradeId,
                row.Action,
                row.Symbol,
                row.Side,
                row.MasterOrderSuccess.ToString(),
                row.MasterDetail,
                row.ChildAccountId.ToString(),
                row.ExpectedChildState,
                row.ActualChildState,
                row.Result,
                row.ErrorMessage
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
