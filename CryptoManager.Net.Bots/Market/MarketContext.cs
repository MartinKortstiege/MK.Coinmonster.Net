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
}

/// <summary>Stage 1/2 provider: no market context at all.</summary>
public sealed class NullMarketContextProvider : IMarketContextProvider
{
    public static NullMarketContextProvider Instance { get; } = new();

    public MarketContext? GetContext(DateTime closeTime) => null;
}
