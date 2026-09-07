
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Contracts;
using CryptoExchange.Net.Interfaces.CommonClients;
using Binance.Net.Interfaces.Clients;

using NetTrader.Indicator;
using System.Reflection;
using CryptoExchange.Net.Objects;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.Extensions;
using System.ComponentModel;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;
using static System.Runtime.InteropServices.JavaScript.JSType;


/// <summary>
/// Provides services for retrieving and processing financial symbol data, including candlestick information and technical indicators.
/// This service integrates with external exchanges (e.g., Binance) and a local repository to provide comprehensive market data.
/// </summary>
/// <remarks>
/// This is a partial class definition and implements the <see cref="ISymbolDataService"/> interface.
/// </remarks>
namespace Mko.CryptoSeeker.Services.TickerService
{
    public partial class SymbolDataService : ISymbolDataService
    {
        private readonly IBinanceRestClient spotClient;
        private IRepositoryService repository;
        private AppConfiguration appConfig;
        /// <summary>
        /// Gets or sets a value indicating whether the service is operating in offline mode.
        /// When true, data retrieval from external exchanges may be limited or bypassed.
        /// </summary>
        public bool IsOfflineMode { get; set; } = false;

        /// <summary>
        /// Initializes a new instance of the <see cref="SymbolDataService"/> class.
        /// </summary>
        /// <param name="spotClient">The Binance REST client used for interacting with the Binance Spot API.</param>
        /// <param name="repository">The repository service used for loading and saving candlestick data.</param>
        /// <param name="appConfig">The application configuration settings.</param>
        public SymbolDataService(IBinanceRestClient spotClient,IRepositoryService repository, AppConfiguration appConfig)
        {
            this.spotClient = spotClient;
            this.repository = repository;
            this.appConfig = appConfig;
            IsOfflineMode = appConfig.IsOfflineMode;
        }

        /// <summary>
        /// Asynchronously retrieves and processes candlestick data for a specified symbol and time interval.
        /// This overload fetches all available data without specific start or end dates.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTCUSDT").</param>
        /// <param name="timeSpan">The time interval for each candlestick (e.g., 5 minutes, 1 day).</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains an enumerable collection of <see cref="Candle"/> objects.</returns>
        public async Task<IEnumerable<Candle>> GetSymbolPriceAsync(string symbol, TimeSpan timeSpan)
        { 
            return await GetSymbolPriceAsync(symbol, timeSpan, null);    
        }

