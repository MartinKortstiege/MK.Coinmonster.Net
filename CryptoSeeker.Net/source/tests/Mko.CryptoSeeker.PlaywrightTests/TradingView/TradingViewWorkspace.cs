using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mko.CryptoSeeker.PlaywrightTests.TradingView
{
	/// <summary>
	/// Die Zugangsdaten einer aufgezeichneten TradingView-Sitzung.
	/// </summary>
	/// <remarks>
	/// Diese Datei liegt bewusst NICHT im Repository, sondern unter
	/// %LOCALAPPDATA%\CryptoSeeker. Das Auth-Token ist ein vollwertiger
	/// Kontozugang und gehoert weder ins Git noch in die Testartefakte.
	/// </remarks>
	public sealed class TradingViewAuth
	{
		/// <summary>Das Token aus dem set_auth_token-Frame.</summary>
		[JsonPropertyName("authToken")]
		public string? AuthToken { get; set; }

		/// <summary>Die Cookies, die die Pine-Facade fuer invite-only Skripte verlangt.</summary>
		[JsonPropertyName("cookies")]
		public Dictionary<string, string> Cookies { get; set; } = new();

		/// <summary>Wann die Sitzung aufgezeichnet wurde - Sessions laufen ab.</summary>
		[JsonPropertyName("capturedUtc")]
		public DateTime CapturedUtc { get; set; }

		/// <summary>Der Cookie-Header fuer HTTP-Aufrufe gegen TradingView.</summary>
		public string ToCookieHeader() =>
			string.Join("; ", Cookies.Select(c => $"{c.Key}={c.Value}"));
	}

	/// <summary>
	/// Legt fest, wo Mitschnitte und Zugangsdaten liegen.
	/// Mitschnitte sind harmlos und landen im Repo-Artefaktordner; Zugangsdaten
	/// landen ausserhalb des Repos.
	/// </summary>
	public static class TradingViewWorkspace
	{
		private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

		/// <summary>
		/// Verzeichnis fuer die Protokollmitschnitte: &lt;repo&gt;/artifacts/tv-protocol.
		/// </summary>
		public static string RecordingDirectory
		{
			get
			{
				var directory = RecordingDirectoryPath;
				Directory.CreateDirectory(directory);
				return directory;
			}
		}

		/// <summary>
		/// Das Chromium-Profil, in dem die TradingView-Anmeldung bestehen bleibt.
		/// Einmal anmelden, danach startet der Recorder bereits eingeloggt.
		/// </summary>
		public static string BrowserProfileDirectory
		{
			get
			{
				var directory = Path.Combine(LocalAppDataDirectory, "tv-playwright-profile");
				Directory.CreateDirectory(directory);
				return directory;
			}
		}

		/// <summary>Pfad der Zugangsdaten - ausserhalb des Repositories.</summary>
		public static string AuthFilePath => Path.Combine(LocalAppDataDirectory, "tradingview-auth.json");

		/// <summary>
		/// Ob bereits Zugangsdaten aufgezeichnet wurden. Legt - anders als
		/// <see cref="AuthFilePath"/> - nichts an und ist daher fuer die
		/// Testerkennung geeignet.
		/// </summary>
		public static bool HasAuth() =>
			File.Exists(Path.Combine(LocalAppDataDirectoryPath, "tradingview-auth.json"));

		/// <summary>
		/// Ob mindestens ein Protokollmitschnitt vorliegt. Legt nichts an.
		/// </summary>
		public static bool HasRecording()
		{
			var directory = RecordingDirectoryPath;
			return Directory.Exists(directory)
				&& Directory.EnumerateFiles(directory, "session-*.jsonl").Any();
		}

		private static string RecordingDirectoryPath =>
			Path.Combine(FindRepositoryRoot(), "artifacts", "tv-protocol");

		private static string LocalAppDataDirectoryPath => Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"CryptoSeeker");

		private static string LocalAppDataDirectory
		{
			get
			{
				var directory = LocalAppDataDirectoryPath;
				Directory.CreateDirectory(directory);
				return directory;
			}
		}

		public static void SaveAuth(TradingViewAuth auth)
		{
			auth.CapturedUtc = DateTime.UtcNow;
			File.WriteAllText(AuthFilePath, JsonSerializer.Serialize(auth, JsonOptions));
		}

		public static TradingViewAuth? LoadAuth()
		{
			if (!File.Exists(AuthFilePath))
			{
				return null;
			}

			return JsonSerializer.Deserialize<TradingViewAuth>(File.ReadAllText(AuthFilePath));
		}

		/// <summary>
		/// Sucht vom Testverzeichnis aufwaerts nach der Projektmappe. Faellt auf das
		/// aktuelle Verzeichnis zurueck, falls die Struktur einmal anders aussieht.
		/// </summary>
		private static string FindRepositoryRoot()
		{
			var directory = new DirectoryInfo(AppContext.BaseDirectory);
			while (directory is not null)
			{
				if (directory.GetFiles("Mko.CryptoSeeker.sln").Length > 0)
				{
					return directory.FullName;
				}

				directory = directory.Parent;
			}

			return Directory.GetCurrentDirectory();
		}
	}
}
