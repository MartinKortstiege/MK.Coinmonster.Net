using Bybit.Net.Clients;
using Bybit.Net.Objects.Models.V5;
using CryptoExchange.Net.Objects;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Messages.ExchangeRestClient;
using Mko.CryptoSeeker.Services.TickerService.Mapper;

namespace Mko.CryptoSeeker.Services.TickerService.Clients
{
    public class ExchangeRestClientByBit : IExchangeRestClient
    {


        private BybitRestClient client;
        public object RestClient { get => (object)client; }

        public ExchangeEnum Exchange => ExchangeEnum.Bybit;

        public ExchangeRestClientByBit(BybitRestClient spotClient)
        {
            this.client = spotClient;
        }

        public async Task<ExchangeRestClientResponse<IEnumerable<DomainModel.BalanceAsset>>> GetBalancecAsync()
        {
            var response = await client.V5Api.Account.GetAllAssetBalancesAsync(Bybit.Net.Enums.AccountType.Unified);
            if (!response.Success || response.Data?.Balances == null)
            {
                return new ExchangeRestClientResponse<IEnumerable<DomainModel.BalanceAsset>>
                {
                    Data = null,
                    Success = false,
                    ErrorMessage = response.Error?.Message
                };
            }

            var balances = response.Data.Balances.Where(x => x.WalletBalance > 0).ToList();
            var mkoBalances = new List<DomainModel.BalanceAsset>();

            var symbols = balances.Select(x => $"{x.Asset}USDT").Where(x => x != "USDTUSDT").ToList();

            var pricesResponse = await client.V5Api.ExchangeData.GetSpotTickersAsync();
            var prices = pricesResponse?.Data?.List == null ? null : pricesResponse.Data.List.Where(x => symbols.Contains(x.Symbol));

            foreach (var balance in balances)
            {
                var mkoBalance = new DomainModel.BalanceAsset
                {
                    Symbol = balance.Asset,
                    Exchange = ExchangeEnum.Bybit,
                    Total = (double)balance.WalletBalance,
                    Free = (double)balance.WalletBalance,
                    Locked = (double)0,
                    Timestamp = DateTime.UtcNow
                };
                var symbolPair = $"{balance.Asset}USDT";
                if (symbolPair == "USDTUSDT")
                {
                    mkoBalance.CurrentPrice = (double)1;
                }
                else if (prices != null && prices.Any(x => x.Symbol == symbolPair))
                {
                    mkoBalance.CurrentPrice = (double)prices.Where(x => x.Symbol == symbolPair).First().LastPrice;
                }
                mkoBalances.Add(mkoBalance);

            }

            return new ExchangeRestClientResponse<IEnumerable<DomainModel.BalanceAsset>>
            {
                Data = mkoBalances,
                Success = true,
                ErrorMessage = null
            };
        }

        public async Task<decimal> GetPriceAsync(string symbol)
        {
                var response = await client.V5Api.ExchangeData.GetSpotTickersAsync(symbol);
                return (decimal)response.Data.List.First().BestBidPrice;
        }

        public async Task<IEnumerable<DomainModel.Trade>> GetUserTradesAsync(string pairSymbol, DateTime? startTime = null)
        {
            var bybitSymbol = pairSymbol.Replace("USDT", "-USDT");
            var symbol = pairSymbol.Replace("USDT", "");
            var trades = new List<DomainModel.Trade>();
            if (startTime.HasValue && startTime <= DateTime.UtcNow.AddYears(-2)) { startTime = null; }
            var endTime = DateTime.UtcNow;

            var endTimePart = ((DateTime)startTime).AddDays(6);
            do
            {
                if ((endTime - startTime).Value.Days > 6)
                {
                    endTimePart = ((DateTime)startTime).AddDays(6);
                }
                else
                {
                    endTimePart = endTime;
                }
                var newTrades = (await GetUserTradesAsync(pairSymbol, symbol, startTime, endTimePart)).Where(x => !trades.Any(y => y.Id == x.Id)).ToList();
                trades.AddRange(newTrades);
                startTime = endTimePart;

            } while (!endTime.Equals(startTime));




            return trades;
        }

       
        
        
        private async Task<IEnumerable<DomainModel.Trade>> GetUserTradesAsync(string pairSymbol, string symbol, DateTime? startTime, DateTime endTime)
        {
            var trades = new List<DomainModel.Trade>();
            
            string? cursor = null;
            WebCallResult<BybitResponse<BybitUserTrade>> tradesResult = null;
            do
            {
                tradesResult = await client.V5Api.Trading.GetUserTradesAsync(category: Bybit.Net.Enums.Category.Spot, symbol: pairSymbol, startTime: startTime, endTime: endTime, cursor: cursor, limit: 100);
                if (tradesResult.Success)
                {
                    trades.AddRange(tradesResult.Data.List.Select(x => x.MapToCryptoSeekerTrade(symbol, "USDT")));
                    cursor = tradesResult.Data.NextPageCursor;
                }
            } while (tradesResult?.Data?.List?.Count() > 0);
            return trades;
        }

        public async Task<IEnumerable<DomainModel.Order>> GetOrdersAsync(string? symbol = null, OrderStatusEnum? status = null, string? orderId = null, DateTime? startTime = null, DateTime? endTime = null, string? idLessThan = null, OrderTakeProfitType? tpslType = null, int? limit = null, CancellationToken ct = default)
        {
            var orders = new List<DomainModel.Order>();

            string? cursor = null;
            WebCallResult<BybitResponse<BybitOrder>> orderResult = null;
            do
            {
                orderResult = await client.V5Api.Trading.GetOrdersAsync( Bybit.Net.Enums.Category.Spot, default, default, default, default, default, default, default, default, cursor, default);
                if (orderResult.Success)
                {
                    orders.AddRange(orderResult.Data.List.Select(x => x.MapToCryptoSeekerOrder()));
                    cursor = orderResult.Data.NextPageCursor;
                }
            } while (orderResult?.Data?.List?.Count() > 0);
            return orders;
        }
    }
}
