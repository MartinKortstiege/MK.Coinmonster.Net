using ObjCRuntime;
using UIKit;

namespace Mko.CryptoSeeker.Apps.MauiClient
{
    /// <summary>
    /// Represents the main entry point class for the Mko.CryptoSeeker.Apps.MauiClient application.
    /// This class contains the static Main method which initializes and runs the application.
    /// </summary>
    public class Program
    {
        // This is the main entry point of the application.
        /// <summary>
        /// The main entry point of the application.
        /// This method is responsible for initializing the UIKit application and starting the application delegate,
        /// typically an instance of <see cref="AppDelegate"/>.
        /// </summary>
        /// <param name="args">Command-line arguments passed to the application.</param>
        static void Main(string[] args)
        {
            // if you want to use a different Application Delegate class from "AppDelegate"
            // you can specify it here.
            UIApplication.Main(args, null, typeof(AppDelegate));
        }
    }
}
