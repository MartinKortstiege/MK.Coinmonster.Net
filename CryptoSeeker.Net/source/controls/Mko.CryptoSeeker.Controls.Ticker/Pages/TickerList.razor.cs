using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;

namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
    /// <summary>
    /// Represents a page or component responsible for displaying a list of tickers or cryptocurrency candle data.
    /// This partial class handles the initialization and retrieval of financial instrument data for display.
    /// </summary>
    public partial class TickerList
    {
        private IEnumerable<Candle>? kLines;

        /// <summary>
        /// Asynchronously initializes the component when it is first rendered.
        /// This method fetches candlestick data for a specific symbol (e.g., BTCUSDT)
        /// and assigns it to the internal <see cref="kLines"/> collection.
        /// </summary>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation.</returns>
        protected override async Task OnInitializedAsync()
        {
                     
            kLines = await SymbolData.GetSymbolPriceAsync("BTCUSDT", new TimeSpan(0,4,0,0));
        }

        
    }
}

