# Claude Code Prompts: Epic Signal-Trading

Basis-Dokumente (ins Repo-Root legen, jeder Prompt verweist darauf): `Architecture.md` (**Pflichtlektüre jeder Session** — Konventionen: DTO-Mirroring, `IBackgroundService`/`AddAsSingletonAndBackgroundService`, Channel-Pipeline, Fake-Test-Pattern, `RequiresManualSync`-Prinzip, NUnit/`TestDbContextFactory`), `EPIC_Signal-Trading.md`, `FEATURE_Signalquelle_Telegram_Userstories.md`, `FEATURE_Signalquelle_TradingView_Userstories.md`.

Reihenfolge: **S1 → S2 → S3 → S4 → S5** (Core), danach **T1 → T4** (Telegram) und/oder **V1 → V3** (TradingView) — die beiden Quellen sind untereinander unabhängig, T/V setzen aber S1–S4 voraus. Nach jedem Prompt bauen, testen, committen. Alle Live-Tests nur gegen Testnet/Demo (`--confirm-live`-Muster des MasterSimulator); die LaptopMK-Echtgeld-Instanz wird niemals automatisiert deployt.

---

## Prompt S1 — Signalquellen-Registry & Konfigurations-UI (ST-1)

```
Kontext: Repository CryptoManager.Net. Lies doc/ai/Architecture.md (UserApiKeys-Muster,
/config-Seite, DTO-Mirroring, Controller-Konventionen mit ApiController/UserId)
und doc/Feature signaltrading/EPIC_Signal-Trading.md ST-1.

Aufgabe:
1. Datenbank (CryptoManager.Net.Database): Entity SignalSource:
   Id, UserId, SourceType (Enum: Manual, Telegram, TradingView), Label
   (unique je User), Enabled, Status (Ok|Degraded|Error), LastError?,
   LastActivityAt?, ConfigJson (typspezifisch), CreatedAt.
   Secrets INNERHALB von ConfigJson werden feldweise verschlüsselt gespeichert —
   prüfe zuerst, wie UserApiKeys Secrets schützt (Verschlüsselung/Protector im
   Code nachschlagen) und verwende exakt denselben Mechanismus; neue Helper-
   Klasse SignalSourceConfigProtector, die deklarierte Secret-Felder je
   SourceType ver-/entschlüsselt. Migration "SignalSources".
2. Plugin-Beschreibung: ISignalSourceDescriptor je SourceType (DisplayName,
   Konfigurationsfelder mit Typ/Pflicht/Secret-Flag, ValidateConfig,
   TestConnectionAsync-Hook) als Registry (DI, keyed nach SourceType).
   Manual-Descriptor: keine Felder, TestConnection = Ok (Ingest folgt in S2).
3. SignalSourcesController: GET (Liste inkl. Status; Secret-Felder maskiert),
   POST/PUT (Validierung über Descriptor; Secret-Felder write-only: leer =
   unverändert), DELETE (409 mit Gruppennamen, wenn eine SignalGroup die Quelle
   nutzt — DbSet kommt in S3, Prüfung defensiv implementieren + TODO-Verweis),
   POST /{id}/test (führt TestConnectionAsync aus, aktualisiert Status).
4. UI: /config um Tab "Signal Sources" erweitern (MudBlazor, Muster API-Keys-
   Tab): Tabelle (Label, Typ, Status-Dot, LastActivity), Anlegen-Dialog mit
   Typ-Auswahl und dynamisch aus dem Descriptor generiertem Formular,
   Test-Button. DTO-Mirroring strikt (Models/Response + UI-Mirror paarweise).
5. Tests (NUnit, TestDbContextFactory): CRUD, Label-Eindeutigkeit,
   Secret-Roundtrip (verschlüsselt in DB, maskiert in Response, leer-lässt-
   unverändert), Descriptor-Validierung.

Abnahme: Migration läuft, beide Solutions bauen, Tab funktioniert, Tests grün,
bestehende Funktionen unverändert.
```

---

## Prompt S2 — Signalmodell, Ingest-Pipeline & Manual-Quelle (ST-2)

