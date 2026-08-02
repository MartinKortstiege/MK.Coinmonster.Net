using CryptoClients.Net.Interfaces;
using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Live trading-fee lookup for the Copytrading reconciliation tabs (P&L / Order History) - deliberately a
    /// separate, narrow seam rather than a new member on IChildTradingClient (that interface's own doc
    /// comment: "narrow and project-owned... so tests can fake order execution with a handful of members" -
    /// a fee-history read is unrelated to order execution and would force every existing
    /// IChildTradingClient fake/test to grow it for no reason). Nothing in the Copytrading pipeline persists
    /// fees anywhere today (confirmed via exhaustive grep before building this) - this always hits the
    /// exchange live, on demand, for just the symbols currently being displayed.
    /// </summary>
    public interface ICopyFeeHistoryClient
    {
        /// <summary>
        /// Fees for one account/symbol's most recent `limit` trades, summed per OrderId (a single order can
        /// have several fills, each with its own fee). Never throws - any failure (bad credentials, exchange
        /// error, unsupported exchange) returns an empty dictionary, which callers must treat as "fee
        /// unknown" for every order id, never as "fee is zero".
        /// </summary>
        Task<IReadOnlyDictionary<string, decimal>> GetFeesByOrderIdAsync(UserApiKey account, TradingMode tradingMode, string baseAsset, string quoteAsset, int limit, CancellationToken ct);
    }

    public class SdkCopyFeeHistoryClient : ICopyFeeHistoryClient
    {
        private readonly IExchangeUserClientProvider _clientProvider;
        private readonly ILogger<SdkCopyFeeHistoryClient> _logger;

        public SdkCopyFeeHistoryClient(IExchangeUserClientProvider clientProvider, ILogger<SdkCopyFeeHistoryClient> logger)
        {
            _clientProvider = clientProvider;
            _logger = logger;
        }

        public async Task<IReadOnlyDictionary<string, decimal>> GetFeesByOrderIdAsync(UserApiKey account, TradingMode tradingMode, string baseAsset, string quoteAsset, int limit, CancellationToken ct)
        {
            try
            {
                var apiCredential = ExchangeCredentials.CreateCredentialsForExchange(account.Exchange, new DynamicCredentials(tradingMode, account.Key, account.Secret, account.Pass));
                var credentials = ExchangeCredentials.CreateFrom(account.Exchange, apiCredential);
                var environments = new Dictionary<string, string?> { { account.Exchange, account.Environment } };
                // Same cache-key convention as SdkChildTradingClient (per UserApiKey, not per app user) - see
                // that class's own doc comment for the real incident this avoids (a Master and Child client
                // silently sharing one cached connection).
                var client = _clientProvider.GetRestClient($"{account.UserId}-{account.Id}-{tradingMode}", credentials, environments);

                var sharedSymbol = new SharedSymbol(tradingMode, baseAsset, quoteAsset);
                var result = await client.GetFuturesUserTradesAsync(account.Exchange, new GetUserTradesRequest(sharedSymbol, limit: limit));
                if (!result.Success)
                {
                    _logger.LogWarning("SdkCopyFeeHistoryClient: failed to fetch trade history for account {AccountId} symbol {BaseAsset}{QuoteAsset}: {Error}", account.Id, baseAsset, quoteAsset, result.Error?.Message);
                    return new Dictionary<string, decimal>();
                }

                return result.Data
                    .Where(x => !string.IsNullOrEmpty(x.OrderId))
                    .GroupBy(x => x.OrderId!)
                    .ToDictionary(g => g.Key, g => g.Sum(x => x.Fee ?? 0m));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SdkCopyFeeHistoryClient: exception fetching trade history for account {AccountId} symbol {BaseAsset}{QuoteAsset}", account.Id, baseAsset, quoteAsset);
                return new Dictionary<string, decimal>();
            }
        }
    }
}
