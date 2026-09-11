
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Contracts;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Services.TickerService.Logic;
using Mko.CryptoSeeker.Services.CryptoManagerClient;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Dto;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Mapping;



/// <summary>
/// Provides services for retrieving and managing cryptocurrency spot data, including balances, trades, and orders,
/// interacting with the CryptoManager server (which itself talks to the exchanges on the user's behalf) and a
/// local data repository.
/// </summary>
namespace Mko.CryptoSeeker.Services.TickerService
{
    public class SpotDataService : ISpotDataService
    {
        private readonly CryptoManagerRestClient _apiClient;
        private readonly CryptoManagerWebSocketClient _webSocketClient;
        private IRepositoryService _repository;
        private AppConfiguration _appConfig;

        private static readonly ExchangeEnum[] _allExchanges = Enum.GetValues<ExchangeEnum>().Where(x => x != ExchangeEnum.None).ToArray();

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
        /// <param name="apiClient">The CryptoManager server REST client.</param>
        /// <param name="webSocketClient">The CryptoManager server WebSocket client.</param>
        /// <param name="repository">The repository service for data persistence and retrieval.</param>
        /// <param name="appConfig">The application configuration settings.</param>
        public SpotDataService(CryptoManagerRestClient apiClient, CryptoManagerWebSocketClient webSocketClient, IRepositoryService repository, AppConfiguration appConfig)
        {
            _apiClient = apiClient;
            _webSocketClient = webSocketClient;
            _repository = repository;
            _appConfig = appConfig;
            IsOfflineMode = appConfig.IsOfflineMode;
        }

        /// <summary>
        /// Asynchronously retrieves the current balance of all assets across all of the user's exchanges (as
        /// configured on the CryptoManager server).
        /// </summary>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation, containing a <see cref="DomainModel.Balance"/> object with the aggregated balance information.</returns>
        public async Task<DomainModel.Balance> GetBalancecAsync()
        {
            var balanceAssets = new List<DomainModel.BalanceAsset>();
            if (!IsOfflineMode)
            {
                var result = await _apiClient.GetBalancesAsync();
                if (result.Success && result.Data != null)
                {
                    balanceAssets.AddRange(result.Data
                        .Where(x => x.Total > 1.0m)
                        .Select(MapBalanceAsset));
                }
            }

            var balance = new DomainModel.Balance(DateTime.UtcNow, _appConfig.ExchangeCurrency, balanceAssets);
            return balance;
        }

        private static DomainModel.BalanceAsset MapBalanceAsset(ApiBalance x) => new()
        {
            Timestamp = DateTime.UtcNow,
            Exchange = ParseExchange(x.Exchange),
            Symbol = x.Asset,
            Total = (double)x.Total,
            Free = (double)(x.Available ?? x.Total),
            Locked = (double)(x.Total - (x.Available ?? x.Total)),
            // The server doesn't return a per-asset spot price, only an already-computed UsdValue for the
            // whole holding - dividing recovers an equivalent "current price" (ExchangeCurrency defaults to
            // USDT, close enough to USD for this purpose, same as the old per-exchange clients hard-coding 1
            // for the exchange currency itself and a fetched price for everything else).
            CurrentPrice = x.Total != 0 && x.UsdValue.HasValue ? (double)(x.UsdValue.Value / x.Total) : 0,
        };

        private static ExchangeEnum ParseExchange(string? exchange)
            => !string.IsNullOrEmpty(exchange) && Enum.TryParse<ExchangeEnum>(exchange, true, out var parsed) ? parsed : ExchangeEnum.None;