```
Kontext: Repository CryptoManager.Net. Lies doc/ai/Architecture.md (Publisher→Channel→
Processor-Pipeline in ChannelRegistrations.cs, ProcessedMasterEvents-Idempotenz,
ICopyJournal + CopyJournalTelegramDecorator) und EPIC ST-2. S1 ist umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. Neuer Ordner Signals/ im Hauptprojekt (Struktur analog Copytrading/):
   Signal-Record exakt nach EPIC ST-2 (inkl. QtySpec als eigenes Modell:
   Mode Absolute|Percent|Unspecified + Wert; ParseConfidence 0..1; RawPayload).
2. Datenbank: ProcessedSignalEvents (SignalSourceId, SourceRef, ProcessedAt;
   Unique-Index) und SignalJournalEntries (Muster CopyJournalEntries:
   UserId, SignalSourceId?, SignalGroupId?, Timestamp, Level, EventType,
   MessageJson mit RawPayload-Feld). Migration "SignalIngest".
3. Pipeline: Channel<Signal> registrieren (ChannelRegistrations-Konvention);
   ISignalSource-Laufzeitvertrag (StartAsync/StopAsync je enabled SignalSource-
   Instanz, schreibt normalisierte Signale in den Channel);
   SignalSourceHostService (IBackgroundService): startet/stoppt Quellen gemäß
   Konfiguration (30-s-Abgleich), setzt SignalSource.Status/LastError.
   Idempotenz-Gate VOR dem Channel: SourceRef bereits in ProcessedSignalEvents
   ⇒ verwerfen + Journal-Debug-Eintrag.
4. ISignalJournal (Muster ICopyJournal) + Telegram-Decorator analog
   CopyJournalTelegramDecorator (Warning/Error spiegeln; vorhandenen
   ITelegramNotifier wiederverwenden, nichts Neues bauen).
5. Manual-Quelle: POST /signals/manual/{sourceId} (JWT, UserId-gescoped,
   Quelle muss Typ Manual + Enabled sein): nimmt ein Signal-DTO an, vergibt
   SourceRef "manual:{Guid}", durchläuft Idempotenz-Gate + Channel wie jede
   andere Quelle. Kleines UI-Formular (Dialog) zum Absetzen von Test-Signalen
   auf der /config-Signal-Sources-Seite.
6. Tests: Idempotenz (Duplikat verworfen, auch nach Neustart-Simulation),
   Quellen-Lifecycle (enable/disable startet/stoppt), Journal-Decorator
   (Warning ⇒ Notifier-Fake aufgerufen), Manual-Endpoint-Validierung.

Abnahme: Migration läuft, Solutions bauen, Tests grün; manuelles Signal
erscheint im Journal (Ausführung folgt erst mit S4).
```

---

## Prompt S3 — Signal-Gruppen, Links & Navigation (ST-3)

```
Kontext: Repository CryptoManager.Net. Lies doc/ai/Architecture.md (CopyGroups/
CopyLinks/CopyLinkSymbolBlocks, CopyController, NavMenu mit dynamischen
Gruppen-Links, Environment-Konvention der UserApiKeys) und EPIC ST-3.
S1/S2 sind umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. Datenbank: SignalGroup (Id, UserId, SignalSourceId, Name, Status
   Active|Paused, CreatedAt), SignalLink (Id, SignalGroupId, ChildApiKeyId,
   Enabled, SizingMode FixedNotional|EquityPercent|FromSignal, SizingValue?,
   MaxSlDistancePct?, DailyOpenLimit?, ApprovalRequired bool,
   RequiresManualSync bool), SignalLinkSymbolBlocks (Muster
   CopyLinkSymbolBlocks). Migration "SignalGroups".
   Validierungen: Environment-Konsistenz Quelle↔Child ist hier nicht prüfbar
   (Quellen haben kein Environment) — stattdessen Warnhinweis-Flag im UI, wenn
   ein Live-Child an einer Quelle hängt; SizingValue Pflicht außer bei
   FromSignal.
2. SignalController (Muster CopyController): CRUD Gruppen + Links +
   SymbolBlocks, Pause/Resume (Status + Journal), GET Journal (paged, Filter).
   DELETE-Blockade aus S1 vervollständigen (Quelle in Gruppe ⇒ 409 mit Name).
3. UI: Navigationsbereich "Signal-Trading" in NavMenu.razor mit dynamischen
   Gruppen-Links (exakt das Copytrading-Muster); Gruppen-Seite
   /signals/{GroupId:int}: Quelle + Status, Links-Tabelle (Child, Sizing,
   Limits, Approval-Toggle, Blocklist-Dialog), Pause/Resume,
   Signal-Feed-Platzhalter (wird in S5/S6 gefüllt). DTO-Mirroring beachten.
4. Tests: CRUD + Validierungen (SizingValue-Pflicht, Blocklist-Eindeutigkeit),
   Pause-Semantik, Lösch-Blockaden in beide Richtungen (Quelle↔Gruppe,
   ApiKey↔Link analog bestehender ApiKey-Prüfungen — nachschlagen, ob
   ApiKeysController Lösch-Blockaden für CopyLinks hat, und SignalLinks dort
   ergänzen).

Abnahme: Migration läuft, Solutions bauen, Gruppen/Links per UI pflegbar,
Tests grün.
```

