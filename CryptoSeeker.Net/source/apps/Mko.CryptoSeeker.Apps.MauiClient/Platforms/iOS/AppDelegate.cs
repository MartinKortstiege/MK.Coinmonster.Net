/// <summary>
/// The <see cref="AppDelegate"/> class serves as the entry point for the .NET MAUI application on iOS and macOS platforms.
/// It inherits from <see cref="MauiUIApplicationDelegate"/> and is responsible for creating the main application instance.
/// </summary>
/// <remarks>
/// This class is registered with the Objective-C runtime as "AppDelegate" and is essential for the application's lifecycle management.
/// </remarks>
using Foundation;

namespace Mko.CryptoSeeker.Apps.MauiClient
{
    public class AppDelegate : MauiUIApplicationDelegate
    {
        /// <summary>
        /// Creates and returns the primary <see cref="MauiApp"/> instance for the application.
        /// This method is invoked by the MAUI framework during application startup to initialize the app.
        /// </summary>
        /// <returns>
        /// An initialized <see cref="MauiApp"/> instance, which defines the application's structure,
        /// services, and UI components.
        /// </returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}

