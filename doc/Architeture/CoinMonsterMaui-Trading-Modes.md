# CoinMonsterMaui.Net: Standalone- vs. Server-Trading-Modus

> Analyse-Stand: 2026-09-12. **Umsetzungsstand 2026-10-31: teilweise umgesetzt, nicht getestet.**
>
> | Punkt | Stand im Code |
> |---|---|
> | 1. `ITradingClient` | Umgesetzt: `CryptoManager.Net.Trading.Abstractions/ITradingClient.cs`, `DirectExchangeTradingClient`, `ServerTradingClient` |
> | 2. Auth & sichere Speicherung | Umgesetzt: `Auth/SecureStorageAuthStore.cs`, `Auth/StandaloneApiKeyStore.cs` |
> | 3. `ConnectionMode` in `AppConfiguration` | Umgesetzt, Auswahl auf der Seite `Account`; `MauiProgram` wählt den Client bei jedem Resolve neu |
> | 4. Marktdaten-Abstraktion (Standalone) | Offen: Bid/Ask im Order-Panel sind nur aus dem letzten Preis geschätzt, keine Tick-/Lot-Regeln je Symbol |
> | 5. Copytrading-/Signal-Dialoge auslagern | Offen |
> | 6. Trading-UI | Teilweise: Order-Panel mit Risikoregeln vorhanden. Im Standalone-Modus ruft „Senden“ `PlaceFuturesOrderAsync` auf (echte Order). Im Server-Modus sind Futures-Orders gesperrt (`SupportsFuturesOrders = false`), weil der Server nur Spot-Orders eröffnen kann. Anzeige von offenen Orders/Positionen fehlt. |
>
> **Bisher wurde aus dem Order-Panel keine echte Order getestet.** Vor dem ersten Einsatz im Standalone-Modus
> mit einem Testnet-Key oder einem minimalen Betrag prüfen.

## Anforderung

- **Standalone-Modus**: CoinMonsterMaui.Net soll komplett ohne CryptoManager.Net-Server nutzbar sein. Der
  Nutzer verbindet sich direkt mit einer Börse (eigener API-Key, lokal gespeichert) und tradet dort.
- **Server-Modus**: Alternativ kann sich der Nutzer aus CoinMonsterMaui.Net heraus an einem
  CryptoManager.Net-Server-Konto anmelden. Statt einer direkten Börsenverbindung wählt er dann einen der
  server-seitig verwalteten API-Keys und tradet darüber.
- Ist **Copytrading** aktiviert, tradet der Nutzer in der App nur auf dem Master-Konto, der Server spiegelt
  das automatisch auf mehrere Kind-Konten/Börsen gleichzeitig.
- **Copytrading** und **Signal-Trading** funktionieren nur in Verbindung mit dem Server, sollen aber aus
  CoinMonsterMaui.Net heraus konfigurierbar sein.

## Bestehende Server-Architektur (Rechercheergebnis)

Relevante Fakten aus dem aktuellen Code, die die Entscheidung unten begründen:

- **API-Keys**: Entity `UserApiKey` (`CryptoManager.Net.Server/CryptoManager.Net.Database/Models/UserApiKey.cs`)
  mit `Exchange, Key, Secret, Pass, IsDefault, ...`, verwaltet über `Controllers/ApiKeysController.cs`.
  **Key/Secret/Pass liegen aktuell im Klartext** in der DB (keine Verschlüsselung - im Unterschied zu den
  Telegram-Bot-Tokens bei Signal-Trading, die über `Signals/SignalSourceConfigProtector.cs` verschlüsselt
  werden). Unabhängig von diesem Vorhaben ein bestehendes Sicherheits-Thema, das separat angegangen werden
  sollte.
- **Order-Ausführung**: läuft über das NuGet-Paket `CryptoClients.Net` (CryptoExchange.Net SharedApis) via
  `IExchangeRestClient`/`ExchangeUserClientProvider` - kein Server-eigenes Protokoll. `OrdersController.cs`
  nutzt das für einfache Orders direkt; Copytrading nutzt zusätzlich `IChildTradingClientFactory` →
  `SdkChildTradingClient` für Fälle, in denen SharedApis nicht ausreicht (native Bybit/Bitget/Bitunix-Pfade).
