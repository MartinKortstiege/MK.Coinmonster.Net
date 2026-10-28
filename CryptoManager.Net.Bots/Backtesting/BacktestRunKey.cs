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
    /// <param name="configHash"><see cref="Dca.DcaDynamics.RunHash"/> - over the configuration as it acts, so switched-off
    /// dynamics blocks (DCA-16) give the same key as none.</param>
    /// <param name="marketContextIdentity">The <see cref="Market.IMarketContextProvider.Identity"/> of a run with
    /// indicator features (I1) - only then part of the key, so every run without them keeps its key.</param>
    public static string Compute(string engineVersion, string configHash, string dataFingerprint, BacktestSettings settings, SymbolTradingRules rules,
        string? marketContextIdentity = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(rules);

        // Canonical JSON (normalized decimals), so 2m and 2.0m slippage give the same key.
        IEnumerable<string> parts =
        [
            engineVersion,
            configHash,
            dataFingerprint,
            JsonSerializer.Serialize(settings, DcaConfigSchema.SerializerOptions),
            JsonSerializer.Serialize(rules, DcaConfigSchema.SerializerOptions)
        ];
        if (marketContextIdentity != null)
        {
            parts = parts.Append("marketContext:" + marketContextIdentity);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))));
    }

    /// <summary>The key of an existing result (its run info carries all inputs).</summary>
    public static string Of(BacktestResult result)
        => Compute(result.Info.EngineVersion, result.Info.ConfigHash ?? string.Empty, result.Info.DataFingerprint, result.Info.Settings, result.Info.Rules,
            result.Info.MarketContextIdentity);
}
