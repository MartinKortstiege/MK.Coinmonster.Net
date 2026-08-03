# Claude Code Prompts: MT5 Execution Gateway

Basis-Dokumente (liegen im Repo unter `doc/AI/Architecture.md` bzw. `doc/Feature MT5 Integration/`, jeder Prompt verweist darauf):
`doc/AI/Architecture.md` (Ist-Architektur — Pflichtlektüre für jede Session), `UMSETZUNGSPLAN_MT5_Anbindung.md`, `FEATURE_MT5_Gateway_Userstories.md`.

Reihenfolge M1 → M9 einhalten (entspricht den Phasen/Gates des Umsetzungsplans). Nach jedem Prompt bauen, testen, committen. **Bis Gate 4 ausschließlich Demo-Konten**; die LaptopMK-Echtgeld-Instanz wird niemals durch Claude Code deployt.

Durchgängige Konventionen (aus Architecture.md, gelten für alle Prompts):
Controller erben von `ApiController`; DTO-Mirroring Server↔UI; `IBackgroundService` + `AddAsSingletonAndBackgroundService`; Tests mit NUnit, `TestDbContextFactory`, Fake-Pattern (`FakeChildTradingClient`/`FakeExchangeState`); keine externen Message-Broker; Migrationen auto-applizieren via `MigrationManager`.

---

## Prompt M1 — PoC-Harness & ADR (Phase 0, außerhalb der Hauptsolution)

```
Kontext: Lies Architecture.md und UMSETZUNGSPLAN_MT5_Anbindung.md (Phase 0).
Ziel ist ein MESSWERKZEUG, kein Produktionscode: MtApi (vdemydiuk/mtapi, .NET-
Terminal-Bridge) und die offizielle MetaTrader5-Python-API sollen gegen ein MT5-
Demo-Konto verglichen werden. Es wird NICHTS in die CryptoManager-Solution
integriert.

Aufgabe: Neues, eigenständiges Repo-Verzeichnis tools/Mt5Poc/ mit:
1. setup/Install-Mt5Terminal.ps1: lädt/installiert ein MT5-Terminal in ein
   dediziertes Verzeichnis (Parameter: InstallDir, BrokerServer, Login,
   PasswortEingabe zur Laufzeit — nie als Skript-Parameter persistieren),
   erzeugt eine start.ini für den /config-Start und dokumentiert im README die
   manuell zu pflegende WebRequest-/Socket-Allowlist (nicht programmatisch
   setzbar) sowie AutoTrading-Aktivierung.
2. dotnet/Mt5PocMtApi: Konsolen-Harness (net8.0, MtApi-NuGet): Connect, Login-
   Verifikation, AccountInfo, SymbolInfo-Dump (Contract Size, VolumeStep/Min/Max,
   StopsLevel, FreezeLevel, FillingModes, MarginMode), Positionen, Deals-History
   (letzte 7 Tage), Market-Order mit TP/SL auf einem per Parameter gewählten
   Symbol mit MinLot, Modify TP/SL, Close. Jede Aktion mit Stopwatch-Messung,
   Ausgabe als CSV (aktion;t_ms;retcode;details).
3. python/mt5_poc.py: identischer Ablauf über das MetaTrader5-PyPI-Paket,
   identisches CSV-Format.
4. chaos/README.md: Testprotokoll-Vorlage für: Terminal-Prozess killen während
   Harness läuft, Netzwerk trennen, Terminal-Neustart — erwartetes vs.
   beobachtetes Verhalten je Bridge.
5. docs/ADR-001-mt5-bridge.md als Vorlage: Entscheidung (MtApi | Python |
   eigener EA), Broker-Wahl, Messwerte-Tabelle, Go/No-Go, Abbruchkriterien.
   Inhalt bleibt leer bis zur Messung — Claude Code trägt nur die Struktur ein.

WICHTIG: Demo-Konto-Pflicht im Code verankern — beide Harnesse verweigern den
Start, wenn AccountInfo einen Real-Account meldet (MT5 liefert den Trade-Mode
des Kontos), Override nur per explizitem --confirm-live Flag (Muster
MasterSimulator aus Architecture.md).

Abnahme: Beide Harnesse bauen/laufen (Python: requirements.txt), CSV entsteht,
README beschreibt den kompletten Ablauf inkl. Allowlist-Handgriffen.
```