---

## Prompt S4 — SignalEngine: Ausführung & Korrelation (ST-4)

```
Kontext: Repository CryptoManager.Net. Lies doc/ai/Architecture.md SEHR GRÜNDLICH zum
Copytrading (CopyEngineService, CopyTradeExecutor, IChildTradingClient +
IChildTradingClientFactory, CopyTrade-Lebenszyklus, Fake-Pattern,
Position-Closed-Notification inkl. ROI-auf-Notional-Hinweis) und EPIC ST-4.
S2/S3 sind umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. Datenbank: SignalPosition (Id, SignalGroupId, OpenSourceRef, Symbol, Side,
   Status Open|Closed, OpenedAt, ClosedAt?) und SignalTrade (Id, SignalLinkId,
   SignalPositionId, Status-Lebenszyklus analog CopyTrade — Felder/Status-Enum
   am CopyTrade orientieren und im Code nachschlagen; zusätzlich
   SignalPriceEntry?, SlippagePct?, RejectReasonCode?, RejectDetailJson?).
   Migration "SignalTrades".
2. SignalEngineService (IBackgroundService): konsumiert den Signal-Channel,
   strikt sequenziell pro SignalGroup (Partitionierung), fächert pro enabled
   SignalLink auf. Korrelation als reine, testbare Klasse SignalCorrelator:
   RefSourceRef-Treffer > Fallback "jüngste offene SignalPosition gleicher
   Gruppe mit Symbol+Side" > kein Treffer ⇒ Journal-Warnung, keine Aktion;
   Mehrdeutigkeit ⇒ Warnung mit Kandidatenliste.
3. SignalTradeExecutor (scoped, Muster CopyTradeExecutor — prüfe zuerst, ob
   sich gemeinsame Teile in eine Basisklasse/Helfer extrahieren lassen, OHNE
   CopyTradeExecutor-Verhalten zu ändern; im Zweifel bewusst duplizieren und
   im Commit begründen):
   - Sizing je Link: FixedNotional (Notional/Preis → Qty), EquityPercent
     (Equity via IChildTradingClient-AccountSnapshot), FromSignal (QtySpec
     Pflicht, sonst Reject NoQty); Rundung auf Symbolregeln der Child-Börse,
     MinNotional-Unterschreitung ⇒ Reject.
   - Open: Market-Order + TP/SL aus dem Signal (sofern vorhanden), Slippage
     Signal-Entry vs. Fill messen und am SignalTrade speichern.
   - ModifyTpSl / PartialClose / Close analog Copytrading-Pfaden; Close räumt
     TP/SL auf, ermittelt Realized PnL und nutzt die BESTEHENDE
     Position-Closed-Notification (NotifyPositionClosedAsync-Pfad
     wiederverwenden — gleiche User-Toggles, gleiche ROI-Basis).
   - Blocklist-Check (SignalLinkSymbolBlocks) vor allem anderen.
   - Alle Rejects endgültig + journaliert (ReasonCodes als Enum), Links
     unabhängig voneinander.
4. Tests (FakeChildTradingClient/FakeExchangeState): Open→Close-Kette per
   RefSourceRef, Fallback-Korrelation, Mehrdeutigkeit, alle Sizing-Modi
   (Tabellen-Tests), PartialClose-Anteile, Reject-Pfade, Idempotenz
   (gleiches Signal zweimal im Channel ⇒ eine Ausführung — Gate aus S2 +
   Engine-Guard).

Abnahme: Migration läuft, Solutions bauen, Tests grün; Durchstich mit der
Manual-Quelle: Open-Signal ⇒ Position auf Testnet-Child, Close-Signal ⇒
geschlossen + Notification (manuell verifiziert, in
docs/SIGNAL_SMOKETEST.md dokumentiert).
```

---

## Prompt S5 — Schutz: EquityGuard, Limits, Approval-Modus, Kill-Switch (ST-5)