- **Copytrading**: reiner Server-Background-Service (`Copytrading/CopyEngineService.cs`), reagiert auf
  Master-Events (`MasterTrackerService`) und führt über `CopyTradeExecutor` + `IChildTradingClientFactory`
  auf den Kindkonten aus. Ein Client konfiguriert nur (Gruppen/Links CRUD über `Controllers/CopyController.cs`,
  UI: `Services/Rest/CopyService.cs`, `Dialogs/CopyGroupDialog.razor`, `CopyLinkDialog.razor`) - keine eigene
  Mirror-Logik nötig.
- **Signal-Trading**: gleiches Muster (`Signals/SignalEngineService.cs` orchestriert, Client konfiguriert nur
  über `SignalsController.cs`/`SignalSourcesController.cs` und die entsprechenden UI-Dialoge).
- **Auth**: JWT + HttpOnly-Refresh-Cookie (`Auth/JwtService.cs`, `Auth/AuthService.cs`,
  `Controllers/UsersController.cs`). Die Web-UI (`CryptoManager.Net.UI`) speichert das JWT in `localStorage`
  via JS-Interop (`Authorization/AuthStateProvider.cs`) - **WASM-only, für MAUI nicht nutzbar**.
- **Bereits gelöstes Vorbild**: `CryptoSeeker.Net`s MauiClient hat dieses Problem schon gelöst -
  `Auth/SecureStorageAuthStore.cs` (JWT via `SecureStorage.Default`) + `Internal/JwtAuthDelegatingHandler.cs`
  (hängt den Bearer-Token an, macht bei 401 automatisch `POST users/refresh`). Fertiges, portierbares Muster.
- **UI-Seiten** (Config/Copytrading/Signal-Dialoge): reines MudBlazor + `HttpClient`-Services, keine
  Browser-only-Abhängigkeiten - außer eben `AuthStateProvider`/`CookieHandler` (nutzt die WASM-only Methode
  `SetBrowserRequestCredentials`). `Services/Stream/StreamService.cs` nutzt normales `ClientWebSocket`, kein
  JS-Interop - direkt wiederverwendbar.
- `CryptoManager.Net.UI.csproj` ist `Sdk="Microsoft.NET.Sdk.BlazorWebAssembly"` - eine MAUI-BlazorWebView-App
  kann davon nicht direkt Komponenten referenzieren. Wiederverwendbare Teile müssen in eine
  `Microsoft.NET.Sdk.Razor`-Bibliothek extrahiert werden (gleiches Muster wie `CryptoManager.Net.Charts`).

## Nötige Architektur-Anpassungen

### 1. Neue Abstraktion `ITradingClient`

Analog zu `IChartDataProvider` (bereits etabliert für Chart-Daten), mit zwei Implementierungen:

- **`DirectExchangeTradingClient`** (Standalone) - nutzt `CryptoClients.Net` direkt mit lokal gespeichertem
  API-Key. Das ist derselbe Code-Pfad, den der Server für einfache Orders selbst nutzt (`OrdersController`) -
  kein Reimplementieren, nur direkter statt server-vermittelter Aufruf.
- **`ServerTradingClient`** (Server-Modus) - dünner HTTP-Client gegen `OrdersController`/`ApiKeysController`
  etc. (wie `OrderService` in CryptoManager.Net.UI), mit JWT-Auth.

### 2. Auth & sichere Speicherung

- `SecureStorageAuthStore`/`JwtAuthDelegatingHandler` aus CryptoSeeker.Net nach CoinMonsterMaui.Net
  portieren/anpassen.
- Für den Standalone-Modus: API-Key/Secret ebenfalls über `SecureStorage.Default` - **niemals** in
  `AppSettings.json` (dort höchstens "welche Börse ist konfiguriert", nie das Secret selbst).

### 3. `AppConfiguration` erweitern

Neuer `ConnectionMode` (Standalone / ServerAccount) plus je nach Modus:
- Standalone: gewählte Börse + Verweis auf den SecureStorage-Eintrag.
- ServerAccount: aktiver `UserApiKey`/Account (vergleichbar mit `AccountResolver.ResolveDefaultAsync`
  server-seitig).

