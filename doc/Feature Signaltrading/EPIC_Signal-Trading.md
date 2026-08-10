# Epic: Signal-Trading

**Betrifft:** CryptoManager.Net (Server, UI, Datenbank).
Zugehörige Dokumente: `Architecture.md` (Ist-Stand 2026.8.10.1559), `FEATURE_Signalquelle_Telegram_Userstories.md`, `FEATURE_Signalquelle_TradingView_Userstories.md`, `CLAUDE_CODE_PROMPTS_Signal_Trading.md`.

---

## 1. Epic-Beschreibung

Signal-Trading erweitert das Copytrading-Prinzip auf **externe Signalquellen**: Beim Copytrading ist der Signalgeber ein Börsen-Account (Master), dessen Fills live getrackt werden. Beim Signal-Trading ist der Signalgeber eine konfigurierbare Quelle — z. B. ein Telegram-Chat, in dem Trades gepostet werden, oder eine TradingView-Strategie, die Alerts per Webhook sendet. Weitere Quellen sollen später mit demselben Muster anbindbar sein, so wie heute Börsen über CryptoClients.Net angebunden werden.

Ein **eingehendes Signal ist im Prinzip eine Order**: Symbol, Richtung, Aktion (Open/Close/Modify), optional Entry/TP/SL/Menge. Jedes Signal trägt eine `SourceRef` (quelleneigene Id), und ein späteres Signal kann sich auf ein früheres beziehen — „Open BTC" gefolgt von „Close BTC" schließt genau die Position, die das erste Signal eröffnet hat.

Verwendung wie beim Copytrading: Der Benutzer richtet eine **Signalquelle** ein (Parameter quellentyp-abhängig, Bedienung wie die API-Key-Konfiguration), erstellt eine **Signal-Gruppe** auf dieser Quelle und **linkt 1–N Child-Accounts** mit je eigener Sizing-/Risiko-Konfiguration. Die Ausführung nutzt die vorhandene, erprobte Copytrading-Ausführungsseite (`CopyTradeExecutor`-Muster → `IChildTradingClient`), inklusive EquityGuard, Journal (mit Telegram-Spiegelung) und Reconciliation-Sicherheitsnetz.

## 2. Architektur-Einordnung (Wiederverwendung vor Neubau)

| Baustein | Signal-Trading | Herkunft |
|---|---|---|
| Ingest | `ISignalSource`-Plugins (Telegram, TradingView, Manual/Test) → normalisiertes `Signal` → In-Process-Channel | neu; Muster analog `IMasterEventSource` + Publisher/Channel-Pipeline |
| Idempotenz | `ProcessedSignalEvents` (SourceInstanceId + SourceRef) | Muster `ProcessedMasterEvents` |
| Konfiguration | `SignalSources` (Instanz + typspezifisches Config-JSON), `SignalGroups`, `SignalLinks`, `SignalLinkSymbolBlocks` | Muster `UserApiKeys` / `CopyGroups`/`CopyLinks`/`CopyLinkSymbolBlocks` |
| Ausführung | `SignalEngineService` → `SignalTradeExecutor` → **`IChildTradingClient`** (unverändert) | Copytrading-Seam, `FakeChildTradingClient`-testbar |
| Positionsführung | `SignalTrades` je Link (+ `SignalPositions` je Gruppe als Korrelationsanker) — **die Signalkette ist die Wahrheit**, es gibt keinen Master-Account als Referenz | neu (zentraler Unterschied zum Copytrading) |
| Schutz | `EquityGuardService` (erweitert um SignalLinks), Symbol-Blocklist, optionaler Approval-Modus | vorhanden / neu |
| Journal & Alarme | `SignalJournalEntries` + Telegram-Decorator-Muster; Close-Notification wie beim Copytrading | vorhanden (Muster) |
| Sicherheitsnetz | `SignalReconciliationService`: vergleicht `SignalTrades` mit Child-Ist, **nie Auto-Korrektur**, nur `SignalLink.RequiresManualSync` | Muster `PositionReconciliationService` |

**Bewusste Abgrenzungen des Epics:** Futures `PerpetualLinear` wie das übrige System (Bybit-gehärtet, andere Börsen generisch); kein Backtesting von Signalquellen in V1; keine Signal-Weiterveröffentlichung (der CryptoManager ist Konsument, nicht Publisher); Signalquellen liefern Intents — Slippage/Abweichungen zwischen Signal-Preis und Ausführungspreis werden gemessen und angezeigt, aber nicht „korrigiert".

---

## 3. Feature: Signal-Trading Core (allgemeiner Teil)