```
Kontext: Repository CryptoManager.Net. Lies doc/ai/Architecture.md
(EquityGuardService-Semantik) und EPIC ST-5. S4 ist umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. EquityGuardService um SignalLinks erweitern: gleiche Schwellwert-Semantik
   wie CopyLinks (Konfigurationsfeld am SignalLink ergänzen, Migration
   "SignalGuard"); Auslösung pausiert den Link, schließt gemäß bestehender
   Guard-Semantik (im Code nachschlagen: schließt der Guard Positionen oder
   pausiert er nur? Verhalten exakt spiegeln) und journaliert.
2. DailyOpenLimit je Link durchsetzen (rollierende 24 h): Überschreitung ⇒
   Reject(DailyLimit) + Link automatisch pausieren + Journal-Warnung.
3. MaxSlDistancePct je Link: Signal-SL weiter entfernt als erlaubt ⇒
   Reject(MaxSlExceeded) mit Ist/Soll (Open wird NICHT mit gekapptem SL
   ausgeführt — bewusst strenger als Copytrading, im XML-Kommentar begründen);
   Signal ganz ohne SL bei gesetzter Regel ⇒ Reject(NoSlDefined).
4. Approval-Modus: Tabelle SignalPendingApprovals (SignalTradeId bzw.
   vorgelagerter Intent, ExpiresAt, Answer?); Opens auf Links mit
   ApprovalRequired landen als Pending (Engine führt nicht aus), UI-Bereich
   auf der Gruppen-Seite mit Approve/Reject-Buttons; Timeout-Monitor
   (Minutentakt) verwirft abgelaufene Pendings mit Journal-Eintrag.
   Close/PartialClose/ModifyTpSl werden IMMER sofort ausgeführt (Safety).
   Pending-Benachrichtigung über ISignalJournal Level Warning (⇒ Telegram-
   Spiegelung inklusive, kein eigener Bot-Flow in dieser Story).
5. Kill-Switch: POST /signals/groups/{id}/panic — schließt alle offenen
   SignalTrades der Gruppe über den Executor, pausiert Gruppe + Links,
   Journal-Eintrag; UI-Button mit Bestätigungsdialog auf der Gruppen-Seite.
6. Tests: Guard-Auslösung für SignalLink, DailyLimit-Rollover, MaxSl-Fälle,
   Approval-Lebenszyklus (approve/reject/timeout, Close ignoriert Approval),
   Panic schließt genau die offenen Trades der Gruppe.

Abnahme: Migration läuft, Solutions bauen, Tests grün.
```

---

## Prompt S6 — Monitoring-UI, Reconciliation & Simulator (ST-6, ST-7)

```
Kontext: Repository CryptoManager.Net. Lies doc/ai/Architecture.md
(CopytradingPositionsPage-Aufbau mit drei Tabs + Dashboard-Sidebar,
ChildStatTile/CopyPerformanceChartGeometry-Wiederverwendung, Mobile-Pattern,
PositionReconciliationService-Prinzipien inkl. Bookkeeping-Row-Filterung,
Reconciliation/status-dot pattern, MasterSimulator) und EPIC ST-6/ST-7.
S4/S5 sind umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. SignalPositionsPage (/signals/{GroupId:int}/positions): drei Tabs
   (Positionen / P&L / Orderhistory) + Dashboard-Sidebar — bestehende
   generische Komponenten wiederverwenden (ChildStatTile, Performance-Chart-
   Geometrie), Mobile-Breakpoint-Pattern der Hauskonvention; Bookkeeping-Rows
   (Closed, Qty 0, PnL null) aus der Anzeige filtern wie beim Copytrading.
2. Signal-Feed auf der Gruppen-Seite vervollständigen: chronologisch alle
   Signale mit Parse-Ergebnis, RawPayload (aufklappbar), Ausführungsstatus je
   Link, Reject-Gründen; Filter (Zeitraum, Symbol, Status); server-paged.
3. SignalReconciliationService (IBackgroundService, Intervall wie
   PositionReconciliationService): vergleicht offene SignalTrades mit dem
   Child-Ist über IChildTradingClient (Position vorhanden? TP/SL wie
   erwartet?); Abweichung ⇒ SignalLink.RequiresManualSync = true + Journal;
   „both sides flat"-Aufräumen als Bookkeeping-Close; NIEMALS Orders
   platzieren. Status-Klassifizierung als reine Funktion (status-dot pattern).
4. Statistik-Endpoint + Kacheln: Korrelations-Trefferquote, Ø-Slippage,
   Reject-Quote nach ReasonCode je Gruppe/Link.
5. tools/SignalSimulator (Konsole, Muster MasterSimulator inkl.
   --confirm-live-Guard): spielt konfigurierbare Signalketten gegen die
   Manual-Quelle (Open→Modify→PartialClose→Close, kaputte Referenzen,
   Duplikate, Stale) mit einstellbarem Tempo; README mit
   Dauerlauf-Anleitung.
6. Neues [Explicit]-Projekt CryptoManager.Net.Signals.LiveTests (Muster
   Copytrading.LiveTests): kompletter Open→Close-Durchstich gegen
   Bybit-Testnet-Child.
7. Tests: Reconciliation-Klassifizierung (alle Statuskombinationen als reine
   Funktionstests), Feed-Paging, Statistik-Aggregation.

Abnahme: Solutions bauen, Tests grün, LiveTest-Durchstich bestanden,
docs/SIGNAL_DAUERLAUF.md (Simulator, 1 Woche, Abbruchkriterien) angelegt.
```

