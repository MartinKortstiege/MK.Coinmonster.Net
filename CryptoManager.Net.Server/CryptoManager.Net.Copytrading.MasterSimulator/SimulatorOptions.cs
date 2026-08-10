namespace CryptoManager.Net.Copytrading.MasterSimulator
{
    public enum SimulatorMode
    {
        Long,
        Short,
        /// <summary>Both Long and Short opened independently and simultaneously for the same symbol - requires the Master account to actually be in Bybit's Hedge (BothSides) position mode per symbol, checked/activated before the first trade on each symbol.</summary>
        Hedge
    }

    public class SimulatorOptions
    {
        public string ConnectionString { get; set; } = "Data Source=.;Initial Catalog=Cryptomanager;Integrated Security=True;TrustServerCertificate=True";
        public required string Group { get; set; }
        public int ConcurrentCoins { get; set; } = 5;
        public SimulatorMode Mode { get; set; } = SimulatorMode.Long;
        public decimal OrderSizeUsdt { get; set; } = 50m;
        public int IntervalSeconds { get; set; } = 30;
        public int VerifyTimeoutSeconds { get; set; } = 30;
        public string CsvPath { get; set; } = $"simulator-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
        public int TopCoinCount { get; set; } = 100;

        public static SimulatorOptions Parse(string[] args)
        {
            string? group = null;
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

            if (!options.TryGetValue("group", out group))
                throw new ArgumentException("Required: --group <CopyGroup Id or Name>");

            var result = new SimulatorOptions { Group = group };

            if (options.TryGetValue("connection", out var conn))
                result.ConnectionString = conn;
            if (options.TryGetValue("coins", out var coins))
                result.ConcurrentCoins = int.Parse(coins);
            if (options.TryGetValue("mode", out var mode))
                result.Mode = Enum.Parse<SimulatorMode>(mode, ignoreCase: true);
            if (options.TryGetValue("size", out var size))
                result.OrderSizeUsdt = decimal.Parse(size, System.Globalization.CultureInfo.InvariantCulture);
            if (options.TryGetValue("interval", out var interval))
                result.IntervalSeconds = int.Parse(interval);
            if (options.TryGetValue("verify-timeout", out var verifyTimeout))
                result.VerifyTimeoutSeconds = int.Parse(verifyTimeout);
            if (options.TryGetValue("csv", out var csv))
                result.CsvPath = csv;
            if (options.TryGetValue("top", out var top))
                result.TopCoinCount = int.Parse(top);

            return result;
        }

        public static void PrintUsage()
        {
            Console.WriteLine("""
                CryptoManager.Net Copytrading Master Simulator

                Connects to the Master account of an existing CopyGroup (credentials/environment read from
                the app's own SQL database - uses exactly what's configured there, e.g. Bybit Demo Trading
                if that account's Environment is set to "demo") and places random Futures trades to exercise
                copytrading end to end, verifying every action against each enabled Child account.

                Usage:
                  dotnet run -- --group <Id or Name> [options]

                Required:
                  --group <id|name>          CopyGroup to act as Master for (matched by Id or exact Name)

                Options:
                  --connection <string>       SQL connection string (default: local Cryptomanager DB)
                  --coins <N>                 Concurrently open coins (default: 5)
                  --mode <Long|Short|Hedge>   Trading mode (default: Long)
                  --size <USDT>               Order size in USDT for opens/enlarges/reduces (default: 50)
                  --interval <seconds>        Seconds between actions (default: 30)
                  --verify-timeout <seconds>  Max seconds to wait for a Child to reflect an action (default: 30)
                  --csv <path>                CSV output path (default: simulator-<timestamp>.csv)
                  --top <N>                   Size of the top-volume coin pool to pick from (default: 100)
                """);
        }
    }
}