### ST-1 — Signalquellen verwalten
**Als** Benutzer **möchte ich** Signalquellen-Instanzen anlegen und konfigurieren wie API-Keys, **damit** verschiedene Quellentypen einheitlich verwaltet werden.

Akzeptanzkriterien:
1. Entity `SignalSource`: Id, UserId, SourceType (Telegram | TradingView | Manual), Label (unique je User), Enabled, Status (Ok | Degraded | Error + LastError), typspezifische Konfiguration als validiertes JSON.
2. UI unter `/config` als eigener Tab „Signal Sources" (Muster API-Keys-Tab, DTO-Mirroring-Konvention): Anlegen mit Typ-Auswahl, typspezifisches Konfigurationsformular (vom Plugin definiert), Verbindungstest-Button, Status-Anzeige.
3. Secrets in der Quellen-Konfiguration (Tokens, Passphrases) werden verschlüsselt gespeichert und im UI nie wieder im Klartext angezeigt (Write-only, Muster API-Secret).
4. Löschen ist blockiert (409 mit Begründung), solange eine Signal-Gruppe die Quelle verwendet.

### ST-2 — Normalisiertes Signalmodell & Ingest-Pipeline
**Als** System **möchte ich** Signale aller Quellen in ein einheitliches Modell normalisieren und exactly-once verarbeiten, **damit** die Engine quellenunabhängig arbeitet.

Akzeptanzkriterien:
1. `Signal`-Modell: SignalId, SignalSourceId, SourceRef (quelleneigene Id, z. B. Telegram-MessageId, TradingView-Alert-Id), RefSourceRef? (Bezug auf früheres Signal), Action (Open | Close | PartialClose | ModifyTpSl), Symbol, Side, optional EntryPrice/Tp/Sl/QtySpec (absolute Menge | Prozent | nicht angegeben), ReceivedAt, RawPayload, ParseConfidence.
2. `ISignalSource`-Plugin-Vertrag: Start/Stop je Quelle, liefert normalisierte Signale in einen Channel; Registrierung analog `AddAsSingletonAndBackgroundService`-Konvention.
3. Idempotenz: `ProcessedSignalEvents` (SignalSourceId, SourceRef) — dieselbe Quellen-Nachricht erzeugt nie zwei Signale, auch nach Neustart/Reconnect.
4. Jedes empfangene, verworfene oder nicht parsebare Signal erzeugt einen `SignalJournal`-Eintrag mit RawPayload (Warning/Error werden per bestehendem Telegram-Decorator-Muster gespiegelt).
5. Eine eingebaute Quelle `Manual` erlaubt das Absetzen von Test-Signalen über UI/API (Grundlage für Tests und den Signal-Simulator, analog `MasterSimulator`).

### ST-3 — Signal-Gruppen & Child-Links
**Als** Benutzer **möchte ich** auf einer Signalquelle eine Gruppe erstellen und 1–N Child-Accounts mit eigener Konfiguration linken, **damit** Signale wie beim Copytrading auf meine Konten wirken.

Akzeptanzkriterien:
1. `SignalGroup` (Quelle, Name, Status Active/Paused) und `SignalLink` (Child = UserApiKey, Enabled, Sizing-Konfiguration, Environment-Konsistenz demo/live validiert) analog `CopyGroups`/`CopyLinks`; `SignalLinkSymbolBlocks` als Blocklist je Link.
2. Sizing je Link, da Signale oft keine Menge tragen: FixedNotional (X USDT) | EquityPercent (X % der Child-Equity) | FromSignal (nur wenn QtySpec vorhanden, sonst Ablehnung mit Journal-Grund) — Pflichtangabe beim Link-Anlegen.
3. Pausieren stoppt neue Opens sofort; offene `SignalTrades` bleiben steuerbar (Close-/Modify-Signale und manuelles Schließen wirken weiter).
4. UI: Navigationsbereich „Signal-Trading" mit dynamischen Gruppen-Links (Muster Copytrading in `NavMenu.razor`), Gruppen-Seite mit Link-Verwaltung.

### ST-4 — SignalEngine: Ausführung & Open/Close-Korrelation
**Als** System **möchte ich** Signale pro Gruppe sequenziell ausführen und Folge-Signale über die SourceRef-Kette der richtigen Position zuordnen, **damit** „Open BTC → Close BTC" deterministisch genau die eröffnete Position schließt.