        /// <summary>
        /// Asynchronously retrieves the current price of a specified trading symbol from a specific exchange.
        /// </summary>
        /// <param name="Symbol">The trading symbol for which to retrieve the price (e.g., "BTCUSDT").</param>
        /// <param name="exchange">The exchange from which to retrieve the price.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation, containing the current price as a <see cref="decimal"/>.</returns>
        public async Task<decimal> GetPriceAsync(string Symbol, ExchangeEnum exchange)
        {
            if (IsOfflineMode)
                return 0;

            var symbolId = SymbolIdMapper.ToSymbolId(Symbol, exchange == ExchangeEnum.None ? ExchangeEnum.Binance : exchange);
            var result = await _apiClient.GetSymbolAsync(symbolId);
            return result.Success ? result.Data?.LastPrice ?? 0 : 0;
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

            if (!IsOfflineMode)
            {
                var exchanges = exchange == ExchangeEnum.None ? _allExchanges : [exchange];
                var tasks = exchanges.Select(ex => GetTradesAsync(symbol, ex, storedTrades)).ToList();
                var results = await Task.WhenAll(tasks);
                foreach (var newTrades in results.Where(x => x.Count > 0))
                {
                    storedTrades.AddRange(newTrades);
                }
            }

            rm.Data = storedTrades.OrderBy(x => x.TradeTime);
            rm.ActionType = ActionTypeEnum.Save;
            _repository.Execute(rm);

            return storedTrades.Where(x => x.TradeTime >= startTime).OrderBy(x => x.TradeTime);
        }

        private async Task<List<DomainModel.Trade>> GetTradesAsync(string symbol, ExchangeEnum exchange, List<DomainModel.Trade> storedTrades)
        {
            string symbolId;
            try
            {
                symbolId = SymbolIdMapper.ToSymbolId(symbol, exchange);
            }
            catch (ArgumentException)
            {
                // This exchange doesn't trade this symbol (e.g. a quote asset this exchange doesn't list) -
                // same as the old per-exchange loop simply not including a client for it.
                return [];
            }

            var result = await _apiClient.GetTradesAsync(symbolId);
            if (!result.Success || result.Data == null)
                return [];

            var trades = result.Data.Select(MapTrade).ToList();
            return trades.Where(x => !storedTrades.Any(y => y.Id == x.Id)).ToList();
        }

        private static DomainModel.Trade MapTrade(ApiUserTrade t)
        {
            var parts = t.SymbolId.Split('-');
            var baseAsset = parts.Length == 3 ? parts[1] : string.Empty;
            var quoteAsset = parts.Length == 3 ? parts[2] : string.Empty;

            return new DomainModel.Trade
            {
                Exchange = ParseExchange(t.Exchange),
                Id = t.Id,
                OrderId = string.Empty,
                Symbol = $"{baseAsset}{quoteAsset}",
                Price = t.Price ?? 0,
                Quantity = t.Quantity ?? 0,
                TradeTime = t.CreateTime ?? DateTime.MinValue,
                IsBuyer = string.Equals(t.OrderSide, "Buy", StringComparison.OrdinalIgnoreCase),
                Fee = t.Fee ?? 0,
                FeeCurrency = t.FeeAsset ?? string.Empty,
                ExchangeCurrency = quoteAsset,
                BaseCurrency = baseAsset,
            };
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

            List<Order> orders = new List<Order>();

            if (!IsOfflineMode)
            {
                var exchanges = exchange == ExchangeEnum.None ? _allExchanges : [exchange];
                var tasks = exchanges.Select(ex => GetOrdersAsync(symbol, ex)).ToList();
                var results = await Task.WhenAll(tasks);
                foreach (var exchangeOrders in results.Where(x => x.Count > 0))
                {
                    orders.AddRange(exchangeOrders);
                }
            }

            var oldOrders = storedOrders.Where(x => !orders.Any(y => y.Id == x.Id));
            orders.AddRange(oldOrders);

            rm.Data = orders.OrderBy(x => x.Timestamp).ToArray();
            rm.ActionType = ActionTypeEnum.Save;
            _repository.Execute(rm);

            return orders.Where(x => startTime == null ? true : x.Timestamp >= startTime && string.IsNullOrEmpty(symbol) ? true : x.Symbol == symbol).OrderBy(x => x.Price);
        }

