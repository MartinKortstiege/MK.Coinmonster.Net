using System.Text;

namespace Mt5PocMtApi
{
    /// <summary>
    /// Hand-rolled, semicolon-delimited per Prompt M1's exact spec ("aktion;t_ms;retcode;details") - same
    /// "no CsvHelper dependency for a small fixed shape" reasoning and RFC 4180-style quoting as
    /// CryptoManager.Net.Copytrading.MasterSimulator's CsvActionLogger, just a 4-column schema and a
    /// semicolon (not comma) delimiter to match what this prompt asked for and stay diffable against the
    /// Python harness's identically-shaped output.
    /// </summary>
    public class CsvLogger : IDisposable
    {
        private static readonly string[] Header = ["aktion", "t_ms", "retcode", "details"];

        private readonly StreamWriter _writer;

        public CsvLogger(string path)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var isNewFile = !File.Exists(path);
            _writer = new StreamWriter(path, append: true, Encoding.UTF8) { AutoFlush = true };
            if (isNewFile)
                _writer.WriteLine(string.Join(";", Header));
        }

        public void Write(string aktion, long tMs, string retcode, string details)
            => _writer.WriteLine(string.Join(";", new[] { aktion, tMs.ToString(), retcode, details }.Select(Escape)));

        private static string Escape(string value)
        {
            if (value.IndexOfAny([';', '"', '\n', '\r']) < 0)
                return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        public void Dispose() => _writer.Dispose();
    }
}
