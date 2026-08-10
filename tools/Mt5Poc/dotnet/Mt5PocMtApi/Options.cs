namespace Mt5PocMtApi
{
    /// <summary>
    /// CLI options for the MtApi5 PoC harness. Parsing mirrors
    /// CryptoManager.Net.Copytrading.MasterSimulator's own SimulatorOptions convention (plain --key value
    /// pairs, no external CLI-parsing package) for consistency with the main solution's house style, even
    /// though this project deliberately doesn't reference it.
    /// </summary>
    public class Options
    {
        public string Host { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 8228;
        public required string Symbol { get; set; }
        public int DealsHistoryDays { get; set; } = 7;
        public string CsvPath { get; set; } = $"mtapi-run-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
        public bool ConfirmLive { get; set; }

        public static Options Parse(string[] args)
        {
            string? symbol = null;
            var options = new Dictionary<string, string>();
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] == "--confirm-live")
                {
                    options["confirm-live"] = "true";
                    continue;
                }

                if (!args[i].StartsWith("--"))
                    continue;

                var name = args[i][2..];
                var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"Missing value for --{name}");
                options[name] = value;
                i++;
            }

            if (!options.TryGetValue("symbol", out symbol))
                throw new ArgumentException("Required: --symbol <name as shown in the terminal, e.g. BTCUSD>");

            var result = new Options { Symbol = symbol };

            if (options.TryGetValue("host", out var host))
                result.Host = host;
            if (options.TryGetValue("port", out var port))
                result.Port = int.Parse(port);
            if (options.TryGetValue("deals-days", out var dealsDays))
                result.DealsHistoryDays = int.Parse(dealsDays);
            if (options.TryGetValue("csv", out var csv))
                result.CsvPath = csv;
            if (options.ContainsKey("confirm-live"))
                result.ConfirmLive = true;

            return result;
        }

        public static void PrintUsage()
        {
            Console.WriteLine("""
                MT5 PoC Harness - MtApi5 bridge

                Runs a scripted sequence (Connect, AccountInfo, SymbolInfo dump, Positions, Deals history,
                Market order with TP/SL at MinLot, Modify TP/SL, Close) against a running MT5 terminal via
                the MtApi5 EA/client bridge, timing every action and writing results to CSV
                (aktion;t_ms;retcode;details). Refuses to place/modify/close orders on a non-Demo account
                unless --confirm-live is passed - do not pass that flag for this PoC.

                Usage:
                  dotnet run -- --symbol <name> [options]

                Required:
                  --symbol <name>        Symbol to trade, exactly as shown in the terminal (e.g. BTCUSD)

                Options:
                  --host <ip>            MtApi5 bridge host (default: 127.0.0.1)
                  --port <n>             MtApi5 bridge port (default: 8228 - confirm against the EA's own config)
                  --deals-days <n>       Deals-history lookback window in days (default: 7)
                  --csv <path>           CSV output path (default: mtapi-run-<timestamp>.csv)
                  --confirm-live         Override the Demo-account guard - do NOT use for this PoC
                """);
        }
    }
}
