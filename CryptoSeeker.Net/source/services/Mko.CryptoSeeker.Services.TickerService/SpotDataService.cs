
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Contracts;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;
using Mko.CryptoSeeker.DomainModel.Enums;
using Binance.Net.Clients;
using Mko.CryptoSeeker.Services.TickerService.Logic;
using Mko.CryptoSeeker.DomainModel.Messages.ExchangeRestClient;



/// <summary>
/// Provides services for retrieving and managing cryptocurrency spot data, including balances, trades, and orders,
/// interacting with various exchanges and a local data repository.
/// </summary>
namespace Mko.CryptoSeeker.Services.TickerService
{
    public class SpotDataService : ISpotDataService
    {
        IExchangeRestClientCollection _exchangeRestClientCollection;
        IExchangeSocketClientCollection _exchangeSocketClientCollection;
        private IRepositoryService _repository;
        private AppConfiguration _appConfig;
        /// <summary>
        /// Gets or sets a value indicating whether the service is operating in offline mode.
        /// </summary>
        /// <value>
        ///   <c>true</c> if in offline mode; otherwise, <c>false</c>.
        /// </value>
        public bool IsOfflineMode { get; set; } = false;

        /// <summary>
        /// Initializes a new instance of the <see cref="SpotDataService"/> class.
        /// </summary>
        /// <param name="exchangeRestClientCollection">The collection of REST client interfaces for different exchanges.</param>
        /// <param name="exchangeSocketClientCollection">The collection of socket client interfaces for different exchanges.</param>
        /// <param name="repository">The repository service for data persistence and retrieval.</param>
        /// <param name="appConfig">The application configuration settings.</param>
        public SpotDataService(IExchangeRestClientCollection exchangeRestClientCollection, IExchangeSocketClientCollection exchangeSocketClientCollection, IRepositoryService repository, AppConfiguration appConfig)
        {
            _exchangeRestClientCollection = exchangeRestClientCollection;
            _exchangeSocketClientCollection = exchangeSocketClientCollection;
            _repository = repository;
            _appConfig = appConfig;
            IsOfflineMode = appConfig.IsOfflineMode;
        }

        /// <summary>
        /// Asynchronously retrieves the current balance of all assets across all configured exchanges.
        /// </summary>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation, containing a <see cref="DomainModel.Balance"/> object with the aggregated balance information.</returns>
        public async Task<DomainModel.Balance> GetBalancecAsync()
        {
            var balanceAssets = new List<DomainModel.BalanceAsset>();
            var tasks = new List<Task<ExchangeRestClientResponse<IEnumerable<DomainModel.BalanceAsset>>>>();
            foreach (var client in _exchangeRestClientCollection.Clients.Where(x => x.Value.RestClient != null))
            {
                tasks.Add(client.Value.GetBalancecAsync());
            }
            await Task.WhenAll(tasks);
            foreach (var task in tasks.Where(x => x.Result.Success))
            {
                balanceAssets.AddRange(task.Result.Data.Where(x => x.ExchangeTotal > 1.0));
            }

            var balance = new DomainModel.Balance(DateTime.UtcNow, _appConfig.ExchangeCurrency, balanceAssets);
            return balance;
        }

        /// <summary>
        /// Asynchronously retrieves the current price of a specified trading symbol from a specific exchange.
        /// </summary>
        /// <param name="Symbol">The trading symbol for which to retrieve the price (e.g., "BTCUSDT").</param>
        /// <param name="exchange">The exchange from which to retrieve the price.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation, containing the current price as a <see cref="decimal"/>.</returns>
        public async Task<decimal> GetPriceAsync(string Symbol, ExchangeEnum exchange)
        {
            var client = _exchangeRestClientCollection.GetClient(exchange);
            var lastPrice = (await client.GetPriceAsync(Symbol));
            return lastPrice;

        }