        /// <summary>
        /// Asynchronously retrieves and processes candlestick data for a specified symbol, time interval, and date range.
        /// This method integrates data from a local repository and fills missing or updated data from a cryptocurrency exchange,
        /// then calculates and embeds various technical indicators into the candlestick data.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTCUSDT").</param>
        /// <param name="timeSpan">The time interval for each candlestick (e.g., 5 minutes, 1 day).</param>
        /// <param name="startDate">The optional start date for the data retrieval. If null, data will be fetched from the earliest available point or repository.</param>
        /// <param name="endDate">The optional end date for the data retrieval. If null, data will be fetched up to the current server time.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains an enumerable collection of <see cref="Candle"/> objects,
        /// each enriched with calculated technical indicators and check values.</returns>
        /// <exception cref="System.Exception">Thrown if there is an error retrieving data from the exchange.</exception>
        public async Task<IEnumerable<Candle>> GetSymbolPriceAsync(string symbol, TimeSpan timeSpan, DateTime? startDate, DateTime? endDate = null)
        {
            try
            {
                var sp = (ISpotClient)spotClient.SpotApi;
                var dataFull = await LoadKLinesFromRepository(symbol, timeSpan);
                
                dataFull = await FillDataFromExchange(symbol, timeSpan, startDate, dataFull, sp);
                var firstElement = dataFull.LastOrDefault(x => x.OpenTime <= startDate);
                var indexFirstElement = firstElement== null?0:Array.IndexOf(dataFull, firstElement);
                
                var data = indexFirstElement < 100?dataFull: dataFull.Skip(indexFirstElement-100).ToArray();
                var rsi7 = new RSI(14);
                rsi7.Load(data);
                var rsi7s = (rsi7.Calculate()).RSI.ToArray();

                var rsi14 = new RSI(7);
                rsi14.Load(data);
                var rsi14s = (rsi14.Calculate()).RSI.ToArray();
                
                var macd = new MACD();
                macd.Load(data);
                var macds = macd.Calculate();
                var dema20 = new DEMA(20);
                dema20.Load(data);
                var dema20s = dema20.Calculate();
                var dema50 = new DEMA(50);
                dema50.Load(data);
                var dema50s = dema50.Calculate();
                var bol = new BollingerBand();
                bol.Load(data);
                var bols = bol.Calculate();

                var hama20 = new HAMA(20);
                hama20.Load(data);
                var hama20s = hama20.Calculate();

                var hama5 = new HAMA(5);
                hama5.Load(data);
                var hama5s = hama5.Calculate();
                var hama = new HAMA(1);
                hama.Load(data);
                var hamas = hama5.Calculate();

                for (int i = 0; i < data.Length; i++)
                {
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.BollingerBand_20_2, (object)new DomainModel.Indicators.BollingerBand(bols.UpperBand[i], bols.MidBand[i], bols.LowerBand[i], bols.BandWidth[i], bols.BPercent[i]));
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.MACD_12_26_9, (object)new DomainModel.Indicators.Macd(macds.Signal[i], macds.MACDLine[i], macds.MACDHistogram[i]));
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.RSI_7, rsi7s[i] == null ? null : rsi7s[i]);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.RSI_14, rsi14s[i] == null ? null : rsi14s[i]);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.DEMA_20, dema20s.Values[i]);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.DEMA_50, dema50s.Values[i]);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.HAMA_20, new DomainModel.Indicators.Hama(hama20s.Open[i], hama20s.Close[i], hama20s.High[i], hama20s.Low[i]));
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.HAMA_5, new DomainModel.Indicators.Hama(hama5s.Open[i], hama5s.Close[i], hama5s.High[i], hama5s.Low[i]));
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.HAMA, new DomainModel.Indicators.Hama(hamas.Open[i], hamas.Close[i], hamas.High[i], hamas.Low[i]));
                }

                var checksRsi = new ChecksRsi();
                checksRsi.Load(data);
                var resultsRsi = checksRsi.Calculate();
                var checksMacd = new ChecksMacd();
                checksMacd.Load(data);
                var resultsMacd = checksMacd.Calculate();


                for (int i = 0; i < data.Length; i++)
                {

                    if (resultsRsi != null && resultsRsi[i] != null && resultsRsi[i].Checks != null)
                    {
                        foreach (var r in resultsRsi[i].Checks)
                        {
                            data[i].CheckValues.UpsertValue(r.Key, r.Value);
                        }
                    }
                    if (resultsMacd != null && resultsMacd[i] != null && resultsMacd[i].Checks != null)
                    {
                        foreach (var r in resultsMacd[i].Checks)
                        {
                            data[i].CheckValues.UpsertValue(r.Key, r.Value);
                        }
                    }

                }



                SaveAsync(data, symbol, timeSpan);


                return data;
            }
            catch (Exception ex)
            {
                throw new Exception($"Error Symbol: {symbol} Interval: {timeSpan.GetTimeSpanString()}");
            }
        }

        private async Task<Candle[]> FillDataFromExchange(string symbol, TimeSpan timeSpan, DateTime? startDate, Candle[] data, ISpotClient sp)
        {
            var minDate = startDate;
            if (data != null && data.Length >= 0 )
            {
                minDate = data.Min(x => x.OpenTime);
            }
            if (startDate != null && minDate > startDate)
            {
                data = null;
            }

            if (data == null || data.Length == 0 )
            {
                var response = await GetKlinesAsync(symbol.ToUpper(), timeSpan, sp, startDate);
                if (response.Error != null)
                {
                    throw new Exception("Error call Data from exchange!");
                }
                data = response.Data.Select(x => MapBinanceToKline(x)).OrderBy(x => x.OpenTime).ToArray();
            }

            var resp = await spotClient.SpotApi.ExchangeData.GetServerTimeAsync();
            var sTime = (resp).Data;
           
            var maxDate = data.Max(x => x.OpenTime);
            System.Diagnostics.Debug.WriteLine($"Symbol {symbol}");
            System.Diagnostics.Debug.WriteLine($"maxDate: {maxDate}\t intervall: {timeSpan.GetTimeSpanString()}");
           
            var deltaTime = sTime - maxDate;
            do
            {
                if (deltaTime > timeSpan)
                {
                    var response = await GetKlinesAsync(symbol, timeSpan, sp, maxDate.AddSeconds(1)); //Binance.Net.Enums.KlineInterval.FiveMinutes, limit: 100);
                    if (response.Error != null)
                    {
                        Console.WriteLine($"Error Symbol {symbol}: \n {response.Error}  ");
                        continue;
                        //throw new Exception("Error call Data from exchange!");
                    }
                    var newData = response.Data.Where(x => x.OpenTime > maxDate).ToArray();
                    if (newData != null && newData.Length == 0 )
                    {
                        return data;
                    }
                    var oldLength = data.Length;
                    Array.Resize(ref data, oldLength + newData.Length);
                    var i = 1;
                    foreach (var item in newData)
                    {
                        data[oldLength + i - 1] = MapBinanceToKline(item);
                        i++;
                    }
                    resp = await spotClient.SpotApi.ExchangeData.GetServerTimeAsync();
                    sTime = (resp).Data;
                    maxDate = data.Max(x => x.OpenTime);
                    System.Diagnostics.Debug.WriteLine($"maxDate: {maxDate}\t intervall: {timeSpan.GetTimeSpanString()} count: {newData.Length} ");
                    deltaTime = sTime - maxDate;
                    if (deltaTime > timeSpan)
                    {
                        //Thread.Sleep(new TimeSpan(0, 0, 0, 1));
                    }
                }


            } while (deltaTime > timeSpan);
            return data;
        }

        private async Task<Candle[]> LoadKLinesFromRepository(string symbol, TimeSpan timeSpan)
        {
            var msg = new RepostitoryMessage<Candle[]>()
            {
                ActionType = ActionTypeEnum.Load,
                DataType = DataTypeEnum.Candle,
                Params = new Dictionary<string, object>()
                {
                    {"Symbol", symbol},
                    {"TimeSpan", timeSpan },
                }
            };

            return (Candle[])(await repository.Execute(msg));
        }

        private static async Task<WebCallResult<IEnumerable<CryptoExchange.Net.CommonObjects.Kline>>> GetKlinesAsync(string symbol, TimeSpan timeSpan, ISpotClient sp, DateTime? startTime)
        {
            if (startTime == null)
            {
                return sp.GetKlinesAsync(symbol, timeSpan).Result;
            }
            return sp.GetKlinesAsync(symbol, timeSpan, startTime:startTime).Result;


        }

        private static Candle MapBinanceToKline(CryptoExchange.Net.CommonObjects.Kline x)
        {
            return new Candle
            {
                ClosePrice = x.ClosePrice,
                HighPrice = x.HighPrice,
                LowPrice = x.LowPrice,
                OpenPrice = x.OpenPrice,
                OpenTime = x.OpenTime,
                Volume = x.Volume,
            };
        }

        protected async Task<string> SaveAsync(Candle[] data, string symbol, TimeSpan timeSpan)
        {
           
            var msg = new RepostitoryMessage<IEnumerable<Candle>>()
            {
                ActionType = ActionTypeEnum.Save,
                DataType = DataTypeEnum.Candle,
                Data = data.Length > 0 ? data.Take(data.Length - 1) : data,
                Params = new Dictionary<string, object>()
                {
                    {"Symbol", symbol},
                    {"TimeSpan", timeSpan },
                }
            };
           
            var filePath = await repository.Execute(msg);           

            return "success"; //todo return real result
        }

       
    }
}


