# TradingView-Indikatoren via WebSocket — Recherche & POC-Plan (Cryptoseeker)

Stand: 2026-09-20

---

## Teil A — Recherche

### A.1 Das Protokoll (am 2026-09-20 live verifiziert)

TradingView betreibt eine undokumentierte, aber sehr stabile WebSocket-API, die der
eigene Chart im Browser benutzt. Alle bekannten OSS-Clients (JS, Python, Rust, Go)
sprechen exakt dasselbe Protokoll.

**Endpunkt**

```
wss://data.tradingview.com/socket.io/websocket?from=chart&type=chart
Header: Origin: https://www.tradingview.com
```

Trotz des Pfads ist das **kein** Socket.IO — nur ein eigenes Längen-Framing:

```
~m~{ByteLaenge}~m~{JSON}
```

Nutzlast je Frame: `{"m":"<methode>","p":[<args>]}`.
Heartbeat kommt als `~m~N~m~~h~N` und muss **unverändert zurückgeschickt** werden,
sonst trennt der Server nach ca. 20 s.

**Ablauf einer Abfrage**

| # | Nachricht | Argumente |
|---|-----------|-----------|
| 1 | `set_auth_token` | `["unauthorized_user_token"]` oder echtes Account-Token |
| 2 | `chart_create_session` | `["cs_<random>", ""]` |
| 3 | `resolve_symbol` | `[cs, "sds_sym_1", "={\"symbol\":\"BINANCE:BTCUSDT\",\"adjustment\":\"splits\"}"]` |
| 4 | `create_series` | `[cs, "sds_1", "s1", "sds_sym_1", "60", 300, ""]` — `"60"` = Timeframe in Minuten (`"1D"`, `"1W"` etc. möglich), `300` = Anzahl Kerzen |
| 5 | `create_study` | `[cs, "st1", "st1", "sds_1", <Typ>, <Inputs>]` |
| + | `request_more_data` | `[cs, "sds_1", N]` — ältere Historie nachladen |

Eingehend: `symbol_resolved`, `series_loading`, `series_completed`, `timescale_update`,
`du` (Delta-Update), `study_completed`, `study_error`, `symbol_error`, `critical_error`.

**Datenform** (in `p[1]` von `timescale_update` / `du`):

```jsonc
"sds_1": { "s":  [ { "i": 299, "v": [1789905600, 80493.21, 80493.21, 80466.01, 80466.02, 12.83] } ] }
//                              time        open      high      low       close     volume
"st1":   { "st": [ { "i": 399, "v": [1789905600, 23.369, 1, 457.111] } ] }
//                              time        plot_0  plot_1 ...
```

`v[0]` ist immer der Unix-Timestamp, danach kommen die Plots **in der Reihenfolge der
Metadaten** (siehe A.2).

### A.2 Indikator-Metadaten: die Pine-Facade-HTTP-API

Der entscheidende Baustein — und er braucht **keinen Login**:

```
GET https://pine-facade.tradingview.com/pine-facade/translate/{pineId}/{version}
GET https://pine-facade.tradingview.com/pine-facade/list?filter=standard    # alle Built-ins
GET https://www.tradingview.com/pubscripts-suggest-json/?search=<begriff>   # Community-Skripte suchen
```

Beispiel `STD%3BRSI/33.0` liefert:

```jsonc
{ "success": true, "result": {
    "IL": "<kompilierter, verschluesselter Bytecode>",
    "ilTemplate": "<dasselbe als Template>",
    "metaInfo": {
      "scriptIdPart": "STD;RSI",
      "pine": { "version": "33.0" },
      "description": "Relative Strength Index",
      "inputs": [ { "id": "in_0", "type": "integer", "defval": 14 } ],
      "plots":  [ { "id": "plot_0", "type": "line" } ],
      "styles": { "plot_0": { "title": "RSI" }, "plot_1": { "title": "RSI-based MA" },
                  "plot_2": { "title": "Upper Bollinger Band" } }
} } }
```

Damit ist alles da, was `create_study` braucht:

```jsonc
// Typ: "Script@tv-scripting-101!"
{ "text": "<ilTemplate>", "pineId": "STD;RSI", "pineVersion": "33.0",
  "in_0": { "v": 14,       "f": true, "t": "integer" },
  "in_1": { "v": "close",  "f": true, "t": "source"  } }
```

`metaInfo.styles[plot_N].title` gibt die **Spaltennamen** für die `v[]`-Werte — man muss
nichts raten. ID-Präfixe: `STD;` = eingebaut, `PUB;<hash>` = veröffentlichtes
Community-Skript, `USER;<hash>` = eigenes.

### A.3 Ergebnis des Live-Tests — der wichtigste Befund

Ich habe das Protokoll gegen `BINANCE:BTCUSDT`, 1h, 300 Kerzen durchgespielt:

| Test | Ergebnis |
|------|----------|
| `resolve_symbol` + `create_series`, anonym | OK — 300 Kerzen OHLCV geliefert |
| Built-in `Volume@tv-basicstudies-241`, anonym | OK — 400 Zeilen Studydaten geliefert |
| Pine-Study `Script@tv-scripting-101!` (RSI), anonym | FEHLER `study_error: study_limit_exceeded` — *"The maximum number of studies per chart has been reached for current subscription"* |
| Pine-Facade-Metadaten (RSI), anonym | OK — vollständig, ohne Login |

**Konsequenz:** Kursdaten und die alte `tv-basicstudies`-Familie gehen anonym. Alles
Pine-basierte — also praktisch jeder interessante Indikator, inkl. RSI/MACD in der
aktuellen Fassung und sämtliche Community-Skripte — **erfordert ein eingeloggtes
TradingView-Konto**. Das Study-Limit pro Chart-Session hängt am Abo; anonym ist es
faktisch 0.

Das ist kein Showstopper, verschiebt aber den Schwerpunkt: die Authentifizierung ist
nicht Beiwerk, sondern Phase 1 des POC.

### A.4 Wozu Playwright genau taugt

