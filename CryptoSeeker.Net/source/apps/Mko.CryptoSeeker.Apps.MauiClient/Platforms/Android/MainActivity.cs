using Android.App;
using Android.Content.PM;
using Android.OS;

namespace Mko.CryptoSeeker.Apps.MauiClient
{
    /// <summary>
    /// Represents the main activity for the MAUI client application.
    /// </summary>
    /// <remarks>
    /// This class serves as the primary entry point for the application on the Android platform.
    /// It inherits from <see cref="MauiAppCompatActivity"/> to integrate with the .NET MAUI framework,
    /// enabling cross-platform UI development. The <c>Activity</c> attribute configures its behavior
    /// within the Android operating system, setting the application's theme, designating it as the main launcher,
    /// and defining how it handles various configuration changes such as screen size, orientation, UI mode,
    /// and density to ensure a responsive user experience.
    /// </remarks>
    [Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    public class MainActivity : MauiAppCompatActivity
    {
    }
}

