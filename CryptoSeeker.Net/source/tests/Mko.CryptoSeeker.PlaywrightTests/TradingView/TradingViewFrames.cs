using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mko.CryptoSeeker.PlaywrightTests.TradingView
{
	/// <summary>
	/// Ein einzelner, bereits dekodierter TradingView-WebSocket-Frame.
	/// </summary>
	/// <param name="TimestampUtc">Zeitpunkt der Aufzeichnung.</param>
	/// <param name="Direction">"out" = vom Browser gesendet, "in" = vom Server empfangen.</param>
	/// <param name="Method">Der Wert des Feldes "m", z.B. create_study oder du.</param>
	/// <param name="Payload">Der Wert des Feldes "p" als Roh-JSON.</param>
	public sealed record TradingViewFrame(
		DateTime TimestampUtc,
		string Direction,
		string Method,
		JsonElement Payload);

	/// <summary>
	/// Dekodiert das Laengen-Framing der TradingView-WebSocket-API.
	/// Ein Frame hat die Form ~m~{ByteLaenge}~m~{JSON}; mehrere Frames koennen in
	/// einer einzigen WebSocket-Nachricht stecken. Heartbeats (~h~N) tragen keine
	/// Nutzlast und werden hier verworfen.
	/// </summary>
	public static class TradingViewFrames
	{
		private static readonly Regex EnvelopeRegex = new(@"~m~\d+~m~", RegexOptions.Compiled);

		/// <summary>
		/// Zerlegt eine rohe WebSocket-Nachricht in ihre JSON-Frames.
		/// Nachrichten ohne "m"-Feld (Heartbeats, Session-Handshakes) werden uebersprungen.
		/// </summary>
		public static IEnumerable<(string Method, JsonElement Payload)> Decode(string raw)
		{
			foreach (var part in EnvelopeRegex.Split(raw))
			{
				if (string.IsNullOrWhiteSpace(part) || part.StartsWith("~h~", StringComparison.Ordinal))
				{
					continue;
				}

				JsonDocument document;
				try
				{
					document = JsonDocument.Parse(part);
				}
				catch (JsonException)
				{
					continue;
				}

				if (document.RootElement.ValueKind != JsonValueKind.Object
					|| !document.RootElement.TryGetProperty("m", out var method)
					|| method.ValueKind != JsonValueKind.String)
				{
					continue;
				}

				var payload = document.RootElement.TryGetProperty("p", out var p)
					? p.Clone()
					: default;

				yield return (method.GetString()!, payload);
			}
		}

		/// <summary>
		/// Prueft, ob eine rohe Nachricht ausschliesslich aus einem Heartbeat besteht.
		/// Solche Frames werden nicht mitgeschnitten, sonst ersaeuft das Protokoll darin.
		/// </summary>
		public static bool IsHeartbeat(string raw) => raw.Contains("~h~", StringComparison.Ordinal);
	}
}