---

## Prompt T1 — Telegram-Quelle: Konfiguration & Verbindung (TG-1)

```
Kontext: Repository CryptoManager.Net. Lies FEATURE_Signalquelle_Telegram TG-1,
EPIC ST-1/ST-2 und den bestehenden ITelegramNotifier-Code (Bot-Infrastruktur
nachschlagen: wie wird der Bot-Token heute verwaltet?). S1/S2 sind umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. Telegram-Descriptor (ISignalSourceDescriptor): Felder BotTokenMode
   (OwnBot|SystemBot), BotToken (Secret, nur bei OwnBot), ChatId (long,
   optional bis Assistent durchlaufen). ValidateConfig + TestConnectionAsync:
   getMe (Token), getChat + Mitglieds-/Adminstatus des Bots im Zielchat;
   präzise Fehlertexte ("Bot ist nicht Admin des Kanals" etc.).
2. Chat-Einrichtungs-Assistent: solange ChatId leer ist, sammelt die Quelle im
   Verbindungsmodus eingehende Updates und bietet die gesehenen Chats (Id,
   Titel, Typ) im UI zur Auswahl an; Auswahl persistiert die ChatId.
3. Duplikat-Schutz: derselbe (BotToken/SystemBot, ChatId) nicht doppelt je
   User.
4. UI: typspezifisches Formular über den Descriptor (aus S1 generiert) —
   prüfen, ob der generische Formular-Renderer reicht; wo nicht (Assistent!),
   eine Telegram-spezifische Dialog-Komponente ergänzen.
5. Tests: Descriptor-Validierung, TestConnection gegen gemockten HTTP-Handler
   (getMe/getChat-Fixtures), Assistent-Zustandsübergänge.

Abnahme: Solutions bauen, Tests grün, Quelle mit echtem Test-Bot einrichtbar
(manuell verifiziert, in docs/TELEGRAM_SOURCE_SETUP.md dokumentiert).
```

---

## Prompt T2 — Telegram-Ingest: Polling, Dedupe, Aufholen (TG-2)

```
Kontext: Repository CryptoManager.Net. Lies FEATURE TG-2 und die
S2-Pipeline-Implementierung. T1 ist umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. TelegramSignalSource (ISignalSource-Implementierung): Long-Polling
   (getUpdates) — EIN Poll-Loop je Bot-Token (mehrere Quellen mit demselben
   Token teilen sich den Loop, Fan-out nach ChatId); Update-Offset je Token
   persistieren (neue Tabelle TelegramPollState), damit nach Neustart
   nahtlos aufgeholt wird.
   ACHTUNG Konflikt: Wenn der bestehende ITelegramNotifier-Bot ebenfalls
   getUpdates nutzt oder künftig nutzen könnte, dürfen nicht zwei Loops
   denselben Token pollen — prüfe die bestehende Notifier-Implementierung
   und konsolidiere auf einen gemeinsamen Update-Dispatcher, falls nötig
   (im Commit dokumentieren).
2. SourceRef "{ChatId}:{MessageId}"; nur Nachrichten des konfigurierten Chats;
   Text + Caption extrahieren; Weiterleitung an den Parser (T3 — bis dahin:
   alles als Unparsed journalieren, Pipeline-Verkabelung steht).
3. Frische-Fenster (Default 10 min, je Quelle konfigurierbar über den
   Descriptor): ältere Nachrichten ⇒ Journal "StaleSignal", keine Ausführung.
4. Edits (edited_message) und Kanal-Posts (channel_post/edited_channel_post)
   korrekt behandeln: channel_post wie message; Edits nur journalieren +
   Feed-Markierung (Signal-Feed zeigt "bearbeitet nach Empfang").
5. Fehlerpfade: Token ungültig/Bot entfernt ⇒ Quelle Status Error mit
   LastError; Netzwerkfehler ⇒ Backoff-Retry, Status Degraded ab 3 Fehlern.
6. Tests: Offset-Aufholen nach simuliertem Neustart, Dedupe über
   ProcessedSignalEvents, Stale-Fenster, Edit-Handling, Token-Sharing-Fanout —
   alles gegen gemockten HTTP-Handler mit Update-Fixtures.

Abnahme: Solutions bauen, Tests grün; echte Test-Gruppe liefert Nachrichten
bis in den Signal-Feed (Unparsed), dokumentiert im Setup-Doc aus T1.
```