Moduswechsel zur Laufzeit ist möglich, aber deutlich aufwändiger (DI-Registrierungen sind aktuell einmalig in
`MauiProgram.CreateMauiApp()` fest verdrahtet). Für den ersten Wurf bewusst vereinfachen: Moduswechsel
erfordert einen Neustart der App.

### 4. Marktdaten-Abstraktion für den Standalone-Fall

`SymbolService`/`KlineService` sprechen aktuell fest mit dem CryptoManager.Net-Server. Für den serverlosen
Fall braucht es eine `IMarketDataSource`-Abstraktion mit einer zweiten Implementierung, die Symbole/Kerzen
direkt von der gewählten Börse holt (wieder über `CryptoClients.Net`, öffentliche Endpunkte ohne Auth).
`CandleCache`/`CoinMetadataCache` bleiben unverändert, solange die Symbol-Keys zwischen beiden Quellen
konsistent bleiben (gleiches "EXCHANGE-BASE-QUOTE"-Schema wie der Server).

### 5. Copytrading-/Signal-Trading-Konfigurationsoberfläche extrahieren

Die reinen Config-Dialoge (`CopyGroupDialog`, `CopyLinkDialog`, `SignalGroupDialog`, `SignalSourceDialog`
etc.) plus ihre REST-Services (`CopyService`, `SignalService`, `SignalSourceService`) in eine neue geteilte
Razor-Class-Library auslagern (gleiches Muster wie `CryptoManager.Net.Charts` diese Session). Damit kann
CoinMonsterMaui.Net dieselben Screens nutzen statt sie neu zu bauen. Nur sichtbar/aktivierbar im
ServerAccount-Modus.

### 6. Neue Trading-UI in CoinMonsterMaui.Net selbst

Order platzieren, Salden/offene Orders/Positionen anzeigen gibt es in der Chart-App heute noch gar nicht.
Das ist unabhängig vom Modus nötig (nur mit unterschiedlichem `ITradingClient` dahinter) und ist vom Umfang
her ein eigenes größeres Feature, kein reiner Architektur-Punkt.

## Empfohlene Reihenfolge

1. Auth-Portierung + `ITradingClient`-Abstraktion (kleinste, klarste Einheit, direkt mit einem echten
   Exchange-Key im Standalone-Modus testbar).
2. Marktdaten-Abstraktion für den serverlosen Fall.
3. Copytrading-/Signal-UI-Extraktion (setzt den ServerAccount-Modus als Voraussetzung voraus, daher zuletzt).

## Kritische Analyse: Handelshistorie primär lokal statt auf dem Server speichern

> Idee (vom Nutzer eingebracht, noch nicht entschieden): abgeschlossene historische Daten (Trades, Orders,
> Copy-/Signal-Journale - NICHT die allgemeinen Cache-Daten wie Kerzen/Coin-Metadaten) nicht mehr dauerhaft
> serverseitig speichern, sondern in eine zweite, lokale SQLite-DB auf dem Client. Der Server hält nur noch,
> was für laufende Copy-/Signal-/Bot-Trades operativ nötig ist. Begründung: geringerer SQL-Speicherplatz und
> Traffic am Server, und dieselbe lokale Speicherung wird für den Standalone-Betrieb ohnehin gebraucht.

### Was an der Prämisse plausibel ist

Ein Blick in `TrackerContext.cs` zeigt: **der Server speichert heute keine Kerzendaten** (`KlinesController`
proxied live vom Exchange, siehe die eigene Notiz weiter oben zu `CandleCache`) - die DB besteht praktisch
komplett aus genau den Tabellen, um die es hier geht: `UserOrder`, `UserTrade`, `UserValuation`,
`UserUpdate`, `CopyTrade`, `CopyJournalEntry`, `SignalTrade`, `SignalJournalEntry`, `FuturesTrade`,
`SimulatorOrder`/`SimulatorPosition`/`SimulatorBalance` etc. Die Vermutung "die Handelshistorie ist ein
wesentlicher Teil des Speicherbedarfs" ist also strukturell nicht abwegig - insbesondere Snapshot-artige
Tabellen wie `UserValuation`/`UserUpdate` wachsen typischerweise linear mit Zeit × Nutzeranzahl und sind ein
klassischer Kandidat für unkontrolliertes Wachstum. **Trotzdem unbestätigt**: ob das tatsächlich schon ein
reales Problem ist (aktuelle DB-Größe, welche Tabelle wie viel davon ausmacht, tatsächliches Anfragevolumen),
wurde nicht gemessen - das wäre der erste Schritt, bevor man daraus eine Architekturentscheidung ableitet.

