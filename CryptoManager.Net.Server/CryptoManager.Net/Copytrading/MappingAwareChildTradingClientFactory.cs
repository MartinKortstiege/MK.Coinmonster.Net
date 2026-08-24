using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// The actual DI-registered IChildTradingClientFactory - wraps `inner`'s result in a
    /// SymbolMappingChildTradingClient only when applySymbolMapping is true, otherwise returns it unchanged.
    /// See IChildTradingClientFactory.Create's own doc comment: applySymbolMapping must only be set true for a
    /// genuine Child-role resolution - this class does no role inference of its own, it only does what the
    /// caller explicitly asked for. Takes the interface (not the concrete DispatchingChildTradingClientFactory)
    /// so a test can substitute a fake inner factory - registered in Program.cs via an explicit factory lambda
    /// resolving the concrete Dispatching singleton, same pattern as CopyJournalTelegramDecorator wrapping
    /// ICopyJournal (both need to depend on the un-decorated concrete type, not re-resolve the same interface
    /// they themselves implement).
    /// </summary>
    public class MappingAwareChildTradingClientFactory : IChildTradingClientFactory
    {
        private readonly IChildTradingClientFactory _inner;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;

        public MappingAwareChildTradingClientFactory(IChildTradingClientFactory inner, IDbContextFactory<TrackerContext> dbContextFactory)
        {
            _inner = inner;
            _dbContextFactory = dbContextFactory;
        }

        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode, bool applySymbolMapping = false)
        {
            var client = _inner.Create(childAccount, tradingMode);
            return applySymbolMapping
                ? new SymbolMappingChildTradingClient(client, _dbContextFactory, childAccount.UserId, childAccount.Exchange, tradingMode)
                : client;
        }
    }
}