### Manuelle Schritte vor M2 (nicht durch Claude Code automatisierbar)

M1s Code/Doku-Gerüst ist vollständig (`tools/Mt5Poc/`), aber unverifiziert: diese
Umgebung hat kein MT5-Terminal, kein `MtApi5.dll`, keinen Broker-Demo-Zugang. Vor
Start von M2 (das die ADR-Entscheidung `tools/Mt5Poc/docs/ADR-001` referenziert)
müssen folgende Schritte von Hand erledigt werden:

- [ ] MT5-Terminal installieren + Broker-Demo-Konto eröffnen (`setup/Install-Mt5Terminal.ps1`)
- [ ] WebRequest-/Socket-Allowlist + AutoTrading manuell aktivieren, EA attachen (`setup/README.md`)
- [ ] `MtApi5.dll` besorgen/bauen (kein NuGet-Paket — bestätigt) und unter `dotnet/Mt5PocMtApi/libs/` ablegen
- [ ] Beide Harnesse gegen das Demo-Konto laufen lassen, reale CSV-Ausgaben erzeugen (`aktion;t_ms;retcode;details`)
- [ ] Alle vier Chaos-Szenarien gegen beide Bridges durchführen, `chaos/README.md`-Tabellen ausfüllen
- [ ] Messwerte-Tabelle, Chaos-Summary, Decision, Go/No-Go, Abbruchkriterien und Broker-Wahl in `docs/ADR-001-mt5-bridge.md` eintragen

Erst wenn ADR-001 eine getroffene Entscheidung (MtApi | Python | eigener EA) mit
echten Messwerten enthält, ist der Platzhalter in M3 (`Bridge laut ADR: […]`)
sinnvoll befüllbar und M2/M3 können beginnen.

---

## Prompt M2 — BrokerAccounts: Datenmodell, API, UI (Phase 1)

```
Kontext: Repository CryptoManager.Net. Lies Architecture.md (Solution-Layout,
Konventionen, UserApiKeys mit Environment live/demo/testnet) und FEATURE MT5-2.
Gate 1 ist bestanden; die Bridge-Wahl steht im ADR (tools/Mt5Poc/docs/ADR-001).

Aufgabe:
1. Datenbank (CryptoManager.Net.Database): Entity BrokerAccount:
   Id, UserId, AccountType (Enum, vorerst nur Mt5), Label (unique je User),
   BrokerServer, BrokerLogin (long), Environment ("demo"/"live" — gleiche
   Konvention wie UserApiKeys), Enabled, CreatedAt, LastGatewayHeartbeat?,
   GatewayStatus (Disconnected|Connected|Degraded), LastError?.
   BEWUSST KEIN Passwort-Feld — Terminal-Passwörter leben ausschließlich auf dem
   Gateway-Host (kommt in M3); XML-Kommentar an der Entity erklärt das.
   Migration "BrokerAccounts".
2. BrokerAccountsController (Konventionen wie bestehende Controller,
   UserId-Scoping): GET (Liste inkl. Status), POST, PUT, DELETE.
   DELETE → 409 mit Begründung, wenn das Konto in einem CopyLink referenziert
   ist oder offene Positionen gemeldet sind (Positionen: defensiv — Feld am
   BrokerAccount OpenPositionCount, wird ab M4 gepflegt, bis dahin 0).
   Hinweis: CopyLink referenziert heute UserApiKeys — ergänze am CopyLink eine
   nullable BrokerAccountId als ALTERNATIVE Child-Referenz (genau eine der
   beiden gesetzt, Check-Constraint); die Copytrading-Logik selbst wird erst in
   M7 angepasst, hier nur Datenmodell + Validierung im Controller.
3. UI (CryptoManager.Net.UI): /config um einen Tab "Broker Accounts (MT5)"
   erweitern (MudBlazor, Muster des API-Keys-Tabs): Tabelle mit Label, Server,
   Login, Environment, Status-Dot (GatewayStatus + LastGatewayHeartbeat),
   Anlegen/Bearbeiten-Dialog, Lösch-Bestätigung. DTO-Mirroring-Konvention
   strikt einhalten (Models/Response + UI/Models/ApiModels/Response paarweise).
4. Tests (CryptoManager.Net.Server.Tests, NUnit + TestDbContextFactory):
   CRUD, Label-Eindeutigkeit, Delete-Blockade bei CopyLink-Referenz,
   Check-Constraint der CopyLink-Doppelreferenz.

Abnahme: Migration läuft, beide Solutions bauen, Tab funktioniert, Tests grün,
bestehende API-Key-/Copytrading-Funktionen unverändert.
```

