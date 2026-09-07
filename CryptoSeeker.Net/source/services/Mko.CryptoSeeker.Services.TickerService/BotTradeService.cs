
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Extensions;
using Mko.Cryptoseeker.Contracts;
using Bybit.Net.Objects.Models.V5;
using System.Diagnostics;
using Mko.CryptoSeeker.Contracts;
using Binance.Net.Objects.Models.Spot;
using System.Numerics;
using NetTrader.Indicator;
using System.Text;
using Mko.CryptoSeeker.DomainModel.Indicators;
using CryptoExchange.Net.CommonObjects;
using Mko.CryptoSeeker.Services.TickerService.Logic;

namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
    /// <summary>
    /// Provides services for backtesting cryptocurrency trading bot strategies.
    /// This service simulates trades based on historical market data and a given bot configuration,
    /// calculating potential profits and losses over a specified period.
    /// </summary>
    public class BotTradeService : IBotTradeService
    {
        IRepositoryService _repoService;
        ISymbolDataService _symbolService;
        ISpotDataService _spotService;

        private Candle[] kLines1h;
        private Candle[] kLines4h;
        private Candle[] kLines5m;
        /// <summary>
        /// Gets the start date and time for the backtesting period.
        /// </summary>
        public DateTime StartTime { get; private set; }
        /// <summary>
        /// Gets the end date and time for the backtesting period.
        /// </summary>
        public DateTime EndTime { get; private set; }
        /// <summary>
        /// Gets the trading symbol (e.g., "BTCUSDT") that the bot is configured to trade.
        /// </summary>
        public string Symbol { get; private set; }

        /// <summary>
        /// Gets or sets a list of simulated trades executed during the backtest.
        /// </summary>
        public List<DomainModel.Trade> Trades { get; set; }
        /// <summary>
        /// Gets or sets a list of asset balances and positions throughout the backtest simulation,
        /// reflecting the portfolio's state after each significant event.
        /// </summary>
        public List<Asset> Assets { get; set; }

        private Asset _openPosition = null;
        private BotConfig _botConfig;

        /// <summary>
        /// Initializes a new instance of the <see cref="BotTradeService"/> class with required service dependencies.
        /// </summary>
        /// <param name="repository">The repository service for data persistence and retrieval (though not directly used in this class's public methods, it's a dependency).</param>
        /// <param name="symbolService">The symbol data service used to retrieve historical market data like K-lines (candlestick data).</param>
        /// <param name="spotdataService">The spot data service used for calculating asset balances and profit (though commented out in the current implementation of <see cref="BackTest"/>).</param>
        public BotTradeService(IRepositoryService repository, ISymbolDataService symbolService, ISpotDataService spotdataService)
        {
            this._repoService = repository;
            this._symbolService = symbolService;
            this._spotService = spotdataService;



        }

        /// <summary>
        /// Asynchronously loads the necessary configuration and historical market data for the backtest.
        /// This method must be called successfully before initiating the backtest process with <see cref="BackTest"/>.
        /// </summary>
        /// <param name="botConfig">The configuration settings for the trading bot, including symbol, start date, end date, and other parameters.</param>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result is <c>true</c> if the data was loaded successfully;
        /// otherwise, <c>false</c>.
        /// </returns>
        /// <exception cref="Exception">Thrown if an error occurs during data retrieval from the symbol data service.</exception>
        public async Task<bool> Load(BotConfig botConfig)
        {
            _botConfig = botConfig;
            Symbol = botConfig.Symbol;
            StartTime = botConfig.StartDate;
            EndTime = botConfig.EndDate;
            kLines1h = (await _symbolService.GetSymbolPriceAsync(botConfig.PairSymbol, TimeIntervals.Hour.GetTimeSpan(), botConfig.StartDate.AddHours(-55), botConfig.EndDate)).Where(x => x.OpenTime >= botConfig.StartDate && x.OpenTime <= botConfig.EndDate).ToArray();
            kLines4h = (await _symbolService.GetSymbolPriceAsync(botConfig.PairSymbol, "4h".GetTimeSpan(), botConfig.StartDate.AddHours(-55 * 4), botConfig.EndDate)).Where(x => x.OpenTime >= botConfig.StartDate && x.OpenTime <= botConfig.EndDate).ToArray();
            kLines5m = (await _symbolService.GetSymbolPriceAsync(botConfig.PairSymbol, "5m".GetTimeSpan(), botConfig.StartDate.AddMinutes(-55 * 5), botConfig.EndDate)).Where(x => x.OpenTime >= botConfig.StartDate && x.OpenTime <= botConfig.EndDate).OrderBy(x => x.OpenTime).ToArray();
            Trades = new List<DomainModel.Trade>();
            Assets = new List<Asset> { new Asset { Symbol = _botConfig.Symbol } };
            return true;
        }


        /// <summary>
        /// Asynchronously executes the backtesting process based on the loaded configuration and historical data.
        /// It simulates trades according to the bot's configured logic and records the outcomes,
        /// populating the <see cref="Trades"/> and <see cref="Assets"/> lists.
        /// </summary>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result is a <see cref="BackTestBot"/> object
        /// containing the aggregated results of the simulation, including simulated trades and asset performance.
        /// </returns>
        /// <exception cref="Exception">Propagates any exceptions that occur during the iterative backtesting process.</exception>
        public async Task<BackTestBot> BackTest()
        {
            var signalType = _botConfig.Direction;
            if (_openPosition != null && _botConfig.Direction == BotConfig.BotDirectionEnum.Buy)
            {
                signalType = BotConfig.BotDirectionEnum.Sell;
            }


            var sb = new StringBuilder();

            try
            {
                Debug.WriteLine($"Date\tOpen\tClose\tColor\tDelta");
                for (var i = 10; i < kLines1h.Length - 1; i++)
                {
                    var signal = CheckSignal(kLines1h[i].OpenTime, TimeIntervals.Hour);
                    if (signal.Direction == null) { continue; }

                    if (signal.Direction == OrderSideEnum.Buy && _openPosition == null)
                    {
                        double price = (double)kLines1h[i + 1].OpenPrice;
                        double quantity = _botConfig.ExAmount / price;
                        var trade = CreateTrade(Trades.Count + 1, Symbol, "USDT", Symbol, quantity, price, kLines1h[i + 1].OpenTime, true);
                        Trades.Add(trade);
                        _openPosition = Trading.CreateAsset(Assets.Last(), trade);
                        Assets.Add(_openPosition);
                    continue;
                }

                if (signal.Direction == OrderSideEnum.Sell && _openPosition != null)
                {
                    double price = (double)kLines1h[i + 1].OpenPrice;
                    double quantity = (double)_openPosition.Amount;
                    var trade = CreateTrade(Trades.Count + 1, Symbol, "USDT", Symbol, quantity, price, kLines1h[i + 1].OpenTime, false);
                    Trades.Add(trade);
                    Assets.Add(Trading.CreateAsset(Assets.Last(), trade));
                    _openPosition = null;
                    continue;
                }

            }

            }
            catch (Exception ex)
            {

                throw;
            }

            ////SpotDataService s = TestHelper.GetSpotDataService();
            ////s.IsOfflineMode = true;
            //var a = new Asset { Symbol = Symbol };
            //var assets = (await s.CalulateBalanceByTrades(a, trades)).ToArray();
            //var profit = (double)(assets[assets.Count() - 1].ExchangeProfitRealizedSum);
            //var profitPercent = profit / (botConfig.ExAmount);
            //var transactions = trades.Count;
            //var sells = trades.Where(x => !x.IsBuyer).Count();
            //var distancePercent = (botConfig.High - botConfig.Low) / ((botConfig.High + botConfig.Low) / 2) / botConfig.GridLines;
            //var profitSell = sells * orderEx * distancePercent;
            //var cost = orderEx * transactions * 0.001;
            //var profitFix = profitSell - cost;
            //var profitFixPercent = profitFix / botConfig.ExAmount;


            return new BackTestBot
            {

                Trades = Trades.ToArray(),
                Assets = Assets.ToArray(),

                //Profit = (decimal)profit,
                //ProfitPercent = (decimal)profitPercent,
                //ProfitPercentPerDay = (decimal)profitPercent / (EndTime - StartTime).Days,

                //Transactions = trades.Count

            };


        }

        private Signal CheckSignal(DateTime checkTime, string interval)
{
    var kLines = GetLastKlineItems(checkTime, interval, 10);
    if (kLines.Length <= 1)
    {
        return new Signal();
    }


    var indexLast = kLines.Length - 1;
    var kline2 = kLines[indexLast];
    var rsi = kLines[indexLast].GetValue<double?>(IndicatorTypeEnum.RSI_7);
    var hama1 = kLines[indexLast - 1].GetValue<Hama>(IndicatorTypeEnum.HAMA_20);
    var hama2 = kLines[indexLast].GetValue<Hama>(IndicatorTypeEnum.HAMA_20);

    if (hama1.Color != hama2.Color)
    {
        Debug.WriteLine($"{kline2.OpenTime}\t{kline2.OpenPrice}\t{kline2.ClosePrice}\t{hama2.Color}\t{hama2.Delta}");
        return new Signal { Direction = hama2.Delta > 0 ? OrderSideEnum.Buy : OrderSideEnum.Sell };
    }
    return new Signal();
}


private Candle[] GetLastKlineItems(DateTime checkTime, string interval, int itemCount)
{
    switch (interval)
    {
        case TimeIntervals.Hour:
            return kLines1h.Where(x => x.OpenTime >= checkTime.AddHours(-itemCount) && x.OpenTime <= checkTime).ToArray();
        default:
            return new Candle[0];
    }
}

private static DomainModel.Trade CreateTrade(int no, string symbol, string exCurrency, string feeAsset, double quantity, double price, DateTime timestamp, bool isBuyer)
{
    Debug.WriteLine($"{timestamp}\t{isBuyer}\t{price}\t{quantity}");
    return new DomainModel.Trade
    {
        Exchange = DomainModel.Enums.ExchangeEnum.Binance,
        Id = (no + 1000000).ToString(),
        OrderId = (no + 1000000).ToString(),
        Price = (decimal)price,
        Quantity = (decimal)quantity,
        ExchangeChangeAmount = (decimal)(price * quantity * (isBuyer?1:(1 - 0.001))),
        TradeTime = timestamp,
        IsBuyer = isBuyer,
        Symbol = symbol.ToUpper(),
        FeeCurrency = feeAsset.ToUpper(),
        Fee = (decimal)(symbol.ToUpper() == feeAsset.ToUpper() ? quantity * 0.001 : price * quantity * 0.001),
        ExchangeCurrency = exCurrency.ToUpper(),
        BaseCurrency = symbol.ToUpper(),
    };
}

    }

}