Playwright ist hier **Analyse- und Login-Werkzeug, nicht Produktivpfad**:

1. **Login & Token-Beschaffung.** Headed Chromium mit persistentem Profil, einmalig
   manuell einloggen (inkl. 2FA/Captcha), danach `sessionid` + `sessionid_sign`
   Cookies abgreifen. Daraus holt man das `auth_token` für `set_auth_token`.
2. **Protokoll-Recorder.** `IPage.WebSocket` → `FrameSent` / `FrameReceived` schneidet
   die echten Frames von `tradingview.com/chart` mit. Man fügt den gewünschten
   Indikator **von Hand im Chart hinzu** und liest anschließend den exakten
   `create_study`-Frame ab: pineId, pineVersion, jeder Input-Wert, jede Plot-Reihenfolge.
   Das ersetzt jedes Reverse-Engineering-Raten.
3. **Golden Files.** Die Aufzeichnungen werden Testfixtures für den .NET-Parser —
   Tests laufen danach offline.

Playwright 1.54 + xunit liegen bereits in
`tests/Mko.CryptoSeeker.PlaywrightTests/` — kein neues Setup nötig.

Im Betrieb dagegen: **kein Browser**. `System.Net.WebSockets.ClientWebSocket` reicht
vollständig, keine externe Abhängigkeit.

### A.5 Risiken und Grenzen

- **Nutzungsbedingungen.** Automatisierter Zugriff auf TradingViews interne API ist von
  den ToS nicht gedeckt, Marktdaten sind lizenziert und dürfen nicht weiterverteilt
  werden. Für einen privaten POC und Eigengebrauch vertretbar — als Feature für Dritte
  oder in einem verkauften Produkt nicht. Diese Grenze sollte bewusst gezogen werden.
- **Undokumentiert.** Feldnamen und IL-Versionen können sich jederzeit ändern. Deshalb:
  hinter einem Interface kapseln, Metadaten immer frisch ziehen (mit TTL-Cache), nie
  IL-Strings hart im Code.
- **Study-Limit je Abo.** Basic 2 · Essential 5 · Plus 10 · **Premium 25** · Ultimate 50
  Indikatoren pro Chart. Mehrere Symbole parallel = mehrere Chart-Sessions, ggf. mit
  Warteschlange. Im POC bewusst auf 12 gedeckelt (siehe Phase 0).
- **Rate Limits / IP-Sperren** bei aggressivem Polling. Ein Symbol-Abo halten und auf
  `du`-Updates hören ist deutlich sparsamer als wiederholtes Neuverbinden.
- **Zeitzonen.** TV liefert Unix-UTC; `switch_timezone` beeinflusst nur die Darstellung.
  Die aktuell offene Kerze wird laufend per `du` nachkorrigiert und darf nicht als final
  weiterverarbeitet werden.

---

## Teil B — POC-Plan für Cryptoseeker

**Ziel:** Die drei invite-only Indikatoren von BitBullTrading (*Anker Indikator*,
*Wellenanker*, *Liquidation Levels*) stehen für `BINANCE:BTCUSDT` 1h in Cryptoseeker
bereit, und ihre Werte bzw. Preisniveaus sind mit dem TradingView-Chart deckungsgleich.
Ein Built-in (RSI 14) dient als Referenzfall zum Einfahren der Pipeline.

### Phase 0 — Vorklärung — ENTSCHIEDEN (2026-09-20)

| Frage | Entscheidung |
|-------|--------------|
| Abo | **TradingView Premium** — 25 Indikatoren pro Chart, 8 Charts pro Tab |
| Limits im Client | **50 % des Abo-Defaults**: `MaxStudiesPerChartSession = 12`, `MaxParallelChartSessions = 4` |
| Zielindikatoren | **Invite-only von BitBullTrading**: Anker Indikator, Wellenanker, Liquidation Levels |
| ToS-Rahmen | App ist reiner **Eigenbedarf**, keine Weitergabe von Daten oder Zugang |

Die Limits gehören in `appsettings` und werden vom Client **hart durchgesetzt**
(Semaphore), nicht nur dokumentiert — so bleibt Luft für parallele TradingView-Nutzung
im Browser, und ein Fehler in einer Schleife kann den Account nicht ins Study-Limit
fahren.

#### Was diese Entscheidungen am Plan ändern

Ich habe die drei Indikatoren gegen den öffentlichen Skript-Index geprüft:

```
pubscripts-suggest-json?search=Wellenanker  -> 0 Treffer
pubscripts-suggest-json?search=bitbull      -> 0 Treffer
pubscripts-suggest-json?search=Anker        -> 4 Treffer, keiner von BitBullTrading
```

Daraus folgen drei konkrete Planänderungen:

1. **Keine Discovery über die API möglich.** Invite-only Skripte tauchen im
   öffentlichen Index nicht auf. `pineId` und `pineVersion` lassen sich **nur** aus dem
   authentifizierten Playwright-Mitschnitt gewinnen. Phase 1 ist damit nicht optional,
   sondern die Voraussetzung für alles Weitere — und muss für alle drei Indikatoren
   laufen.
2. **Die Pine-Facade prüft *keinen* Zugriff.** ⚠️ Eine frühere Fassung dieses Dokuments
   behauptete, invite-only Skripte bräuchten dort die Session-Cookies. **Das ist falsch,
   nachgemessen am 2026-09-20:** `translate/PUB;<hash>/<v>` liefert für alle drei
   BitBull-Indikatoren auch **völlig ohne Anmeldung** `HTTP 200` samt kompiliertem Code.
   Ein `HTTP 404` bedeutet nur „Skript existiert nicht", nicht „kein Zugriff".
   Die Berechtigung wird erst beim `create_study` über den WebSocket geprüft — dort
   zählt das Auth-Token. Der `PineFacadeClient` schickt die Cookies weiterhin mit
   (schadet nicht), darf daraus aber keine Zugriffsaussage ableiten.