---

## Prompt T3 — Telegram-Parser: Vorlagen mit Test-Vorschau (TG-3)

```
Kontext: Repository CryptoManager.Net. Lies FEATURE TG-3. T2 ist umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. Datenbank: TelegramParseTemplates (SignalSourceId, Order, Name, Pattern,
   Action, Enabled) + Normalisierungsregeln als Teil der Quellen-Config
   (Symbol-Aliasse, Side-Synonyme, Dezimal-Komma). Migration
   "TelegramTemplates".
2. Parser als reine Klasse TelegramSignalParser: Muster mit benannten
   Platzhaltern ({symbol}, {side}, {entry}, {tp}, {sl}, {qtyPercent}, {ref})
   → intern zu kompilierten Regex mit Named Groups übersetzt (Platzhalter-
   Syntax dokumentieren; Freitext zwischen Platzhaltern tolerant matchen);
   erste passende enabled-Vorlage gewinnt; Ergebnis: Signal mit
   ParseConfidence (1.0 bei Volltreffer, abgestuft bei fehlenden optionalen
   Feldern) oder Unparsed.
3. Verdrahtung in TelegramSignalSource: geparste Signale in die Pipeline,
   Unparsed ins Journal + Feed mit "Als manuelles Signal übernehmen"-Aktion
   (öffnet den Manual-Dialog aus S2 vorbefüllt mit Rohtext-Bezug).
4. UI Vorlagen-Editor je Telegram-Quelle: Liste (sortierbar), Editor mit
   Live-Vorschau (Beispieltext → Parse-Ergebnis je Vorlage), Zugriff auf die
   letzten 50 empfangenen Nachrichten als Testfälle, speicherbare
   Regressionsliste (TelegramParserTestCases-Tabelle: Text + erwartetes
   Ergebnis; "Alle Testfälle prüfen"-Button).
5. Zwei mitgelieferte Beispiel-Vorlagen (gängige Formate wie
   "LONG BTCUSDT Entry 42000 TP 44000 SL 41000" und ein mehrzeiliges Format)
   als kopierbare Presets, in docs/TELEGRAM_TEMPLATES.md dokumentiert.
6. Tests: Parser-Fixtures (Treffer, Teiltreffer, Unparsed, Normalisierung,
   Dezimal-Komma, Groß/Klein), Vorlagen-Reihenfolge, Regressionslisten-Lauf.

Abnahme: Solutions bauen, Tests grün, Vorlage per UI anleg- und testbar.
```

---

## Prompt T4 — Telegram-Korrelation über Replies (TG-4)

```
Kontext: Repository CryptoManager.Net. Lies FEATURE TG-4 und die
SignalCorrelator-Implementierung aus S4. T3 ist umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. TelegramSignalSource: reply_to_message ⇒ RefSourceRef =
   "{ChatId}:{ReplyToMessageId}" am Signal setzen; ist die Reply-Nachricht
   selbst kein bekanntes Signal (nicht in ProcessedSignalEvents), trotzdem
   setzen — der Correlator behandelt Nicht-Treffer bereits.
2. Symbol-Erbschaft: Close/Modify-Signal ohne Symbol ({symbol} nicht gematcht)
   + vorhandener RefSourceRef ⇒ Symbol/Side aus der referenzierten
   SignalPosition übernehmen (Erweiterung im SignalCorrelator als klar
   abgegrenzter Schritt, quellenneutral implementiert).
3. Mehrdeutigkeits-/Approval-Verhalten aus ST-4/ST-5 verifizieren: Close ohne
   Reply und ohne Symbol, mehrere offene Positionen ⇒ Warnung mit
   Kandidatenliste; bei ApprovalRequired als Pending mit Kandidaten-Auswahl
   im Approval-UI (Auswahlfeld ergänzen).
4. Tests (Fixtures): Reply-Close, Reply-ModifyTpSl, Freitext-Close mit Symbol,
   Close ohne alles (Warnung), Kandidaten-Auswahl im Approval-Pfad;
   Ende-zu-Ende-Fixture: Open-Nachricht → Reply "Close" → Position zu.

Abnahme: Solutions bauen, Tests grün; Durchstich in der echten Test-Gruppe
(Open-Post, Reply "close") gegen Testnet-Child dokumentiert.
```

