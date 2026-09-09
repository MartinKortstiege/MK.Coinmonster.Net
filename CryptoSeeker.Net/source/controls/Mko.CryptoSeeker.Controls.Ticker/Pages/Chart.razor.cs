using ApexCharts;
using Microsoft.AspNetCore.Components;
using Mko.CryptoSeeker.DomainModel;
using Radzen;
using Radzen.Blazor;
using Mko.CryptoSeeker.Extensions;
using Microsoft.JSInterop;
using static Mko.CryptoSeeker.DomainModel.GridBotConfig;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Indicators;


/// <summary>
/// A Blazor component responsible for displaying financial charts (Candlestick, MACD, RSI) for selected symbols,
/// including integrations with a watchlist and grid bot configurations. It allows users to select
/// different time spans and symbols to view historical price data and related indicators.
/// </summary>
namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
    public partial class Chart
    {
        /// <summary>
        /// Gets or sets the financial symbol for which the chart data should be displayed.
        /// This property is typically set from a parent component or route parameter.
        /// </summary>
        [Parameter]
        public string Symbol { get; set; }

        private ApexChart<Candle> chartCandle;
        private ApexChart<Candle> chartMacd;
        private ApexChart<Candle> chartRsi;
        private ApexChart<Candle> chartCheck;
        private RadzenSplitterPane paneCandle;
        private RadzenSplitterPane paneMacd;
        private RadzenSplitterPane paneRsi;
        private RadzenSplitterPane paneCheck;
        private RadzenBody componentBody;
        private ElementReference gridDiv;

        private IEnumerable<Candle> kLines = [];
        private IEnumerable<WatchListEntry>? watchLists;
        //private IEnumerable<string>? symbols;

        private ApexChartOptions<Candle> optionsRSI = new ApexChartOptions<Candle>();
        private ApexChartOptions<Candle> optionsCandle = new ApexChartOptions<Candle>();
        private ApexChartOptions<Candle> optionsMACD = new ApexChartOptions<Candle>();
        private ApexChartOptions<Candle> optionsCheck = new ApexChartOptions<Candle>();
        private YAxisLabels yAxisLabels = new YAxisLabels { MaxWidth = 50, MinWidth = 50 };
        private ApexPointSeries<Candle> checkSeries;

        private WatchListEntry selectedWatchList = null;
        private string selectedTimeSpan = "4h";
        private List<string> timeSpans = DropDownItems.TimeSpans;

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

        /// <summary>
        /// Initializes a new instance of the <see cref="Chart"/> class.
        /// </summary>
        public Chart()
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
        /// Gets or sets the search text used for filtering watch list entries.
        /// The setter automatically converts the input to uppercase.
        /// </summary>
        /// <value>The current search string, converted to uppercase.</value>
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
            //if (kLines.Count() == 0) { return; }
           
            RenderRSIChart();
            RenderCandleChart();
            RenderMacdChart();
            RenderCheckChart();
            await InvokeAsync(StateHasChanged);
        }

        private void RenderCheckChart()
        {
            optionsCheck.Chart.Group = "MainCharts";
            if (chartCheck != null && optionsCheck != null)
            {
                optionsCheck.Yaxis = new List<YAxis>();
                optionsCheck.Yaxis.Add(new YAxis
                {

                    SeriesName = "Check",
                    DecimalsInFloat = 0,
                    Labels = new YAxisLabels { Show = false, MinWidth = yAxisLabels.MinWidth, MaxWidth = yAxisLabels.MaxWidth }

                });
            }
            optionsCheck.Tooltip = ToolTipTemplateEmpty;
            optionsCheck.Chart.Toolbar = new Toolbar { Show = false };
        }
        private void RenderMacdChart()
        {
            optionsMACD.Chart.Group = "MainCharts";
            optionsMACD.Yaxis = new List<YAxis>();
            optionsMACD.Yaxis.Add(new YAxis
            {

                //    SeriesName = "MACD",
                DecimalsInFloat = 5,
                Labels = yAxisLabels
            });
            optionsMACD.Chart.Toolbar = new Toolbar { Show = false };

        }
        private void RenderRSIChart()
        {
           optionsRSI.Chart.Group = "MainCharts";

            optionsRSI.Annotations = new Annotations
            {
                Yaxis = new List<AnnotationsYAxis> { new AnnotationsYAxis
                        {
                            Y = 70,
                           // BorderWidth = 3,
                            BorderColor = "blue",
                        },
                        new AnnotationsYAxis
                        {
                            Y = 50,
                           // BorderWidth = 3,
                            BorderColor = "blue",
                        },
                        new AnnotationsYAxis
                        {
                            Y = 30,
                           // BorderWidth = 3,
                            BorderColor = "blue",
                        }
                   }
            };
            optionsRSI.Yaxis = new List<YAxis>();
            optionsRSI.Yaxis.Add(new YAxis
            {
                SeriesName = "RSI",
                DecimalsInFloat = 2,
                Min = 0,
                Max = 100,
                Labels = yAxisLabels
            });
            optionsRSI.Tooltip = ToolTipTemplateData;
            optionsRSI.Chart.Toolbar = new Toolbar { Show = false };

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

                optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation(selectedWatchList.GridBotConfig.Low, "Low", "green"));
                optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation(selectedWatchList.GridBotConfig.High, "High", "green"));
                if (selectedWatchList.GridBotConfig.BepPrice != null)
                {
                    optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation(selectedWatchList.GridBotConfig.BepPrice, "Bep", "orange"));
                }

                if (selectedWatchList.GridBotConfig?.StartDate != null)
                {
                    optionsCandle.Annotations.Xaxis.Add(CreateXAxisAnnotation(selectedWatchList.GridBotConfig.StartDate, "Start Bot"));
                }

                if (selectedWatchList.GridBotConfig?.EndDate != null)
                {
                    optionsCandle.Annotations.Xaxis.Add(CreateXAxisAnnotation(selectedWatchList.GridBotConfig.EndDate, "End Bot"));
                }
                max = max < selectedWatchList.GridBotConfig.High ? selectedWatchList.GridBotConfig.High : max;
                min = min > selectedWatchList.GridBotConfig.Low ? selectedWatchList.GridBotConfig.Low : min;

                if (selectedWatchList.GridBotConfig.EndDate != null)
                {
                    optionsCandle.Annotations.Xaxis.Add(CreateXAxisAnnotation(selectedWatchList.GridBotConfig.EndDate, "End Bot"));
                    if (selectedWatchList.GridBotConfig.BepPrice != 0 && selectedWatchList.GridBotConfig.CloseType == BotCloseTypeEnum.LimitOrder)
                    {
                        optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation(selectedWatchList.GridBotConfig.BepPrice, "Limit Sell ", "red"));
                    }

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
        /// Performs initialization logic for the component. This method is called once when the component is initialized,
        /// before the first render. It loads the watchlist and initial K-line data for the selected symbol.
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
                .Where(x => !x.Symbol.Contains("CURRENYPRICEIN")).OrderByDescending(x => x.CheckValue);

            ReloadWatchList();

            selectedWatchList = watchLists.Where(x => x.Symbol == Symbol).FirstOrDefault(watchLists.First());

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
            if (paneCandle == null || paneMacd == null || paneRsi == null || paneCheck == null)
            {
                return;
            }

            try
            {
                var rectCandle = await jsRuntime.InvokeAsync<Model.ElementBoundingRectangle>("window.getRectangle", paneCandle.UniqueID);
                if (rectCandle != null)
                {
                    chartWidth = (int)rectCandle.Width;
                    chartcandleHeight = (int)rectCandle.Height;
                    if (chartCandle != null)
                    {
                        await chartCandle.UpdateOptionsAsync(false, false, true);
                    }
                }

                var rectMacd = await jsRuntime.InvokeAsync<Model.ElementBoundingRectangle>("window.getRectangle", paneMacd.UniqueID);
                if (rectMacd != null)
                {
                    chartMacdHeight = (int)rectMacd.Height;
                    if (chartMacd != null)
                    {
                        await chartMacd.UpdateOptionsAsync(false, false, true);
                    }
                }

                var rectRsi = await jsRuntime.InvokeAsync<Model.ElementBoundingRectangle>("window.getRectangle", paneRsi.UniqueID);
                if (rectRsi != null)
                {
                    chartRsiHeight = (int)rectRsi.Height;
                    if (chartRsi != null)
                    {
                        await chartRsi.UpdateOptionsAsync(false, false, true);
                    }

                }
                var rectCheck = await jsRuntime.InvokeAsync<Model.ElementBoundingRectangle>("window.getRectangle", paneCheck.UniqueID);
                if (rectCheck != null)
                {
                    chartCheckHeight = (int)rectCheck.Height;

                    if (chartCheck != null)
                    {
                        chartCheckHeight = (int)rectCheck.Height;
                    }

                }
            }
            catch (Exception)
            {
                // ignored intentionally to prevent UI resize jitter from interrupting rendering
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

        protected override async Task OnAfterRenderAsync(bool firstRender)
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