---

## Prompt M3 — Mt5Gateway-Dienst + Server-Kanal (Phase 1)

```
Kontext: Repository CryptoManager.Net. Lies Architecture.md (Websockets/
WebsocketManager, Auth-Middleware, IBackgroundService-Konvention),
UMSETZUNGSPLAN Abschnitt Leitentscheidung 3 (outbound only) und FEATURE MT5-3.
Bridge laut ADR: [BEIM AUSFÜHREN EINSETZEN: MtApi | Python-Sidecar].

Aufgabe:
Teil A — Server:
1. Gateway-Auth: technischer User-Typ "gateway" (eigenes langlebiges API-Token
   pro Gateway-Host, Tabelle GatewayTokens: Id, UserId, TokenHash, Label,
   CreatedAt, LastUsed; Verwaltung im Profil/Config-UI). AuthMiddleware um
   Token-Pfad erweitern, ohne den JWT-Pfad zu verändern.
2. Mt5GatewayHub: WebSocket-Endpunkt /gateway/ws (eigener Handler neben dem
   bestehenden /ws-WebsocketManager, NICHT hineingemischt):
   - Registrierung: Gateway meldet {GatewayId, BrokerAccountIds[]}.
   - Lease pro BrokerAccount: genau ein Gateway aktiv; zweite Registrierung für
     dasselbe Konto → Ablehnung mit aktuellem Owner.
   - Nachrichtenformat (JSON): Command (Server→Gateway, mit CommandId) und
     Event (Gateway→Server: Heartbeat, AccountSnapshot, PositionsSnapshot,
     DealsBatch, CommandResult, Error). Versionfeld für spätere Evolution.
   - Heartbeat-Verarbeitung: aktualisiert BrokerAccount.GatewayStatus/
     LastGatewayHeartbeat; > 60 s ohne Heartbeat → Degraded (kleiner
     IBackgroundService-Monitor).
3. IMt5GatewayChannel (DI-Singleton): SendCommandAsync(brokerAccountId, command)
   mit Antwort-Korrelation über CommandId + Timeout; Events als beobachtbarer
   Stream für spätere Konsumenten (M4/M5).

Teil B — Gateway (neues Deployable src/Mt5Gateway/, eigenes Solution-File,
net8.0 Windows Worker):
4. Konfiguration appsettings + DPAPI-geschützte secrets.json auf dem Host:
   ServerUrl, GatewayToken, Accounts[]: {BrokerAccountId, TerminalPath,
   BrokerServer, Login, EncryptedPassword}. Ein Setup-Kommando
   "Mt5Gateway protect-secret" verschlüsselt Passwörter per DPAPI (CurrentUser).
5. Pro Account eine TerminalSession: startet/verbindet die Bridge laut ADR,
   führt die funktionale Probe aus (AccountInfo-Roundtrip < 5 s, letzter Tick
   des Referenzsymbols < 60 s alt, AutoTrading-Status) und sendet Heartbeats.
6. Outbound-WS-Client zum /gateway/ws mit Reconnect/Backoff und
   Re-Registrierung; Command-Dispatcher-Skelett (verarbeitet vorerst nur Ping/
   Snapshot-Anforderungen — Trading-Commands kommen in M5).
7. Tests: Server-seitig Lease-Logik (zwei Registrierungen, eine gewinnt) und
   Heartbeat→Status-Übergänge mit einem Fake-Gateway über echten WS
   (TestServer); Gateway-seitig Probe-Logik gegen gefakte Bridge-Schnittstelle
   (IBridgeClient-Abstraktion einziehen, damit MtApi/Python austauschbar bleibt).

Abnahme: Beide Solutions bauen; Fake-Gateway-Integrationstest grün; manueller
Smoke-Test dokumentiert (docs/MT5_GATEWAY_SMOKETEST.md): Gateway verbindet,
Konto zeigt "Connected" im Config-Tab, Heartbeat-Ausfall zeigt "Degraded".
```

