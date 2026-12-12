namespace CryptoManager.Net.Bots.Market;

/// <summary>Market phase classification - stage 3 (volume strategy / AI). Stage 1 always reports
/// <see cref="Unknown"/>.</summary>
public enum MarketPhase
{
    Unknown,
    Accumulation,
    Markup,
    Distribution,
    Markdown,
    Range
}

/// <summary>
/// What is known about the market at one point in time, handed to the entry gates with every closed candle
/// (ARCHITEKTUR §9). Stage 1 never fills it (<see cref="NullMarketContextProvider"/>); stage 3 adds market phase and
/// named features (VWAP distance, money flow/CVD, Wellenanker signals, ...). A provider must only use data that was
/// KNOWN at <see cref="Time"/> - no look-ahead, or backtests become worthless.
/// </summary>
public sealed record MarketContext(DateTime Time, MarketPhase Phase, IReadOnlyDictionary<string, double> Features)
{
    public static MarketContext Unknown(DateTime time) => new(time, MarketPhase.Unknown, new Dictionary<string, double>());
}

public interface IMarketContextProvider
{
    /// <summary>The context as known at the close of the candle ending at <paramref name="closeTime"/>, or null when
    /// the provider has nothing to say.</summary>
    MarketContext? GetContext(DateTime closeTime);

    /// <summary>
    /// Everything the contexts depend on beyond the run's own candles - calculation version, feature definitions, the
    /// history before the period (I1). Part of the <see cref="Backtesting.BacktestRunKey"/>; null = the provider adds
    /// nothing, and the run keeps the key it had without one.
    /// </summary>
    string? Identity => null;
}

/// <summary>
/// I4: indicator features computed ONCE for a whole optimization job, over one series - each run gets a view on the
/// features its configuration reads instead of a provider of its own. A view's values and
/// <see cref="IMarketContextProvider.Identity"/> are the source's, so every candidate reads exactly what a backtest
/// with the source's features over the same series reads.
/// </summary>
public interface IFeatureContextSource
{
    /// <summary>Every feature the source holds.</summary>
    IReadOnlyList<Features.FeatureDefinition> Definitions { get; }

    /// <summary>The provider of a run that reads <paramref name="features"/>.</summary>
    /// <exception cref="ArgumentException">A feature the source doesn't hold.</exception>
    IMarketContextProvider For(IReadOnlyCollection<Features.FeatureDefinition> features);
}

/// <summary>Stage 1/2 provider: no market context at all.</summary>
public sealed class NullMarketContextProvider : IMarketContextProvider
{
    public static NullMarketContextProvider Instance { get; } = new();

    public MarketContext? GetContext(DateTime closeTime) => null;

    public string? Identity => null;
}
