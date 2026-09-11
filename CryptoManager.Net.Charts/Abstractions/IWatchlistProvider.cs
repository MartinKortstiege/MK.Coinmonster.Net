namespace CryptoManager.Net.Charts.Abstractions;

public interface IWatchlistProvider
{
    Task<IReadOnlyList<WatchlistItem>> GetWatchlistAsync();
}