---

## Prompt M4 — Read-only: Mt5ChildTradingClient + Futures Dashboard (Phase 1)

```
Kontext: Repository CryptoManager.Net. Lies Architecture.md GRÜNDLICH zu:
IChildTradingClient (narrow seam), FuturesTradeSyncService (sync-then-read,
7-Tage-Fenster-Quirk, Watermark = MAX(CloseTime), Brutto-PnL-Entscheidung),
FuturesTrade als durable Tabelle, Fake-Test-Pattern. Lies FEATURE MT5-4.
M3 ist umgesetzt (IMt5GatewayChannel, Events).

Aufgabe:
1. Gateway-Seite: Snapshot-/History-Commands implementieren:
   GetAccountInfo, GetPositions, GetDeals(from,to) — Deals aus der MT5-History
   inkl. Commission/Swap/Profit je Deal; Gateway aggregiert Deals zu
   geschlossenen Positionen (Position-Ticket) mit ClosedPnl (brutto), Fees und
   Swap separat ausgewiesen.
2. Server-Seite: Mt5ChildTradingClient : IChildTradingClient — implementiere
   die Read-Methoden (Balance/AccountSnapshot, Positionen, GetClosedPnlAsync)
   über IMt5GatewayChannel; Trading-Methoden werfen vorerst
   NotSupportedException mit Verweis auf M7. Factory-Erweiterung: der
   bestehende IChildTradingClientFactory-Mechanismus (SdkChildTradingClient-
   Factory) erhält eine Weiche nach Kontotyp (UserApiKey → SDK, BrokerAccount →
   Mt5) — Signaturen im Code nachschlagen und minimal-invasiv erweitern.
3. Futures Dashboard: MT5-Konten als Kacheln aufnehmen — FuturesController/
   FuturesTradeSyncService akzeptieren BrokerAccounts als Kontoquelle
   (Watermark-Inkrementalsync über GetClosedPnlAsync wie bei Bybit; das
   7-Tage-Fenster-Looping als Strategie des jeweiligen Clients kapseln, MT5
   braucht es nicht zwingend — Client entscheidet über sein eigenes Paging).
   OpenPositionCount am BrokerAccount beim Sync pflegen (für die
   Delete-Blockade aus M2).
4. UI: Dashboard-Kachel + FuturesAccountPage funktionieren unverändert für
   MT5-Konten (Live/Demo-Tab nach Environment); MT5-spezifisch nur: Ausweis
   "Fees/Swap separat" im Detail, wo die Daten es hergeben.
5. Tests: FakeMt5Gateway (In-Memory-Implementierung von IMt5GatewayChannel mit
   seedbarem Konto-/Deal-Zustand analog FakeExchangeState); Sync-Idempotenz
   (zweiter Sync erzeugt 0 neue Zeilen), Watermark-Fortschreibung,
   Aggregation Deals→ClosedPnl (Teilschließungen!).

Abnahme: Solutions bauen, Tests grün; docs/MT5_DASHBOARD_ABGLEICH.md
dokumentiert den Side-by-side-Vergleich Kachel vs. MT5-Terminal (Vorlage
anlegen, Messung erfolgt manuell).
```

---

## Prompt M5 — Command Queue mit Idempotenz (Phase 2)

