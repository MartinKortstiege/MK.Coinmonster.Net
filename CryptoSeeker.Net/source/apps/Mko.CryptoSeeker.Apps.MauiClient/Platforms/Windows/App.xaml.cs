using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Mko.CryptoSeeker.Apps.MauiClient.WinUI
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class,
    /// serving as the entry point for the WinUI application.
    /// </summary>
    public partial class App : MauiWinUIApplication
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="App"/> class.
        /// This is the primary entry point for authored application code and performs
        /// component initialization required for the application's startup.
        /// </summary>
        public App()
        {
            this.InitializeComponent();
        }

        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }

}