3. **„Liquidation Levels" ist vermutlich kein Plot-Indikator.** Solche Skripte zeichnen
   Preisniveaus über `graphicsCmds` (`horizlines`, `dwglines`, `dwgboxes`, `dwglabels`)
   statt über eine Plot-Zeitreihe in `st`. Der ursprünglich geplante `st`-Parser reicht
   dafür nicht. Gleiches gilt möglicherweise für den Anker-Indikator (Labels/Linien).
   Phase 1 muss deshalb **zuerst klassifizieren**, welcher der drei Indikatoren Plots
   liefert und welcher Grafik-Objekte — davon hängt das Datenmodell in Phase 2/3 ab.

### Phase 1 — Protokoll-Recorder mit Playwright (1,5 Tage)

Neu: `tests/Mko.CryptoSeeker.PlaywrightTests/TradingViewProtocolRecorder.cs`

- `LaunchPersistentContextAsync` mit festem UserDataDir, `Headless = false` →
  Login einmalig manuell, Session bleibt erhalten.
- `page.WebSocket += ...` → `FrameSent`/`FrameReceived`, `~m~`-Frames dekodieren,
  als JSONL nach `artifacts/tv-protocol/<indikator>.jsonl`.
- **Auth-Token fällt dabei gratis ab:** der allererste gesendete Frame jeder
  Chart-Session ist `set_auth_token` und enthält das Token im Klartext. Der Recorder
  greift es dort ab — kein Nachbau des Login-Endpunkts nötig. Zusätzlich die Cookies
  `sessionid`/`sessionid_sign` exportieren (die braucht der Pine-Facade-Aufruf).
  Ablage in `dotnet user-secrets`.
- **Pro Indikator einmal durchspielen**: Chart auf `BINANCE:BTCUSDT` 1h, Indikator aus
  der eigenen Favoritenliste hinzufügen, Recording prüfen.

**Auswertung je Indikator — das ist das eigentliche Ziel der Phase:**

| Was | Woher |
|-----|-------|
| `pineId`, `pineVersion` | `create_study`-Frame, Feld `pineId` / `pineVersion` |
| alle Input-Werte | `create_study`-Frame, Felder `in_0…in_N` mit `v`/`f`/`t` |
| **Plots oder Grafik?** | Antwort-Frames: `st`-Array = Zeitreihe, `graphicsCmds` = gezeichnete Objekte |
| Plot-Namen / Spaltenreihenfolge | `metaInfo.styles[plot_N].title` aus der Pine-Facade |

**Ergebnis:** je Indikator ein Steckbrief (ID, Version, Inputs, Typ Plot vs. Grafik) +
Golden-File-Mitschnitt + gültiges Auth-Token. **Erst danach steht fest, wie umfangreich
Phase 2 wird** — reine Plot-Indikatoren sind deutlich billiger als Grafik-Indikatoren.

#### Stand: implementiert (2026-09-20)

In `tests/Mko.CryptoSeeker.PlaywrightTests/TradingView/`:

| Datei | Aufgabe |
|-------|---------|
| `TradingViewFrames.cs` | Dekodiert das `~m~`-Framing, verwirft Heartbeats |
| `StudyProfile.cs` | Baut je Study den Steckbrief; erkennt Plots vs. Grafik |
| `TradingViewWorkspace.cs` | Pfade für Mitschnitt, Browserprofil und Zugangsdaten |
| `TradingViewProtocolRecorder.cs` | Der Mitschnitt selbst + erneute Auswertung ohne Browser |
| `TradingViewInviteOnlyCheck.cs` | Prüft mit der Sitzung die Erreichbarkeit der Skripte |
| `ManualFactAttributes.cs` | Hält die Handarbeits-Tests aus normalen Läufen heraus |

**Bedienung**

```powershell
# 1. Mitschnitt (öffnet einen sichtbaren Browser)
$env:TV_RECORD = "1"
dotnet test tests/Mko.CryptoSeeker.PlaywrightTests --filter "FullyQualifiedName~Record_ChartSession"

# 2. Erneut auswerten, ohne Browser und ohne Netz
dotnet test tests/Mko.CryptoSeeker.PlaywrightTests --filter "FullyQualifiedName~Analyze_Latest_Recording"

# 3. Zugriff auf die invite-only Skripte prüfen (IDs gibt Schritt 1 aus)
$env:TV_PINE_IDS = "PUB;<hash>/<version>,..."
dotnet test tests/Mko.CryptoSeeker.PlaywrightTests --filter "FullyQualifiedName~InviteOnlyCheck"
```

Ohne gesetzte Variablen bzw. ohne vorhandenen Mitschnitt melden sich die Tests als
**übersprungen** — sie fallen also weder in CI noch bei einem normalen `dotnet test`
zur Last, und ein fehlender Mitschnitt gilt nicht als bestanden.

**Verifiziert gegen echte Daten:**

- Anonymer Referenzmitschnitt (`Volume@tv-basicstudies-241`): korrekt als `Plots`
  klassifiziert, 400 Zeilen × 4 Werte, Inputs gelesen.
- Einminütiger Lauf gegen `tradingview.com/chart`: 472 Frames, sechs Studies erkannt,
  `Volume@tv-basicstudies-277` mit 482 Zeilen als `Plots` klassifiziert.

**Dabei aufgefallen:** der echte Chart vergibt **zufällige Study-IDs** (`x2eri9`,
`O2pEix`) statt `st1`. Die Zuordnung von Antwortdaten zu Studies darf sich also nicht
auf Namensmuster verlassen — sie läuft jetzt über die aus `create_study` bekannten IDs
plus Strukturerkennung. Für Phase 2 heißt das: eigene IDs vergeben ist in Ordnung,
aber ein Parser, der `st*` erwartet, geht am echten Chart baden.

**Sicherheit:** Das Auth-Token wird beim Schreiben des Mitschnitts durch `<entfernt>`
ersetzt und landet ausschließlich in `%LOCALAPPDATA%\CryptoSeeker\tradingview-auth.json`
— außerhalb des Repositories. (`artifacts/` ist ohnehin gitignored, aber der Mitschnitt
soll auch weitergegeben werden können.)