```
Kontext: Repository CryptoManager.Net. Lies Architecture.md
(ProcessedMasterEvents-Idempotenzmuster, CopyJournal), UMSETZUNGSPLAN
Leitentscheidung 5 und FEATURE MT5-5. M3/M4 sind umgesetzt.

Aufgabe:
1. Datenbank: Mt5Command (Id/CommandId Guid, BrokerAccountId, UserId,
   IntentType {SubmitMarket, SubmitWithTpSl, ModifyTpSl, ClosePosition,
   ClosePartial}, PayloadJson, Status {Pending, SentToGateway, Acked,
   Executed, Failed, Reconciling, Superseded}, RetcodeInfo?, ResultJson?,
   CreatedAt, UpdatedAt, Attempts) + Mt5CommandStatusHistory (Append-only).
   Migration "Mt5Commands".
2. Server: Mt5CommandDispatcher (IBackgroundService): nimmt Commands aus der
   Tabelle (Status Pending), sendet über IMt5GatewayChannel, verfolgt Ack/
   Result, persistiert jede Statusänderung. Timeout ohne Result → Status
   Reconciling, NIEMALS automatischer Resend.
3. Gateway: Trading-Command-Handler:
   - magic = stabiler Hash der CommandId (Kollisionsdokumentation), Comment =
     "CM:{CommandId:N}" (MT5-Comment-Längenlimit beachten, ggf. gekürzte Id +
     Mapping im Gateway-Log).
   - VOR jeder Ausführung eines Commands mit Status-Retry oder nach Reconnect:
     Positions-/Orders-/Deals-Abfrage nach magic/Comment — existiert die
     Wirkung bereits, wird Executed mit dem gefundenen Ergebnis gemeldet
     (Reconciliation-vor-Retry).
   - Retcode-Mapping: MT5-Retcodes in strukturierte Fehlerkategorien
     (Requote/OffQuotes → retryfähig mit Backoff max. 3; InvalidStops/
     NotEnoughMoney/TradeDisabled → endgültig Failed).
4. Server-API/UI: Command-Log je BrokerAccount einsehbar (Status, Retcode,
   Dauer, Payload gekürzt) — kleiner Tab in der FuturesAccountPage oder unter
   /config; Alarm-Journal-Eintrag (CopyJournal, Level Warning) bei Command
   > 60 s in SentToGateway/Reconciling (der bestehende Telegram-Decorator
   spiegelt das automatisch).
5. Tests: Statusmaschine (alle legalen Übergänge, illegale werfen),
   Reconciliation-vor-Retry gegen FakeMt5Gateway (Szenario: Ack verloren,
   Wirkung existiert → kein zweiter Submit), Retcode-Klassifizierung,
   Chaos-Test als Integrationstest: Dispatcher-Neustart zwischen Sent und
   Result → genau eine Ausführung.

Abnahme: Migration läuft, Solutions bauen, Tests grün, Chaos-Test dokumentiert.
```

---

## Prompt M6 — Symbol-, Volumen- und Capability-Mapping (Phase 2)