        /// <summary>
        /// Asynchronously retrieves the balance of all assets from all exchanges, loads previously stored balances, and updates them with current data.
        /// </summary>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation, containing an enumerable collection of <see cref="DomainModel.Balance"/> objects, including historical and updated balances.</returns>
        public async Task<IEnumerable<DomainModel.Balance>> GetBalancecsAsync()
        {
            var balance = await GetBalancecAsync();
            var rm = new RepostitoryMessage<IEnumerable<DomainModel.Balance>> { ActionType = ActionTypeEnum.Load, DataType = DataTypeEnum.Balance, Params = new Dictionary<string, object> { { "Categorie", "Balance" } } };
            var balances = (await _repository.Execute(rm)).ToList();
            if (balances != null)
            {
                var lastBalance = balances.OrderBy(x => x.Timestamp).Last();
                foreach (var newAsset in balance.BalanceAssets.Where(x => x.AvgBuyPrice == 0))
                {
                    var lastAsset = lastBalance.BalanceAssets.Where(x => x.Symbol == newAsset.Symbol && x.Exchange == newAsset.Exchange && x.AvgBuyPrice != 0).FirstOrDefault();
                    var pairSymbol = $"{newAsset.Symbol}{balance.ExchangeCurrency}";
                    if (lastAsset != null)
                    {
                        if (lastAsset.TradeInfo != null)
                        {
                            newAsset.TradeInfo = await CalculateAVGPriceByTrades(pairSymbol, lastAsset.TradeInfo.FirstTradeTime, (decimal)newAsset.CurrentPrice, newAsset.Exchange);
                            newAsset.AvgBuyPrice = newAsset.TradeInfo.AVGPriceBuy;
                            continue;
                        }
                        newAsset.AvgBuyPrice = lastAsset.AvgBuyPrice;
                        continue;
                    }
                    if (newAsset.Symbol == _appConfig.ExchangeCurrency)
                    {
                        newAsset.AvgBuyPrice = 1;
                        continue;
                    }
                    newAsset.TradeInfo = await CalculateAVGPriceByTrades(pairSymbol, lastBalance.Timestamp, (decimal)newAsset.CurrentPrice, newAsset.Exchange);
                    newAsset.AvgBuyPrice = newAsset.TradeInfo.AVGPriceBuy;
                }
            }
            balances.Add(balance);
            rm = new RepostitoryMessage<IEnumerable<DomainModel.Balance>> { Data = balances, ActionType = ActionTypeEnum.Save, DataType = DataTypeEnum.Balance, Params = new Dictionary<string, object> { { "Categorie", "Balance" } } };
            _repository.Execute(rm);
            return balances;
        }


        /// <summary>
        /// Asynchronously retrieves user trades for a specified symbol from one or all exchanges,
        /// incorporating stored trades and fetching new ones.
        /// </summary>
        /// <param name="symbol">The trading symbol for which to retrieve trades (e.g., "BTCUSDT").</param>
        /// <param name="startTime">Optional. The start time from which to retrieve trades. If <see langword="null"/>, recent trades are retrieved.</param>
        /// <param name="exchange">Optional. The specific exchange from which to retrieve trades. If <see cref="ExchangeEnum.None"/>, trades from all configured exchanges are retrieved.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation, containing an enumerable collection of <see cref="DomainModel.Trade"/> objects.</returns>
        public async Task<IEnumerable<DomainModel.Trade>> GetTradesAsync(string symbol, DateTime? startTime = null, ExchangeEnum exchange = ExchangeEnum.None)
        {
            var rm = new RepostitoryMessage<IEnumerable<DomainModel.Trade>> { ActionType = ActionTypeEnum.Load, DataType = DataTypeEnum.Trade, Params = new Dictionary<string, object> { { "Categorie", "Trades" }, { "Symbol", symbol } } };
            List<DomainModel.Trade> storedTrades = new List<DomainModel.Trade>();

            var storedTradeResult = await _repository.Execute(rm);
            if (storedTradeResult != null)
            {
                storedTrades = storedTradeResult.ToList();
            }

            var tasks = new List<Task<List<DomainModel.Trade>>>(); //[spotClients.Count];
            foreach (var client in _exchangeRestClientCollection.Clients.Where(x => x.Value.RestClient != null && (exchange == ExchangeEnum.None || x.Key == exchange)))
            {
                tasks.Add(GetTradesAsync(client.Value, symbol, startTime, storedTrades));
            }
            await Task.WhenAll(tasks);
            foreach (var task in tasks.Where(x => x.Result.Count > 0))
            {
                storedTrades.AddRange(task.Result);
            }

            rm.Data = storedTrades.OrderBy(x => x.TradeTime);
            rm.ActionType = ActionTypeEnum.Save;
            _repository.Execute(rm);

            return storedTrades.Where(x => x.TradeTime >= startTime).OrderBy(x => x.TradeTime);
        }

