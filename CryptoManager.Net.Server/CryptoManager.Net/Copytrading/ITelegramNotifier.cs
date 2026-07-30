namespace CryptoManager.Net.Copytrading
{
    /// <summary>Best-effort alert sender. No-op (and never throws) when Telegram:BotToken/Telegram:ChatId
    /// aren't configured, so it's safe to call unconditionally from anywhere - dev/tests included.</summary>
    public interface ITelegramNotifier
    {
        Task NotifyAsync(string message, CancellationToken ct = default);
    }
}
