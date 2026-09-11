using CryptoManager.Net.Charts;

namespace CoinMonsterMaui.Net
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();

            MainPage = new MainPage();
        }

        /// <summary>
        /// Window.Destroying fires as soon as the native window starts closing - earlier than Blazor gets
        /// around to disposing TradingChartPage. Flipping ChartHostLifecycle.IsShuttingDown here, rather than
        /// only relying on the component's own DisposeAsync, closes the gap during which a background
        /// timer's InvokeAsync(StateHasChanged) could still race the window teardown and throw the
        /// NullReferenceException reported live in Microsoft.Maui.Dispatching.DispatcherExtensions.
        /// DispatchAsync (uncatchable from application code - it happens inside the platform dispatcher's own
        /// queued callback).
        /// </summary>
        protected override Window CreateWindow(IActivationState? activationState)
        {
            var window = base.CreateWindow(activationState);
            window.Destroying += (_, _) => ChartHostLifecycle.IsShuttingDown = true;
            return window;
        }
    }
}
