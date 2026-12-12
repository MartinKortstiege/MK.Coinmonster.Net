/// <summary>
/// Represents the main entry point and application class for the .NET MAUI client application.
/// This class initializes and runs the MAUI application, inheriting core functionality from <see cref="Microsoft.Maui.MauiApplication"/>.
/// </summary>
/// <remarks>
/// As an internal class, its primary role is to serve as the application's starting point,
/// orchestrating the lifecycle and initial setup of the MAUI application.
/// </remarks>
using Microsoft.Maui;
using Microsoft.Maui.Hosting;
using System;

namespace Mko.CryptoSeeker.Apps.MauiClient
{
    internal class Program : MauiApplication
    {
        /// <summary>
        /// Creates and configures the <see cref="MauiApp"/> instance for this application.
        /// This method is overridden from the base <see cref="Microsoft.Maui.MauiApplication"/> class
        /// and is a crucial part of the .NET MAUI application lifecycle, delegating to <see cref="MauiProgram.CreateMauiApp"/>.
        /// </summary>
        /// <returns>A fully configured <see cref="MauiApp"/> instance ready to be run.</returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

        /// <summary>
        /// The main entry point for the application.
        /// This static method initializes an instance of the <see cref="Program"/> class and starts the MAUI application.
        /// </summary>
        /// <param name="args">Command-line arguments passed to the application upon execution.</param>
        static void Main(string[] args)
        {
            var app = new Program();
            app.Run(args);
        }
    }
}