Akzeptanzkriterien:
1. `SignalEngineService` konsumiert den Signal-Channel, verarbeitet strikt sequenziell pro Gruppe und fächert pro enabled `SignalLink` auf; Ausführung über `SignalTradeExecutor` → `IChildTradingClient` (Fake-testbar, kein neuer Exchange-Zugriffspfad).
2. Open: `SignalPosition` (Gruppe, SourceRef, Symbol, Side) + je Link ein `SignalTrade` (Status-Lebenszyklus analog `CopyTrade`, inkl. Entry-Slippage-Messung Signal-Preis vs. Fill).
3. Close/Modify-Korrelation: explizit per RefSourceRef; fehlt sie, greift die dokumentierte Fallback-Regel „jüngste offene SignalPosition der Gruppe mit gleichem Symbol+Side"; kein Treffer → Journal-Warnung, keine Aktion.
4. PartialClose reduziert anteilig; ModifyTpSl setzt TP/SL auf den Childs; Close räumt TP/SL-Orders auf und meldet Realized PnL (Close-Notification-Verhalten wie Copytrading, per User-Toggle).
5. Ablehnungen (Blocklist, Sizing nicht ermittelbar, MinNotional unterschritten, Symbol auf Child-Börse nicht handelbar) sind endgültig, journaliert mit Reason-Code und betreffen nur den jeweiligen Link.

### ST-5 — Schutzmechanismen: EquityGuard, Limits, Approval-Modus
**Als** Benutzer **möchte ich** Schutzschalter und optional eine manuelle Freigabe je Signal, **damit** fehlerhafte oder bösartige Signale kein Konto leerräumen.

Akzeptanzkriterien:
1. `EquityGuardService` überwacht SignalLinks mit derselben Schwellwert-Semantik wie CopyLinks (Erweiterung, kein Parallelbau).
2. Pro Link: Tages-Limit an Opens (Default konfigurierbar) und optional MaxSl-Distanz; Überschreitung ⇒ Ablehnung + Journal; Tages-Limit-Bruch pausiert den Link automatisch.
3. Approval-Modus je Link (Default aus): Opens landen als `PendingApproval` (Timeout konfigurierbar, Default 15 min) und werden erst nach Bestätigung im UI ausgeführt; Close-Signale werden aus Sicherheitsgründen **immer sofort** ausgeführt.
4. Kill-Switch je Gruppe: „Alle Positionen schließen & pausieren" mit Bestätigungsdialog.

### ST-6 — Monitoring, Journal & Reconciliation
**Als** Benutzer **möchte ich** Positionen, Historie und alle Signal-Ereignisse einsehen sowie Abweichungen erkennen, **damit** ich dem System vertrauen und eingreifen kann.

Akzeptanzkriterien:
1. `SignalPositionsPage` im Muster der `CopytradingPositionsPage` (drei Tabs Positionen/P&L/Orderhistory + Dashboard-Sidebar mit Balance-Tiles/Performance-Chart — vorhandene generische Komponenten wie `ChildStatTile` wiederverwenden, mobile-responsive nach Hauskonvention).
2. Signal-Feed je Gruppe: chronologische Liste aller Signale mit RawPayload, Parse-Ergebnis, Ausführungsstatus je Link, Ablehnungsgründen.
3. `SignalReconciliationService` (periodisch): vergleicht `SignalTrades` mit dem Child-Ist (Positionen/TP/SL), bootstrapped nichts, korrigiert nichts automatisch — setzt nur `SignalLink.RequiresManualSync` und journaliert (Muster `PositionReconciliationService`, inklusive Filterung reiner Bookkeeping-Rows aus der Anzeige).
4. Statistik je Gruppe/Link: Trefferquote der Signal-Korrelation, Ø-Slippage, Ablehnungsquote nach Reason-Code.

### ST-7 — Signal-Simulator & Testinfrastruktur
**Als** Entwickler **möchte ich** Signalketten automatisiert einspeisen können, **damit** Engine und Quellen dauerhaft regressionsgetestet sind.

Akzeptanzkriterien:
1. Konsolen-Tool `SignalSimulator` (Muster `MasterSimulator`): spielt konfigurierbare Signalketten (Open→Modify→PartialClose→Close, fehlerhafte Referenzen, Duplikate) gegen die Manual-Quelle ein; verweigert Live-Umgebungen ohne `--confirm-live`.
2. Unit-/Integrationstests nach Hauskonvention (`TestDbContextFactory`, `FakeChildTradingClient`/`FakeExchangeState`): Korrelation inkl. Fallback, Sizing-Varianten, Idempotenz, Approval-Timeout, EquityGuard-Auslösung.
3. Ein `[Explicit]`-LiveTest-Szenario gegen Bybit-Testnet (Muster `Copytrading.LiveTests`) für den vollständigen Open→Close-Durchstich.
