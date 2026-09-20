using Xunit;

namespace Mko.CryptoSeeker.PlaywrightTests.TradingView
{
	/// <summary>
	/// Ein Test, der nur auf Zuruf laeuft, weil er einen sichtbaren Browser und
	/// Handarbeit braucht. Ohne die gesetzte Umgebungsvariable meldet xunit ihn als
	/// uebersprungen - nicht als bestanden.
	/// </summary>
	public sealed class ManualFactAttribute : FactAttribute
	{
		public ManualFactAttribute(string environmentVariable, string howToRun)
		{
			if (Environment.GetEnvironmentVariable(environmentVariable) != "1")
			{
				Skip = $"Manueller Test. Start: {howToRun}";
			}
		}
	}

	/// <summary>
	/// Ein Test, der einen vorhandenen Protokollmitschnitt voraussetzt.
	/// </summary>
	public sealed class RequiresRecordingFactAttribute : FactAttribute
	{
		public RequiresRecordingFactAttribute()
		{
			if (!TradingViewWorkspace.HasRecording())
			{
				Skip = "Kein Protokollmitschnitt vorhanden. Erst den Recorder laufen lassen "
					+ "(TV_RECORD=1).";
			}
		}
	}

	/// <summary>
	/// Ein Test, der die aufgezeichneten TradingView-Zugangsdaten voraussetzt.
	/// </summary>
	public sealed class RequiresAuthFactAttribute : FactAttribute
	{
		public RequiresAuthFactAttribute()
		{
			if (!TradingViewWorkspace.HasAuth())
			{
				Skip = "Keine TradingView-Zugangsdaten vorhanden. Erst den Recorder laufen lassen "
					+ "(TV_RECORD=1) und dort anmelden.";
			}
		}
	}
}
