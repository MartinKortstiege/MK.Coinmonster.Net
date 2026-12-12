using Android.App;
using Android.Runtime;

namespace Mko.CryptoSeeker.Apps.MauiClient
{
/// <summary>
/// Represents the main application class for the Android platform, inheriting from <see cref="MauiApplication"/>.
/// This class serves as the entry point for the Android application lifecycle and is responsible for creating and
/// initializing the .NET MAUI application instance.
/// </summary>
[Application]
    public class MainApplication : MauiApplication
    {
    /// <summary>
    /// Initializes a new instance of the <see cref="MainApplication"/> class.
    /// This constructor is required for Android application lifecycles and forwards
    /// the native handle and ownership to the base <see cref="MauiApplication"/> class.
    /// </summary>
    /// <param name="handle">The pointer to the Android application's native handle.</param>
    /// <param name="ownership">A <see cref="JniHandleOwnership"/> enum value that specifies how the JNI handle is managed.</param>
        public MainApplication(IntPtr handle, JniHandleOwnership ownership)
            : base(handle, ownership)
        {
        }

    /// <summary>
    /// Creates and configures the .NET MAUI application instance.
    /// This method is an override from <see cref="MauiApplication"/> and is called by the framework
    /// to obtain the root MAUI application object.
    /// </summary>
    /// <returns>
    /// A configured instance of <see cref="MauiApp"/> that represents the application's root.
    /// The actual application creation logic is delegated to <see cref="MauiProgram.CreateMauiApp"/>.
    /// </returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}