---

## Prompt V1 — TradingView-Webhook-Endpoint & Sicherheit (TV-1)

```
Kontext: Repository CryptoManager.Net. Lies FEATURE_Signalquelle_TradingView
TV-1, EPIC ST-1/ST-2 und doc/ai/Architecture.md (AuthMiddleware/[AllowAnonymous],
Caching/Middleware-Aufbau). S1/S2 sind umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. TradingView-Descriptor: Felder Passphrase (Secret, Pflicht), IpAllowlist
   (Liste, vorbefüllt mit den offiziellen TradingView-Webhook-IPs als
   Konstante — Werte beim Implementieren aus der TradingView-Doku übernehmen
   und als wartbare Konstante mit Quellenkommentar ablegen), AllowlistEnabled
   (Default true), RateLimitPerMinute (Default 60). SourceToken (URL-Secret)
   wird beim Anlegen generiert (kryptografisch, 32 Zeichen) und ist über
   einen "Rotate"-Endpoint erneuerbar.
2. Endpoint POST /signals/tradingview/{sourceToken} ([AllowAnonymous]):
   - Lookup über Token-Hash (Token nie im Klartext in der DB); unbekannt ⇒
     404 ohne Body.
   - Reihenfolge: IP-Check (wenn enabled) → Rate-Limit → Payload-Größenlimit
     (16 KB) → Roh-Payload in neue Tabelle TradingViewInbox (SignalSourceId,
     ReceivedAt, SourceIp, RawBody, ProcessState Pending|Processed|Rejected,
     RejectReason?) → sofort 200. KEINE Verarbeitung im Request-Pfad
     (accept-then-process).
   - Fehlversuche (falsches Token via bekanntem Muster, IP-Verstoß,
     Rate-Limit) journalieren (Level Warning, mit IP).
3. Inbox-Processor (IBackgroundService): verarbeitet Pending-Einträge →
   Passphrase-Prüfung (401-äquivalent: Rejected + Journal) → Weitergabe an
   den Übersetzer (V2; bis dahin: als Unparsed journalieren) → ProcessState
   pflegen.
4. UI-Einrichtung: fertige Webhook-URL (aus Server-BaseUrl-Konfiguration +
   Token) mit Copy-Button, Passphrase write-only, Allowlist-Editor,
   Rotate-Button mit Bestätigung; Hinweisbox zur Erreichbarkeits-
   Voraussetzung (öffentliches HTTPS) und fehlender Zustellgarantie.
5. Tests: Token-Lookup (hash), IP-Allowlist an/aus, Rate-Limit, Größenlimit,
   accept-then-process (Endpoint schreibt nur Inbox), Passphrase-Ablehnung im
   Processor.

Abnahme: Migration ("TradingViewInbox") läuft, Solutions bauen, Tests grün;
curl-Beispiele in der .http-Datei bzw. docs/TRADINGVIEW_SETUP.md.
```

---

## Prompt V2 — TradingView-Payload-Schema & Übersetzung (TV-2)

```
Kontext: Repository CryptoManager.Net. Lies FEATURE TV-2. V1 ist umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. Payload-Schema v1 als Record + Validierung (System.Text.Json, strikt):
   Pflicht: version, passphrase, action (open|close|partial_close|modify),
   symbol; optional: side, qty, qtyPercent, entry, tp, sl, orderId,
   refOrderId, marketPosition, prevMarketPosition, alertTime (ISO-8601).
   Übersetzer TradingViewSignalTranslator (reine Klasse) → ST-2-Signalmodell;
   SourceRef = orderId, sonst Hash(SourceId, symbol, alertTime, action);
   RefSourceRef = refOrderId, sonst orderId bei close/modify (Konvention:
   gleiche Id für Entry/Exit-Paar), sonst leer.
2. Symbol-Normalisierung: "BYBIT:BTCUSDT.P"/"BTCUSDT.P"/"BTCUSD" →
   Systemsymbol; Regeln + Alias-Tabelle je Quelle (Descriptor-Feld);
   nicht auflösbar ⇒ Unparsed-Journal, Inbox Rejected(SymbolUnknown).
3. Frische-Prüfung: alertTime älter als Frische-Fenster (Descriptor-Feld,
   Default 10 min) ⇒ Rejected(Stale) + Journal; fehlendes alertTime ⇒
   ReceivedAt gilt (dokumentieren).
4. Inbox-Processor aus V1 verdrahten: validieren → übersetzen → Idempotenz-
   Gate → Signal-Channel; jeder Schemafehler mit präzisem Grund in
   RejectReason + Journal.
5. UI: Kopiervorlagen-Bereich in der Quellen-Einrichtung — zwei Vorlagen
   (Strategie-Alert mit {{strategy.*}}-Platzhaltern, statischer Indikator-
   Alert) mit eingesetzter Passphrase-Variable und Kurzanleitung;
   docs/TRADINGVIEW_SETUP.md um die Vorlagen + Alert-Anlage-Schritte
   erweitern.
6. Tests: Schema-Fixtures (gültig, jedes fehlende Pflichtfeld, falsche Typen,
   unbekannte Version), Übersetzung inkl. SourceRef/RefSourceRef-Regeln,
   Symbol-Normalisierungstabelle, Stale-Fälle.

Abnahme: Solutions bauen, Tests grün; Ende-zu-Ende: curl-Payload → Signal im
Feed (Ausführung über S4 gegen Testnet manuell verifiziert).
```