**Robustheit:** Der Mitschnitt wird fortlaufend geschrieben, nicht erst am Ende, und
die Cookies werden im Sekundentakt nachgeführt. Grund: sobald das Browserfenster
geschlossen wird, ist der Playwright-Kontext tot — jeder Zugriff danach läuft in eine
`TargetClosedException`, und ein erst am Schluss geschriebener Mitschnitt wäre samt
der gesamten Handarbeit verloren. Das Schließen des Fensters ist der vorgesehene Weg,
den Lauf zu beenden, und lässt den Test nicht mehr scheitern.

#### Ergebnisse Phase 1 — ABGESCHLOSSEN (2026-09-20)

Alle drei Zielindikatoren sind erschlossen: ID, Version, sämtliche Eingaben und die Art
der Ausgabe stehen fest, und die Pine-Facade liefert zu jedem die vollständigen
Metadaten samt kompiliertem Code — **damit ist bewiesen, dass Phase 2 ohne Browser
auskommt.** (Die Metadaten gibt es sogar ohne Anmeldung, siehe die Korrektur oben; den
Browser braucht es allein, um die IDs überhaupt zu erfahren und die Sitzung für
`create_study` zu bekommen.)

| Indikator | pineId | Ver. | Inputs | Ausgabe |
|-----------|--------|------|--------|---------|
| **Anker Indikator** | `PUB;90a5affba81340beb6af7f362e0e475f` | 2.0 | 82 | `PlotsAndGraphics` |
| **Wellenanker** | `PUB;b348aa79a4b74c4a8b7ee143b1faa14e` | 2.0 | 62 | `PlotsAndGraphics` |
| **Liquidation Levels** | `PUB;182c0c2967c8473db70ef4b4cc4cb1dd` | 1.0 | 18 | **`Graphics`** |

**Anker Indikator** — 40 Plot-Spalten, 26 davon benannt: `Daily VWAP`, `Weekly VWAP`,
`Monthly VWAP`, `ATH VWAP`, `ATL VWAP`, `EMA 21/50/200`, `CVD`, `Bull/Bear Engulfing`,
`Daily VWAP – First Touch`, `🟢 LONG Setup – Engulfing AM VWAP` und weitere.
Grafik: `dwgboxes`, `dwglabels`, `dwglines`, `dwgpolylines`.

**Wellenanker** — 43 Plot-Spalten, 26 benannt: `Welle Fläche`, `Welle Linie`,
`Signallinie`, `Geldfluss`, `Long-/Short-Punkt`, `Extrem Long/Short`,
`Divergenz (Long + Short)`, `Sammelalarm (alles)` und weitere.
Grafik: `dwglines` (Divergenzlinien), `dwgtables` (Panel).

**Liquidation Levels** — **keine Plots, ausschließlich `dwglines`.** Die Vermutung aus
Phase 0 hat sich exakt bestätigt: ein reiner Zeichen-Indikator, dessen Ergebnis aus
Preisniveaus besteht, nicht aus einer Zeitreihe.

**Was das für Phase 2 festlegt:**

1. Der **Grafik-Parser ist Pflicht**, nicht optional — ohne ihn liefert *Liquidation
   Levels* überhaupt nichts, und die beiden anderen wären unvollständig.
2. Zu unterstützende Objektarten: `dwglines`, `dwgboxes`, `dwglabels`, `dwgpolylines`,
   `dwgtables`.
3. Beide Datenpfade in `TvStudyResult` sind bestätigt richtig: zwei Indikatoren füllen
   `Bars` **und** `Graphics`, einer nur `Graphics`.

**Nebenbefund zur Spaltenzuordnung:** `metaInfo.styles` benennt nur 26 der 43 Plots —
die übrigen sind Colorer und Füllungen ohne eigenen Titel. Die Schlüssel sind nicht
lückenlos (`plot_0`, `plot_2`, `plot_4`, …). Der Parser muss also über die Position im
`v`-Array gehen (`v[i]` → `plot_{i-1}`) und den Titel nur zur Beschriftung nachschlagen,
nicht zur Zuordnung.

**Bestätigt: invite-only Skripte lassen sich nicht aufzählen.** Geprüft mit gültiger
Session: `pine-facade/list?filter=saved` liefert nur eigene Skripte,
`filter=invite_only` und `filter=saved_and_invite_only` werden mit `HTTP 400` abgelehnt,
`pubscripts-suggest-json?search=Anker Indikator` bleibt leer. Jeder invite-only
Indikator muss einmal von Hand im Chart aufgezeichnet werden.

**Praxishinweis zum Mitschnitt:** Es zählt nur, was während des Laufs neu hinzugefügt
wird oder mit dem geladenen Chart mitkommt. Ein leeres Chart und die Indikatoren von
Hand hinzuzufügen ist der verlässlichste Weg — im Mitschnitt sind die manuellen
`create_study`-Frames dann klar an ihrem Zeitstempel zu erkennen (hier bei +29 s und
+54 s, während der Chart-Ladevorgang in den ersten 4 s liegt).

