using ApexCharts;
using Microsoft.AspNetCore.Components;
using Mko.CryptoSeeker.DomainModel;
using Radzen;
using Radzen.Blazor;
using Mko.CryptoSeeker.Extensions;
using Microsoft.JSInterop;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;


namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
/// <summary>
/// Represents a Blazor component page that displays live cryptocurrency chart data,
/// including candlestick charts, MACD, RSI, and custom annotations for trades and orders.
/// It allows users to select watchlists, symbols, and time spans to view historical and live market data.
/// </summary>
    public partial class ChartLiveBots
    {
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
        private RadzenAccordion accordion;

        private IEnumerable<Candle>? kLines;
        private IEnumerable<WatchListEntry>? watchLists;
        //private IEnumerable<string>? symbols;

        private ApexChartOptions<Candle> optionsRSI = new ApexChartOptions<Candle>();
        private ApexChartOptions<Candle> optionsCandle = new ApexChartOptions<Candle>();
        private ApexChartOptions<Candle> optionsMACD = new ApexChartOptions<Candle>();
        private ApexChartOptions<Candle> optionsCheck = new ApexChartOptions<Candle>();
        private YAxisLabels yAxisLabels = new YAxisLabels { MaxWidth = 50, MinWidth = 50 };
        private ApexPointSeries<Candle> checkSeries;

        private WatchListEntry selectedWatchList = null;
        private string selectedTimeSpan = "1h";
        private List<string> timeSpans = DropDownItems.TimeSpans;

        private bool sidebarExpanded = true;
        private int chartcandleHeight = 400;
        private int chartMacdHeight = 200;
        private int chartRsiHeight = 200;
        private int chartCheckHeight = 200;
        private int chartWidth = 0;
        private Model.Size windowSize = null;
        private bool showOnlyRunning = false;
        private string searchText;
        private bool showOnlyTop100 = false;
        private bool orderByChecks = false;
        private RadzenSidebar sidebarControl;
        private IEnumerable<WatchListEntry> watchListElements;
        private BackTestGridBot bt = null;
        private string selectedSymbol = "";
        private RadzenText ProfitPerDay;
        private Balance _lastBalance;
        private BalanceAsset _lastAsset;
        private decimal _currentPrice = 0;

        private ApexCharts.Tooltip ToolTipTemplateEmpty = new()
        {
            Custom = @"function({series, seriesIndex, dataPointIndex, w}) { var data = w.globals.initialSeries[seriesIndex].data[dataPointIndex];  return '<div><h3>' + data.x + '</h3></div>' }",
            Shared = true,
            FillSeriesColor = false,

        };
        //options.Tooltip = new ApexCharts.Tooltip { Custom = @"function({series, seriesIndex, dataPointIndex, w}) { var data = w.globals.initialSeries[seriesIndex].data[dataPointIndex];  return '<div>' + data.x + ': ' +  data.y + '</div>' }" };

        private ApexCharts.Tooltip ToolTipTemplateData = new() { Custom = @"function({series, seriesIndex, dataPointIndex, w}) { var data = w.globals.initialSeries[seriesIndex].data[dataPointIndex];  return '<div></div> ' }" };

    /// <summary>
    /// Gets or sets the search text used to filter symbols in the watchlist.
    /// The value is automatically converted to uppercase when set.
    /// </summary>
        public string SearchText
        {
            get { return searchText; }
            set { searchText = value?.ToUpper(); }
        }


    /// <summary>
    /// Handles the change event for the selected time span.
    /// This method triggers a reload of the K-lines (candlestick data) based on the new time span.
    /// </summary>
    /// <param name="selectedObject">The object representing the newly selected time span.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        private async Task TimeSpanChange(object selectedObject)
        {
            await ReloadKlines();

        }


    /// <summary>
    /// Handles the change event for the selected symbol.
    /// This method triggers a reload of the K-lines (candlestick data) based on the new symbol.
    /// </summary>
    /// <param name="selectedObject">The object representing the newly selected symbol.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        private async Task SymbolChange(object selectedObject)
        {
            await ReloadKlines();

        }

    /// <summary>
    /// Asynchronously reloads the K-lines (candlestick data) for the currently selected symbol and time span.
    /// This method also retrieves and processes trades and open orders to display on the chart,
    /// and initializes a backtesting object for grid bot analysis if a watchlist is selected.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        private async Task ReloadKlines()
        {
            var startTime = DateTime.Now.AddDays(-30);
            GridBotConfig botConfig = null;
            if (selectedWatchList != null && selectedSymbol != selectedWatchList.Symbol )
            {
                _lastAsset = _lastBalance.BalanceAssets.Where(x => x.PriceSymbol == selectedWatchList.Symbol).FirstOrDefault();
                if (_lastAsset != null && _lastAsset.TradeInfo != null) 
                {
                    startTime = _lastAsset.TradeInfo.FirstTradeTime;
                }
                var trades = (await SpotData.GetTradesAsync(selectedWatchList.Symbol, startTime, _lastAsset.Exchange)).Where(x => x.Symbol == selectedWatchList.Symbol );
                var openOrders = (await SpotData.GetOrdersAsync(selectedWatchList.Symbol, startTime, _lastAsset.Exchange)).Where(x => x.Status == OrderStatusEnum.Active && x.Symbol == selectedWatchList.Symbol ).OrderBy(x => x.Price).ToList();
                _currentPrice = (await SpotData.GetPriceAsync(selectedWatchList.Symbol, _lastAsset.Exchange));

                botConfig = new GridBotConfig
                {
                    High = openOrders.Any() ? (double)openOrders.Last().Price : 0,
                    Low = openOrders.Any() ? (double)openOrders.First().Price : 0,
                    GridLines = openOrders.Any() ? openOrders.Count() + 1 : 0,
                    StartDate = trades.Any() ? trades.Min(x => x.TradeTime): startTime,
                    EndDate = DateTime.Now,
                    Symbol = selectedWatchList.Symbol,

                };
                startTime = openOrders.Any() ? openOrders.Min(x => x.Timestamp) : trades.Any() ? trades.Min(x => x.TradeTime) : startTime;
                //selectedSymbol = selectedWatchList.Symbol;
                bt = new BackTestGridBot();
                bt.Orderlines = openOrders.Select(x => new OrderLine { Price = (double)x.Price,  }).ToArray();
                bt.Orders = openOrders.ToArray();
                bt.Trades = trades == null ? new Trade[1]: trades.Where(y => y.TradeTime >= startTime).ToArray();
                bt.Profit = (decimal)_lastAsset.Profit + (decimal)(_lastAsset.CurrentPrice - _lastAsset.AvgBuyPrice) * (decimal)_lastAsset.Total;
                //await BackTestService.Load(botConfig);
                //bt = (BackTestGridBot)await BackTestService.CalculateGridBot(botConfig);
                
                //startTime = trades.Any() ? trades.Min(x => x.TradeTime) : startTime;
            }

            if (botConfig == null )
            {
                startTime = new DateTime(startTime.Year, startTime.Month, startTime.Day);
            }
            else
            {
               var intervallMinutes = selectedTimeSpan.GetTimeSpanMinutes();
               startTime = botConfig.StartDate.AddMinutes(-intervallMinutes*5);
            }
            

            if (selectedWatchList == null) { return; }
            kLines = null;
            kLines = (await SymbolData.GetSymbolPriceAsync(selectedWatchList.Symbol, selectedTimeSpan.GetTimeSpan(), startTime))
               .Where(x => x.OpenTime >= startTime);
            if (kLines.Count() == 0) { return; }
            optionsMACD.Chart.Group = "MainCharts";

            RenderCandleChart();


            await ResizeCharts();
            this.ShouldRender();
        }



    /// <summary>
    /// Renders and configures the candlestick chart with annotations for average buy price, current price,
    /// grid bot order lines, and individual trades. It dynamically adjusts the Y-axis range
    /// to best fit the market data and trade/order annotations.
    /// </summary>
        private async void RenderCandleChart()
        {

            optionsCandle = new ApexChartOptions<Candle>();
            optionsCandle.Chart.Group = "MainCharts";
            optionsCandle.Annotations = null;
            optionsCandle.Annotations = new Annotations
            {
                Yaxis = new(),
                Xaxis = new(),
                Points = new(),
            };


            if (bt != null && kLines != null)
            {
                optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation((double)_lastAsset.AvgBuyPrice, $"BEP", "Orange", false ));
                optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation((double)_currentPrice, $"", "Blue", true));
                var d = 0.005;
                var maxKline = (double)kLines.Max(x => x.HighPrice);
                var minKLine = (double)kLines.Min(x => x.LowPrice);
                var maxOrder = bt.Orderlines.Length == 0? maxKline:(double)bt.Orderlines.Max(x => x.Price);
                var minOrder = bt.Orderlines.Length == 0 ? minKLine : (double)bt.Orderlines.Min(x => x.Price);
                var orderDelta = bt.Orderlines.Length == 0 ? 0 : (maxOrder - minOrder) / (bt.Orderlines.Length-1);
                var max = Math.Max(maxKline, maxOrder) + orderDelta ;
                var min = Math.Min(minKLine, minOrder) - orderDelta;

                for (int i = 0; i < bt.Orders.Length; i++)
                {
                    var color = "Green";

                    switch (bt.Orders[i].Side)
                    {   
                        case OrderSideEnum.Buy:
                            color = "Green";
                            break;
                        case OrderSideEnum.Sell:
                            color = "Red";
                            break;
                        default:
                            color = "Lightgrey";
                            break;
                    }

                    optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation((double)bt.Orders[i].Price, $"", color, !(i == 0 || i == bt.Orderlines.Length - 1)));
                }

                for (int i = 0; i < bt.Trades.Length; i++)
                {
                    optionsCandle.Annotations.Points.Add(CreatePointAnnotation(bt.Trades[i]));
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

        }

    /// <summary>
    /// Creates an ApexCharts point annotation for a given trade.
    /// The annotation indicates the trade time and price with a marker colored based on trade direction (buy/sell).
    /// </summary>
    /// <param name="trade">The <see cref="DomainModel.Trade"/> object to create an annotation for.</param>
    /// <returns>An <see cref="AnnotationsPoint"/> object configured for the trade.</returns>
        private AnnotationsPoint CreatePointAnnotation(DomainModel.Trade trade)
        {
            return new AnnotationsPoint
            {
                //Label = new Label
                //{
                //    Text = "",//$"{trade.TradeTime}",
                //    Style = new Style { Color = trade.IsBuyer ? "#12c444" : "#c41e12" }
                //},
                Marker = new AnnotationMarker { StrokeColor = trade.IsBuyer ? "#12c444" : "#c41e12", FillColor = "Transparent", Size = 5 },
                X = (long)(trade.TradeTime - new DateTime(1970, 1, 1)).TotalMilliseconds,
                Y = (double)trade.Price,
                Id = trade.Id,

            };
        }

    /// <summary>
    /// Creates an ApexCharts X-axis annotation at a specific date and with a given text label.
    /// </summary>
    /// <param name="date">The <see cref="DateTime"/> at which the annotation should be placed on the X-axis.</param>
    /// <param name="text">The text to display as the annotation label.</param>
    /// <returns>An <see cref="AnnotationsXAxis"/> object configured for the specified date and text.</returns>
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

    /// <summary>
    /// Handles annotation events triggered by the ApexCharts component.
    /// This method can be used for debugging or logging annotation interactions.
    /// </summary>
    /// <param name="e">The <see cref="AnnotationEvent{DomainModel.Trade}"/> containing details about the triggered event.</param>
        private void AnnotationEvent(AnnotationEvent<DomainModel.Trade> e)
        {
            var message = $"{e.EventType} {e.Target}: '{e.Annotation?.Label?.Text}' [{e.AnnotationId}]";
        }

    /// <summary>
    /// Creates an ApexCharts Y-axis annotation at a specified Y-value with a given text, color, and label visibility.
    /// </summary>
    /// <param name="Yvalue">The Y-axis value where the annotation line should be drawn.</param>
    /// <param name="text">The descriptive text for the annotation label.</param>
    /// <param name="color">The color of the annotation line and label background.</param>
    /// <param name="hideLabel">A boolean indicating whether the label text should be hidden (true) or visible (false).</param>
    /// <returns>An <see cref="AnnotationsYAxis"/> object configured for the specified parameters.</returns>
        private static AnnotationsYAxis CreateYAxisAnnotation(double Yvalue, string text, string color, bool hideLabel = false)
        {
            var annotation = new AnnotationsYAxis
            {
                Label = new Label
                {
                    Text = hideLabel ? "" : $"{text} {Yvalue.ToString("0.0000")}",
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
    /// Lifecycle method that is called when the component is initialized.
    /// It loads the latest balance, filters watchlists based on existing assets,
    /// and triggers the initial loading of K-lines for the selected symbol.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        protected override async Task OnInitializedAsync()
        {
            var rm = new RepostitoryMessage<IEnumerable<DomainModel.Balance>> { ActionType = ActionTypeEnum.Load, DataType = DataTypeEnum.Balance, Params = new Dictionary<string, object> { { "Categorie", "Balance" } } };
            _lastBalance = (await Repository.Execute(rm)).ToList().Last();
            var assetSymbols = _lastBalance.BalanceAssets.Where(x => x.Symbol != "USDT").Select(x => x.PriceSymbol ).ToList();

            watchListElements = (await WatchList.LoadWatchlistAsync()).Where(x => assetSymbols.Contains(x.Symbol));
            ReloadWatchList();

            selectedWatchList = watchLists.Where(x => x.Symbol == "USDT").FirstOrDefault(watchLists.First());

            await ReloadKlines();
        }

    /// <summary>
    /// Placeholder method for handling item selection events.
    /// </summary>
    /// <returns>An <see cref="EventCallback{TValue}"/> for integer values.</returns>
    /// <exception cref="NotImplementedException">Always throws a <see cref="NotImplementedException"/> as this method is not yet implemented.</exception>
        private EventCallback<int> ItemSelected()
        {
            throw new NotImplementedException();
        }

    /// <summary>
    /// Reloads and filters the watchlist elements based on current display settings
    /// such as "show only top 100" and "order by checks".
    /// </summary>
        private void ReloadWatchList()
        {
            watchLists = null;

            if (watchListElements.Any() && showOnlyTop100 & orderByChecks)
            {
                watchLists = watchListElements.Where(x => x.Rank <= 100).OrderByDescending(x => x.CheckValue);
            }
            else
            {
                watchLists = watchListElements.OrderBy(x => x.Rank);
            }

            watchLists = watchListElements.Where(x => !x.Symbol.Contains("CURRENYPRICEIN")).OrderByDescending(x => x.CheckValue);

        }

    /// <summary>
    /// Handles the collapse event of a RadzenSplitter pane.
    /// </summary>
    /// <param name="args">The <see cref="RadzenSplitterEventArgs"/> containing information about the collapsed pane.</param>
        void OnCollapse(RadzenSplitterEventArgs args)
        {
            //console.Log($"Pane {args.PaneIndex} Collapse");
        }

    /// <summary>
    /// Handles the expand event of a RadzenSplitter pane.
    /// </summary>
    /// <param name="args">The <see cref="RadzenSplitterEventArgs"/> containing information about the expanded pane.</param>
        void OnExpand(RadzenSplitterEventArgs args)
        {
            //console.Log($"Pane {args.PaneIndex} Expand");
        }

    /// <summary>
    /// Handles the resize event of a RadzenSplitter pane.
    /// This method triggers a chart resize operation to adapt to the new pane dimensions.
    /// </summary>
    /// <param name="args">The <see cref="RadzenSplitterResizeEventArgs"/> containing information about the resize operation.</param>
        async void OnResize(RadzenSplitterResizeEventArgs args)
        {
            await ResizeCharts();


        }

    /// <summary>
    /// Asynchronously resizes the charts displayed on the page to fit their parent container dimensions.
    /// This method queries the bounding rectangle of the chart panes and updates the chart dimensions accordingly.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        private async Task ResizeCharts()
        {
            try
            {
                var rectCandle = await jsRuntime.InvokeAsync<Model.ElementBoundingRectangle>("window.getRectangle", paneCandle.UniqueID);
                if (rectCandle != null && chartCandle != null)
                {
                    chartWidth = (int)rectCandle.Width;
                    chartcandleHeight = (int)rectCandle.Height;
                    chartCandle.UpdateOptionsAsync(false, false, true);
                }




            }
            catch (Exception)
            {

                // throw;
            }


        }

    /// <summary>
    /// Handles the collapse event for a RadzenSplitter pane where collapsing is programmatically disabled.
    /// </summary>
    /// <param name="args">The <see cref="RadzenSplitterEventArgs"/> containing information about the collapse attempt.
    /// The <see cref="RadzenSplitterEventArgs.Cancel"/> property is set to true to prevent collapsing.</param>
        void OnCollapseDisabled(RadzenSplitterEventArgs args)
        {
            args.Cancel = true;
            //console.Log($"Pane {args.PaneIndex} Collapse programmatically disabled");
        }

    /// <summary>
    /// Handles the resize event for a RadzenSplitter pane where resizing is programmatically disabled.
    /// </summary>
    /// <param name="args">The <see cref="RadzenSplitterResizeEventArgs"/> containing information about the resize attempt.
    /// The <see cref="RadzenSplitterResizeEventArgs.Cancel"/> property is set to true to prevent resizing.</param>
        void OnResizeDisabled(RadzenSplitterResizeEventArgs args)
        {
            args.Cancel = true;
            //console.Log($"Pane {args.PaneIndex} Resize (New size {args.NewSize}) programmatically disabled");
        }

    /// <summary>
    /// Lifecycle method that is called after the component has rendered.
    /// It triggers a chart resize operation to ensure charts are rendered correctly after initial load or updates.
    /// </summary>
    /// <param name="firstRender">A boolean indicating whether this is the first time the component has rendered.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        private async Task OnAfterRenderAsync(bool firstRender)
        {

            await ResizeCharts();
        }

    /// <summary>
    /// Handles click events on menu items, specifically for selecting a watchlist symbol.
    /// If a valid symbol is selected, it updates the selected watchlist and reloads the K-lines.
    /// </summary>
    /// <param name="args">The <see cref="MenuItemEventArgs"/> containing information about the clicked menu item.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        async Task OnClickMenuItem(MenuItemEventArgs args)
        {
            if (watchLists != null && watchLists.Any(x => x.Symbol == args.Text))
            {
                selectedWatchList = watchLists.First(x => x.Symbol == args.Text);
                await ReloadKlines();
                this.ShouldRender();
            }

        }



    /// <summary>
    /// Determines the color representation for a given trade based on whether it was a buyer or seller initiated trade.
    /// </summary>
    /// <param name="trade">The <see cref="DomainModel.Trade"/> object to evaluate.</param>
    /// <returns>A string representing the color ("Green" for buyer, "Red" for seller).</returns>
        private string GetColorForTrade(DomainModel.Trade trade)
        {
            if (trade.IsBuyer) return "Green";
            return "Red";
        }

       


    }


}

