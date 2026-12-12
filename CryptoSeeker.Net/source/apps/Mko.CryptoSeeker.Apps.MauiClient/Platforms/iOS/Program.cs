using ObjCRuntime;
using UIKit;

/// <summary>
/// Provides the main entry point for the application.
/// This class is responsible for initializing and running the user interface application.
/// </summary>
namespace Mko.CryptoSeeker.Apps.MauiClient
{
    public class Program
    {
        // This is the main entry point of the application.
        /// <summary>
        /// The main entry point for the application.
        /// This method is called when the application starts, and it initializes the iOS/Mac Catalyst application delegate.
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

