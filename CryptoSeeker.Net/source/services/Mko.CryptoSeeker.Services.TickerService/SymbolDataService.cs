using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Services.CryptoManagerClient;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Dto;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Mapping;

using NetTrader.Indicator;
using System.Reflection;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.Extensions;
using System.ComponentModel;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;


/// <summary>
/// Provides services for retrieving and processing financial symbol data, including candlestick information and technical indicators.
/// This service integrates with the CryptoManager server (which backs onto the actual exchanges) and a local
/// repository to provide comprehensive market data.
/// </summary>
/// <remarks>
/// This is a partial class definition and implements the <see cref="ISymbolDataService"/> interface.
/// </remarks>
namespace Mko.CryptoSeeker.Services.TickerService
{
    public partial class SymbolDataService : ISymbolDataService
    {
        private readonly CryptoManagerRestClient apiClient;
        private IRepositoryService repository;
        private AppConfiguration appConfig;
        /// <summary>
        /// Gets or sets a value indicating whether the service is operating in offline mode.
        /// When true, data retrieval from the server is skipped entirely - the local cache is the only source.
        /// </summary>
        public bool IsOfflineMode { get; set; } = false;

        /// <summary>
        /// Initializes a new instance of the <see cref="SymbolDataService"/> class.
        /// </summary>
        /// <param name="apiClient">The CryptoManager server API client used to back-fill missing candle ranges.</param>
        /// <param name="repository">The repository service used for loading and saving candlestick data.</param>
        /// <param name="appConfig">The application configuration settings.</param>
        public SymbolDataService(CryptoManagerRestClient apiClient, IRepositoryService repository, AppConfiguration appConfig)
        {
            this.apiClient = apiClient;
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
        /// This method integrates data from a local repository and fills missing or updated data from the
        /// CryptoManager server, then calculates and embeds various technical indicators into the candlestick data.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTCUSDT").</param>
        /// <param name="timeSpan">The time interval for each candlestick (e.g., 5 minutes, 1 day).</param>
        /// <param name="startDate">The optional start date for the data retrieval. If null, data will be fetched from the earliest available point or repository.</param>
        /// <param name="endDate">The optional end date for the data retrieval. If null, data will be fetched up to the current time.</param>
        /// <param name="exchange">The exchange the symbol should be resolved against when the server needs to be consulted. Defaults to Binance, preserving this method's historical behavior for callers that don't yet track a symbol's exchange.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains an enumerable collection of <see cref="Candle"/> objects,
        /// each enriched with calculated technical indicators and check values.</returns>
        /// <exception cref="System.Exception">Thrown if there is an error retrieving data from the exchange.</exception>
        public async Task<IEnumerable<Candle>> GetSymbolPriceAsync(string symbol, TimeSpan timeSpan, DateTime? startDate, DateTime? endDate = null, ExchangeEnum exchange = ExchangeEnum.Binance)
        {
            try
            {
                var dataFull = await LoadKLinesFromRepository(symbol, timeSpan);

                dataFull = await FillDataFromExchange(symbol, timeSpan, startDate, dataFull, exchange);
                var firstElement = dataFull.LastOrDefault(x => x.OpenTime <= startDate);
                var indexFirstElement = firstElement == null ? 0 : Array.IndexOf(dataFull, firstElement);

                var data = indexFirstElement < 100 ? dataFull : dataFull.Skip(indexFirstElement - 100).ToArray();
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
                var hamas = hama.Calculate();

                var vwapDay = new PeriodicVwap(VwapResetPeriod.Day);
                vwapDay.Load(data);
                var vwapDays = vwapDay.Calculate();
                var vwapWeek = new PeriodicVwap(VwapResetPeriod.Week);
                vwapWeek.Load(data);
                var vwapWeeks = vwapWeek.Calculate();
                var vwapMonth = new PeriodicVwap(VwapResetPeriod.Month);
                vwapMonth.Load(data);
                var vwapMonths = vwapMonth.Calculate();

                // "Significant" swing high/low = at least 2% away from the prior pivot (see
                // SwingAnchoredVwap's own remarks) - a plain zigzag with no minimum size would treat almost
                // every candle as a fresh pivot.
                var swingVwap = new SwingAnchoredVwap(minSwingPercent: 2.0);
                swingVwap.Load(data);
                var swingVwaps = swingVwap.Calculate();

                var athVwap = new AllTimeHighAnchoredVwap();
                athVwap.Load(data);
                var athVwaps = athVwap.Calculate();

                var pocDay = new PriorPeriodVolumeProfile(VolumeProfilePeriod.Day);
                pocDay.Load(data);
                var pocDays = pocDay.Calculate();
                var pocWeek = new PriorPeriodVolumeProfile(VolumeProfilePeriod.Week);
                pocWeek.Load(data);
                var pocWeeks = pocWeek.Calculate();

                for (int i = 0; i < data.Length; i++)
                {
                    var upperBand = i < bols.UpperBand.Count ? bols.UpperBand[i] : null;
                    var midBand = i < bols.MidBand.Count ? bols.MidBand[i] : null;
                    var lowerBand = i < bols.LowerBand.Count ? bols.LowerBand[i] : null;
                    var bandWidth = i < bols.BandWidth.Count ? bols.BandWidth[i] : null;
                    var bPercent = i < bols.BPercent.Count ? bols.BPercent[i] : null;

                    var macdSignal = i < macds.Signal.Count ? macds.Signal[i] : null;
                    var macdTrend = i < macds.MACDLine.Count ? macds.MACDLine[i] : null;
                    var macdHistogram = i < macds.MACDHistogram.Count ? macds.MACDHistogram[i] : null;

                    var rsi7Value = i < rsi7s.Length ? rsi7s[i] : null;
                    var rsi14Value = i < rsi14s.Length ? rsi14s[i] : null;

                    var dema20Value = i < dema20s.Values.Count ? dema20s.Values[i] : null;
                    var dema50Value = i < dema50s.Values.Count ? dema50s.Values[i] : null;

                    var hama20Open = i < hama20s.Open.Count ? hama20s.Open[i] : null;
                    var hama20Close = i < hama20s.Close.Count ? hama20s.Close[i] : null;
                    var hama20High = i < hama20s.High.Count ? hama20s.High[i] : null;
                    var hama20Low = i < hama20s.Low.Count ? hama20s.Low[i] : null;

                    var hama5Open = i < hama5s.Open.Count ? hama5s.Open[i] : null;
                    var hama5Close = i < hama5s.Close.Count ? hama5s.Close[i] : null;
                    var hama5High = i < hama5s.High.Count ? hama5s.High[i] : null;
                    var hama5Low = i < hama5s.Low.Count ? hama5s.Low[i] : null;

                    var hamaOpen = i < hamas.Open.Count ? hamas.Open[i] : null;
                    var hamaClose = i < hamas.Close.Count ? hamas.Close[i] : null;
                    var hamaHigh = i < hamas.High.Count ? hamas.High[i] : null;
                    var hamaLow = i < hamas.Low.Count ? hamas.Low[i] : null;

                    var vwapDayValue = i < vwapDays.Values.Count ? vwapDays.Values[i] : null;
                    var vwapWeekValue = i < vwapWeeks.Values.Count ? vwapWeeks.Values[i] : null;
                    var vwapMonthValue = i < vwapMonths.Values.Count ? vwapMonths.Values[i] : null;
                    var vwapSwingHighValue = i < swingVwaps.FromLastSwingHigh.Count ? swingVwaps.FromLastSwingHigh[i] : null;
                    var vwapSwingLowValue = i < swingVwaps.FromLastSwingLow.Count ? swingVwaps.FromLastSwingLow[i] : null;
                    var vwapAllTimeHighValue = i < athVwaps.Values.Count ? athVwaps.Values[i] : null;
                    var pocDayValue = i < pocDays.Values.Count ? pocDays.Values[i] : null;
                    var pocWeekValue = i < pocWeeks.Values.Count ? pocWeeks.Values[i] : null;

                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.BollingerBand_20_2, (object)new DomainModel.Indicators.BollingerBand(upperBand, midBand, lowerBand, bandWidth, bPercent));
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.MACD_12_26_9, (object)new DomainModel.Indicators.Macd(macdSignal, macdTrend, macdHistogram));
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.RSI_7, rsi7Value == null ? null : rsi7Value);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.RSI_14, rsi14Value == null ? null : rsi14Value);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.DEMA_20, dema20Value);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.DEMA_50, dema50Value);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.HAMA_20, new DomainModel.Indicators.Hama(hama20Open, hama20Close, hama20High, hama20Low));
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.HAMA_5, new DomainModel.Indicators.Hama(hama5Open, hama5Close, hama5High, hama5Low));
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.HAMA, new DomainModel.Indicators.Hama(hamaOpen, hamaClose, hamaHigh, hamaLow));
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.VWAP_Day, vwapDayValue);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.VWAP_Week, vwapWeekValue);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.VWAP_Month, vwapMonthValue);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.VWAP_SwingHigh, vwapSwingHighValue);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.VWAP_SwingLow, vwapSwingLowValue);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.VWAP_AllTimeHigh, vwapAllTimeHighValue);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.VolumeProfilePoc_Day, pocDayValue);
                    data[i].Indicators.UpsertValue(DomainModel.Enums.IndicatorTypeEnum.VolumeProfilePoc_Week, pocWeekValue);
                }

                var checksRsi = new ChecksRsi();
                checksRsi.Load(data);
                var resultsRsi = checksRsi.Calculate();
                var checksMacd = new ChecksMacd();
                checksMacd.Load(data);
                var resultsMacd = checksMacd.Calculate();

                for (int i = 0; i < data.Length; i++)
                {

                    if (resultsRsi != null && i < resultsRsi.Length && resultsRsi[i] != null && resultsRsi[i].Checks != null)
                    {
                        foreach (var r in resultsRsi[i].Checks)
                        {
                            data[i].CheckValues.UpsertValue(r.Key, r.Value);
                        }
                    }
                    if (resultsMacd != null && i < resultsMacd.Length && resultsMacd[i] != null && resultsMacd[i].Checks != null)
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
                throw new Exception($"Error Symbol: {symbol} Interval: {timeSpan.GetTimeSpanString()} | {ex.Message}", ex);
            }
        }

        private async Task<Candle[]> FillDataFromExchange(string symbol, TimeSpan timeSpan, DateTime? startDate, Candle[] data, ExchangeEnum exchange)
        {
            // Offline mode (SI-3 AC3): the local cache, whatever it holds, is the only source - never reach
            // out to the server. This mirrors IsOfflineMode's existing gating in SpotDataService; this method
            // never actually checked it before, which was the gap this fixes.
            if (IsOfflineMode)
                return data ?? [];

            var minDate = startDate;
            if (data != null && data.Length > 0)
            {
                minDate = data.Min(x => x.OpenTime);
            }
            if (startDate != null && minDate > startDate)
            {
                data = null;
            }

            var symbolId = SymbolIdMapper.ToSymbolId(symbol.ToUpper(), exchange);
            var interval = timeSpan.GetTimeSpanString();

            if (data == null || data.Length == 0)
            {
                var response = await apiClient.GetKlinesAsync(symbolId, interval, startDate);
                if (!response.Success || response.Data == null)
                {
                    throw new Exception("Error call Data from exchange!");
                }
                data = response.Data.Select(MapApiKlineToCandle).OrderBy(x => x.OpenTime).ToArray();
            }

            // No equivalent of the old ISpotClient.GetServerTimeAsync() round trip on the new API - the
            // client's own clock is accurate enough at candle-interval granularity (minutes+).
            var now = DateTime.UtcNow;

            var maxDate = data.Max(x => x.OpenTime);
            System.Diagnostics.Debug.WriteLine($"Symbol {symbol}");
            System.Diagnostics.Debug.WriteLine($"maxDate: {maxDate}\t intervall: {timeSpan.GetTimeSpanString()}");

            var deltaTime = now - maxDate;
            do
            {
                if (deltaTime > timeSpan)
                {
                    var response = await apiClient.GetKlinesAsync(symbolId, interval, maxDate.AddSeconds(1));
                    if (!response.Success || response.Data == null)
                    {
                        Console.WriteLine($"Error Symbol {symbol}: \n {response.Errors.FirstOrDefault()?.Message}  ");
                        continue;
                        //throw new Exception("Error call Data from exchange!");
                    }
                    var newData = response.Data.Where(x => x.OpenTime > maxDate).OrderBy(x => x.OpenTime).ToArray();
                    if (newData != null && newData.Length == 0 )
                    {
                        return data;
                    }
                    var oldLength = data.Length;
                    Array.Resize(ref data, oldLength + newData.Length);
                    var i = 1;
                    foreach (var item in newData)
                    {
                        data[oldLength + i - 1] = MapApiKlineToCandle(item);
                        i++;
                    }
                    now = DateTime.UtcNow;
                    maxDate = data.Max(x => x.OpenTime);
                    System.Diagnostics.Debug.WriteLine($"maxDate: {maxDate}\t intervall: {timeSpan.GetTimeSpanString()} count: {newData.Length} ");
                    deltaTime = now - maxDate;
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

        private static Candle MapApiKlineToCandle(ApiKline x)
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

