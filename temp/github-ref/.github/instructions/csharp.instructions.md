---
description: "C#- und .NET-Regeln für die Wasserfurren-API: Stil, Tests, Sicherheit. Abgeleitet aus ECC rules/csharp."
applyTo: "**/*.cs,**/*.csproj,**/appsettings*.json"
---
# C#-Regeln

## Stil

- Nullable Reference Types aktiv. Warnungen nicht mit `!` oder `#pragma` unterdrücken.
- Explizite Zugriffsmodifizierer. Eine Datei pro Haupttyp. Klassen ohne Vererbung sind `sealed`.
- `record` für unveränderliche Daten (DTOs, Datensätze), `class` für Dienste, `interface` an Dienstgrenzen. Kein `dynamic`.
- Eingabemodelle nicht verändern, sondern mit `with` neue Instanzen erzeugen.
- `async`/`await` durchgehend, nie `.Result` oder `.Wait()`. Öffentliche asynchrone Methoden erhalten einen `CancellationToken`.
- Keine leeren `catch`-Blöcke. Spezifische Ausnahmen werfen, strukturiert loggen (`logger.LogError(ex, "… {Id}", id)`).
- Formatierung mit `dotnet format`. Der Build läuft mit `-warnaserror`.

## Tests

- xUnit, AwesomeAssertions, NSubstitute. Für echte Infrastruktur Testcontainers (Cosmos-DB-Emulator, Azurite).
- `tests/` spiegelt die Struktur von `src/`. Testnamen beschreiben Verhalten: `Methode_Ergebnis_WennBedingung`.
- API-Tests über `WebApplicationFactory<Program>` und HTTP, nicht an der Middleware vorbei. Anmeldung, Validierung und Serialisierung immer mittesten.
- Abdeckung mindestens 80 % für Fachlogik, Validierung, Berechtigungen und Fehlerpfade.
- Details: Skill `csharp-testing`.

## Sicherheit

- Keine Schlüssel, Tokens oder Verbindungszeichenfolgen im Code oder in `appsettings*.json`. Azure-Zugriff über Managed Identity, lokal Emulator bzw. `dotnet user-secrets`.
- Cosmos-Abfragen nur mit `QueryDefinition` und `WithParameter`, nie mit String-Verkettung.
- Eingaben an der API-Grenze validieren (Register und Ordner nur aus fester Liste, IDs nach Format prüfen).
- Anmeldung über die Framework-Handler, keine eigene Token-Auswertung. Berechtigung an jedem Endpunkt über Policies.
- Keine Tokens, Passwörter oder Personendaten loggen. Fehlerantworten als `ProblemDetails` ohne Stacktrace, Pfade oder Abfragetexte.
- Details: Skill `security-review`.
