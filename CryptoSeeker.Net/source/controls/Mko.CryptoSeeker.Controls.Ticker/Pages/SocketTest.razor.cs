using CryptoExchange.Net.Objects.Sockets;
using CryptoExchange.Net.Objects;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using System.Collections.Concurrent;
using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
/// <summary>
/// Represents a component or page for demonstrating real-time cryptocurrency ticker updates from multiple exchanges.
/// This component subscribes to various exchange APIs to fetch and display the latest price for a specific trading pair.
/// </summary>
    public partial class SocketTest
    {
        private ConcurrentDictionary<string, decimal> _prices = new ConcurrentDictionary<string, decimal>();
        private UpdateSubscription[] _subs = Array.Empty<UpdateSubscription>();

    /// <summary>
    /// Initializes the component asynchronously by subscribing to ticker updates from various cryptocurrency exchanges.
    /// This method is typically invoked as part of a Blazor component's lifecycle.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        protected override async Task OnInitializedAsync()
        {
            var tasks = new Task<List<IMiniTick>>[]
            {
                SpotData.SubscribeTickerUpdates("BTCUSDT", data => UpdateData("Binance", data.LastPrice), ExchangeEnum.Binance),
                SpotData.SubscribeTickerUpdates("BTCUSDT", data => UpdateData("Bitget", data.LastPrice), ExchangeEnum.Bitget),
                SpotData.SubscribeTickerUpdates("BTCUSDT", data => UpdateData("Bybit", data.LastPrice), ExchangeEnum.Bybit),
                SpotData.SubscribeTickerUpdates("BTCUSDT", data => UpdateData("OKX", data.LastPrice), ExchangeEnum.OKX)
            };

            var results = await Task.WhenAll(tasks);
            //_subs = results.SelectMany(x => x).ToArray();
        }

        private void UpdateData(string exchange, decimal price)
        {
            _prices[exchange] = price;
            InvokeAsync(StateHasChanged);
        }

    /// <summary>
    /// Releases the unmanaged resources used by the <see cref="SocketTest"/> component.
    /// This method closes all active ticker update subscriptions to prevent resource leaks.
    /// </summary>
        public void Dispose()
        {
            foreach (var sub in _subs)
                _ = sub.CloseAsync();
        }
    }

      


    
}

