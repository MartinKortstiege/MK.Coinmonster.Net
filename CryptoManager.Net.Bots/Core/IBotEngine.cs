namespace CryptoManager.Net.Bots.Core;

/// <summary>
/// A bot's decision logic as a pure function (ARCHITEKTUR §6.1, decision E1): state + event in, new state + commands
/// out. No clock, no randomness, no I/O, no mutable static state - the backtest runner and the live server runner
/// drive the SAME implementation, which is what makes backtests a faithful prediction of the live bot.
/// </summary>
public interface IBotEngine<TState>
{
    /// <summary>SemVer, raised on EVERY behavior change - stored with every backtest run and live bot.</summary>
    string Version { get; }

    /// <summary>Must not mutate <paramref name="state"/>.</summary>
    (TState State, IReadOnlyList<BotCommand> Commands) Handle(TState state, BotEvent evt);
}
