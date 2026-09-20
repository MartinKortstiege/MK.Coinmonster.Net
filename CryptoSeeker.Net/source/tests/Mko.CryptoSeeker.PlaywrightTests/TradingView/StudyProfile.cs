using System.Text;
using System.Text.Json;

namespace Mko.CryptoSeeker.PlaywrightTests.TradingView
{
	/// <summary>
	/// Wie ein Indikator seine Ergebnisse liefert. Bestimmt, welches Datenmodell
	/// die Client-Bibliothek in Phase 2 braucht.
	/// </summary>
	public enum StudyOutputKind
	{
		/// <summary>Noch keine Antwortdaten im Mitschnitt gesehen.</summary>
		Unknown,

		/// <summary>Zeitreihe in "st" - ein Wert je Kerze und Plot.</summary>
		Plots,

		/// <summary>Gezeichnete Objekte (Linien, Boxen, Labels) in "ns.d".</summary>
		Graphics,

		/// <summary>Beides gleichzeitig.</summary>
		PlotsAndGraphics
	}

	/// <summary>
	/// Der Steckbrief eines Indikators, so wie er sich aus einem Protokollmitschnitt
	/// ablesen laesst. Das ist das eigentliche Ergebnis von Phase 1: alles, was die
	/// Client-Bibliothek braucht, um denselben Indikator ohne Browser anzufordern.
	/// </summary>
	public sealed class StudyProfile
	{
		/// <summary>Die Study-ID innerhalb der Chart-Session, z.B. "st6".</summary>
		public required string StudyId { get; init; }

		/// <summary>Der Studientyp, z.B. Script@tv-scripting-101! oder Volume@tv-basicstudies-241.</summary>
		public string? StudyType { get; set; }

		/// <summary>Die Skript-ID, z.B. STD;RSI oder PUB;&lt;hash&gt;. Null bei Built-ins ohne Pine.</summary>
		public string? PineId { get; set; }

		/// <summary>Die Skript-Version, die der Chart tatsaechlich geladen hat.</summary>
		public string? PineVersion { get; set; }

		/// <summary>Alle in_N-Eingaben mit ihrem Wert und Typ, in der Reihenfolge des Frames.</summary>
		public Dictionary<string, string> Inputs { get; } = new();

		/// <summary>Wie der Indikator seine Ergebnisse liefert.</summary>
		public StudyOutputKind OutputKind { get; set; } = StudyOutputKind.Unknown;

		/// <summary>Anzahl der beobachteten Datenzeilen (nur bei Plots aussagekraeftig).</summary>
		public int ObservedRows { get; set; }

		/// <summary>Anzahl der Werte je Zeile, inklusive Zeitstempel an Position 0.</summary>
		public int ValuesPerRow { get; set; }

		/// <summary>Im Grafik-Zweig vorgefundene Objektarten, z.B. horizlines, dwgboxes.</summary>
		public SortedSet<string> GraphicKinds { get; } = new(StringComparer.Ordinal);

		/// <summary>Fehler, die der Server zu dieser Study gemeldet hat.</summary>
		public List<string> Errors { get; } = new();

		public override string ToString()
		{
			var sb = new StringBuilder();
			sb.AppendLine($"  Study      : {StudyId}");
			sb.AppendLine($"  Typ        : {StudyType ?? "(unbekannt)"}");
			sb.AppendLine($"  PineId     : {PineId ?? "(keiner - Built-in ohne Pine)"}");
			sb.AppendLine($"  PineVersion: {PineVersion ?? "-"}");
			sb.AppendLine($"  Ausgabe    : {OutputKind}");

			if (OutputKind is StudyOutputKind.Plots or StudyOutputKind.PlotsAndGraphics)
			{
				sb.AppendLine($"  Zeitreihe  : {ObservedRows} Zeilen, {ValuesPerRow} Werte je Zeile "
					+ $"(= Zeitstempel + {Math.Max(0, ValuesPerRow - 1)} Plots)");
			}

			if (GraphicKinds.Count > 0)
			{
				sb.AppendLine($"  Grafik     : {string.Join(", ", GraphicKinds)}");
			}

			if (Inputs.Count > 0)
			{
				sb.AppendLine("  Inputs     :");
				foreach (var (key, value) in Inputs)
				{
					sb.AppendLine($"    {key,-10} = {value}");
				}
			}

			foreach (var error in Errors)
			{
				sb.AppendLine($"  FEHLER     : {error}");
			}

			return sb.ToString();
		}
	}

