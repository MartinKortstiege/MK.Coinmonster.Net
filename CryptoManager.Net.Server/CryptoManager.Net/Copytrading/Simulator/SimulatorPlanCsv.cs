using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;
using System.Globalization;

namespace CryptoManager.Net.Copytrading.Simulator
{
    public record SimulatorPlanCsvResult(List<SimulatorPlanEntry> Entries, List<string> Errors);

    /// <summary>
    /// Hand-rolled reader for the Ablaufplan CSV format (no CsvHelper dependency - same convention
    /// MasterSimulator's own CsvActionLogger already establishes for this project), RFC 4180-aware (quoted
    /// fields, doubled embedded quotes) since the file is meant to be hand-edited and a naive Split(',')
    /// would break on any quoted field.
    ///
    /// Columns: SequenceNumber,Timestamp,EventType,Symbol,BaseAsset,QuoteAsset,PositionSide,Qty,Price,
    /// ExchangeOrderId. No raw Side column - Side is always derived from EventType+PositionSide at replay
    /// time (see SimulatorMasterEventSource.BuildSharedFuturesOrder), so a hand-edited file can't produce a
    /// "Side says Sell but PositionSide says Long" contradiction.
    ///
    /// Validates structurally (parseable rows, required fields, valid enum values, positive Qty/Price,
    /// ExchangeOrderId unique within the file) but does NOT require every Entry to have a matching Exit - an
    /// unmatched Entry is a legitimate still-open position at export time, not an error (see
    /// PLAN's "reconciliation caveat": a fast/compressed replay only gets a handful of real reconciliation
    /// sweeps, so this validation is the only safety net a malformed plan gets - it just isn't the right
    /// place to reject an intentionally-open position).
    /// </summary>
    public static class SimulatorPlanCsv
    {
        private static readonly string[] Header =
        [
            "SequenceNumber", "Timestamp", "EventType", "Symbol", "BaseAsset", "QuoteAsset", "PositionSide", "Qty", "Price", "ExchangeOrderId"
        ];

        public static SimulatorPlanCsvResult Parse(TextReader reader)
        {
            var entries = new List<SimulatorPlanEntry>();
            var errors = new List<string>();
            var seenOrderIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var headerLine = reader.ReadLine();
            if (headerLine == null)
            {
                errors.Add("File is empty.");
                return new SimulatorPlanCsvResult(entries, errors);
            }

            var headerFields = SplitLine(headerLine);
            if (!headerFields.SequenceEqual(Header, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"Unexpected header. Expected: {string.Join(",", Header)}");
                return new SimulatorPlanCsvResult(entries, errors);
            }

            var lineNumber = 1;
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                lineNumber++;
                if (line.Length == 0)
                    continue;

                var fields = SplitLine(line);
                if (fields.Count != Header.Length)
                {
                    errors.Add($"Line {lineNumber}: expected {Header.Length} columns, found {fields.Count}.");
                    continue;
                }

                if (!TryParseRow(fields, lineNumber, out var entry, out var rowError))
                {
                    errors.Add(rowError!);
                    continue;
                }

                if (!seenOrderIds.Add(entry!.ExchangeOrderId))
                {
                    errors.Add($"Line {lineNumber}: duplicate ExchangeOrderId '{entry.ExchangeOrderId}' - each row must have a unique order id.");
                    continue;
                }

                entries.Add(entry);
            }

            return new SimulatorPlanCsvResult(entries, errors);
        }

        private static bool TryParseRow(List<string> fields, int lineNumber, out SimulatorPlanEntry? entry, out string? error)
        {
            entry = null;

            if (!int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sequenceNumber))
            {
                error = $"Line {lineNumber}: invalid SequenceNumber '{fields[0]}'.";
                return false;
            }
            if (!DateTime.TryParse(fields[1], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var timestamp))
            {
                error = $"Line {lineNumber}: invalid Timestamp '{fields[1]}' (expected a round-trip ISO 8601 value).";
                return false;
            }
            if (!Enum.TryParse<SimulatorPlanEventType>(fields[2], ignoreCase: true, out var eventType))
            {
                error = $"Line {lineNumber}: invalid EventType '{fields[2]}' (expected Entry or Exit).";
                return false;
            }
            var symbol = fields[3];
            var baseAsset = fields[4];
            var quoteAsset = fields[5];
            if (string.IsNullOrWhiteSpace(symbol) || string.IsNullOrWhiteSpace(baseAsset) || string.IsNullOrWhiteSpace(quoteAsset))
            {
                error = $"Line {lineNumber}: Symbol/BaseAsset/QuoteAsset must not be blank.";
                return false;
            }
            if (!Enum.TryParse<SharedPositionSide>(fields[6], ignoreCase: true, out var positionSide))
            {
                error = $"Line {lineNumber}: invalid PositionSide '{fields[6]}' (expected Long or Short).";
                return false;
            }
            if (!decimal.TryParse(fields[7], NumberStyles.Number, CultureInfo.InvariantCulture, out var qty) || qty <= 0)
            {
                error = $"Line {lineNumber}: invalid Qty '{fields[7]}' (must be a positive number).";
                return false;
            }
            if (!decimal.TryParse(fields[8], NumberStyles.Number, CultureInfo.InvariantCulture, out var price) || price <= 0)
            {
                error = $"Line {lineNumber}: invalid Price '{fields[8]}' (must be a positive number).";
                return false;
            }
            var exchangeOrderId = fields[9];
            if (string.IsNullOrWhiteSpace(exchangeOrderId))
            {
                error = $"Line {lineNumber}: ExchangeOrderId must not be blank.";
                return false;
            }

            entry = new SimulatorPlanEntry
            {
                SequenceNumber = sequenceNumber,
                Timestamp = timestamp,
                EventType = eventType,
                Symbol = symbol,
                BaseAsset = baseAsset,
                QuoteAsset = quoteAsset,
                PositionSide = positionSide,
                Qty = qty,
                Price = price,
                ExchangeOrderId = exchangeOrderId
            };
            error = null;
            return true;
        }

        private static List<string> SplitLine(string line)
        {
            var fields = new List<string>();
            var current = new System.Text.StringBuilder();
            var inQuotes = false;

            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            current.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        current.Append(c);
                    }
                }
                else if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            fields.Add(current.ToString());
            return fields;
        }
    }
}
