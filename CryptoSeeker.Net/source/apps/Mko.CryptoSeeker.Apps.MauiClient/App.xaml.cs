namespace Mko.CryptoSeeker.Apps.MauiClient
{
    /// <summary>
    /// The main application class for the CryptoSeeker MAUI client application.
    /// </summary>
    /// <remarks>
    /// This class inherits from <see cref="Microsoft.Maui.Controls.Application"/> and is responsible for initializing
    /// the application's components and setting the initial main page.
    /// </remarks>
    public partial class App : Application
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="App"/> class.
        /// </summary>
        /// <remarks>
        /// This constructor performs essential application setup, including loading the XAML components
        /// via <see cref="Microsoft.Maui.Controls.Application.InitializeComponent"/> and setting the application's
        /// primary display page to a new instance of <see cref="MainPage"/>.
        /// </remarks>
        public App()
        {
            InitializeComponent();

            MainPage = new MainPage();
        }
    }
}

