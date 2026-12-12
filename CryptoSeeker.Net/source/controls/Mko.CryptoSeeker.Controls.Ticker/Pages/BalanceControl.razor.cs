using ApexCharts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Radzen;
using Radzen.Blazor;
using System.Collections.Concurrent;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
/// <summary>
/// Represents a Blazor component that displays a user's cryptocurrency balance assets and provides
/// functionality to view historical balance data and navigate to asset-specific charts.
/// This control fetches balance information and current prices for assets.
/// </summary>
    public partial class BalanceControl
    {
        /// <summary>
        /// Gets or sets the <see cref="NavigationManager"/> instance, used for programmatic navigation within the Blazor application.
        /// </summary>
        [Inject]
        protected NavigationManager NavigationManager { get; set; }

        private SideBarControl sideBar;
        private List<DomainModel.BalanceAsset> balanceAssets = null;
        private List<DomainModel.Balance> balances = null;
        private ApexChart<Balance> balanceChart;
        private ApexPointSeries<Balance> balanceSeries;
        private RadzenBody body;
        private int bodyWidth = 500;
        private RadzenDataGrid<DomainModel.BalanceAsset> gridBalanceAssets;
        private ConcurrentDictionary<string, double> _prices = new ConcurrentDictionary<string, double>();

        /// <summary>
        /// Initializes the component asynchronously by fetching balance data and current prices for assets.
        /// It also attempts to determine the width of the main body element for layout purposes.
        /// </summary>
        /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        protected override async Task OnInitializedAsync()
        {
            //balanceAssets = (await SpotData.GetBalancecAsync()).BalanceAssets;

            balances = (List<DomainModel.Balance>)(await SpotData.GetBalancecsAsync());
            balanceAssets = balances.First(x => x.Timestamp == balances.Max(x => x.Timestamp)).BalanceAssets.ToList();


            var tasks = new List<Task<List<IMiniTick>>>();
            foreach (var asset in balanceAssets)
            {
                if (asset.Symbol == "USDT") { continue; }
                var currentPrice = (double)await SpotData.GetPriceAsync(asset.Symbol + "USDT", asset.Exchange);
                asset.CurrentPrice = currentPrice;
                _prices[$"{asset.Exchange}-{asset.Symbol}"] = currentPrice;
               //tasks.Add(SpotData.SubscribeTickerUpdates(asset.Symbol + "USDT", data => UpdateData(asset.Exchange, asset.Symbol, (double)data.LastPrice), asset.Exchange));
            }
           
            //var results = await Task.WhenAll(tasks);

            var rectCandle = await JSRuntime.InvokeAsync<Model.ElementBoundingRectangle>("window.getRectangle", body.UniqueID);
            if (rectCandle != null)
            {
                bodyWidth = (int)rectCandle.Width;
            }


            if (balanceAssets == null)
            {
            }

        }

        //private void UpdateData(ExchangeEnum exchange, string symbol, double price)
        //{
        //    _prices[$"{exchange}-{symbol}"] = price;
        //    //balanceAssets.First(x => x.Symbol == symbol && x.Exchange == exchange).CurrentPrice = 
        //    InvokeAsync(StateHasChanged);
        //}


        /// <summary>
        /// Determines a CSS font color based on the provided numeric value.
        /// Returns "green" for positive values and "red" for zero or negative values.
        /// </summary>
        /// <param name="value">The numeric value to evaluate for color determination.</param>
        /// <returns>A CSS style string, e.g., "color: green" or "color: red".</returns>
        public string GetFontColor(double value)
        {
            var color = value > 0 ? "green" : "red";
            return $"color: {color}";
        }

        /// <summary>
        /// Handles the event when a row in the Radzen DataGrid is clicked, navigating the user to a chart page
        /// for the selected balance asset's price symbol.
        /// </summary>
        /// <param name="args">The <see cref="MouseEventArgs"/> containing data about the mouse click event,
        /// expected to be a <see cref="DataGridRowMouseEventArgs{TItem}"/> where TItem is <see cref="DomainModel.BalanceAsset"/>.</param>
        /// <returns>A <see cref="Task"/> representing the asynchronous navigation operation.</returns>
        protected async Task OpenChart(MouseEventArgs args)
        {
          var argsentry = args as DataGridRowMouseEventArgs<DomainModel.BalanceAsset>; 
           NavigationManager.NavigateTo($"/chart/{argsentry.Data.PriceSymbol}");
        }

    }
}