### Kernprobleme mit dem Vorschlag

1. **"Copytrading läuft weiter, wenn ich die App schließe" ist kein neues Argument.** Das gilt schon heute -
   `CopyEngineService`/`SignalEngineService` sind reine Server-Background-Services, komplett unabhängig davon,
   ob irgendein Client verbunden ist. Diese Formulierung suggeriert einen Vorteil, den die Idee gar nicht
   erst herstellen muss.

2. **Bricht die Multi-Device-Konsistenz, die heute der eigentliche Vorteil ist.** Aktuell ist der Server die
   EINE Quelle der Wahrheit - Web und MAUI-App zeigen (nach dem Login) exakt dieselbe Historie, unabhängig
   davon, wo zuletzt gearbeitet wurde. Verschiebt man die Historie in eine lokale, geräteeigene SQLite-DB,
   sieht jedes Gerät nur das, was JEWEILS DORT synchronisiert wurde. Ein Nutzer, der abwechselnd am
   Laptop-Browser und am Handy arbeitet, bekäme zwei divergierende, unvollständige Sichten auf seine eigene
   Handelshistorie - genau die Flexibilität, die der Nutzer selbst als Status quo beschreibt ("ich kann
   wählen, ob ich im Browser oder in der App arbeiten will"), ginge dadurch verloren oder müsste durch einen
   waschechten Zwei-Wege-Sync ersetzt werden - der die eingesparte Serverspeicherung an anderer Stelle als
   Sync-Zustand/Konfliktbehandlung wieder hereinholt.

3. **Der Server muss die Daten trotzdem vorhalten, bis ein Client sie abgeholt hat - keine echte Ersparnis,
   nur eine Verschiebung.** "Logt er sich mit der App ein, werden abgeschlossene Trades lokal gespeichert"
   heißt im Umkehrschluss: bis zu diesem Login müssen die Daten irgendwo liegen - beim Server. Ein Nutzer,
   der sich wochen-/monatelang nicht einloggt (während Copytrading im Hintergrund weiterläuft), lässt den
   ungesyncten Rückstand serverseitig unbegrenzt wachsen, außer man baut zusätzlich eine eigene
   Aufbewahrungs-/Verfalls-Regel dafür - was die ursprüngliche Vereinfachung wieder zunichtemacht. Es kommt
   echte verteilte-Systeme-Komplexität hinzu (Sync-Fortschritt pro Gerät, Wiederaufnahme nach Abbruch, was
   passiert bei zwei Geräten am selben Konto), für einen Effekt, der sich am Ende eher wie "Löschung mit
   Verzögerung" als "keine Speicherung" anfühlt.

4. **"Nur was für laufenden Betrieb nötig ist" ist schwerer zu definieren, als es klingt.** Regelauswertung
   bei Copytrading/Signal-Trading (Cooldowns, Drift-Erkennung, PnL-basierte Limits, Duplikat-Vermeidung)
   könnte durchaus auf ältere abgeschlossene Trades zurückgreifen müssen. Wird die Grenze "operativ nötig"
   zu eng gezogen, fehlen einer Regel-Engine genau die Daten, die sie im Zweifel braucht - ein subtiler,
   schwer zu testender Fehlerkanal.

5. **Dauerhaftigkeit/Robustheit sinkt.** Ein Server mit Backups ist widerstandsfähiger als die einzige Kopie
   der Handelshistorie auf einem Telefon, das verloren gehen, kaputtgehen oder eine App-Neuinstallation
   erleben kann. Für eine Handelsanwendung (Steuer-/Nachvollziehbarkeitsinteresse eingeschlossen) ist "die
   einzige Kopie liegt auf irgendeinem Client-Gerät" ein Rückschritt gegenüber "liegt gesichert auf dem
   Server".

6. **Web-Dashboards würden eingeschränkt - das ist vom Nutzer selbst schon erkannt, aber die Tragweite ist
   groß.** Vermutlich ist die Web-App aktuell die vollständigere/etabliertere Oberfläche (Balances,
   Copytrading-Positionsseite etc.). Diese zugunsten der neueren, noch im Aufbau befindlichen MAUI-App
   einzuschränken, ist ein spürbarer Kompromiss in die falsche Richtung, wenn das Ziel eigentlich nur
   "Server entlasten" war.

7. **Traffic wird nicht wirklich reduziert, nur verschoben.** Jede historische Zeile muss trotzdem mindestens
   einmal vom Server zum Client übertragen werden, um dort landen zu können - die Gesamtmenge übertragener
   Daten sinkt dadurch nicht. Wenn das eigentliche Ziel "weniger wiederholte Anfragen/Traffic pro
   Dashboard-Aufruf" ist, erreicht ein reiner **Client-seitiger Cache** (Server bleibt alleinige Quelle der
   Wahrheit, Client cached nur, was er ohnehin abruft) denselben Effekt, ohne die Konsistenz-, Robustheits-
   und Dashboard-Nachteile oben - siehe auch die frühere Analyse zu IndexedDB-Caching für die Web-App in
   diesem Dokument-Umfeld.

