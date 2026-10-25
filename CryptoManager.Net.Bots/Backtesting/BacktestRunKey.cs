using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>
/// Identity of a backtest run (ARCHITEKTUR §7.2): engine version, config hash, data fingerprint, the run's assumptions
/// and the symbol rules - everything the result depends on. Same key ⇒ bit-identical result, so a stored run can be
/// shown instead of simulating again (story DCA-7; stage 3 deduplicates its search with it).
/// </summary>
public static class BacktestRunKey
{
    public static string Compute(string engineVersion, string configHash, string dataFingerprint, BacktestSettings settings, SymbolTradingRules rules)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(rules);

        // Canonical JSON (normalized decimals), so 2m and 2.0m slippage give the same key.
        var text = string.Join('\n',
            engineVersion,
            configHash,
            dataFingerprint,
            JsonSerializer.Serialize(settings, DcaConfigSchema.SerializerOptions),
            JsonSerializer.Serialize(rules, DcaConfigSchema.SerializerOptions));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>The key of an existing result (its run info carries all inputs).</summary>
    public static string Of(BacktestResult result)
        => Compute(result.Info.EngineVersion, result.Info.ConfigHash ?? string.Empty, result.Info.DataFingerprint, result.Info.Settings, result.Info.Rules);
}
