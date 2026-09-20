using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace Mko.CryptoSeeker.PlaywrightTests.TradingView
{
	/// <summary>
	/// Phase 1 des TradingView-POC: schneidet den WebSocket-Verkehr des echten
	/// TradingView-Charts mit, um fuer jeden Zielindikator pineId, pineVersion,
	/// saemtliche Eingaben und die Art der Ausgabe zu ermitteln.
	/// </summary>
	/// <remarks>
	/// Warum ueberhaupt ein Browser: die drei Zielindikatoren von BitBullTrading sind
	/// invite-only und tauchen im oeffentlichen Skript-Index nicht auf. Ihre IDs lassen
	/// sich ausschliesslich aus einer angemeldeten Sitzung gewinnen. Im spaeteren
	/// Betrieb kommt kein Browser mehr vor.
	///
	/// Der Test laeuft NICHT automatisch mit - er braucht einen sichtbaren Browser und
	/// Handarbeit. Start:
	///
	///   $env:TV_RECORD = "1"
	///   dotnet test --filter "FullyQualifiedName~TradingViewProtocolRecorder"
	/// </remarks>
	public sealed class TradingViewProtocolRecorder
	{
		private const string DefaultChartUrl = "https://www.tradingview.com/chart/?symbol=BINANCE%3ABTCUSDT&interval=60";

		/// <summary>
		/// Das aufzuzeichnende Chart. Standardmaessig das generische BTCUSDT-Chart -
		/// wer seine Indikatoren in einem gespeicherten Layout hat, setzt TV_CHART_URL
		/// auf dessen Adresse (z.B. https://www.tradingview.com/chart/&lt;id&gt;/).
		/// </summary>
		private static string ChartUrl =>
			Environment.GetEnvironmentVariable("TV_CHART_URL") is { Length: > 0 } url
				? url
				: DefaultChartUrl;

		/// <summary>Cookies, die die Pine-Facade fuer invite-only Skripte sehen will.</summary>
		private static readonly string[] RequiredCookies = ["sessionid", "sessionid_sign", "device_t"];

		private readonly ITestOutputHelper output;

		public TradingViewProtocolRecorder(ITestOutputHelper output) => this.output = output;

		[ManualFact("TV_RECORD",
			"$env:TV_RECORD=\"1\"; dotnet test --filter \"FullyQualifiedName~TradingViewProtocolRecorder\"")]
		public async Task Record_ChartSession_And_Profile_Indicators()
		{
			var minutes = int.TryParse(Environment.GetEnvironmentVariable("TV_RECORD_MINUTES"), out var m) ? m : 15;
			var recordingPath = Path.Combine(
				TradingViewWorkspace.RecordingDirectory,
				$"session-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl");

			var frames = new ConcurrentQueue<TradingViewFrame>();
			string? authToken = null;

			// Jeder Frame geht sofort auf die Platte. Ein am Ende geschriebener
			// Mitschnitt waere beim Schliessen des Browsers verloren - und damit die
			// gesamte Handarbeit des Laufs.
			await using var recording = new RecordingWriter(recordingPath);

			using var playwright = await Playwright.CreateAsync();

			// Persistentes Profil: die Anmeldung ueberlebt den Testlauf, sodass der
			// zweite und jeder weitere Mitschnitt ohne Login startet.
			var context = await playwright.Chromium.LaunchPersistentContextAsync(
				TradingViewWorkspace.BrowserProfileDirectory,
				new BrowserTypeLaunchPersistentContextOptions
				{
					Headless = false,
					ViewportSize = ViewportSize.NoViewport,
					Args = ["--start-maximized"]
				});

			// Auf ALLE Seiten hoeren, auch auf spaeter geoeffnete Tabs und Fenster.
			// Wer den Indikator in einem zweiten Tab hinzufuegt, wuerde sonst
			// aufzeichnen, ohne dass davon etwas ankommt.
			void WirePage(IPage target)
			{
				target.WebSocket += (_, webSocket) =>
				{
					if (!webSocket.Url.Contains("tradingview.com", StringComparison.OrdinalIgnoreCase))
					{
						return;
					}

					webSocket.FrameSent += (_, frame) => Capture("out", frame.Text);
					webSocket.FrameReceived += (_, frame) => Capture("in", frame.Text);
				};
			}

			context.Page += (_, opened) => WirePage(opened);

			foreach (var existing in context.Pages)
			{
				WirePage(existing);
			}

			var page = context.Pages.FirstOrDefault() ?? await context.NewPageAsync();

			void Capture(string direction, string? text)
			{
				if (string.IsNullOrEmpty(text) || TradingViewFrames.IsHeartbeat(text))
				{
					return;
				}

				foreach (var (method, payload) in TradingViewFrames.Decode(text))
				{
					var frame = new TradingViewFrame(DateTime.UtcNow, direction, method, payload);
					frames.Enqueue(frame);
					recording.Write(frame);

					// Der allererste gesendete Frame jeder Chart-Session traegt das
					// Auth-Token im Klartext - damit entfaellt jeder Nachbau des Logins.
					if (method == "set_auth_token"
						&& payload.ValueKind == JsonValueKind.Array
						&& payload.GetArrayLength() > 0
						&& payload[0].ValueKind == JsonValueKind.String)
					{
						var token = payload[0].GetString();
						if (!string.IsNullOrEmpty(token) && token != "unauthorized_user_token")
						{
							authToken = token;
						}
					}
				}
			}

			await page.GotoAsync(ChartUrl, new PageGotoOptions { Timeout = 90_000 });

			PrintInstructions(minutes, recordingPath);

			// Die Cookies werden waehrend des Laufs laufend mitgenommen. Nach dem
			// Schliessen des Fensters ist der Kontext tot und gibt nichts mehr her.
			var cookies = await WaitForOperator(context, TimeSpan.FromMinutes(minutes));

			await TryCloseAsync(context);
			await recording.DisposeAsync();

			var recorded = frames.ToArray();
			output.WriteLine($"{recorded.Length} Frames aufgezeichnet -> {recordingPath}");

			SaveAuth(authToken, cookies);
			ReportProfiles(recorded);

			Assert.True(recorded.Length > 0,
				"Kein einziger Frame aufgezeichnet. Wurde das Chart wirklich geladen?");
		}

		/// <summary>
		/// Wertet einen bereits vorhandenen Mitschnitt erneut aus - ohne Browser und
		/// ohne Netz. Praktisch, um nach einer Aenderung am Profiler die alten
		/// Aufzeichnungen noch einmal durchzurechnen.
		/// </summary>
		[RequiresRecordingFact]
		public async Task Analyze_Latest_Recording()
		{
			var latest = new DirectoryInfo(TradingViewWorkspace.RecordingDirectory)
				.GetFiles("session-*.jsonl")
				.OrderByDescending(f => f.LastWriteTimeUtc)
				.First();

			var frames = new List<TradingViewFrame>();
			foreach (var line in await File.ReadAllLinesAsync(latest.FullName))
			{
				if (string.IsNullOrWhiteSpace(line))
				{
					continue;
				}

				using var document = JsonDocument.Parse(line);
				var root = document.RootElement;
				frames.Add(new TradingViewFrame(
					root.GetProperty("ts").GetDateTime(),
					root.GetProperty("dir").GetString()!,
					root.GetProperty("m").GetString()!,
					root.TryGetProperty("p", out var p) ? p.Clone() : default));
			}

			output.WriteLine($"Mitschnitt: {latest.Name} ({frames.Count} Frames)");
			ReportProfiles(frames);
		}

		private void PrintInstructions(int minutes, string recordingPath)
		{
			output.WriteLine("");
			output.WriteLine("=== TradingView-Protokollmitschnitt laeuft ===");
			output.WriteLine("");
			output.WriteLine("Im geoeffneten Browser bitte:");
			output.WriteLine("  1. Anmelden, falls noch nicht geschehen (nur beim ersten Mal noetig).");
			output.WriteLine("  2. Chart auf BINANCE:BTCUSDT, Intervall 1h stellen.");
			output.WriteLine("  3. Indikatoren-Dialog oeffnen (Schaltflaeche \"Indikatoren\" oder Taste /),");
			output.WriteLine("     dort den Reiter \"Nur auf Einladung\" bzw. \"Invite-only scripts\" waehlen");
			output.WriteLine("     und nacheinander hinzufuegen - jeweils warten, bis der Indikator zeichnet:");
			output.WriteLine("       - Anker Indikator      (BitBullTrading)");
			output.WriteLine("       - Wellenanker          (BitBullTrading)");
			output.WriteLine("       - Liquidation Levels   (BitBullTrading)");
			output.WriteLine("  4. Browserfenster schliessen - danach wertet der Test automatisch aus.");
			output.WriteLine("");
			output.WriteLine("Es zaehlt nur, was WAEHREND dieses Laufs neu hinzugefuegt wird oder beim");
			output.WriteLine("Laden des Charts mitkommt - ein Indikator aus einem anderen Layout taucht");
			output.WriteLine("hier nicht auf. Liegen die Indikatoren in einem gespeicherten Layout, dieses");
			output.WriteLine("vorab per TV_CHART_URL angeben.");
			output.WriteLine("");
			output.WriteLine($"Chart: {ChartUrl}");
			output.WriteLine($"Abbruch spaetestens nach {minutes} Minuten.");
			output.WriteLine($"Ziel: {recordingPath}");
			output.WriteLine("");
		}

		/// <summary>
		/// Wartet, bis Fenster oder Kontext geschlossen werden - oder bis die Zeit
		/// abgelaufen ist - und liefert den letzten brauchbaren Cookie-Stand zurueck.
		/// </summary>
		/// <remarks>
		/// Die Cookies werden im Sekundentakt nachgefuehrt, statt sie am Ende einmal
		/// zu lesen: sobald der Anwender das Fenster schliesst, ist der Kontext weg
		/// und jeder Zugriff darauf laeuft in eine TargetClosedException.
		/// </remarks>
		private static async Task<Dictionary<string, string>> WaitForOperator(
			IBrowserContext context,
			TimeSpan limit)
		{
			var closed = new TaskCompletionSource();
			context.Close += (_, _) => closed.TrySetResult();

			var cookies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			var deadline = DateTime.UtcNow + limit;

			// Es zaehlt der Kontext, nicht eine einzelne Seite: wer in einem zweiten
			// Tab arbeitet und den ersten schliesst, soll weiter aufgezeichnet werden.
			while (context.Pages.Any(p => !p.IsClosed)
				&& DateTime.UtcNow < deadline
				&& !closed.Task.IsCompleted)
			{
				var snapshot = await TryReadCookies(context);
				if (snapshot.Count > 0)
				{
					cookies = snapshot;
				}

				await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(1)));
			}

			return cookies;
		}

		/// <summary>
		/// Liest die fuer die Pine-Facade noetigen Cookies. Liefert eine leere Menge,
		/// sobald der Kontext nicht mehr erreichbar ist.
		/// </summary>
		private static async Task<Dictionary<string, string>> TryReadCookies(IBrowserContext context)
		{
			try
			{
				var cookies = await context.CookiesAsync();
				return cookies
					.Where(c => c.Domain.Contains("tradingview.com", StringComparison.OrdinalIgnoreCase))
					.Where(c => RequiredCookies.Contains(c.Name, StringComparer.OrdinalIgnoreCase))
					.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
					.ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
			}
			catch (PlaywrightException)
			{
				return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			}
		}

		/// <summary>
		/// Schliesst den Kontext, falls er noch lebt. Das Fenster von Hand zu
		/// schliessen ist der vorgesehene Weg, den Mitschnitt zu beenden - und darf
		/// den Test nicht scheitern lassen.
		/// </summary>
		private static async Task TryCloseAsync(IBrowserContext context)
		{
			try
			{
				await context.CloseAsync();
			}
			catch (PlaywrightException)
			{
				// Bereits vom Anwender geschlossen.
			}
		}

		/// <summary>
		/// Schreibt den Mitschnitt fortlaufend als JSONL - eine Zeile je Frame,
		/// sofort auf die Platte.
		/// </summary>
		/// <remarks>
		/// Das Auth-Token wird dabei unkenntlich gemacht. Der Mitschnitt liegt im
		/// Repository-Artefaktordner und koennte sonst versehentlich eingecheckt oder
		/// weitergegeben werden; das Token allein genuegt fuer den Kontozugriff.
		/// Es steht weiterhin in der Zugangsdatei ausserhalb des Repositories.
		/// </remarks>
		private sealed class RecordingWriter : IAsyncDisposable
		{
			private readonly StreamWriter writer;
			private readonly Lock gate = new();

			public RecordingWriter(string path) =>
				writer = new StreamWriter(path) { AutoFlush = true };

			/// <summary>
			/// Schreibt einen Frame. Wird aus Playwrights Ereignisfaeden aufgerufen,
			/// daher der Riegel.
			/// </summary>
			public void Write(TradingViewFrame frame)
			{
				var payload = frame.Method == "set_auth_token"
					? "[\"<entfernt>\"]"
					: frame.Payload.ValueKind == JsonValueKind.Undefined
						? "null"
						: frame.Payload.GetRawText();

				var line = $"{{\"ts\":\"{frame.TimestampUtc:O}\",\"dir\":\"{frame.Direction}\","
					+ $"\"m\":{JsonSerializer.Serialize(frame.Method)},\"p\":{payload}}}";

				lock (gate)
				{
					writer.WriteLine(line);
				}
			}

			public async ValueTask DisposeAsync()
			{
				try
				{
					await writer.DisposeAsync();
				}
				catch (ObjectDisposedException)
				{
					// Bereits geschlossen - der Mitschnitt steht dann schon vollstaendig.
				}
			}
		}

		private void SaveAuth(string? authToken, Dictionary<string, string> cookies)
		{
			if (authToken is null && cookies.Count == 0)
			{
				output.WriteLine("WARNUNG: Weder Auth-Token noch Cookies gefunden - "
					+ "die Sitzung war offenbar nicht angemeldet.");
				return;
			}

			TradingViewWorkspace.SaveAuth(new TradingViewAuth
			{
				AuthToken = authToken,
				Cookies = cookies
			});

			output.WriteLine("");
			output.WriteLine($"Zugangsdaten gespeichert: {TradingViewWorkspace.AuthFilePath}");
			output.WriteLine($"  Auth-Token : {(authToken is null ? "FEHLT" : Mask(authToken))}");
			output.WriteLine($"  Cookies    : {(cookies.Count == 0 ? "FEHLEN" : string.Join(", ", cookies.Keys))}");
			output.WriteLine("  (liegt ausserhalb des Repositories und gehoert nicht ins Git)");
		}

		private static string Mask(string token) =>
			token.Length <= 12 ? "***" : $"{token[..6]}...{token[^4..]} ({token.Length} Zeichen)";

		private void ReportProfiles(IEnumerable<TradingViewFrame> frames)
		{
			var profiles = StudyProfiler.Profile(frames);

			output.WriteLine("");
			output.WriteLine($"=== Steckbriefe: {profiles.Count} Indikator(en) ===");
			output.WriteLine("");

			foreach (var profile in profiles)
			{
				output.WriteLine(profile.ToString());
			}

			var pineIds = profiles
				.Where(p => !string.IsNullOrEmpty(p.PineId))
				.Select(p => $"{p.PineId}/{p.PineVersion}")
				.Distinct(StringComparer.Ordinal)
				.ToArray();

			if (pineIds.Length > 0)
			{
				output.WriteLine("Fuer den Zugriffstest (TradingViewInviteOnlyCheck):");
				output.WriteLine($"  $env:TV_PINE_IDS = \"{string.Join(",", pineIds)}\"");
			}
		}
	}
}