	/// <summary>
	/// Wertet einen Protokollmitschnitt aus und destilliert je Indikator einen
	/// <see cref="StudyProfile"/> heraus.
	/// </summary>
	public static class StudyProfiler
	{
		/// <summary>
		/// Baut die Steckbriefe aus der Frame-Folge eines Mitschnitts.
		/// </summary>
		public static IReadOnlyList<StudyProfile> Profile(IEnumerable<TradingViewFrame> frames)
		{
			var profiles = new Dictionary<string, StudyProfile>(StringComparer.Ordinal);
			var materialized = frames as IReadOnlyCollection<TradingViewFrame> ?? frames.ToArray();

			// Erster Durchgang: welche Studies gibt es ueberhaupt? Der echte Chart
			// vergibt zufaellige IDs wie "x2eri9" - an den Namen laesst sich eine
			// Study also nicht von einer Kursserie unterscheiden.
			foreach (var frame in materialized)
			{
				if (frame.Method is "create_study" or "modify_study")
				{
					ReadStudyRequest(frame, profiles);
				}
			}

			// Zweiter Durchgang: die Antwortdaten den bekannten Studies zuordnen.
			foreach (var frame in materialized)
			{
				switch (frame.Method)
				{
					case "timescale_update":
					case "du":
						ReadStudyData(frame, profiles);
						break;

					case "study_error":
						ReadStudyError(frame, profiles);
						break;
				}
			}

			return profiles.Values
				.OrderBy(p => p.StudyId, StringComparer.Ordinal)
				.ToList();
		}

		/// <summary>
		/// Liest pineId, pineVersion, Typ und alle in_N-Eingaben aus einem
		/// create_study- oder modify_study-Frame.
		/// </summary>
		private static void ReadStudyRequest(TradingViewFrame frame, Dictionary<string, StudyProfile> profiles)
		{
			// create_study: [session, studyId, parentId, quelle, typ, inputs]
			// modify_study: [session, studyId, parentId, inputs]
			if (frame.Payload.ValueKind != JsonValueKind.Array)
			{
				return;
			}

			var args = frame.Payload.EnumerateArray().ToArray();
			if (args.Length < 4 || args[1].ValueKind != JsonValueKind.String)
			{
				return;
			}

			var studyId = args[1].GetString()!;
			var profile = GetOrCreate(profiles, studyId);

			var inputs = args[^1];
			if (args.Length >= 6 && args[4].ValueKind == JsonValueKind.String)
			{
				profile.StudyType = args[4].GetString();
			}

			if (inputs.ValueKind != JsonValueKind.Object)
			{
				return;
			}

			foreach (var property in inputs.EnumerateObject())
			{
				switch (property.Name)
				{
					case "pineId":
						profile.PineId = property.Value.ToString();
						break;

					case "pineVersion":
						profile.PineVersion = property.Value.ToString();
						break;

					// Der kompilierte Bytecode ist tausende Zeichen lang und wird
					// spaeter ohnehin frisch aus der Pine-Facade geholt.
					case "text":
						break;

					default:
						profile.Inputs[property.Name] = DescribeInput(property.Value);
						break;
				}
			}
		}

		/// <summary>
		/// Formatiert eine Eingabe der Form {"v":14,"f":true,"t":"integer"} lesbar.
		/// </summary>
		private static string DescribeInput(JsonElement input)
		{
			if (input.ValueKind != JsonValueKind.Object)
			{
				return Shorten(input.ToString());
			}

			var value = input.TryGetProperty("v", out var v) ? Shorten(v.ToString()) : "?";
			var type = input.TryGetProperty("t", out var t) ? t.ToString() : "?";
			return $"{value}   [{type}]";
		}

		private static string Shorten(string value) =>
			value.Length <= 60 ? value : value[..57] + "...";