```
Kontext: Repository CryptoManager.Net. Lies FEATURE MT5-6 und UMSETZUNGSPLAN
Leitentscheidung 7. M4 liefert SymbolInfo-Daten über das Gateway.

Aufgabe:
1. Datenbank: Mt5SymbolMapping (BrokerAccountId, CryptoSymbol z. B. "BTCUSDT",
   BrokerSymbol z. B. "BTCUSD", Confirmed bool) + Mt5SymbolInfoCache
   (BrokerAccountId, BrokerSymbol, ContractSize, VolumeMin/Max/Step, StopsLevel,
   FreezeLevel, FillingModes, Digits, RefreshedAt). Migration "Mt5Symbols".
2. Gateway-Command GetSymbolInfos: liefert die Symbolliste des Terminals mit
   allen relevanten Feldern; Server cached in Mt5SymbolInfoCache (Refresh beim
   Gateway-Connect und täglich).
3. Mt5SymbolMapper (Server, reine testbare Klasse):
   - AutoSuggest: normalisiert Broker-Symbolnamen (Suffixe wie ".r", "m",
     Punkt-Notationen) gegen CryptoSymbols und schlägt Mappings vor
     (Confirmed=false); Benutzer bestätigt im UI.
   - MapQuantity: Stück → Lots via ContractSize, Rundung ABWÄRTS auf VolumeStep
     (nie mehr Risiko als der Master), Unterschreitung VolumeMin →
     Ablehnung(MinLot); Überschreitung VolumeMax → Ablehnung (kein Splitting
     in V1, dokumentiert).
   - ValidateStops: TP/SL-Abstände gegen StopsLevel/FreezeLevel; Verletzung →
     Ablehnung(InvalidStops) mit Ist/Soll — NIEMALS Preise automatisch
     verschieben.
   - CheckCapabilities: Netting-Konto + Hedging-anforderndes Szenario →
     Ablehnung(NettingUnsupported) in V1.
4. UI: Mapping-Verwaltung je BrokerAccount (Vorschläge bestätigen, manuell
   zuordnen, SymbolInfo einsehen) — Unterseite der FuturesAccountPage oder
   /config-Tab.
5. Ablehnungen als strukturierte Reason-Codes, kompatibel zum
   RequiresManualSync-/Journal-Muster (Verdrahtung in die Copy-Engine folgt
   in M7).
6. Tests: MapQuantity-Tabellen-Tests (ContractSize 1 / 0.1 / 100er-Fälle,
   Step-Rundung, Min/Max-Grenzen), Stops-Validierung, AutoSuggest gegen eine
   realistische Broker-Symbolliste (Fixture), Netting-Check.

Abnahme: Migration läuft, Solutions bauen, Tests grün, Mapping per UI pflegbar.
```

---

## Prompt M7 — MT5 als Copytrading-Child (Phase 2)

```
Kontext: Repository CryptoManager.Net. Lies Architecture.md SEHR GRÜNDLICH zum
Copytrading-Subsystem (MasterTrackerService, CopyEngineService,
CopyTradeExecutor, IChildTradingClient, PositionReconciliationService mit
"never auto-correct, nur RequiresManualSync", EquityGuardService,
Copytrading.LiveTests, MasterSimulator) und FEATURE MT5-7. M5 (Commands) und
M6 (Mapping) sind umgesetzt.

Aufgabe:
1. Mt5ChildTradingClient vervollständigen: alle Trading-Methoden von
   IChildTradingClient (Signaturen im Code nachschlagen — Order platzieren,
   TP/SL setzen/ändern, Position schließen/teilschließen, ggf. Margin-/
   Leverage-Aufrufe: was MT5 nicht kennt, als dokumentierter No-Op bzw.
   NotSupported mit klarer Semantik) — Implementierung ausschließlich über
   Mt5Commands (M5) + Mt5SymbolMapper (M6), niemals direkt am Dispatcher
   vorbei.
2. Factory-Weiche aus M4 vervollständigen: CopyLink mit BrokerAccountId →
   Mt5ChildTradingClient; bestehende UserApiKey-Links unverändert. Copytrading-
   UI: Child-Auswahl beim Link-Anlegen bietet BrokerAccounts (MT5) zusätzlich
   an — im Demo-Environment nur Demo-Master mit Demo-Child kombinierbar
   (Environment-Konsistenz validieren).
3. PositionReconciliationService: MT5-Spezifika über den Client kapseln
   (Positions-Ticket als Korrelations-Id, Netting-Konten liefern EINE Position
   pro Symbol). Der Service selbst bleibt unverändert — prüfe, ob die
   bestehende Abstraktion reicht; wo nicht, erweitere den IChildTradingClient-
   Vertrag MINIMAL und ziehe FakeChildTradingClient + SdkChildTradingClient
   nach (alle Implementierungen konsistent halten).
4. Ablehnungen aus M6 (MinLot, InvalidStops, NettingUnsupported, kein Mapping)
   in der Copy-Engine als Journal-Einträge mit Reason-Code verdrahten;
   Verhalten identisch zu bestehenden Ablehnungspfaden (kein Sonderweg).
5. EquityGuardService: verifiziere per Test, dass MT5-Childs erfasst werden
   (Equity aus AccountSnapshot des Mt5ChildTradingClient).
6. Tests:
   - Unit/Integration mit FakeMt5Gateway: Master-Fill → Mt5Command Submit mit
     korrekt gemappten Lots/TP/SL; TP/SL-Änderung → ModifyTpSl; Close →
     ClosePartial/ClosePosition; Ablehnungspfade.
   - Neues [Explicit]-Projekt CryptoManager.Net.Mt5.LiveTests (Muster
     Copytrading.LiveTests): Bybit-Testnet-Master → MT5-DEMO-Child, Szenarien
     Open/ModifyTpSl/PartialClose/FullClose; Demo-Guard wie im MasterSimulator
     (--confirm-live).
7. docs/MT5_COPY_DAUERLAUF.md: Anleitung für den 2-Wochen-Dauerlauf mit
   MasterSimulator (Bybit-Testnet) gegen MT5-Demo-Child inkl. Abbruchkriterien
   und täglicher Checkliste (Command-Log, Journal, Positionsabgleich).

Abnahme: Solutions bauen, alle Tests grün, LiveTest-Szenarien manuell gegen
Demo bestanden und im Doc abgehakt.
```

