using ApexCharts;
using Microsoft.AspNetCore.Components;
using Mko.CryptoSeeker.DomainModel;
using Radzen;
using Radzen.Blazor;
using Mko.CryptoSeeker.Extensions;
using Microsoft.JSInterop;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Indicators;


namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
 /// <summary>
/// Represents a Blazor component for displaying cryptocurrency ticker charts and related data.
/// This component provides interactive visualizations of candle data, indicators, and backtesting results.
/// </summary>
    public partial class ChartV2
    {
        private ApexChart<Candle> chartCandle;
        private ApexChart<Candle> chartMacd;
        private ApexChart<Candle> chartRsi;
        private ApexChart<Candle> chartCheck;
        private RadzenCard paneCandle;
        private RadzenSplitterPane paneMacd;
        private RadzenSplitterPane paneRsi;
        private RadzenSplitterPane paneCheck;
        private RadzenBody componentBody;
        private ElementReference gridDiv;

        private IEnumerable<Candle> kLines = [];
        private List<Candle> kLinesMinMax = new List<Candle>();
        private IEnumerable<WatchListEntry>? watchLists;
        //private IEnumerable<string>? symbols;

        private ApexChartOptions<Candle> optionsRSI = new ApexChartOptions<Candle>();
        private ApexChartOptions<Candle> optionsCandle = new ApexChartOptions<Candle>();
        private ApexChartOptions<Candle> optionsMACD = new ApexChartOptions<Candle>();
        private ApexChartOptions<Candle> optionsCheck = new ApexChartOptions<Candle>();
        private YAxisLabels yAxisLabels = new YAxisLabels { MaxWidth = 50, MinWidth = 50 };
        private ApexPointSeries<Candle> checkSeries;

        private WatchListEntry selectedWatchList = null;
        private string selectedTimeSpan = "5m";
        private string selectedTimeSpanLine = "30m";
        private List<string> timeSpans = DropDownItems.TimeSpans;
        private List<IndicatorTypeEnum> candleTypes = DropDownItems.CandleTypes;
        private IndicatorTypeEnum selectedCandleType = IndicatorTypeEnum.HAMA_5;
        private BackTestBot bt = null;

        private bool sidebarExpanded = true;
        private int chartcandleHeight = 400;
        private int chartMacdHeight = 200;
        private int chartRsiHeight = 200;
        private int chartCheckHeight = 200;
        private int chartWidth = 200;
        private Model.Size windowSize = null;
        private bool showOnlyRunning = false;
        private string searchText;
        private bool showOnlyTop100 = false;
        private bool orderByChecks = false;
        private RadzenSidebar sidebarControl;
        private IEnumerable<WatchListEntry> watchListElements;
        private int _countCandles = 200;
        private bool _showMinMax = true;
        private bool _showTrades = true;
        private Asset _lastAsset = null;
        private int _tpTradeCount = 0;
        private int _slTradeCount = 0;
        private decimal _profit = 0;

        /// <summary>
        /// Initializes a new instance of the <see cref="ChartV2"/> class.
        /// </summary>
        public ChartV2()
        {
            
        }

        private ApexCharts.Tooltip ToolTipTemplateData = new()
        {
            Custom = @"function({series, seriesIndex, dataPointIndex, w}) { var data = w.globals.initialSeries[seriesIndex].data[dataPointIndex];  return '<div><h3>' + data.x + '</h3></div>' }",
            Shared = true,
            FillSeriesColor = false,

        };
        //options.Tooltip = new ApexCharts.Tooltip { Custom = @"function({series, seriesIndex, dataPointIndex, w}) { var data = w.globals.initialSeries[seriesIndex].data[dataPointIndex];  return '<div>' + data.x + ': ' +  data.y + '</div>' }" };

        private ApexCharts.Tooltip ToolTipTemplateEmpty = new() { Custom = @"function({series, seriesIndex, dataPointIndex, w}) { var data = w.globals.initialSeries[seriesIndex].data[dataPointIndex];  return '<div></div> ' }" };

        /// <summary>
        /// Gets or sets the search text used to filter watch list entries.
        /// The value is automatically converted to uppercase when set.
        /// </summary>
        public string SearchText
        {
            get { return searchText; }
            set { searchText = value?.ToUpper(); }
        }


        private async Task TimeSpanChange(object selectedObject)
        {
            await ReloadKlines();

        }


        private async Task SymbolChange(object selectedObject)
        {

            await ReloadKlines();

        }

        private async Task ReloadKlines()
        {
            var intervallMinutes = selectedTimeSpan.GetTimeSpanMinutes() * (_countCandles + 100); //max 250 candles
            
            kLines = null;
            kLines = (await SymbolData.GetSymbolPriceAsync(selectedWatchList.Symbol, selectedTimeSpan.GetTimeSpan(), DateTime.UtcNow.AddMinutes(-intervallMinutes)))
                .Where(x => x.GetValue<double?>(IndicatorTypeEnum.DEMA_20) != null && x.GetValue<double?>(IndicatorTypeEnum.DEMA_50) != null );
            kLinesMinMax = null;

            var startTime = kLines.Min(x => x.OpenTime).AddMinutes(-100 * selectedTimeSpanLine.GetTimeSpanMinutes());
            var lineKLines = ((await SymbolData.GetSymbolPriceAsync(selectedWatchList.Symbol, selectedTimeSpanLine.GetTimeSpan(), startTime))
               .Where(x => x.OpenTime >= kLines.Min(x => x.OpenTime))).ToArray<Candle>();
            // add candle for the last frame
            var kLinesMemory = new Memory<Candle>(lineKLines);
            kLinesMinMax = (await BackTest.GetResistancZonesCandles(kLinesMemory, PriceTypeEnum.DirectionMax)).ToList();
            MapMinMaxToLowerTimeframe(kLines, kLinesMinMax);
            CalculateMkoBos(kLinesMinMax);


            var maxOpenTime = lineKLines.Max(x => x.OpenTime);
            var lastCandles = kLines.Where(x => x.OpenTime > maxOpenTime);
            if (lastCandles.Any())
            {
                var lastCandle = new Candle
                {
                    OpenTime = kLines.Max(x => x.OpenTime),
                    OpenPrice = lastCandles.First().OpenPrice,
                    ClosePrice = kLines.Last().ClosePrice,
                    HighPrice = lastCandles.Max(x => x.HighPrice),
                    LowPrice = lastCandles.Min(x => x.LowPrice),
                    Volume = lastCandles.Sum(x => x.Volume),
                    Indicators = new Dictionary<IndicatorTypeEnum, object> { { IndicatorTypeEnum.MKO_BOS, 0 } }
                };
                kLinesMinMax.Add(lastCandle);
            }
            
            
            optionsMACD.Chart.Group = "MainCharts";

            //var startTime = new DateTime(2024, 1, 1);
            //var endTime = new DateTime(2024, 1, 2).AddSeconds(-1);

            var backtestConfig = new BackTestBot
            {
                BotConfig = new BotConfig
                {
                    Symbol = selectedWatchList.Symbol,
                    StartDate = kLines.First().OpenTime,
                    EndDate = kLines.Last().OpenTime.Add(selectedTimeSpan.GetTimeSpan()).AddMinutes(-1) ,
                    ExAmount = 100,
                    ExCurrency = "USDT",
                    BreakEvenPercent = 0.03,
                    MaxDrawDownPercent = .5 ,
                }
            };

            await BackTest.Load(backtestConfig.BotConfig.Symbol, backtestConfig.BotConfig.StartDate, backtestConfig.BotConfig.EndDate);
          

            bt = BackTest.CalculateBot(backtestConfig).Result;
            _lastAsset = bt.Assets.LastOrDefault();
            _tpTradeCount = bt.TpTradesCount;
            _slTradeCount = bt.SlTradesCount;
            _profit = bt.Profit;



            RenderCandleChart();
            
            
            await ResizeCharts();
            this.ShouldRender();
        }

        private void CalculateMkoBos(IEnumerable<Candle> kLinesMinMax)
        {
            var mkobos = 0;
            if(kLinesMinMax.ElementAt(1).GetDirectionMaxPrice() > kLinesMinMax.ElementAt(0).GetDirectionMaxPrice())
            {
                mkobos = 1;
            }
            if (kLinesMinMax.ElementAt(1).GetDirectionMaxPrice() < kLinesMinMax.ElementAt(0).GetDirectionMaxPrice())
            {
                mkobos = -1;
            }
            kLinesMinMax.ElementAt(1).Indicators.Add(IndicatorTypeEnum.MKO_BOS, mkobos);

            for (int i = 2; i < kLinesMinMax.Count(); i++)
            {
                mkobos = 0;
                if (kLinesMinMax.ElementAt(i).GetDirectionMaxPrice() > kLinesMinMax.ElementAt(i-2).GetDirectionMaxPrice())
                {
                    mkobos = 1;
                }
                if (kLinesMinMax.ElementAt(i).GetDirectionMaxPrice() < kLinesMinMax.ElementAt(i-2).GetDirectionMaxPrice())
                {
                    mkobos = -1;
                }
                kLinesMinMax.ElementAt(i).Indicators.Add(IndicatorTypeEnum.MKO_BOS, mkobos);
            }
        }

        private void MapMinMaxToLowerTimeframe(IEnumerable<Candle> kLines, IEnumerable<Candle> kLinesMinMax)
        {
            foreach (var maxCandle in kLinesMinMax)
            {
                var closeTime = maxCandle.OpenTime.AddMinutes(selectedTimeSpanLine.GetTimeSpanMinutes());
                DateTime newOpenTime;
               
                    var lowerCandle = kLines.Where(k => k.OpenTime >= maxCandle.OpenTime && k.OpenTime < closeTime).OrderBy( k => Math.Abs((decimal)k.GetDirectionMaxPrice() - (decimal)maxCandle.GetDirectionMaxPrice())).FirstOrDefault();
                    
               
                 
                if (lowerCandle != null)
                {
                    newOpenTime = lowerCandle.OpenTime;
                    maxCandle.OpenTime = newOpenTime;
                }
            }
            

        }

       
      

        private void RenderCandleChart()
        {
            var d = 0.005;
            var max = (double)kLines.Max(x => x.HighPrice);
            var min = (double)kLines.Min(x => x.LowPrice);
            optionsCandle = new ApexChartOptions<Candle>();
            optionsCandle.Chart.Group = "MainCharts";
            if (selectedWatchList.GridBotConfig != null)
            {
                optionsCandle.Annotations = new Annotations
                {
                    Yaxis = new(),
                    Xaxis = new(),
                };




            }

            optionsCandle.Annotations = new();
            optionsCandle.Annotations.Points = new();
            if (kLinesMinMax != null && _showMinMax)
            {
                foreach (var item in kLinesMinMax)
                {
                    optionsCandle.Annotations.Points.Add(CreatePointAnnotation(item));
                }
            }
            
        
            max += max * d;
            min -= min * d;

            optionsCandle.Yaxis = new List<YAxis>();

            optionsCandle.Yaxis.Add(new YAxis
            {
                Title = new AxisTitle { Text = "USDT" },
                SeriesName = "Candle",
                DecimalsInFloat = 5,
                ForceNiceScale = false,
                Max = max,
                Min = min,
                Labels = yAxisLabels
            });
            optionsCandle.Tooltip = ToolTipTemplateData;

            if (_showTrades)
            {

            

            for (int i = 0; i < bt.Trades.Length; i++)
            {
                var trade = bt.Trades[i];
                var text = "";
                if (i > 1 && !trade.IsBuyer)
                {
                    var lastTrade = bt.Trades[i - 1];
                    if (lastTrade.Price < trade.Price)
                    {
                        text = $"TP";
                    }
                    if (lastTrade.Price > trade.Price)
                    {
                        text = $"SL";
                    }
                }
                else
                {
                    text = ""; // trade.IsBuyer ?$"Buy" : "Sell";
                }
                optionsCandle.Annotations.Points.Add(CreatePointAnnotation(bt.Trades[i], text));
            }
            }

        }

        private AnnotationsPoint CreatePointAnnotation(DomainModel.Trade trade, string text = "")
        {
            return new AnnotationsPoint
            {
                Label = new Label
                {
                    Text = text,
                    Style = new Style { Background = text.StartsWith("TP") ? "#12c444" : "#c41e12", Color = "white" }
                },
                Marker = new AnnotationMarker
                {
                    StrokeColor = trade.IsBuyer ? "#12c444" : "#c41e12",
                    FillColor = trade.IsBuyer ? "#12c444" : "#c41e12",
                    Size = 5,
                },
                X = (long)(trade.TradeTime - new DateTime(1970, 1, 1)).TotalMilliseconds,
                Y = (double)trade.Price,
                Id = trade.Id,
                
            };
        }

        private AnnotationsPoint CreatePointAnnotation(Candle candle)
        {
            var color = candle.GetValue<int?>(IndicatorTypeEnum.MKO_BOS) == 1 ? "green" : candle.GetValue<int?>(IndicatorTypeEnum.MKO_BOS) == -1 ? "red" : "blue";
            return new AnnotationsPoint
            {
                Marker = new AnnotationMarker { StrokeColor = color, FillColor = "Transparent", Size = 5 },
                X = (long)(candle.OpenTime - new DateTime(1970, 1, 1)).TotalMilliseconds,
                Y = (double)candle.GetDirectionMaxPrice(),

            };
        }

        private static AnnotationsXAxis CreateXAxisAnnotation(DateTime date, string text)
        {
            var startAnnotation = new AnnotationsXAxis
            {
                Label = new Label
                {
                    Text = text,
                    Style = new Style { Background = "blue", Color = "white" }
                },
                X = (long)(date - new DateTime(1970, 1, 1)).TotalMilliseconds,
                BorderWidth = 1,
                StrokeDashArray = 0,
                BorderColor = "blue"
            };
            return startAnnotation;
        }

        private static AnnotationsYAxis CreateYAxisAnnotation(double Yvalue, string text, string color)
        {
            var annotation = new AnnotationsYAxis
            {
                Label = new Label
                {
                    Text = $"{text} {Yvalue}",
                    Style = new Style { Background = color, Color = "white" },
                    Position = LabelPosition.Left
                },
                Y = Yvalue,
                BorderWidth = 1,
                BorderColor = color,
                StrokeDashArray = 0
            };
            return annotation;
        }



        /// <summary>
        /// Method invoked when the component is initialized.
        /// This method loads watch lists, sets the default selected watch list, and reloads K-lines data.
        /// </summary>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        protected override async Task OnInitializedAsync()
        {
            //watchLists = (await WatchList.LoadWatchlistAsync()).Where((x => !showOnlyRunning ? true : x.GridBotConfig == null ? false : x.GridBotConfig?.BotStatus == BotStatusEnum.Running)).OrderBy(x => x.Symbol);
            //watchListElements = (await WatchList.LoadWatchlistAsync())
            //    .Where(x => !showOnlyRunning ? 
            //                !x.Symbol.Contains("CURRENYPRICEIN") && x.LastCheckDate > new DateTime(1900, 01, 02)
            //                 //&& x.Checks.GetValueOrDefault(WatchListCheckEnum.KlineChecksGreen, 0) == 2
            //                : x.GridBotConfig == null ? false : x.GridBotConfig?.BotStatus == BotStatusEnum.Running );

            watchListElements = (await WatchList.LoadWatchlistAsync())
                .Where(x => !x.Symbol.Contains("CURRENYPRICEIN")).OrderBy(x => x.Rank);

            ReloadWatchList();

            selectedWatchList = watchLists.Where(x => x.Symbol == "BTCUSDT").FirstOrDefault(watchLists.First());

            await ReloadKlines();

        }

        private void ReloadWatchList()
        {
            watchLists = null;

            if (watchListElements.Any() && showOnlyTop100 & orderByChecks)
            {
                watchLists = watchListElements.Where(x => x.Rank <= 100).OrderByDescending(x => x.CheckValue);
            }
            else
            {

            }

            watchLists = watchListElements.Where(x => !x.Symbol.Contains("CURRENYPRICEIN")).OrderByDescending(x => x.CheckValue);

        }

        void OnCollapse(RadzenSplitterEventArgs args)
        {
            //console.Log($"Pane {args.PaneIndex} Collapse");
        }

        void OnExpand(RadzenSplitterEventArgs args)
        {
            //console.Log($"Pane {args.PaneIndex} Expand");
        }

        async void OnResize(RadzenSplitterResizeEventArgs args)
        {
            await ResizeCharts();


        }

        private async Task ResizeCharts()
        {
            try
            {
                var rectCandle = await jsRuntime.InvokeAsync<Model.ElementBoundingRectangle>("window.getRectangle", paneCandle.UniqueID);
                if (rectCandle != null)
                {
                    chartWidth = (int)rectCandle.Width;
                    chartcandleHeight = (int)rectCandle.Height;
                    if (chartCandle != null)
                    {
                        chartCandle.UpdateOptionsAsync(false, false, true);
                    }
                }


              
            }
            catch (Exception)
            {

                // throw;
            }


        }

        void OnCollapseDisabled(RadzenSplitterEventArgs args)
        {
            args.Cancel = true;
            //console.Log($"Pane {args.PaneIndex} Collapse programmatically disabled");
        }

        void OnResizeDisabled(RadzenSplitterResizeEventArgs args)
        {
            args.Cancel = true;
            //console.Log($"Pane {args.PaneIndex} Resize (New size {args.NewSize}) programmatically disabled");
        }

        private async Task OnAfterRenderAsync(bool firstRender)
        {

            await ResizeCharts();
        }

        async Task OnClickMenuItem(MenuItemEventArgs args)
        {
            if (watchLists != null && watchLists.Any(x => x.Symbol == args.Text))
            {
                selectedWatchList = watchLists.First(x => x.Symbol == args.Text);
                await ReloadKlines();
                this.ShouldRender();
            }

        }

        async Task ClickCard(WatchListEntry watchListEntry)
        {
            if (watchLists != null)
            {
                selectedWatchList = watchListEntry;
                await ReloadKlines();
                this.ShouldRender();
            }

        }

        private string GetColorForBackgroundColor(WatchListEntry entry)
        {
            var baseStyle = "height: 100%;width: 100%; ";
            if (entry.Symbol == selectedWatchList.Symbol) { return $"{baseStyle}background-color:LightGrey"; }

            return $"{baseStyle}background-color:White";



        }

        private string GetColorForCheck(DomainModel.Candle kLine, CheckEnum checkName)
        {
            var check = 0;
            kLine.CheckValues.TryGetValue(checkName, out check);
            switch (check)
            {
                case 1: return "Green";
                case -1: return "Red";
                case -99: return "Black";
                default: return "LightGrey";
            }


        }

        private SeriesStroke GetColorForMacdHist(DomainModel.Candle candle)
        {
            var color = "#020afa";
            var histValue = candle.GetValue<Macd?>(IndicatorTypeEnum.MACD_12_26_9).MacdHistogram;
            if (histValue > 0) { color = "#020afa"; }
            if (histValue < 0) { color = "#f54242"; }
            return new SeriesStroke
            {
                Width = 1,
                DashSpace = 0,
                Color = color
            };
        }
        private string GetCheckName(CheckEnum check)
        {
            CheckDefinition checkDef;
            CheckDefinitions.Checks.TryGetValue(check, out checkDef);
            if (checkDef != null) { return checkDef.Name; }

            return "???";


        }


    }
}