		/// <summary>
		/// Erkennt anhand der Antwortdaten, ob ein Indikator eine Zeitreihe ("st")
		/// oder gezeichnete Objekte ("ns.d") liefert - die Frage, an der in Phase 2
		/// das Datenmodell haengt.
		/// </summary>
		private static void ReadStudyData(TradingViewFrame frame, Dictionary<string, StudyProfile> profiles)
		{
			if (frame.Payload.ValueKind != JsonValueKind.Array)
			{
				return;
			}

			var args = frame.Payload.EnumerateArray().ToArray();
			if (args.Length < 2 || args[1].ValueKind != JsonValueKind.Object)
			{
				return;
			}

			foreach (var entry in args[1].EnumerateObject())
			{
				if (entry.Value.ValueKind != JsonValueKind.Object)
				{
					continue;
				}

				// Zuordnung ueber die aus create_study bekannten IDs; zusaetzlich gilt
				// alles als Study, was ein "st"-Array mitbringt. Kursserien tragen
				// stattdessen ein "s"-Array und fallen so heraus.
				var isKnownStudy = profiles.ContainsKey(entry.Name);
				var hasStudyData = entry.Value.TryGetProperty("st", out var st)
					&& st.ValueKind == JsonValueKind.Array;

				if (!isKnownStudy && !hasStudyData)
				{
					continue;
				}

				var profile = GetOrCreate(profiles, entry.Name);

				if (hasStudyData)
				{
					var rows = st.EnumerateArray().ToArray();
					if (rows.Length > 0)
					{
						profile.ObservedRows = Math.Max(profile.ObservedRows, rows.Length);
						if (rows[^1].TryGetProperty("v", out var values) && values.ValueKind == JsonValueKind.Array)
						{
							profile.ValuesPerRow = Math.Max(profile.ValuesPerRow, values.GetArrayLength());
						}

						profile.OutputKind = profile.GraphicKinds.Count > 0
							? StudyOutputKind.PlotsAndGraphics
							: StudyOutputKind.Plots;
					}
				}

				ReadGraphics(entry.Value, profile);
			}
		}

		/// <summary>
		/// Die gezeichneten Objekte stecken als eingebettete JSON-Zeichenkette in ns.d.
		/// </summary>
		private static void ReadGraphics(JsonElement study, StudyProfile profile)
		{
			if (!study.TryGetProperty("ns", out var ns)
				|| ns.ValueKind != JsonValueKind.Object
				|| !ns.TryGetProperty("d", out var d)
				|| d.ValueKind != JsonValueKind.String)
			{
				return;
			}

			var raw = d.GetString();
			if (string.IsNullOrWhiteSpace(raw))
			{
				return;
			}

			JsonDocument document;
			try
			{
				document = JsonDocument.Parse(raw);
			}
			catch (JsonException)
			{
				return;
			}

			using (document)
			{
				if (!document.RootElement.TryGetProperty("graphicsCmds", out var cmds)
					|| cmds.ValueKind != JsonValueKind.Object)
				{
					return;
				}

				// create/erase/... -> je Kommando die enthaltenen Objektarten sammeln.
				foreach (var command in cmds.EnumerateObject())
				{
					if (command.Value.ValueKind != JsonValueKind.Object)
					{
						continue;
					}

					foreach (var kind in command.Value.EnumerateObject())
					{
						profile.GraphicKinds.Add(kind.Name);
					}
				}
			}

			if (profile.GraphicKinds.Count > 0)
			{
				profile.OutputKind = profile.OutputKind is StudyOutputKind.Plots or StudyOutputKind.PlotsAndGraphics
					? StudyOutputKind.PlotsAndGraphics
					: StudyOutputKind.Graphics;
			}
		}

		private static void ReadStudyError(TradingViewFrame frame, Dictionary<string, StudyProfile> profiles)
		{
			if (frame.Payload.ValueKind != JsonValueKind.Array)
			{
				return;
			}

			var args = frame.Payload.EnumerateArray().ToArray();
			if (args.Length < 2 || args[1].ValueKind != JsonValueKind.String)
			{
				return;
			}

			GetOrCreate(profiles, args[1].GetString()!).Errors.Add(frame.Payload.ToString());
		}

		private static StudyProfile GetOrCreate(Dictionary<string, StudyProfile> profiles, string studyId)
		{
			if (!profiles.TryGetValue(studyId, out var profile))
			{
				profile = new StudyProfile { StudyId = studyId };
				profiles[studyId] = profile;
			}

			return profile;
		}
	}
}
