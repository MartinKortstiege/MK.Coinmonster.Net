namespace CryptoManager.Net.Signals.SignalSimulator
{
    public class SimulatorOptions
    {
        public string ConnectionString { get; set; } = "Data Source=.;Initial Catalog=Cryptomanager;Integrated Security=True;TrustServerCertificate=True";
        public required string Group { get; set; }
        public string BaseUrl { get; set; } = "https://localhost:7301";
        public required string Email { get; set; }
        public required string Password { get; set; }
        public int ConcurrentCoins { get; set; } = 5;
        public int IntervalSeconds { get; set; } = 30;
        public int VerifyTimeoutSeconds { get; set; } = 30;
        /// <summary>Percent chance per tick of sending a "chaos" signal instead of advancing a normal
        /// Open/PartialClose/Close lifecycle - broken references, duplicate opens, stale closes (ST-6/ST-7
        /// acceptance criteria's "kaputte Referenzen, Duplikate, Stale").</summary>
        public int ChaosRatePct { get; set; } = 15;
        public string CsvPath { get; set; } = $"signal-simulator-{DateTime.Now:yyyyMMdd-HHmmss}.csv";

        public static SimulatorOptions Parse(string[] args)
        {
            var options = new Dictionary<string, string>();
            for (var i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--"))
                    continue;

                var name = args[i][2..];
                var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"Missing value for --{name}");
                options[name] = value;
                i++;
            }

            if (!options.TryGetValue("group", out var group))
                throw new ArgumentException("Required: --group <SignalGroup Id or Name>");
            if (!options.TryGetValue("email", out var email))
                throw new ArgumentException("Required: --email <login email>");
            if (!options.TryGetValue("password", out var password))
                throw new ArgumentException("Required: --password <login password>");

            var result = new SimulatorOptions { Group = group, Email = email, Password = password };

            if (options.TryGetValue("connection", out var conn))
                result.ConnectionString = conn;
            if (options.TryGetValue("base-url", out var baseUrl))
                result.BaseUrl = baseUrl;
            if (options.TryGetValue("coins", out var coins))
                result.ConcurrentCoins = int.Parse(coins);
            if (options.TryGetValue("interval", out var interval))
                result.IntervalSeconds = int.Parse(interval);
            if (options.TryGetValue("verify-timeout", out var verifyTimeout))
                result.VerifyTimeoutSeconds = int.Parse(verifyTimeout);
            if (options.TryGetValue("chaos-rate", out var chaosRate))
                result.ChaosRatePct = int.Parse(chaosRate);
            if (options.TryGetValue("csv", out var csv))
                result.CsvPath = csv;

            return result;
        }

        public static void PrintUsage()
        {
            Console.WriteLine("""
                CryptoManager.Net Signal-Trading Simulator

                Logs in against the app's own HTTP API (like any real user) and posts configurable signal
                chains (Open -> Modify TP/SL -> PartialClose -> Close) to an existing Manual SignalSource's
                ingest endpoint (POST /signals/manual/{sourceId}), exercising the full Signal-Trading pipeline
                end to end against a real Child account - correlation, execution, reconciliation. Periodically
                injects "chaos" signals (broken RefSourceRef, duplicate Opens, stale Closes on an already-
                closed position) instead of a normal lifecycle step, per --chaos-rate.

                Verifies each normal lifecycle step by polling the app's own
                GET /signal/groups/{id}/positions?childApiKeyId=... until the expected state appears (or the
                verify-timeout elapses), same "expected vs actual" CSV audit trail convention as the
                Copytrading Master Simulator.

                Usage:
                  dotnet run -- --group <Id or Name> --email <email> --password <password> [options]

                Required:
                  --group <id|name>       SignalGroup to drive (matched by Id or exact Name) - its SignalSource
                                          must be of type Manual
                  --email <email>         Login email for the account that owns the group
                  --password <password>   Login password

                Options:
                  --connection <string>   SQL connection string (default: local Cryptomanager DB)
                  --base-url <url>        App base URL (default: https://localhost:7301)
                  --coins <N>             Concurrently open coin slots (default: 5)
                  --interval <seconds>    Seconds between ticks (default: 30)
                  --verify-timeout <sec>  Max seconds to wait for a step to be reflected (default: 30)
                  --chaos-rate <0-100>    Percent chance per tick of a chaos signal instead of a normal
                                          lifecycle step (default: 15)
                  --csv <path>            CSV output path (default: signal-simulator-<timestamp>.csv)
                """);
        }
    }
}