---

## Prompt V3 — TradingView: Korrelation, Ingest-Log & Replay (TV-3)

```
Kontext: Repository CryptoManager.Net. Lies FEATURE TV-3, SignalCorrelator
(S4) und die Inbox aus V1/V2. V2 ist umgesetzt.
Alle Feature Dokumente im ordner doc/Feature signaltrading/

Aufgabe:
1. Plausibilitätsprüfung: marketPosition/prevMarketPosition (wenn beide
   vorhanden) gegen die abgeleitete Aktion prüfen (flat→long = Open Long,
   long→flat = Close, long→short = Close + Open als ZWEI Signale in korrekter
   Reihenfolge — Flip-Fall explizit implementieren und testen); Widerspruch ⇒
   Journal-Warnung, Ausführung nur bei eindeutiger Aktion.
2. Ingest-Log-UI je TradingView-Quelle (auf der Quellen-Detail-/Config-Seite):
   server-paged Tabelle der TradingViewInbox (Zeit, IP, ProcessState,
   RejectReason, erzeugte SignalRef), RawBody aufklappbar; Filter nach State/
   Zeitraum.
3. Replay: Button je Rejected-Eintrag "Erneut verarbeiten" (POST
   /signals/tradingview-inbox/{id}/replay, JWT): läuft erneut durch
   Passphrase→Schema→Übersetzung→Idempotenz-Gate — Dedupe respektieren
   (bereits verarbeitete SourceRef ⇒ Ergebnis "Duplicate", kein zweites
   Signal); gedacht für den Fall "Alias/Vorlage korrigiert, alte Payload
   nachziehen".
4. Test-Webhook: Button in der Einrichtung sendet eine generierte
   Beispiel-Payload intern durch den kompletten Pfad als Dry-Run
   (Kennzeichnung am Inbox-Eintrag, erzeugt NIE ein ausführbares Signal)
   und zeigt das Stationen-Ergebnis (IP/Token übersprungen, Schema ok,
   Übersetzung ok, Symbol ok).
5. Tests: Flip-Fall (zwei Signale, Reihenfolge), Widerspruchs-Warnung,
   Replay-Dedupe, Dry-Run erzeugt kein Signal, Ingest-Log-Paging.

Abnahme: Solutions bauen, Tests grün; kompletter Strategie-Durchstich
(Entry-Alert → Exit-Alert gegen Testnet-Child) in docs/TRADINGVIEW_SETUP.md
als Checkliste dokumentiert und abgehakt.
```

---

### Hinweise

- **Wiederverwendung ist Programm:** Ausführung (`IChildTradingClient`), EquityGuard, Journal-/Telegram-Decorator, Close-Notification, Reconciliation-Prinzip („nie auto-korrigieren"), Fake-Test-Pattern und Simulator-Muster stammen 1:1 aus dem Copytrading — die Prompts weisen Claude Code jeweils an, das Original im Code nachzuschlagen, statt Verhalten zu erraten. Bei Abweichung zwischen Prompt und Repo-Code gilt der Repo-Code.
- **Sicherheitsprinzipien über alle Quellen:** Signale werden nie „best effort" ausgeführt (Unparsed/Stale/mehrdeutig ⇒ journalieren statt raten); Close-Aktionen sind nie approval-pflichtig; alle Trading-Tests gegen Testnet/Demo mit `--confirm-live`-Guard.
- Telegram und TradingView sind unabhängig umsetzbar — sinnvolle erste Ausbaustufe ist S1–S6 + eine der beiden Quellen; die zweite folgt ohne Änderungen am Core.
