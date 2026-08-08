using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Futures
{
    /// <summary>
    /// On-demand, incremental sync of a plain (non-Copytrading) UserApiKey's own closed-trade history from
    /// the exchange into FuturesTrade - called at the top of every Futures dashboard endpoint ("sync then
    /// read"), not a live background tracker (the user explicitly doesn't want one - this data is also meant
    /// to be reused later for other analysis/bot development, so it's a real persisted table, not a cache).
    /// Unlike MasterTradeTracker, there's no FIFO entry/exit matching here - Bybit's Closed PnL endpoint
    /// already aggregates each closed position into one row with real realized PnL.
    /// </summary>
    public class FuturesTradeSyncService
    {
        // First-ever sync for an account has no watermark to resume from - bounded rather than unbounded so
        // a very old account doesn't pull years of history on its very first dashboard view. Later syncs
        // always resume from MAX(CloseTime), so this only ever applies once per account.
        private static readonly TimeSpan InitialLookback = TimeSpan.FromDays(90);

        // Confirmed live: Bybit's closed-pnl endpoint caps the queryable [startTime, endTime] interval at 7
        // days per call (and silently defaults to "last 7 days" if endTime is omitted) - a wider window
        // must be split into consecutive <=7-day chunks, each independently cursor-paginated.
        private static readonly TimeSpan MaxQueryWindow = TimeSpan.FromDays(7);

        private readonly TrackerContext _dbContext;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly ILogger<FuturesTradeSyncService> _logger;

        public FuturesTradeSyncService(TrackerContext dbContext, IChildTradingClientFactory clientFactory, ILogger<FuturesTradeSyncService> logger)
        {
            _dbContext = dbContext;
            _clientFactory = clientFactory;
            _logger = logger;
        }

        /// <summary>Best-effort - a failed exchange call (or any other exception) is logged and swallowed so
        /// the dashboard still renders off whatever's already persisted, rather than failing the whole page
        /// over a transient exchange issue.</summary>
        public async Task SyncAsync(UserApiKey account, TradingMode tradingMode, CancellationToken ct)
        {
            try
            {
                var lastCloseTime = await _dbContext.FuturesTrades
                    .Where(x => x.UserApiKeyId == account.Id)
                    .OrderByDescending(x => x.CloseTime)
                    .Select(x => (DateTime?)x.CloseTime)
                    .FirstOrDefaultAsync(ct);

                var startTime = lastCloseTime ?? DateTime.UtcNow.Subtract(InitialLookback);
                var overallEnd = DateTime.UtcNow;
                _logger.LogInformation("FuturesTradeSyncService: syncing account {AccountId} ({Exchange}) from {StartTime} to {EndTime}", account.Id, account.Exchange, startTime, overallEnd);

                var client = _clientFactory.Create(account, tradingMode);
                var fetched = new List<FuturesTrade>();

                for (var windowStart = startTime; windowStart < overallEnd; windowStart = windowStart.Add(MaxQueryWindow))
                {
                    var windowEnd = windowStart.Add(MaxQueryWindow) < overallEnd ? windowStart.Add(MaxQueryWindow) : overallEnd;
                    string? cursor = null;

                    do
                    {
                        var (items, nextCursor) = await client.GetClosedPnlAsync(windowStart, windowEnd, cursor, ct);
                        if (items == null)
                        {
                            _logger.LogWarning("FuturesTradeSyncService: closed PnL fetch failed for account {AccountId} - falling back to already-persisted data", account.Id);
                            return;
                        }

                        foreach (var item in items)
                        {
                            var (baseAsset, quoteAsset) = SplitUsdtQuotedSymbol(item.Symbol);
                            fetched.Add(new FuturesTrade
                            {
                                UserApiKeyId = account.Id,
                                ExchangeOrderId = item.ExchangeOrderId,
                                Symbol = item.Symbol,
                                BaseAsset = baseAsset,
                                QuoteAsset = quoteAsset,
                                Side = item.Side,
                                Qty = item.Qty,
                                EntryPrice = item.EntryPrice,
                                ExitPrice = item.ExitPrice,
                                RealizedPnl = item.RealizedPnl,
                                OpenFee = item.OpenFee,
                                CloseFee = item.CloseFee,
                                Leverage = item.Leverage,
                                OpenTime = item.OpenTime,
                                CloseTime = item.CloseTime
                            });
                        }

                        cursor = nextCursor;
                    } while (!string.IsNullOrEmpty(cursor));
                }

                _logger.LogInformation("FuturesTradeSyncService: account {AccountId} fetched {Count} closed-PnL rows total", account.Id, fetched.Count);

                if (fetched.Count == 0)
                    return;

                // Re-fetching from the watermark forward will always include the boundary trade(s) closed
                // exactly at lastCloseTime again - dedup against what's already persisted rather than
                // assuming everything returned is new.
                var fetchedOrderIds = fetched.Select(x => x.ExchangeOrderId).ToList();
                var existingOrderIds = (await _dbContext.FuturesTrades
                    .Where(x => x.UserApiKeyId == account.Id && fetchedOrderIds.Contains(x.ExchangeOrderId))
                    .Select(x => x.ExchangeOrderId)
                    .ToListAsync(ct))
                    .ToHashSet();

                var toInsert = fetched.Where(x => !existingOrderIds.Contains(x.ExchangeOrderId)).ToList();
                if (toInsert.Count == 0)
                    return;

                _dbContext.FuturesTrades.AddRange(toInsert);
                await _dbContext.SaveChangesAsync(ct);
                _logger.LogInformation("FuturesTradeSyncService: account {AccountId} persisted {Count} new rows ({SkippedCount} already known)", account.Id, toInsert.Count, fetched.Count - toInsert.Count);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FuturesTradeSyncService: sync failed for account {AccountId} - falling back to already-persisted data", account.Id);
            }
        }

        // Bybit's Closed PnL response gives the combined symbol only (e.g. "BTCUSDT") - same
        // best-effort USDT-quoted assumption CopySyncCalculator.SplitUsdtQuotedSymbol already makes
        // elsewhere in this codebase, inlined here since that helper takes a SharedPosition, not a raw string.
        private static (string BaseAsset, string QuoteAsset) SplitUsdtQuotedSymbol(string symbol)
        {
            const string quoteAsset = "USDT";
            return symbol.EndsWith(quoteAsset, StringComparison.OrdinalIgnoreCase)
                ? (symbol[..^quoteAsset.Length], quoteAsset)
                : (string.Empty, string.Empty);
        }
    }
}
