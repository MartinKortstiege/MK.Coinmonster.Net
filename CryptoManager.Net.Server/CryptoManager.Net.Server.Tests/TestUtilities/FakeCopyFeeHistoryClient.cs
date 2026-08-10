using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Server.Tests.TestUtilities
{
    /// <summary>Test double for ICopyFeeHistoryClient - seeded per (AccountId, Symbol) with the fee
    /// dictionary GetFeesByOrderIdAsync should return, and tracks how many times each (AccountId, Symbol)
    /// pair was actually queried so tests can assert the caller batches by symbol instead of calling once
    /// per row (same CallCount convention FakeExchangeState already uses, e.g. GetAllSymbolRulesCallCount).</summary>
    public class FakeCopyFeeHistoryClient : ICopyFeeHistoryClient
    {
        private readonly Dictionary<(int AccountId, string Symbol), IReadOnlyDictionary<string, decimal>> _feesByAccountSymbol = new();
        public Dictionary<(int AccountId, string Symbol), int> CallCounts { get; } = new();

        public void Seed(int accountId, string baseAsset, string quoteAsset, IReadOnlyDictionary<string, decimal> feesByOrderId)
            => _feesByAccountSymbol[(accountId, $"{baseAsset}{quoteAsset}")] = feesByOrderId;

        public Task<IReadOnlyDictionary<string, decimal>> GetFeesByOrderIdAsync(UserApiKey account, TradingMode tradingMode, string baseAsset, string quoteAsset, int limit, CancellationToken ct)
        {
            var key = (account.Id, $"{baseAsset}{quoteAsset}");
            CallCounts[key] = CallCounts.GetValueOrDefault(key) + 1;

            return Task.FromResult(_feesByAccountSymbol.TryGetValue(key, out var fees) ? fees : new Dictionary<string, decimal>());
        }
    }
}
