
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Extensions;
using Mko.Cryptoseeker.Contracts;
using System.Diagnostics;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.Services.TickerService.Logic;
using Mko.CryptoSeeker.DomainModel.Indicators;
using System.Runtime.InteropServices;
using System.Reflection.Metadata;

namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
    public class BackTestService : IBackTestService
    {
        IRepositoryService _repositoryService;
        ISymbolDataService _symbolService;
        ISpotDataService _spotService;

        private Candle[] kLines1h;
        private Candle[] kLines4h;
        private Candle[] kLines5m;
        private Candle[] kLines1m;
        public DateTime StartTime { get; private set; }
        public DateTime EndTime { get; private set; }
        public string Symbol { get; private set; }

        public double Min { get; private set; }
        public double Max { get; private set; }
        public double AvgDelta1h { get; private set; }
        public double MinDelta1h { get; private set; }
        public double MaxDelta1h { get; private set; }


        public BackTestService(IRepositoryService repository, ISymbolDataService symbolService, ISpotDataService spotdataService)
        {
            this._repositoryService = _repositoryService;
            this._symbolService = symbolService;
            this._spotService = spotdataService;

        }

        public async Task<bool> Load(GridBotConfig botConfig)
        {
            return await Load(botConfig.Symbol, botConfig.StartDate, botConfig.EndDate);
        }

        public async Task<bool> Load(string symbol, DateTime startDate, DateTime endDate)
        {
            Symbol = symbol;
            StartTime = startDate;
            EndTime = endDate;
            var t = new List<Task>();
            t.Add(Task.Run(async () => kLines1h = (await _symbolService.GetSymbolPriceAsync(Symbol, TimeIntervals.Hour.GetTimeSpan(), StartTime.AddHours(-55), endDate)).Where(x => x.OpenTime >= StartTime && x.OpenTime <= EndTime).ToArray()));
            t.Add(Task.Run(async () => kLines4h = (await _symbolService.GetSymbolPriceAsync(Symbol, "4h".GetTimeSpan(), StartTime.AddHours(-55 * 4), endDate)).Where(x => x.OpenTime >= StartTime && x.OpenTime <= EndTime).ToArray()));
            t.Add(Task.Run(async () => kLines5m = (await _symbolService.GetSymbolPriceAsync(Symbol, "5m".GetTimeSpan(), StartTime.AddMinutes(-55 * 5), endDate)).Where(x => x.OpenTime >= StartTime && x.OpenTime <= EndTime).OrderBy(x => x.OpenTime).ToArray()));
            t.Add(Task.Run(async () => kLines1m = (await _symbolService.GetSymbolPriceAsync(Symbol, "1m".GetTimeSpan(), StartTime.AddMinutes(-55 * 1), endDate)).Where(x => x.OpenTime >= StartTime && x.OpenTime <= EndTime).OrderBy(x => x.OpenTime).ToArray()));
            await Task.WhenAll(t);
            Min = (double)kLines4h.Min(x => x.LowPrice);
            Max = (double)kLines4h.Max(x => x.HighPrice);
            AvgDelta1h = (double)kLines1h.Average(x => x.HighPrice - x.LowPrice);
            MinDelta1h = (double)kLines1h.Min(x => x.HighPrice - x.LowPrice);
            MaxDelta1h = (double)kLines1h.Max(x => x.HighPrice - x.LowPrice);
            return true;
        }

        public async Task<BackTestBot> CalculateBot(BackTestBot config)
        {
            int tp = 0;
            int sl = 0;
            int buy = 0;
            var trades = new List<DomainModel.Trade>();
            DomainModel.Trade openTrade = null;
            for (var i = 5; i < kLines1m.Length; i++)
            {
                ProcessTrade(config, ref tp, ref sl, ref buy, trades, ref openTrade, i);
            }

            var a = new Asset { Symbol = Symbol };
            var currentPrice = (decimal)kLines1m.Last().ClosePrice; //await _spotService.GetPriceAsync(Symbol, trades.First().Exchange);
            var assets = Services.TickerService.Logic.Trading.CalulateBalanceByTrades(a, trades, currentPrice).ToArray();
            var profit = (double)(assets[assets.Count() - 1].ExchangeProfitRealizedSum);
            //var profitPercent = profit / (botConfig.ExAmount);
            var transactions = trades.Count;
            var sells = trades.Where(x => !x.IsBuyer).Count();
            //var distancePercent = (botConfig.High - botConfig.Low) / ((botConfig.High + botConfig.Low) / 2) / botConfig.GridLines;
            //var profitSell = sells * orderEx * distancePercent;
            //var cost = orderEx * transactions * 0.001;
            //var profitFix = profitSell - cost;
            //var profitFixPercent = profitFix / botConfig.ExAmount;

            config.Trades = trades.ToArray();
            config.Assets = assets.ToArray();
            config.Profit = (decimal)profit;
           


            return config;
        }

        private void ProcessTrade(BackTestBot config, ref int tp, ref int sl, ref int buy, List<Trade> trades, ref Trade openTrade, int i)
        {
            var openTime = kLines1m[i].OpenTime;
            var lastCandles = kLines1m.AsMemory().Slice(i - 1, 1);
            var nextCandle1m = kLines1m.Where(x => x.OpenTime >= kLines1m[i].OpenTime.AddMinutes(1)).FirstOrDefault();

            try
            {
                  if (nextCandle1m == null)
                {
                    nextCandle1m = kLines1m.Last();
                }

                //if (openTrade == null && (AreLastCandlesSwitchDirection(lastCandles, IndicatorTypeEnum.HAMA_5) == 1 || AreLastCandlesColor(lastCandles, IndicatorTypeEnum.HAMA_5, "Green")))
                if (openTrade == null && HamaCandleDirection(kLines1m[i], IndicatorTypeEnum.HAMA_5) == 1 
                                      && kLines1m[i].GetSumCheckValues(1) >2)
                {
                    var baseAmount = config.BotConfig.ExAmount / (double)kLines1m[i].ClosePrice;
                    openTrade = Trading.CreateTrade(trades.Count + 1, config.BotConfig.Symbol, config.BotConfig.ExCurrency, config.BotConfig.Symbol, baseAmount, (double)kLines1m[i].ClosePrice, nextCandle1m.OpenTime, true);
                    trades.Add(openTrade);
                    Debug.WriteLine($"Buy {i}");
                    buy++;
                    return;
                }
                if (openTrade == null) { return; }
                //if ((double)kLines1m[i].GetMinPrice() < (double)openTrade.Price * ((100 - config.BotConfig.MaxDrawDownPercent) / 100)) //SL
                if(HamaCandleDirection(kLines1m[i], IndicatorTypeEnum.HAMA_5) == -1
                   )
                {
                    trades.Add(Trading.CreateTrade(trades.Count + 1, config.BotConfig.Symbol, config.BotConfig.ExCurrency, config.BotConfig.ExCurrency, (double)openTrade.BaseChangeAmount, (double)kLines1m[i].ClosePrice, nextCandle1m.OpenTime, false));
                    openTrade = null;
                    Debug.WriteLine($"Sell {i}");
                    sl++;
                    return;
                }
                //if ((double)kLines1m[i].ClosePrice <= (double)openTrade.Price * ((100 + config.BotConfig.BreakEvenPercent) / 100))
                //{
                //    return;
                //}
                //if ((double)kLines1m[i].ClosePrice >= (double)openTrade.Price  //TP
                //    && AreLastCandlesSwitchDirection(kLines1m.AsMemory().Slice(i - 3, 3), IndicatorTypeEnum.HAMA_5) == -1)
                //{
                //    Debug.WriteLine($"Sell TP {i}");
                //    trades.Add(Trading.CreateTrade(trades.Count + 1, config.BotConfig.Symbol, config.BotConfig.ExCurrency, config.BotConfig.ExCurrency, (double)openTrade.BaseChangeAmount, (double)kLines1m[i].ClosePrice, nextCandle1m.OpenTime, false));
                //    openTrade = null;
                //    tp++;
                //    return;
                //}
            }
            catch (Exception ex)
            {

                throw;
            }
        }

        private bool AreLastCandlesColor(Memory<Candle> lastCandles, IndicatorTypeEnum indicatorType, string color)
        {
            for (int i = 0; i < lastCandles.Length; i++)
            {
                var indicatorCandle = lastCandles.Span[i].GetValue<DomainModel.Indicators.Hama>(indicatorType);
                if (indicatorCandle.Color != color)
                {
                    return false;
                }
            }
            return true;
        }

        private int HamaCandleDirection(Candle candle, IndicatorTypeEnum indicatorType )
        {
            var hamaCandle = candle.GetValue<DomainModel.Indicators.Hama>(indicatorType);
            if (hamaCandle.Color == "Red") { return -1; }
            if (hamaCandle.Color == "Green" ) { return 1; }
            return 0;
        }

        private int AreLastCandlesSwitchDirection(Memory<Candle> candles, IndicatorTypeEnum indicatorType)
        {
            if (candles.Length < 3)
            {
                return  0;
            }
            var candle1 = candles.Span[0].GetValue<DomainModel.Indicators.Hama>(indicatorType);
            var candle2 = candles.Span[1].GetValue<DomainModel.Indicators.Hama>(indicatorType);
            var candle3 = candles.Span[2].GetValue<DomainModel.Indicators.Hama>(indicatorType);

            if (candle1.Color == "Red" && candle2.Color == "Green" && candle3.Color == "Green") {  return 1;  }
            if (candle1.Color == "Green" && candle2.Color == "Red" && candle3.Color == "Red") { return -1; }
            return 0;
        }

        public async Task<BackTestGridBot> CalculateGridBot(GridBotConfig botConfig)
        {
            double stepWidth = (botConfig.High - botConfig.Low) / botConfig.GridLines;
            OrderLine[] orderlines = new OrderLine[botConfig.GridLines + 1];
            int currentLine = 99999;
            double orderEx = botConfig.ExAmount / (botConfig.GridLines + 1);

            for (int i = 0; i <= botConfig.GridLines; i++)
            {
                double linePrice = (double)(botConfig.Low + i * stepWidth);
                if ((linePrice >= (double)kLines1m[0].ClosePrice))
                {
                    if (currentLine == 99999)
                    {
                        currentLine = i;
                    }
                }
                orderlines[i] = new OrderLine { Index = i, Price = linePrice, BuyIsExecuted = currentLine <= i };
                Debug.WriteLine($"{i}, \t{linePrice}, \t{currentLine > 0}");
            }



            int executedOrdersOnStart = orderlines.Length - currentLine;
            //startorders
            double quantity = (orderEx * (executedOrdersOnStart)) / (double)kLines1m[0].ClosePrice;
            double buyAvgPrice = (double)kLines1m[0].ClosePrice;
            double realProfit = 0;
            var trades = new List<DomainModel.Trade>();
            var tradeNo1 = Trading.CreateTrade(1, Symbol, "USDT", Symbol, quantity, buyAvgPrice, kLines1m[0].OpenTime, true);
            if (executedOrdersOnStart > 0)
            {
                trades.Add(tradeNo1);
            }
            var executedOrders = orderlines.Where(x => x.BuyIsExecuted);
            foreach (var orderLine in executedOrders)
            {
                orderLine.Amount = (double)tradeNo1.BaseChangeAmount / executedOrders.Count();
            }



            try
            {
                for (var i = 1; i < kLines1m.Length; i++)
                {
                    var sellIndex = currentLine >= orderlines.Length - 2 ? orderlines.Length - 1 : currentLine + 1;
                    var buyIndex = currentLine == 0 ? 0 : currentLine - 1;
                    //Debug.WriteLine($"{i},\t{kLines1m[i].OpenTime}, \t{kLines1m[i - 1].ClosePrice}, \t{kLines1m[i].HighPrice},\t{orderlines[buyIndex].Price},\t{orderlines[sellIndex].Price},\t{currentLine}");

                    var sellLines = orderlines.Where(x => x.Price > (double)kLines1m[i - 1].ClosePrice && x.Price < (double)kLines1m[i].HighPrice && x.Index > currentLine).OrderBy(x => x.Price);
                    var buyLines = orderlines.Where(x => x.Price < (double)kLines1m[i - 1].ClosePrice && x.Price > (double)kLines1m[i].LowPrice && x.Index < currentLine).OrderByDescending(x => x.Price);

                    //sell
                    foreach (var l in sellLines)
                    {
                        //if (l.Index <= currentLine) { continue; }
                        var sellPrice = l.Price + ((double)kLines1m[i].HighPrice - l.Price) / 2;
                        var countExecutedOrders = orderlines.Count(x => x.BuyIsExecuted);

                        trades.Add(Trading.CreateTrade(i, Symbol, "USDT", "USDT", l.Amount, sellPrice, kLines1m[i].OpenTime, false));
                        l.BuyIsExecuted = false;
                        l.Amount = 0;
                        currentLine = l.Index;

                    }

                    foreach (var l in buyLines)
                    {
                        //if (l.Index >= currentLine) { continue; }
                        var buyPrice = l.Price - (l.Price - (double)kLines1m[i].LowPrice) / 2;
                        var amount = orderEx / buyPrice;
                        var trade = Trading.CreateTrade(i, Symbol, "USDT", Symbol, amount, buyPrice, kLines1m[i].OpenTime, true);
                        trades.Add(trade);
                        l.Amount = (double)trade.BaseChangeAmount;
                        l.BuyIsExecuted = true;//buy
                        currentLine = l.Index;
                    }


                }
            }
            catch (Exception ex)
            {

                throw;
            }

            //SpotDataService s = TestHelper.GetSpotDataService();
            //s.IsOfflineMode = true;
            var a = new Asset { Symbol = Symbol };
            var currentPrice = _spotService.GetPriceAsync(Symbol, trades.First().Exchange);
            var assets = Services.TickerService.Logic.Trading.CalulateBalanceByTrades(a, trades, currentPrice.Result).ToArray();
            var profit = (double)(assets[assets.Count() - 1].ExchangeProfitRealizedSum);
            var profitPercent = profit / (botConfig.ExAmount);
            var transactions = trades.Count;
            var sells = trades.Where(x => !x.IsBuyer).Count();
            var distancePercent = (botConfig.High - botConfig.Low) / ((botConfig.High + botConfig.Low) / 2) / botConfig.GridLines;
            var profitSell = sells * orderEx * distancePercent;
            var cost = orderEx * transactions * 0.001;
            var profitFix = profitSell - cost;
            var profitFixPercent = profitFix / botConfig.ExAmount;


            return new BackTestGridBot
            {
                Orderlines = orderlines,
                Trades = trades.ToArray(),
                Assets = assets.ToArray(),
                CurrentLine = currentLine,
                Profit = (decimal)profit,
                ProfitPercent = (decimal)profitPercent,
                ProfitPercentPerDay = (decimal)profitPercent / (EndTime - StartTime).Days,
                Lines = botConfig.GridLines,
                Transactions = trades.Count

            };



        }


        public async Task<List<Candle>> GetResistancZonesCandles(Memory<Candle> klines, PriceTypeEnum priceType)
        {
            var candles = new List<Candle>();
            candles.Add(klines.Span[0]);
            var lastMin = klines.Span[0].GetPrice(IndicatorTypeEnum.None, priceType);
            var lastMax = klines.Span[0].GetPrice(IndicatorTypeEnum.None, priceType);
            var lastMaxCandle = klines.Span[0];
            var lastMinCandle = klines.Span[0];
            var lastCandle = klines.Span[0];
            var lastDirection = 0;
            Debug.WriteLine($"{klines.Span[0].GetPrice(IndicatorTypeEnum.None, priceType)}");
            for (var i = 1; i < klines.Length; i++)
            {

                var candle = klines.Span[i];
                var price = candle.GetPrice(IndicatorTypeEnum.None, priceType); ;
                var previousPrice = klines.Span[i - 1].GetPrice(IndicatorTypeEnum.None, priceType);
                Debug.WriteLine($"{price}");

                var direction = price > previousPrice ? 1 : -1;
                if (price > lastMax)
                {
                    if (lastDirection == -1)
                    {
                        candles.Add(lastMinCandle);
                    }
                    lastMax = price;
                    lastMin = price;
                    lastMaxCandle = candle;
                    lastDirection = 1;
                    continue;
                }
                if (price < lastMin)
                {
                    if (lastDirection == 1)
                    {
                        candles.Add(lastMaxCandle);
                    }
                    lastMin = price;
                    lastMax = price;
                    lastMinCandle = candle;
                    lastDirection = -1;

                }

            }



            return candles;
        }






        public async Task<GridBotConfig> CalculateRange(int candlesInRangePercent, GridBotConfig botConfig)
        {
            double expectedDiffPercent = (double)(100 - candlesInRangePercent) / 2;
            int allCandles = kLines1m.Length;
            double actualDiffPercent = 0;
            double n = 1;
            do
            {
                n -= 0.001;
                int reducedcandles = kLines1m.Where(x => (double)x.HighPrice <= Max * n).Count();
                actualDiffPercent = 100 - (double)reducedcandles / allCandles * 100;
            } while (actualDiffPercent < expectedDiffPercent);
            botConfig.High = Max * (n + 0.001);

            n = 1;
            do
            {
                n += 0.001;
                int reducedcandles = kLines1m.Where(x => (double)x.LowPrice >= Min * n).Count();
                actualDiffPercent = 100 - (double)reducedcandles / allCandles * 100;
            } while (actualDiffPercent < expectedDiffPercent);
            botConfig.Low = Min * (n + 0.001);
            botConfig.GridLines = (int)((botConfig.High - botConfig.Low) / AvgDelta1h);
            return botConfig;
        }
    }
}