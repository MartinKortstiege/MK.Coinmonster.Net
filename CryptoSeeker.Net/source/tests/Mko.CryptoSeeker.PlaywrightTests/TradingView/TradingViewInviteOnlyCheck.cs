using System.Net;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace Mko.CryptoSeeker.PlaywrightTests.TradingView
{
	/// <summary>
	/// Prueft mit den aufgezeichneten Zugangsdaten, ob die invite-only Indikatoren
	/// ueber die Pine-Facade erreichbar sind - und liest ihre Metadaten aus.
	/// </summary>
	/// <remarks>
	/// Das ist der Beweis, dass Phase 2 ohne Browser auskommt: sobald hier Inputs und
	/// Plot-Titel eines invite-only Skripts erscheinen, kann die Client-Bibliothek
	/// denselben Indikator per WebSocket anfordern.
	///
	/// Start (IDs stammen aus dem Recorder-Lauf):
	///   $env:TV_PINE_IDS = "PUB;abc.../4,PUB;def.../2"
	///   dotnet test --filter "FullyQualifiedName~TradingViewInviteOnlyCheck"
	/// </remarks>
	public sealed class TradingViewInviteOnlyCheck
	{
		private const string PineFacade = "https://pine-facade.tradingview.com/pine-facade";

		private readonly ITestOutputHelper output;

		public TradingViewInviteOnlyCheck(ITestOutputHelper output) => this.output = output;

		[RequiresAuthFact]
		public async Task InviteOnly_Indicators_Are_Reachable_With_Recorded_Session()
		{
			var auth = TradingViewWorkspace.LoadAuth();
			Assert.NotNull(auth);
			Assert.True(auth!.Cookies.Count > 0,
				$"Die Zugangsdaten unter {TradingViewWorkspace.AuthFilePath} enthalten keine Cookies. "
				+ "Der Recorder-Lauf war offenbar nicht angemeldet.");

			var age = DateTime.UtcNow - auth.CapturedUtc;
			output.WriteLine($"Sitzung vom {auth.CapturedUtc:yyyy-MM-dd HH:mm} UTC "
				+ $"({age.TotalDays:F1} Tage alt), Cookies: {string.Join(", ", auth.Cookies.Keys)}");
			output.WriteLine("");

			using var http = CreateClient(auth);

			await ListSavedScripts(http);

			var ids = ReadRequestedIds();
			if (ids.Length == 0)
			{
				output.WriteLine("TV_PINE_IDS ist leer - es wurde kein einzelnes Skript geprueft.");
				output.WriteLine("Die IDs gibt der Recorder am Ende seines Laufs aus.");
				return;
			}

			var failures = new List<string>();
			foreach (var id in ids)
			{
				if (!await DescribeScript(http, id))
				{
					failures.Add(id);
				}
			}

			Assert.True(failures.Count == 0,
				"Nicht erreichbar: " + string.Join(", ", failures)
				+ ". Entweder fehlt dem Konto der Zugriff, oder die Sitzung ist abgelaufen "
				+ "- dann den Recorder erneut laufen lassen.");
		}

		private static HttpClient CreateClient(TradingViewAuth auth)
		{
			var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
			http.DefaultRequestHeaders.Add("Cookie", auth.ToCookieHeader());
			http.DefaultRequestHeaders.Add("Origin", "https://www.tradingview.com");
			http.DefaultRequestHeaders.Add("Referer", "https://www.tradingview.com/");
			http.DefaultRequestHeaders.Add("User-Agent",
				"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
			return http;
		}

		private static string[] ReadRequestedIds() =>
			(Environment.GetEnvironmentVariable("TV_PINE_IDS") ?? string.Empty)
				.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		/// <summary>
		/// Listet die im Konto gespeicherten Skripte. Zeigt, ob die Sitzung ueberhaupt
		/// als angemeldet erkannt wird - anonym kommt hier nichts Persoenliches zurueck.
		/// </summary>
		private async Task ListSavedScripts(HttpClient http)
		{
			try
			{
				var response = await http.GetAsync($"{PineFacade}/list/?filter=saved");
				output.WriteLine($"Gespeicherte Skripte: HTTP {(int)response.StatusCode}");

				if (!response.IsSuccessStatusCode)
				{
					return;
				}

				using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
				if (document.RootElement.ValueKind != JsonValueKind.Array)
				{
					return;
				}

				foreach (var script in document.RootElement.EnumerateArray().Take(40))
				{
					var name = Text(script, "scriptName") ?? Text(script, "scriptTitle") ?? "(ohne Namen)";
					var id = Text(script, "scriptIdPart") ?? Text(script, "imageUrl") ?? "?";
					var access = Text(script, "scriptAccess") ?? Text(script, "access") ?? "-";
					output.WriteLine($"  {name}   | {id} | Zugriff: {access}");
				}
			}
			catch (Exception ex)
			{
				output.WriteLine($"Auflisten fehlgeschlagen: {ex.Message}");
			}

			output.WriteLine("");
		}

		/// <summary>
		/// Holt Metadaten zu einem Skript und gibt Inputs sowie Plot-Titel aus -
		/// genau die Angaben, die die Client-Bibliothek fuer create_study braucht.
		/// </summary>
		private async Task<bool> DescribeScript(HttpClient http, string idWithVersion)
		{
			var parts = idWithVersion.Split('/', 2);
			var id = parts[0];
			var version = parts.Length > 1 ? parts[1] : "last";

			var url = $"{PineFacade}/translate/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(version)}";
			var response = await http.GetAsync(url);

			output.WriteLine($"--- {id} @ {version} -> HTTP {(int)response.StatusCode}");

			if (response.StatusCode == HttpStatusCode.NotFound)
			{
				// Genau das liefert die Pine-Facade auch fuer ein invite-only Skript
				// ohne Zugriff - der Unterschied zu "gibt es nicht" ist von aussen
				// nicht erkennbar.
				output.WriteLine("    Kein Zugriff oder Sitzung abgelaufen.");
				return false;
			}

			if (!response.IsSuccessStatusCode)
			{
				return false;
			}

			using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
			if (!document.RootElement.TryGetProperty("result", out var result))
			{
				output.WriteLine("    Antwort ohne result-Zweig.");
				return false;
			}

			if (!result.TryGetProperty("metaInfo", out var meta))
			{
				output.WriteLine("    Antwort ohne metaInfo.");
				return false;
			}

			output.WriteLine($"    Name       : {Text(meta, "description")}");
			output.WriteLine($"    Kurzname   : {Text(meta, "shortDescription")}");

			if (meta.TryGetProperty("pine", out var pine))
			{
				output.WriteLine($"    Version    : {Text(pine, "version")}");
			}

			if (meta.TryGetProperty("inputs", out var inputs) && inputs.ValueKind == JsonValueKind.Array)
			{
				output.WriteLine($"    Inputs     : {inputs.GetArrayLength()}");
				foreach (var input in inputs.EnumerateArray())
				{
					var inputId = Text(input, "id");
					if (inputId is null or "text" or "pineId" or "pineVersion")
					{
						continue;
					}

					output.WriteLine($"      {inputId,-8} {Text(input, "name"),-28} "
						+ $"[{Text(input, "type")}] = {Shorten(Raw(input, "defval"))}");
				}
			}

			// Die Plot-Titel bestimmen, welcher Wert in der Zeitreihe an welcher
			// Position steht. Fehlen sie, zeichnet das Skript vermutlich nur Objekte.
			if (meta.TryGetProperty("styles", out var styles) && styles.ValueKind == JsonValueKind.Object)
			{
				var titles = styles.EnumerateObject()
					.Select(s => $"{s.Name}={Text(s.Value, "title")}")
					.ToArray();

				output.WriteLine(titles.Length > 0
					? $"    Plots      : {string.Join(", ", titles)}"
					: "    Plots      : keine - vermutlich ein Zeichen-Indikator");
			}

			output.WriteLine("");
			return true;
		}

		private static string? Text(JsonElement element, string property) =>
			element.ValueKind == JsonValueKind.Object
			&& element.TryGetProperty(property, out var value)
			&& value.ValueKind == JsonValueKind.String
				? value.GetString()
				: null;

		private static string Raw(JsonElement element, string property) =>
			element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
				? value.ToString()
				: "-";

		private static string Shorten(string value) =>
			value.Length <= 40 ? value : value[..37] + "...";
	}
}