---

## Prompt M8 — Watchdog, Terminal-Lifecycle & Produktionshärtung (Phase 3)

```
Kontext: Repository CryptoManager.Net + Mt5Gateway. Lies FEATURE MT5-8,
UMSETZUNGSPLAN Phase 3 und das Gate-1-ADR (Bridge-Entscheidung für Produktion:
[EINSETZEN: eigenes MQL5-EA-Gateway | gehärteter MtApi-Fork]).

Aufgabe:
1. Terminal-Lifecycle im Mt5Gateway:
   - TerminalSupervisor pro Account: startet das Terminal per /config aus einem
     versionierten Setup-Verzeichnis (terminal-setups/{accountLabel}/ mit
     start.ini, EA-Preset, Checkliste README), überwacht den Prozess UND die
     funktionale Probe; Probe-Fehlschlag n=3 → kontrollierter Terminal-Neustart
     mit Journal-Eintrag; Neustart-Sturm-Bremse (max. 3 Neustarts/Stunde,
     danach Degraded + Alarm statt Endlosschleife).
   - Wartungsfenster-Konfiguration: außerhalb des Fensters keine Terminal-
     Updates/geplanten Neustarts.
2. Produktions-Bridge gemäß ADR hinter der bestehenden IBridgeClient-
   Abstraktion implementieren:
   Variante EA: schlanker MQL5-EA (mql5/CmGatewayEA.mq5) mit lokalem TCP-
   Server (nur localhost), Kommandoprotokoll 1:1 zu den Mt5Command-Intents,
   EA-Heartbeat (Tick-Zähler) als Teil der funktionalen Probe; Gateway spricht
   den EA statt MtApi. Allowlist-/Setup-Schritte in der Setup-Checkliste.
   Variante MtApi-Fork: Fork einfrieren (Commit-Pin), Timeout-/Reconnect-
   Härtung, Fehlerpfade auditieren — Ergebnis als Doku.
3. Active/Passive-Failover: Gateway-Übernahme eines Kontos (Lease-Wechsel)
   erzwingt server-seitig eine vollständige Reconciliation ALLER offenen
   Mt5Commands (Status Reconciling abarbeiten) und einen Positionsabgleich,
   bevor neue Commands dispatcht werden (Sperre im Mt5CommandDispatcher).
4. Audit vervollständigen: jede Command-Entscheidung, jeder Broker-Retcode und
   jede Supervisor-Aktion ist unveränderbar in Mt5CommandStatusHistory/
   CopyJournal; Warning/Error laufen über den bestehenden Telegram-Decorator.
5. Betrieb: docs/MT5_RUNBOOK.md (Start/Stop, Failover, Broker-Dialog-Notfall,
   Break-glass-RDP, Wartungsfenster, Alarm-Liste mit Reaktion) und
   docs/MT5_CHAOS_TESTPLAN.md (Terminal-Kill mitten im Submit, Netztrennung,
   Server-Neustart, Gateway-Neustart, Uhrzeit-Drift) — Chaos-Tests als
   [Explicit]-Tests automatisieren, wo möglich.
6. Deployment: Mt5Gateway in die ReleaseBuild.Runtime.ps1-Familie integrieren
   (eigenes DeployMt5Gateway.Runtime.ps1, Versionierung im selben Schema);
   NIEMALS einen Deploy-Pfad für die LaptopMK-Instanz automatisieren —
   expliziter Hinweis im Skript-Header.

Abnahme: Solutions bauen, Chaos-Tests grün bzw. protokolliert, Runbook
vollständig; Gate-4-Checkliste (4 Wochen Demo-Dauerbetrieb) als Vorlage in
docs/MT5_GATE4_CHECKLISTE.md.
```

