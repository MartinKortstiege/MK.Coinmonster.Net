/// <summary>
/// Represents the application delegate for the MAUI application on iOS/macOS.
/// This class is responsible for the application's lifecycle and initialization.
/// </summary>
/// <remarks>
/// This class is decorated with <see cref="Foundation.RegisterAttribute"/> to register it
/// with the Objective-C runtime under the name "AppDelegate", which is essential for
/// iOS and macOS application bootstrapping.
/// </remarks>
using Foundation;

namespace Mko.CryptoSeeker.Apps.MauiClient
{
    public class AppDelegate : MauiUIApplicationDelegate
    {
        /// <summary>
        /// Creates and returns the MAUI application instance.
        /// This method is overridden to provide the main application entry point.
        /// </summary>
        /// <returns>
        /// A new instance of <see cref="MauiApp"/> that represents the application.
        /// </returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}