        private async Task<List<DomainModel.Trade>> GetTradesAsync(IExchangeRestClient spotClient, string symbol, DateTime? startTime, List<DomainModel.Trade> storedTrades)
        {
            var newTrades = new List<DomainModel.Trade>();
            IEnumerable<DomainModel.Trade> trades = null;
            var queryTime = startTime < DateTime.UtcNow.AddYears(-2) || startTime == null ? DateTime.UtcNow.AddYears(-2).AddMinutes(1) : startTime;
            if (storedTrades?.Count > 0)
            {
                var exTrades = storedTrades.Where(x => x.Exchange == spotClient.Exchange);
                DateTime maxTradeTime = (DateTime)queryTime;
                DateTime minTradeTime;
                if (exTrades != null && exTrades.Count() > 0 )
                {
                    queryTime = exTrades.Max(x => x.TradeTime);
                }
            }

            if (storedTrades.Count == 0 && queryTime == null && !IsOfflineMode)
            {
                trades = await spotClient.GetUserTradesAsync(symbol, null);
            }
            else if (!IsOfflineMode)
            {
                trades = await spotClient.GetUserTradesAsync(symbol, startTime: queryTime);
            }
            if (trades != null)
            {
                if (storedTrades == null)
                {
                    storedTrades = new List<DomainModel.Trade>();
                }

                newTrades = trades.Where(x => !storedTrades.Any(y => y.Id == x.Id)).ToList();

            }

            return newTrades;
        }


        /// <summary>
        /// Asynchronously retrieves user orders for a specified symbol from one or all exchanges,
        /// merging them with stored orders.
        /// </summary>
        /// <param name="symbol">The trading symbol for which to retrieve orders (e.g., "BTCUSDT").</param>
        /// <param name="startTime">Optional. The start time from which to retrieve orders. If <see langword="null"/>, recent orders are retrieved.</param>
        /// <param name="exchange">Optional. The specific exchange from which to retrieve orders. If <see cref="ExchangeEnum.None"/>, orders from all configured exchanges are retrieved.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation, containing an enumerable collection of <see cref="Order"/> objects.</returns>
        public async Task<IEnumerable<Order>> GetOrdersAsync(string symbol, DateTime? startTime = null, ExchangeEnum exchange = ExchangeEnum.None)
        {
            var rm = new RepostitoryMessage<IEnumerable<Order>> { ActionType = ActionTypeEnum.Load, DataType = DataTypeEnum.Order, Params = new Dictionary<string, object> { { "Categorie", "Orders" }, { "Symbol", symbol } } };
            List<Order> storedOrders = new List<Order>();

            var storedOrderResult = await _repository.Execute(rm);
            if (storedOrderResult != null)
            {
                //storedOrders = storedOrderResult.ToList();
            }

            List<Order> orders = new List<Order>();



            if (!IsOfflineMode)
            {
                var tasks = new List<Task<IEnumerable<Order>>>();
                foreach (var client in _exchangeRestClientCollection.Clients.Where(x => x.Value.RestClient != null && (exchange == ExchangeEnum.None || x.Key == exchange)))
                {
                    tasks.Add(client.Value.GetOrdersAsync(symbol: symbol, startTime: startTime));
                }
                await Task.WhenAll(tasks);
                foreach (var task in tasks.Where(x => x.Result.Count() > 0))
                {
                    orders.AddRange(task.Result);
                }
            }
            if (orders != null)
            {
                if (storedOrders == null)
                {
                    storedOrders = new List<Order>();
                }
                var oldOrders = storedOrders.Where(x => !orders.Any(y => y.Id == x.Id));
                orders.AddRange(oldOrders);

                rm.ActionType = ActionTypeEnum.Save;

                rm.Data = orders.OrderBy(x => x.Timestamp).ToArray();
                rm.ActionType = ActionTypeEnum.Save;
                _repository.Execute(rm);
            }
            return orders.Where(x => startTime == null ? true : x.Timestamp >= startTime && string.IsNullOrEmpty(symbol) ? true : x.Symbol == symbol).OrderBy(x => x.Price);
        }