---

## Prompt M9 — Skalierung & Azure-Option (Phase 4, optional)

```
Kontext: Repository CryptoManager.Net + Mt5Gateway. Lies FEATURE MT5-9 und die
Architekturstudie (Azure-Abschnitt: Windows VM/VMSS, Automatic Instance
Repairs, Azure Monitor). Produktion (M8) läuft.

Aufgabe:
1. Provisionierung: tools/mt5-provisioning/New-Mt5AccountInstance.ps1 legt eine
   neue Terminal-Instanz reproduzierbar an (Setup-Verzeichnis aus Vorlage,
   start.ini, DPAPI-Secret-Eintrag, Gateway-Konfig-Erweiterung,
   Allowlist-Checkliste als Ausgabe); Remove-Skript analog (mit Schutz:
   verweigert bei offenen Positionen/aktivem CopyLink).
2. Multi-Host: Gateway-Konfiguration erlaubt Teilmengen von Accounts pro Host;
   Server-Lease (M3) verhindert Doppel-Bedienung — ergänze einen Konflikt-
   Report im UI (welches Konto von welchem Gateway bedient wird).
3. Azure-Deployment als Dokumentation + Skripte (KEINE Ressourcen anlegen):
   docs/MT5_AZURE_DEPLOY.md — Windows-VM-Basis-Setup (VM-Größe, Disk, kein
   öffentlicher Inbound, nur outbound zum Server), Health-Endpoint des
   Mt5Gateway für VMSS Automatic Instance Repairs (lokaler HTTP-Health nur an
   den Azure-Health-Agent), Azure-Monitor-Alarmvorschläge (Heartbeat-Metrik,
   Neustart-Sturm, Command-Latenz); Bicep-Gerüst unter deploy/azure/ als
   Startpunkt.
4. Tests: Provisioning-Skript-Trockenlauf (WhatIf-Modus), Lease-Konflikt-Report.

Abnahme: Skripte laufen im WhatIf-/Lab-Modus, Doku vollständig, keine Änderung
am Datenmodell nötig (Beleg: Migrations-Diff leer).
```

---

### Hinweise

- **Architecture.md ist in jeder Session Pflichtlektüre** — sie enthält die Konventionen (DTO-Mirroring, Fake-Test-Pattern, Sync-then-read, RequiresManualSync, Retcode-/PnL-Erfahrungswerte), an denen die Prompts hängen. Bei Abweichung zwischen Prompt und Repo-Code gilt der Repo-Code.
- Platzhalter `[EINSETZEN: …]` in M3/M8 vor dem Ausführen mit der Gate-1-ADR-Entscheidung füllen.
- **Demo-Guard überall:** Jeder Pfad, der Orders auslösen kann, prüft das Konto-Environment; Live nur mit explizitem Confirm-Mechanismus (MasterSimulator-Muster). Die LaptopMK-Echtgeld-Instanz bleibt vollständig außerhalb jeder Automatisierung.
- MT5-Terminal-Setup (Installation, Broker-Login, Allowlist) bleibt ein teilmanueller Schritt — die Skripte und Checklisten machen ihn reproduzierbar, ersetzen ihn aber nicht; das ist eine dokumentierte MT5-Eigenschaft, kein Implementierungsmangel.