Invite-only Skripte stehen im Indikatoren-Dialog in einem eigenen Reiter („Nur auf
Einladung"), nicht in der allgemeinen Suche. Liegen sie in einem gespeicherten Layout,
lässt sich dieses über `TV_CHART_URL` direkt laden.

### Phase 2 — TradingView-Client-Bibliothek (3–4 Tage)

Neu: `services/Mko.CryptoSeeker.Services.TradingViewClient/` (net10.0, keine Fremdpakete)

| Datei | Aufgabe |
|-------|---------|
| `TradingViewProtocol.cs` | Frame-Encode/Decode, `~h~`-Heartbeat |
| `TradingViewSocketClient.cs` | `ClientWebSocket`, Receive-Loop, Reconnect mit Backoff |
| `TradingViewChartSession.cs` | `resolve_symbol` / `create_series` / `create_study` / `request_more_data`, je Anfrage ein `TaskCompletionSource`; **Semaphore auf `MaxStudiesPerChartSession`** |
| `TradingViewSessionPool.cs` | begrenzt parallele Chart-Sessions auf `MaxParallelChartSessions` |
| `PineFacadeClient.cs` | `HttpClient` **mit Session-Cookies** → `translate/{pineId}/{version}`, metaInfo → Inputs + Plotnamen, `MemoryCache` mit TTL; HTTP 404 → `TradingViewAccessDeniedException` |
| `StudyPlotParser.cs` | `st`-Array → Zeitreihe |
| `StudyGraphicsParser.cs` | `graphicsCmds` → Levels/Zonen/Labels (**nur falls Phase 1 das zeigt**) |
| `Models/TvStudyDefinition.cs` | `PineId`, `Version`, `Inputs`, `PlotNames` |
| `Models/TvStudyBar.cs` | `DateTime TimeUtc`, `decimal?[] Values` |
| `Models/TvStudyGraphics.cs` | `HorizontalLines`, `Boxes`, `Labels` — Preisniveau + Zeitspanne + Text |

Contract neu: `contracts/Mko.CryptoSeeker.Contracts.TickerService/ITradingViewIndicatorClient.cs`

```csharp
Task<TvStudyResult> GetStudyAsync(
    string symbol, string interval, int barCount,
    TvStudyRequest study, CancellationToken ct);
```

`TvStudyResult` trägt **beide** Ausprägungen: `Bars` (Zeitreihe) und `Graphics`
(Preisniveaus). Welche gefüllt ist, hängt am Indikator — für „Liquidation Levels"
voraussichtlich `Graphics`, für den RSI-Referenzfall `Bars`.

Auth über `ITradingViewAuthProvider` (user-secrets / Umgebungsvariable): liefert
Auth-Token für den Socket **und** Cookies für die Pine-Facade. Ohne gültiges Token
sind die invite-only Indikatoren nicht erreichbar — der Client wirft dann eine klare
Ausnahme mit dem Hinweis, Phase 1 erneut zu fahren, statt stillschweigend leere Werte
zu liefern. (Abgelaufene Sessions sind hier der wahrscheinlichste Dauerärger.)

#### Stand Phase 2/3 — IMPLEMENTIERT (2026-09-20)

Abweichend vom ursprünglichen Plan liegt die Bibliothek **nicht** im Cryptoseeker, sondern
im CryptoManager-Server: dort besitzt genau ein Prozess die TradingView-Sitzung, und Web-UI,
MAUI-App und der Cryptoseeker-POC bekommen später dieselben Werte aus derselben Quelle.

**Server — `CryptoManager.Net.Server/CryptoManager.Net/TradingView/`**

| Datei | Aufgabe |
|-------|---------|
| `TradingViewOptions.cs` | Konfiguration inkl. der halbierten Limits |
| `TradingViewProtocol.cs` | `~m~`-Framing, Heartbeat, Intervall-Übersetzung |
| `PineColor.cs` | CSS-Farbe → gepacktes ARGB |
| `TradingViewAuthTokenProvider.cs` | erneuert das 4-Stunden-Token aus den Cookies, mit JWT-Ablaufprüfung |
| `PineFacadeClient.cs` | Metadaten + kompilierter Code, `MemoryCache`, 404 → `TradingViewAccessDeniedException` |
| `StudyGraphicsParser.cs` | `dwglines`/`dwgboxes`/`dwglabels`/`dwgpolylines` → Preisniveaus |
| `TradingViewChartSession.cs` | eine Anfrage: verbinden, Serie, Study, einsammeln, trennen |
| `TradingViewStudyService.cs` | öffentliche API, Session-Semaphore, Timeout |
| `TradingViewModels.cs` | `TvStudyRequest`/`TvStudyResult`/`TvStudyBar`/`TvPriceLevel` |

Dazu `Controllers/TradingViewController.cs` (`GET /TradingView/study`, `GET /TradingView/script`),
vier neue `ApiErrors`, die Registrierung in `Program.cs` und der `TradingView`-Abschnitt in
`appsettings.json`.

**Einrichtung:** `AuthToken` und `CookieHeader` bleiben in `appsettings.json` leer und gehören
in User-Secrets bzw. Umgebungsvariablen (`TradingView__AuthToken`, `TradingView__CookieHeader`).
Beide liefert der Playwright-Recorder aus Phase 1.

```powershell
.\tools\Update-TradingViewSession.ps1
```

Das Skript prüft die konfigurierte Sitzung, **startet bei Bedarf selbst den Playwright-Recorder**
(sichtbarer Browser, Anmeldung von Hand), schreibt das Ergebnis in die User-Secrets des
Server-Projekts und verifiziert es. Läuft die Sitzung noch, tut es nichts. `-Force` erzwingt eine
Neuaufzeichnung, `-NoRecord` prüft nur.

##### Token vs. Cookies — der wichtige Unterschied

Gemessen an einer echten Sitzung: **das Auth-Token ist ein JWT mit genau vier Stunden Laufzeit**
(`iat` 14:13 → `exp` 18:13). Ein einmal gespeicherter Token wäre also noch am selben Nachmittag
wertlos. Die **Cookies** halten dagegen lange.

Deshalb gilt:

- **Cookies = das dauerhafte Geheimnis.** Nur sie stammen aus dem Playwright-Lauf.
- **Token = daraus abgeleitet.** `TradingViewAuthTokenProvider` zieht sich bei Bedarf einen
  frischen Token aus der Chart-Seite (`https://www.tradingview.com/chart/`, Feld `auth_token` im
  HTML) und erneuert ihn fünf Minuten vor Ablauf. Verifiziert: mit einem bereits abgelaufenen
  gespeicherten Token laufen Wellenanker und Liquidation Levels weiterhin fehlerfrei.

Playwright wird damit nur noch gebraucht, wenn die **Cookies** sterben — nicht alle vier Stunden.

Das Prüfkriterium des Skripts ist entsprechend die Anmeldung der Cookies
(`https://www.tradingview.com/` liefert `class="is-authenticated"` bzw. `is-not-authenticated`),
**nicht** die Pine-Facade: die gibt invite-only Skripte auch anonym heraus und taugt als Test nicht.

Nebenbei liefert das JWT die Kontolimits und bestätigt die halbierte Konfiguration:
`plan: pro_premium`, `max_studies: 25`, `max_charts: 8`, `max_connections: 50`.

**Der Server macht das nicht von selbst:** er läuft headless (und in Azure), wo ein interaktiver
Browser-Login weder möglich noch erwünscht ist. Das Erneuern der Sitzung bleibt ein bewusster,
lokaler Schritt — genau dieses Skript.

##### Auf einem neuen Rechner

Im Cryptoseeker selbst gibt es **keinen** TradingView-Login — die App spricht nur mit dem Server,
und nur der Server hält die Sitzung. Was zu tun ist, hängt daran, welchen Server sie anspricht:

| `ServerUrl` zeigt auf … | zu tun |
|---|---|
| einen Server, der die Sitzung schon hat | **nichts** — der Seeker holt die Indikatoren von dort |
| einen lokalen Server auf dem neuen Rechner | einmal `.\tools\Update-TradingViewSession.ps1` |

Das Skript installiert den Playwright-Browser bei Bedarf selbst (rund 150 MB, einmalig) — ein
frischer Checkout braucht sonst nichts außer dem .NET-SDK. Die Anmeldung erfolgt im sichtbaren
Browser von Hand; das Chromium-Profil ist rechnergebunden, eine bestehende Sitzung von einem
anderen Rechner hilft also nicht.

⚠️ **Für einen veröffentlichten Server gelten User-Secrets nicht** — die liest ASP.NET Core nur in
`Development`. Dort kommt die Konfiguration aus Umgebungsvariablen:

```
TradingView__CookieHeader=<Cookies>
```

Das Token muss **nicht** mitverteilt werden; der Server erzeugt es sich aus den Cookies.

Der Token gehört **nicht** in die Cryptoseeker-`AppConfiguration`: dort liest ihn niemand. Der
Cryptoseeker spricht ausschließlich über `ServerUrl` mit dem Server, und nur der Server hält
die TradingView-Sitzung — genau deshalb liegt die Brücke serverseitig.

**Live verifiziert (2026-09-20), `BINANCE:BTCUSDT` 1h, 300 Kerzen:**

| Indikator | Ergebnis |
|-----------|----------|
| RSI (`STD;RSI`) | 400 Zeilen, `RSI 48,24` / `RSI-based MA 42,41` |
| Wellenanker | 400 Zeilen + 104 Linien; `Welle Fläche −22,66`, `Geldfluss −19,79` |
| Anker Indikator | 400 Zeilen + 22 Objekte (10 Boxen, 8 Labels wie „50 EMA", 2 Linien, 2 Polylinien); `Weekly VWAP 78 095`, `EMA 50 80 339`, `CVD 54 484` |
| Liquidation Levels | **0 Zeitreihen-Zeilen, 503 gezeichnete Linien** |

**Zwei Fehler, die erst der Live-Lauf gezeigt hat:**

1. **Farben.** Die Pine-Facade meldet Farb-Defaults als CSS-Text (`rgba(0,230,119,0.85)`),
   `create_study` akzeptiert aber nur gepacktes ARGB. Der Text führt serverseitig zu
   `NumberFormatException` und die Study startet nie. `PineColor` rechnet um — verifiziert am
   Mitschnitt: `rgba(0,230,119,0.85)` reist als `3648513536` = `0xD900E677`.
2. **Overflow.** Indikatoren markieren „kein Wert" nicht nur mit `NaN`, sondern auch mit
   riesigen Sentinel-Zahlen. `double.IsFinite` allein reicht nicht, `decimal` läuft über;
   jetzt wird zusätzlich der Wertebereich geprüft.

**UI — nur Cryptoseeker ChartV4**, wie abgestimmt:
`controls/Mko.CryptoSeeker.Controls.Ticker/Pages/ChartV4.TradingView.cs` (neue Partial-Klasse),
Dropdown und Statuszeile in `ChartV4.razor`, `GetTradingViewStudyAsync` im
`CryptoManagerRestClient`. Plots landen als Linien in einer eigenen Pane (Index 3),
gezeichnete Niveaus als Preislinien auf der Kerzen-Pane — bei 503 Linien werden die dem
letzten Close nächstgelegenen 40 gezeigt, sonst ist von den Kerzen nichts mehr zu sehen.

**Nicht verifizierbar auf dieser Maschine:** Die Server-Projektmappe verweist auf ein
Nachbar-Repo `C:\dev\Privat\CryptoTools\Bitunix.Net`, das hier fehlt — der Server ließ sich
deshalb nicht bauen. Die TradingView-Bibliothek wurde stattdessen isoliert kompiliert und
gegen die echte API ausgeführt (Ergebnisse oben). Controller und DI-Registrierung sind damit
**nicht** compilergeprüft und sollten beim ersten Build auf einer vollständigen Maschine
gegengelesen werden.

#### Nachträge (2026-09-21)

**Rendering in Cryptoseeker korrigiert.** `PushTradingViewLevelsAsync` zeichnete Preisniveaus
über `_candleSeries.CreatePriceLine(...)`, das in Lightweight Charts immer über die gesamte
sichtbare Chartbreite läuft und ein Achsenlabel trägt — sichtbar als gleichmäßige graue
Strichleiter, ganz anders als TradingViews eigene Heatmap-Darstellung (Screenshot-Vergleich in
`temp/Cryptoseeker.docx`). Jetzt eine eigene, zeitlich begrenzte `LineSeries` pro Level
(`From`/`To`, die schon immer im Modell steckten, wurden vorher schlicht ignoriert), Farbe direkt
von TradingView statt Grau-Fallback, Anzeigelimit 40 → 120.

**SQLite-Cache für Metadaten und Study-Ergebnisse.** Neu: `TradingView/TradingViewCache.cs` —
persistiert `PineFacadeClient`s Metadaten-Cache (`MetadataCacheMinutes`) und die Study-Ergebnisse
(neu: `StudyCacheSeconds`, 30s Default) in SQLite statt nur `IMemoryCache`/HTTP-`[ResponseCache]`,
damit ein Server-Neustart nicht wieder kalt startet. Bewusst **kein** neues `TrackerContext`-Schema
(EF Core/SQL Server) — das wäre unpassend für einen reinen, verwerfbaren Cache — sondern derselbe
handgerollte `Microsoft.Data.Sqlite`-ADO.NET-Stil wie `CoinMonsterMaui.Net`s eigene Caches
(`CandleCache`/`IndicatorCache`/`CoinMetadataCache`), nur in einer eigenen Datei
(`App_Data/tradingview-cache.db`, Pfad via `TradingViewOptions.CacheDbPath`) — es gibt zwischen
Server- und MAUI-Prozess nichts Physisches zu teilen, nur denselben Stil.

**History-Paging für Backtesting (`request_more_data`).** `TvStudyRequest` hat jetzt
`HistoryBars` (Controller-Parameter `historyBars`, Cap `_maxHistoryBars = 200_000`). Am
Mitschnitt verifiziert (`artifacts/tv-protocol/session-20260920-224400.jsonl` Zeile 33ff.):
`request_more_data(cs, "sds_1", N)` löst `series_loading` → `timescale_update` (ältere Bars mit
**negativen** `i`-Indizes, z.B. `-41..-1`) → `series_completed` → für die eine angehängte Study
erneut `study_loading` → `du` → `study_completed` aus — derselbe Zyklus wie beim Erstladen, kein
separates Protokoll. `TradingViewChartSession` paged jetzt in `HistoryPageSize = 5000`er Blöcken,
bis entweder `HistoryBars` erreicht ist oder eine Seite weniger Bars liefert als angefragt (Anfang
der verfügbaren Historie). Bewusst **nur für Indikatoren mit echter Bar-Zeitreihe** gedacht
(Anker Indikator, Wellenanker) — „Liquidation Levels" hat keine Plots, History-Paging würde dort
nur mehr Kerzen und gezeichnete Levels bringen, keine zusätzlichen Auswertungsdaten.
`TradingViewCache`s Study-Schlüssel wurde um `HistoryBars` erweitert, sonst würde ein kurzer und
ein langer Abruf sich gegenseitig im Cache überschreiben.

**Noch offen (nächster Schritt für Backtesting):** ein dauerhafter, MAUI-seitiger Cache für die
per-Bar-Werte dieser Indikatoren (analog `CandleCache`: Lückenerkennung über
`GetEarliestOpenTimeAsync`/`GetLatestOpenTimeAsync`, Nachladen nur der fehlenden Bereiche via
`historyBars`). Der neue SQLite-Cache im Server ist bewusst kurzlebig (Sekunden/Minuten) und kein
Ersatz dafür.

#### Nachträge (2026-09-21, Fortsetzung)

**Lokaler Indikator-Cache entfernt.** `CoinMonsterMaui.Net.Data.IndicatorCache` (SQLite-Cache für
die selbst berechneten Indikatoren DEMA/RSI/MACD/VWAP/...) wurde gelöscht — `GetAsync` wurde
nirgendwo aufgerufen, der Cache existierte nur als Fire-and-forget-Write ohne jeden Leser.
`IndicatorCachePayload` (der In-Memory-Ergebnistyp) bleibt unverändert bestehen, nur die
Disk-Persistierung ist weg. `AppIndicatorDataProvider`s eigene In-Memory-Memoization deckt das
einzige tatsächlich existierende Zugriffsmuster bereits ab.

**MAUI-seitiger TradingView-Bar-Cache implementiert.** Neu in `CoinMonsterMaui.Net`:
`Data/TradingViewIndicatorCache.cs` (Tabellen `TradingViewBars` — Key `(Symbol, IntervalMinutes,
PineId, PineVersion, OpenTime)`, und `TradingViewScripts` für Plot-Metadaten pro Skript-Version,
beides in derselben `candles.db`), `Services/Rest/TradingViewService.cs` (ruft `TradingView/study`
serverseitig auf, inkl. `historyBars`) und `Services/ChartAdapters/AppTradingViewIndicatorProvider.cs`
(verbindet beides: liest den Cache, backfillt nur die fehlende Lücke über `historyBars`, schreibt
zurück). Bewusst **nicht** in eine UI-Seite verdrahtet — es gibt noch keine Backtesting-Seite, das
ist die Grundlage dafür.

**Plot-Stil-Metadaten für „genau wie TradingView"-Rendering.** Die Pine-Facade liefert pro Plot-Spalte
weit mehr als einen Titel: `metaInfo.plots[i].type` (line/shapes/colorer/alertcondition),
`metaInfo.defaults.styles[id]` (Farbe, Linienbreite, numerischer Pine-Plot-Stil bzw. Shape-String)
und `metaInfo.styles[id]` (Titel, und bei Shapes die Größe "tiny"/"small"). Live gegen Wellenanker
verifiziert (`PUB;b348aa79a4b74c4a8b7ee143b1faa14e@2.0`, direkter Pine-Facade-Abruf, 2026-09-21): von
43 Spalten sind 6 "line" (2 davon Pine-Stil 4 = Fläche — „Welle Fläche"/„Geldfluss", der Rest Stil 0
= Linie), 13 "shapes" (`shape_circle`/`shape_diamond`, Größe „tiny" oder „small" — genau die
kleiner/größer-Punkt-Unterscheidung), 13 "colorer" (färben nur eine andere Spalte pro Bar um, keine
eigene Serie) und 7 "alertcondition" (kein Wert, nur ein Alarm-Trigger).

Neu: `PinePlot`/`ApiTradingViewPlot` (Server, MAUI, CryptoSeeker-Dto je eine Kopie) tragen das jetzt
positional zu `PlotNames`/`Bars[].Values` mit. `ChartV4.TradingView.cs` rendert entsprechend:
"line" mit Pine-Stil 4 → `AreaSeries`, sonst `LineSeries` (mit echter Default-Farbe/-Breite statt
fixer 4-Farben-Palette); "shapes" → `SeriesMarkerPrice`-Marker (Größe skaliert von Pine tiny=0.5 bis
huge=2.5, `AtPriceMiddle` positioniert exakt am Indikatorwert); "colorer"/"alertcondition" → gar
nicht gerendert. Einzige bekannte Abweichung: Lightweight Charts kennt keine Raute — `shape_diamond`
(bei Wellenanker die beiden "Extrem Long/Short"-Signale) wird als Quadrat angenähert.

### Phase 3 — Verdrahtung in Cryptoseeker (1,5 Tage)

**Pfad A — Zeitreihen-Indikatoren (RSI-Referenz, ggf. Wellenanker):**

- `Candle` bekommt zusätzlich `Dictionary<string, decimal?> ExternalIndicators`
  (Key z. B. `"TV:PUB;<hash>:Wellenanker"`). **`IndicatorTypeEnum` bleibt unverändert** —
  ein geschlossenes Enum passt nicht zu beliebigen TV-Skripten.
- `TradingViewIndicatorMerger`: joint `TvStudyBar` per `OpenTime` (UTC) auf die
  vorhandenen `Candle[]`; letzte, noch offene Kerze wird markiert.
- Optionales Mapping bekannter Plots auf `IndicatorTypeEnum` (z. B. `plot_0` → `RSI_14`)
  hinter einem Schalter `IndicatorSource: Local | TradingView`. Damit können
  `ChecksRsi` / `ChecksMacd` **ohne Codeänderung** gegen TV-Werte laufen — und man sieht
  sofort, ob sich die Signale unterscheiden.

**Pfad B — Level-Indikatoren (Liquidation Levels, ggf. Anker):**

- Preisniveaus gehören **nicht** an die einzelne Kerze — sie sind Objekte mit Preis,
  Gültigkeitsspanne und Label. Eigenes Modell `TvPriceLevel` neben `Candle[]`, nicht
  hineingequetscht.
- Merge nur zeitlich: welche Levels waren zum Zeitpunkt einer Kerze aktiv.
- Für Signal-Checks später interessant: Abstand des Close zum nächsten Level.

**Gemeinsam:**

- Console-App: `tv-study BINANCE:BTCUSDT 60 "<pineId>"` → Tabelle der letzten 20 Werte
  bzw. Liste der aktiven Levels.

### Phase 4 — Verifikation (1 Tag)

- **Abgleich gegen den Chart, je Indikator:** Werte bzw. Levels aus dem POC gegen den
  TradingView-Chart am selben Symbol/Timeframe, Toleranz dokumentieren. Das ist bei
  invite-only Indikatoren der einzig mögliche Abgleich — eine zweite Quelle gibt es
  nicht, der Code ist geschlossen.
- **RSI-Referenzfall:** TV-RSI vs. `NetTrader.Indicator`-RSI über 300 Kerzen — zeigt
  die systematische Abweichung zwischen TradingView und lokaler Berechnung.
- **Offline-Test:** Golden-Files aus Phase 1 gegen den .NET-Parser, ohne Netzzugriff.
- **Limit-Test:** 12 Studies in einer Session anfordern, prüfen dass die 13. sauber
  abgewiesen statt an TradingView geschickt wird.
- Verhalten bei `study_error`, abgelaufener Session, Reconnect, Timeout.

### Definition of Done

1. Alle drei BitBull-Indikatoren liefern über `tv-study` Daten für `BINANCE:BTCUSDT` 1h.
2. Werte bzw. Levels stimmen mit dem TradingView-Chart überein (Abweichung dokumentiert).
3. RSI-Referenzfall läuft über denselben Pfad und ist gegen die lokale Berechnung
   verglichen.
4. Study- und Session-Limits werden clientseitig erzwungen und sind getestet.
5. Abgelaufene Session führt zu einer klaren Fehlermeldung, nicht zu leeren Werten.
6. Parser-Tests laufen offline grün.
7. Bekannte Grenzen (Limits, ToS/Eigenbedarf, Instabilität) sind im Repo festgehalten.

**Aufwand gesamt: ca. 7–8 Tage** (vorher 5–6; +1 Tag Grafik-Parser, +1 Tag für drei
statt einen Indikator).

### Offene Entscheidungen

1. **Einsatzgebiet:** nur Anzeige im Cryptoseeker, oder sollen TV-Werte auch
   Signal-Checks/Bot-Entscheidungen speisen? Letzteres macht die Verfügbarkeit von
   TradingView zur Laufzeitabhängigkeit — bei invite-only Indikatoren gibt es
   **keinen lokalen Fallback**, weil der Code geschlossen ist. Dann braucht es eine
   bewusste Regel, was der Bot tut, wenn TradingView nicht liefert.
2. **Aktualisierungsintervall:** einmalige Abfrage je Analyse, oder dauerhaftes Abo mit
   `du`-Updates? Letzteres ist sparsamer, hält aber eine Session offen.

---

## Quellen

- [Mathieu2301/TradingView-API](https://github.com/Mathieu2301/TradingView-API) — vollständigste OSS-Referenz (Protokoll, Pine-Facade, Studies)
- [ch99q/twc](https://github.com/ch99q/twc) — TypeScript-Client, WebSocket + Screener
- [mrme000m/tvcli](https://github.com/mrme000m/tvcli) — Go-Client, Pine-Facade + Study-Lifecycle
- [tradingview-rs](https://crates.io/crates/tradingview-rs) — Rust, eigene Pine-Skripte
- [vlad-yeghiazaryan/tradingView-websocket-api](https://github.com/vlad-yeghiazaryan/tradingView-websocket-api) — minimale Python-Referenz
- [tradingview-ta](https://pypi.org/project/tradingview-ta/) — Scanner-API (HTTP), Alternative ohne WebSocket
- [TradingView: Private invite-only scripts](https://www.tradingview.com/support/solutions/43000615189-private-invite-only-scripts/) — Zugriffsmodell, Closed Source
- [TradingView Plan Comparison 2026](https://chartwisehub.com/tradingview-plan-comparison/) — Indikator-Limits je Abo