        /// <summary>
        /// Subscribes to real-time ticker updates for a specified symbol from a particular exchange.
        /// </summary>
        /// <param name="symbol">The trading symbol for which to subscribe to ticker updates (e.g., "BTCUSDT").</param>
        /// <param name="callback">An <see cref="Action{T}"/> to be invoked when a new ticker update is received.</param>
        /// <param name="exchange">The specific exchange from which to receive ticker updates.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation, containing a <see cref="List{T}"/> of <see cref="IMiniTick"/> objects representing initial or historical ticker data.</returns>
        public Task<List<IMiniTick>> SubscribeTickerUpdates(string symbol, Action<IMiniTick> callback, ExchangeEnum exchange = ExchangeEnum.None)
        {
            var socketClient = _exchangeSocketClientCollection.GetClient(exchange);
            return socketClient.GetTickerUpdates(symbol, callback);
        }


        private async Task<BalanceTradeInfo> CalculateAVGPriceByTrades(string pairSymbol, DateTime startTime, decimal currentPrice, ExchangeEnum exchange)
        {
            var trades = await GetTradesAsync(pairSymbol, startTime, exchange);
            if (trades.Count() == 0)
            {
                return new BalanceTradeInfo();
            }
            var tradeAssets = Trading.CalulateBalanceByTrades(new Asset { Symbol = pairSymbol }, trades, currentPrice).Where(x => x.Timestamp > DateTime.MinValue);
            var avgPriceBuy = (double)tradeAssets.Last().AvgPriceBuy;
            var ti = new BalanceTradeInfo { FirstTradeTime = tradeAssets.First().Timestamp.AddSeconds(-1), LastTradeTime = tradeAssets.Last().Timestamp, AVGPriceBuy = (double)tradeAssets.Last().AvgPriceBuy, ExchangeProfitRealizedSum = (double)tradeAssets.Last().ExchangeProfitRealizedSum };
            return ti;
        }


        private void CalulateBalanceByTradesAVG(Asset asset, IEnumerable<DomainModel.Trade> trades)
        {
            try
            {
                var filledtrades = trades.Where(p => p.IsBuyer == true).OrderBy(x => x.TradeTime);
                decimal quantityBuy = 0;
                decimal exAmountBuy = 0;
                if (asset.Amount > 0)
                {
                    quantityBuy = asset.Amount;
                    exAmountBuy = asset.Amount * asset.AvgPriceBuy;
                }
                foreach (var filledtrade in filledtrades)
                {
                    quantityBuy += filledtrade.BaseChangeAmount;
                    exAmountBuy += filledtrade.ExchangeChangeAmount;
                }

                var filledtradesSell = trades.Where(p => p.IsBuyer == false).OrderBy(x => x.TradeTime);
                decimal quantitySell = 0;
                decimal exAmountSell = 0;
                foreach (var filledtrade in filledtradesSell)
                {

                    quantitySell += filledtrade.BaseChangeAmount;
                    exAmountSell += filledtrade.ExchangeChangeAmount;
                }

                asset.Amount = quantityBuy - quantitySell;
                asset.AvgPriceBuy = exAmountBuy / quantityBuy;
                asset.AvgPriceSold = exAmountSell / quantitySell;
                asset.AmountSold = quantitySell;
                asset.AmountBuy = quantityBuy;
            }
            catch (Exception ex)
            {

            }

        }


        private void CalulateBalanceByOrders(Asset asset, IEnumerable<Order> orders)
        {
            try
            {
                var filledOrders = orders.Where(p => p.Status == OrderStatusEnum.Filled && p.Side == OrderSideEnum.Buy);
                decimal quantity = 0;
                decimal exAmount = 0;
                foreach (var filledOrder in filledOrders)
                {
                    quantity += (decimal)filledOrder.QuantityFilled * (decimal)(1 - 0.001);
                    exAmount += (decimal)filledOrder.QuantityFilled * (decimal)filledOrder.Price;
                }

                var filledOrdersSell = orders.Where(p => p.Status == OrderStatusEnum.Filled && p.Side == OrderSideEnum.Sell);
                decimal quantitySell = 0;
                decimal exAmountSell = 0;
                foreach (var filledOrder in filledOrdersSell)
                {
                    quantitySell += (decimal)filledOrder.QuantityFilled;
                    exAmountSell += (decimal)filledOrder.QuantityFilled * (decimal)filledOrder.Price;
                }
                var qq = quantity - quantitySell;
                var ee = exAmount - exAmountSell;
                var avg = ee / qq;

                asset.Amount = qq;
                asset.AvgPriceBuy = avg;

            }
            catch (Exception ex)
            {

            }

        }


    }
}

