using System.Runtime.CompilerServices;
using CryptoManager.Net.Charts.Abstractions;

// Moved to CryptoManager.Net.Charts.Abstractions in I1 (no Razor/Blazor there, so the indicator math no longer needs
// the chart library). Assemblies compiled against this one still find the type here.
[assembly: TypeForwardedTo(typeof(ChartCandle))]
