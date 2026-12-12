namespace CryptoManager.Net.Safety
{
    /// <summary>
    /// <c>Testing:DemoOnly</c> - set only by the E2E instance (appsettings.E2E.json), never by Runtime/Production.
    /// When enabled, API keys that could trade real money are refused at entry (ApiKeysController) and when an
    /// exchange client is created (DemoOnly*Factory decorators). See doc/Testautomatisierung-Empfehlungen.md §5.
    /// </summary>
    public class DemoOnlyGuard
    {
        public const string ConfigKey = "Testing:DemoOnly";
        public const string StartupLogMessage = "E2E: nur Demo/Simulator";

        // Allowlist on purpose: exchanges also have live regional environments ("eu", "us", "hk", ...), so
        // "anything but live" would let real-money keys through.
        private static readonly string[] _demoEnvironmentMarkers = ["demo", "test", "sandbox", "paper"];

        public bool Enabled { get; }

        public DemoOnlyGuard(IConfiguration configuration) : this(configuration.GetValue<bool>(ConfigKey))
        {
        }

        public DemoOnlyGuard(bool enabled)
        {
            Enabled = enabled;
        }

        public static bool IsDemoOrSimulator(string exchange, string? environment)
            => string.Equals(exchange, "Simulator", StringComparison.OrdinalIgnoreCase)
               || (!string.IsNullOrWhiteSpace(environment) && _demoEnvironmentMarkers.Any(x => environment.Contains(x, StringComparison.OrdinalIgnoreCase)));

        public bool Allows(string exchange, string? environment) => !Enabled || IsDemoOrSimulator(exchange, environment);

        public string RejectionMessage(string exchange, string? environment)
            => $"{ConfigKey}: {exchange} key with environment '{environment ?? "<none>"}' refused - this instance only accepts demo/testnet keys and the Simulator exchange.";

        public void EnsureAllowed(string exchange, string? environment)
        {
            if (!Allows(exchange, environment))
                throw new InvalidOperationException(RejectionMessage(exchange, environment));
        }
    }
}