8. **Vermischt zwei unterschiedlich schwere Probleme unter demselben Stichwort "SQLite lokal".** Für den
   Standalone-Betrieb (kein Server-Konto) ist eine lokale SQLite-DB die einzig mögliche Lösung - dort gibt
   es keine Mehrgeräte-Frage, keine "wer ist die Quelle der Wahrheit"-Frage, kein Sync-Problem. Das ist ein
   sauberer, in sich geschlossener Fall. Historische Daten von SERVER-Konten primär clientseitig zu führen,
   ist ein grundsätzlich anderes, viel schwierigeres Problem (Mehrschreiber-Sync, Teilverfügbarkeit,
   Konfliktbehandlung), nur weil beide Fälle zufällig dieselbe Speichertechnologie (SQLite) verwenden.

### Risikoärmere Alternative für dasselbe Ziel

Falls sich nach echter Messung bestätigt, dass Server-Speicherplatz/Traffic ein reales Problem ist, gibt es
Wege, die dasselbe Ziel erreichen, ohne die "Quelle der Wahrheit" zu verschieben:

- **Reiner Client-Cache statt Ownership-Verschiebung**: Web (IndexedDB) und MAUI (SQLite) cachen lokal, was
  sie ohnehin vom Server abrufen - reduziert wiederholten Traffic/Serverlast im Alltag, ohne
  Konsistenz-/Dauerhaftigkeits-/Dashboard-Nachteile, weil der Server weiterhin die vollständige, autoritative
  Kopie behält.
- **Serverseitige Archivierung**: abgeschlossene, alte Datensätze (z.B. älter als N Tage/Monate) aus der
  operativen DB in günstigeren Kaltspeicher verschieben (Blob-Storage, komprimiertes Archiv-Schema), statt
  sie komplett vom Server zu entfernen - reduziert die Größe der operativen DB und damit Backup-/Query-Kosten,
  ohne die Daten irgendeinem Client-Gerät als einzige Kopie anzuvertrauen.
- **Pagination/Aggregation für Dashboards**: falls das eigentliche Problem "zu viele/zu große Anfragen" statt
  "zu viel Speicherplatz" ist, löst das oft schon eine bessere Abfragestruktur (aggregierte
  Zusammenfassungen statt volle Historie laden), ohne die Speicherarchitektur überhaupt anzufassen.

### Empfehlung

Vor einer Entscheidung: reale Zahlen sammeln (aktuelle DB-Größe und ihre Zusammensetzung nach Tabelle,
tatsächliches Anfrage-/Traffic-Volumen der Dashboards). Erst dann lässt sich beurteilen, ob das Problem groß
genug ist, um die oben beschriebenen Konsistenz-, Robustheits- und Dashboard-Nachteile einer echten
Ownership-Verschiebung zu rechtfertigen - oder ob eine der risikoärmeren Alternativen (Client-Cache,
Archivierung, bessere Abfragen) denselben Effekt erzielt.