        private async Task<List<Order>> GetOrdersAsync(string symbol, ExchangeEnum exchange)
        {
            string symbolId;
            try
            {
                symbolId = SymbolIdMapper.ToSymbolId(symbol, exchange);
            }
            catch (ArgumentException)
            {
                return [];
            }

            var parts = symbolId.Split('-');
            var exchangeName = parts[0];
            var baseAsset = parts[1];
            var quoteAsset = parts[2];

            var openResult = await _apiClient.GetOpenOrdersAsync(exchangeName, baseAsset, quoteAsset);
            var closedResult = await _apiClient.GetClosedOrdersAsync(exchangeName, baseAsset, quoteAsset);

            var orders = new List<Order>();
            if (openResult.Success && openResult.Data != null)
                orders.AddRange(openResult.Data.Select(x => MapOrder(x, symbol)));
            if (closedResult.Success && closedResult.Data != null)
                orders.AddRange(closedResult.Data.Select(x => MapOrder(x, symbol)));

            return orders;
        }

        private static Order MapOrder(ApiOrder o, string symbol) => new()
        {
            Exchange = ParseExchange(o.Exchange),
            Id = o.Id,
            Symbol = symbol,
            Price = o.OrderPrice,
            Quantity = o.OrderQuantityBase,
            QuantityFilled = o.QuantityFilledBase,
            Status = ParseOrderStatus(o.Status),
            Side = string.Equals(o.OrderSide, "Sell", StringComparison.OrdinalIgnoreCase) ? OrderSideEnum.Sell : OrderSideEnum.Buy,
            Type = ParseOrderType(o.OrderType),
            Timestamp = o.CreateTime ?? DateTime.MinValue,
        };

        private static OrderStatusEnum ParseOrderStatus(string status) => status switch
        {
            "Filled" => OrderStatusEnum.Filled,
            "Canceled" or "Cancelled" or "Expired" or "Rejected" => OrderStatusEnum.Canceled,
            _ => OrderStatusEnum.Active,
        };

        private static OrderTypeEnum ParseOrderType(string type) => type switch
        {
            "Limit" => OrderTypeEnum.Limit,
            "Market" => OrderTypeEnum.Market,
            _ => OrderTypeEnum.Other,
        };

        /// <summary>
        /// Subscribes to real-time ticker updates for a specified symbol from a particular exchange.
        /// </summary>
        /// <param name="symbol">The trading symbol for which to subscribe to ticker updates (e.g., "BTCUSDT").</param>
        /// <param name="callback">An <see cref="Action{T}"/> to be invoked when a new ticker update is received.</param>
        /// <param name="exchange">The specific exchange from which to receive ticker updates.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation, containing an <see cref="IDisposable"/> handle - dispose it to unsubscribe.</returns>
        public async Task<IDisposable> SubscribeTickerUpdates(string symbol, Action<IMiniTick> callback, ExchangeEnum exchange = ExchangeEnum.None)
        {
            if (IsOfflineMode)
                return NoopSubscription.Instance;

            var resolvedExchange = exchange == ExchangeEnum.None ? ExchangeEnum.Binance : exchange;
            var symbolId = SymbolIdMapper.ToSymbolId(symbol, resolvedExchange);
            return await _webSocketClient.SubscribeTickerAsync(symbolId, ticker => callback(MapMiniTick(ticker, symbol, resolvedExchange)));
        }

        private sealed class NoopSubscription : IDisposable
        {
            public static readonly NoopSubscription Instance = new();
            public void Dispose() { }
        }

        private static MiniTick MapMiniTick(ApiTicker t, string symbol, ExchangeEnum exchange) => new()
        {
            Symbol = symbol,
            Exchange = exchange,
            LastPrice = t.LastPrice ?? 0,
            HighPrice = t.HighPrice ?? 0,
            LowPrice = t.LowPrice ?? 0,
            OpenPrice = 0,
            Volume = t.Volume ?? 0,
            QuoteVolume = t.QuoteVolume ?? 0,
            Timestamp = DateTime.UtcNow,
        };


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
