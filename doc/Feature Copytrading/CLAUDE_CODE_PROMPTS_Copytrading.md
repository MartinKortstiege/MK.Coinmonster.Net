# Claude Code Prompts: Copytrading (ein Prompt je User Story)

Basis: `FEATURE_Copytrading_Userstories.md` und `ARCHITEKTUR_Copytrading.md` — beide ins Repo-Root des CryptoManager.Net legen; jeder Prompt verweist darauf. Reihenfolge US-1 → US-8 einhalten; nach jedem Prompt bauen, Migration prüfen, committen. US-1 bis US-8 betreffen das Repository **CryptoManager.Net**; nur der Seeker-Teil von US-7 das Repository **CryptoSeeker**.

---

## Prompt US-1 — Mehrere Trading-Accounts pro Börse

```
Kontext: Repository CryptoManager.Net (Server net10.0, EF Core/SQL Server).
Lies FEATURE_Copytrading_Userstories.md (US-1) und ARCHITEKTUR_Copytrading.md
Abschnitt 1. Ist-Zustand: UserApiKey erlaubt mehrere ApiKeys pro Börse



---

## Prompt US-2 — Copy-Gruppen und Links (Konfiguration + API + UI-Gerüst)

```
Kontext: Repository CryptoManager.Net, US-1 ist umgesetzt (mehrere Accounts,
AccountResolver). Lies FEATURE (US-2) und ARCHITEKTUR Abschnitte 2 und 3.3.

Aufgabe:
1. Datenbank: Entities CopyGroup, CopyLink, CopyTrade, CopyJournalEntry exakt nach
   ARCHITEKTUR Abschnitt 2 (inkl. Unique-Index CopyTrade(CopyLinkId, MasterOrderId)),
   Migration "Copytrading".
2. Rollen-Validierung als eigene, testbare Klasse CopyRoleValidator:
   Ein Account darf systemweit (über alle Gruppen des Users) nur EINE Rolle haben —
   entweder Master ODER Child, nie beides; Master ≠ Child innerhalb der Gruppe;
   ein Child-Account nur in einer Gruppe. Verstöße → sprechende ApiErrors.
3. CopyController (JWT, UserId-gescoped, Konventionen wie bestehende Controller):
   - GET/POST /Copy/groups, GET/PUT/DELETE /Copy/groups/{id}
   - POST /Copy/groups/{id}/pause und /resume (Status-Wechsel + Journal-Eintrag)
   - POST/PUT/DELETE /Copy/groups/{id}/links (Factor > 0 validieren; Regel-Felder
     MinProfitRatePct/MinProfitAmount/MaxSlPct/TrailingSlPct optional, >0 wenn gesetzt)
   - GET /Copy/journal?groupId=&from=&to=&eventType= (paged)
   - Response-/Request-Modelle unter Models/Response bzw. Models/Requests.
4. Journal-Schreiber als injizierbare Klasse ICopyJournal (Append-only) — wird von
   Controller UND später von der Engine genutzt; jede Konfigurationsänderung
   (Gruppe/Link/Pause) erzeugt einen Eintrag mit Vorher/Nachher-Json.
5. UI (CryptoManager.Net.UI): neuer Bereich "Copytrading" mit Gruppen-Übersicht
   (Status, Master-Label, Child-Anzahl, Pause/Resume) und Gruppen-Detailseite
   (Links-Tabelle mit Faktor + Regel-Editor als Dialog; Regel-Felder leer =
   "1:1 kopieren" als Hinweistext). Rest-Service CopyService nach dem Muster der
   bestehenden Services.
6. DELETE-Schutz aus US-1 vervollständigen (Account in Gruppe → 409 mit Gruppenname).
7. Tests: CopyRoleValidator (alle Konstellationen), Link-Validierung, Pause-Semantik
   (Status + Journal).

Abnahme: Migration läuft, Solutions bauen, Gruppen/Links per UI anleg- und
pausierbar, Journal zeigt Konfigurationsänderungen, Tests grün.
```

---

## Prompt US-3 — MasterTrackerService

```
Kontext: Repository CryptoManager.Net, US-1/US-2 umgesetzt. Lies FEATURE (US-3) und
ARCHITEKTUR Abschnitt 3.1. Vorbilder im Repo: Hintergrunddienst-Konvention
(IBackgroundService + AddAsSingletonAndBackgroundService), Channel-Pipeline
(CryptoManager.Net.Publish/Process), Shared-Socket-Clients von CryptoClients.Net
(exakte Interface-Namen für User-Order-/UserTrade-Subscriptions im NuGet-Quellcode
nachschlagen, nicht raten).

Aufgabe:
1. Event-Modell in einem neuen Ordner Copytrading/: MasterEvent (GroupId,
   MasterAccountId, Symbol, Typ { EntryFilled, ExitFilled, TpSet, TpMoved,
   TpCancelled, SlSet, SlMoved, SlCancelled }, Menge, Preis, ExchangeOrderId,
   Timestamp, RawJson) + Channel<MasterEvent> als Singleton (Muster der
   bestehenden Publisher).
2. MasterTrackerService (IBackgroundService):
   - Lädt aktive CopyGroups; pro Gruppe eine TrackingSession mit den Credentials
     des Master-Accounts (AccountResolver): User-Data-Subscription für Order- und
     Trade-Updates über die Shared-Socket-Clients; Reconnect-Handling der
     CryptoExchange.Net-Subscriptions nutzen.
   - Konfigurations-Watch: neue/pausierte/gelöschte Gruppen im 30-s-Takt abgleichen
     (Sessions starten/stoppen).
   - REST-Aufholen: nach (Re-)Connect und zusätzlich alle PollIntervalSeconds
     (Default 30, appsettings) Orders/Trades seit dem letzten verarbeiteten
     Timestamp laden; Dedupe über eine Tabelle ProcessedMasterEvents
     (GroupId, ExchangeEventId, Timestamp; Migration ergänzen) — kein Event doppelt
     in den Channel.
   - Filter: Orders mit ClientOrderId-Präfix "CPY-" oder "MKO-" verwerfen.
   - TP/SL-Klassifizierung v1 als eigene, testbare Klasse MasterOrderClassifier:
     offene Gegenrichtungs-Limit-Order über dem Einstand = TP, Stop-/Stop-Limit-Order
     unter dem Einstand = SL (bzw. native TP/SL-Order-Typen der Shared-Modelle,
     wenn vorhanden); Heuristik in XML-Doku dokumentieren.
   - Jedes klassifizierte Event → Channel + Journal (EventType MasterFill etc.).
3. Fake-Infrastruktur für Tests: IMasterEventSource-Abstraktion zwischen
   Socket/REST und Klassifizierung, damit Unit-Tests aufgezeichnete Order-Sequenzen
   einspeisen können.
4. Tests: Klassifizierung (Long-Position mit TP+SL, nur SL, TP verschieben,
   Ignorieren von CPY-/MKO-Orders), Dedupe (gleiches Event zweimal → ein
   Channel-Eintrag), Aufhol-Logik nach simuliertem Disconnect.

Abnahme: Solution baut, Tests grün; gegen ein Exchange-Testnet (manuell, in
docs/COPY_TRACKER_SMOKETEST.md dokumentiert) erscheinen Fill- und
SL-Verschiebe-Events im Journal.
```

---

## Prompt US-4 — CopyEngine: Duplizierung mit Faktor

```
Kontext: Repository CryptoManager.Net, US-1–US-3 umgesetzt (MasterEvents landen in
einem Channel). Lies FEATURE (US-4) und ARCHITEKTUR Abschnitt 3.2 inkl.
Sicherheits-Leitplanken und Abschnitt 5 (Teilfüllungen, QuoteMismatch,
InsufficientBalance).

Aufgabe:
1. ClientOrderId-Schema als Klasse CopyOrderIds: "CPY-{linkId8}-{tag}" mit Tags
   E{n}/TP{n}/SL{n}/X{n} (Exit); Build/TryParse/IsOwnedBy + Unit-Tests
   (Längenlimit <= 32 Zeichen beachten).
2. CopyEngineService (IBackgroundService): konsumiert den MasterEvent-Channel,
   verarbeitet Events strikt sequenziell pro GroupId (Partitionierung, z. B.
   eine Verarbeitungs-Queue je Gruppe), fächert pro aktivem CopyLink auf.
3. VolumeCalculator: ChildQty = MasterQty × Factor, gerundet auf die
   Symbol-Handelsregeln der Child-Börse (Lot-/Step-/MinNotional aus den
   Shared-Symbol-Daten von CryptoClients.Net; pro Börse+Symbol 10 min cachen).
   Unterschreitung MinNotional/MinQty → Reject(MinOrderSize). Quote-Währung des
   Symbols auf der Child-Börse ungleich Master-Quote → Reject(QuoteMismatch).
4. Executor für EntryFilled:
   - CopyTrade anlegen (Status Pending; Unique-Index fängt Doppelverarbeitung —
     bei Konflikt: Event verwerfen, Journal-Hinweis).
   - Vor dem Platzieren: per GET open orders mit ClientOrderId prüfen, ob
     CPY-{linkId8}-E{n} bereits existiert (Neustart-Idempotenz).
   - Market-Order über den Shared-Client des Child-Accounts (AccountResolver);
     Fill-Preis erfassen, Slippage zu MasterEntryPrice speichern; Status Copied.
   - Fehler (Guthaben, API, Symbol nicht handelbar) → Status Rejected/Error mit
     ReasonCode; andere Links unabhängig weiterverarbeiten.
   - Teilfüllungs-Regel aus der Architektur: Aggregationsfenster (Default 5 s,
     konfigurierbar) pro Master-Order; Nachfüllungen erzeugen E2, E3, …
5. Executor für ExitFilled: anteilige (Factor) Market-Gegenorder X{n}, zugehörige
   offene TP/SL-Child-Orders stornieren (kommen in US-6, defensiv implementieren),
   CopyTrade → Closed, realisierte PnL berechnen und im Journal ablegen.
6. Tages-Limit pro CopyLink (Default 50 Copy-Trades/24 h, appsettings) — bei
   Überschreitung Reject(DailyLimit) + Gruppe automatisch pausieren + Journal-Alarm.
7. Fake-Exchange für Integrationstests: In-Memory-Implementierung hinter denselben
   Abstraktionen wie der echte Executor (Order annehmen, sofort füllen,
   Symbol-Regeln simulierbar). Integrationstest: Master-Entry-Event → zwei Links
   (1× und 2×) → korrekte Mengen/Rundung; Neustart-Simulation → keine Doppelorder;
   ein Link mit zu kleinem Volumen → Reject, anderer Link kopiert trotzdem.

Abnahme: Solution baut, Tests grün, Journal zeigt den kompletten Lebenszyklus
(MasterFill → Copied/Rejected → Closed).
```

---

## Prompt US-5 — RuleEvaluator (optionale Kopier-Regeln)

```
Kontext: Repository CryptoManager.Net, US-4 umgesetzt (CopyEngine kopiert 1:1×Faktor).
Lies FEATURE (US-5, inkl. Regel-Definitionstabelle in Abschnitt 1) und ARCHITEKTUR
Abschnitt 3.2 Punkt 1.

Aufgabe:
1. Klasse RuleEvaluator mit reiner Funktion
   Evaluate(CopyLink link, MasterTradeContext ctx) → RuleResult:
   - ctx: EntryPrice, TpPrice?, SlPrice?, ChildQty, Side.
   - MinProfitRatePct: (Tp−Entry)/Entry*100 (Long; Short gespiegelt) >= Soll;
     TpPrice null und Regel gesetzt → Reject(NoTpDefined).
   - MinProfitAmount: |Tp−Entry| × ChildQty >= Soll (Quote-Währung);
     TpPrice null → Reject(NoTpDefined).
   - MaxSlPct: |Entry−Sl|/Entry*100 <= Soll; SlPrice null und Regel gesetzt →
     Reject(NoSlDefined).
   - Nicht gesetzte Regeln (null) werden übersprungen; keine Regel gesetzt →
     Pass (1:1-Prinzip laut Feature).
   - RuleResult: Pass | Reject(RuleCode, ActualValue, RequiredValue) — RuleCodes
     als Enum { MaxSlExceeded, MinProfitRateNotMet, MinProfitAmountNotMet,
     NoTpDefined, NoSlDefined, MinOrderSize, QuoteMismatch, InsufficientBalance,
     DailyLimit } (die letzten vier aus US-4 hierher konsolidieren).
2. Integration in die CopyEngine: Evaluate VOR dem Executor; Reject → CopyTrade
   Status Rejected, RejectReasonCode + RejectDetailJson (Actual/Required),
   Journal-Eintrag Rejected. WICHTIG: TP/SL des Masters zum Kopierzeitpunkt
   ermitteln — der MasterTracker liefert den zuletzt bekannten TP/SL-Stand der
   Position mit dem EntryFilled-Event mit (MasterEvent erweitern; TP/SL-Orders
   können kurz NACH dem Entry gesetzt werden: konfigurierbares Regel-Wartefenster
   RuleGraceSeconds, Default 10 s, in dem auf TpSet/SlSet gewartet wird, bevor
   evaluiert wird).
3. Force-Copy-Pfad: POST /Copy/trades/{id}/force → nur für Status Rejected;
   führt den Executor OHNE RuleEvaluator aus (Rundung/Faktor/Guthaben-Checks
   gelten weiter), Status AwaitingApproval→Copied bzw. Rejected→Copied,
   Journal-EventType ForceCopy. Dieser Pfad wird 1:1 von der Telegram-Ausbaustufe
   (US-8) wiederverwendet — als eigene Methode in der Engine kapseln.
4. Tests: jede Regel einzeln (Pass/Reject/Grenzwert exakt), Kombinationen,
   fehlende TP/SL-Fälle, Short-Richtung, Grace-Fenster (SL kommt 3 s nach Entry →
   wird berücksichtigt), Force-Copy (Regeln übersprungen, Rundung nicht).

Abnahme: Solution baut, Tests grün; Journal-Einträge enthalten maschinenlesbare
Ist/Soll-Werte (Basis für US-8).
```

---

## Prompt US-6 — TP/SL-Synchronisation + Trailing SL

```
Kontext: Repository CryptoManager.Net, US-5 umgesetzt. Lies FEATURE (US-6) und
ARCHITEKTUR Abschnitt 3.2 Punkte 3–6 und Abschnitt 5 (EngineManaged-Risiken).
Vorhandene Ticker-Infrastruktur: Subscription-Services + Websockets (Topic Ticker)
im Server wiederverwenden — keine Parallel-Infrastruktur bauen.

Aufgabe:
1. TP/SL-Platzierung auf dem Child nach erfolgreichem Entry (erweitert US-4-Executor):
   - Ermitteln, ob die Child-Börse Spot-Stop-Orders über die Shared-Clients
     unterstützt (Fähigkeiten im CryptoClients.Net-Quellcode nachschlagen):
     ja → native Orders CPY-{linkId8}-TP{n}/-SL{n}, SlMode Native;
     nein → SlMode EngineManaged, TP/SL nur als Preise am CopyTrade.
   - Preise werden 1:1 vom Master übernommen (Mengen skalieren, Preise nicht).
2. TpSlSyncHandler in der CopyEngine für TpMoved/SlMoved/TpCancelled/SlCancelled:
   - Native: bestehende Child-Order canceln + neu platzieren (n hochzählen);
     EngineManaged: Preise am CopyTrade aktualisieren.
   - MaxSlPct-Deckelung: verschiebt der Master den SL weiter weg als erlaubt,
     bleibt der Child-SL beim Deckel (Journal SlCapped mit beiden Werten);
     zieht der Master den SL ENGER, wird immer übernommen.
3. TrailingWorker (IBackgroundService):
   - Für CopyTrades mit TrailingSlPct: Ticker des Symbols abonnieren (bestehende
     Subscription-Infrastruktur); neues Hoch (Long) → SL = Hoch × (1 − X %) wenn
     enger als aktueller SL; TrailingHighWatermark persistieren (neustartfest);
     SL nie lockern. Master-SL-Änderungen: übernehmen, wenn enger als Trailing-Stand.
4. EngineManagedStopWorker (IBackgroundService): überwacht Ticker für
   EngineManaged-Trades; TP- oder SL-Preis erreicht → Market-Close X{n},
   CopyTrade Closed, Journal (TriggerType Tp|Sl). Trigger-Prüfung idempotent
   (Status-Guard), Reihenfolge SL vor TP bei gleichzeitiger Verletzung.
5. Aufräumen: ExitFilled des Masters oder Engine-Close → alle offenen
   CPY-…-TP/SL-Orders des Trades stornieren (aus US-4 vervollständigen).
6. Tests (gegen den Fake-Exchange aus US-4 + simulierte Tickerfolgen):
   SL-Verschiebung nativ, SL-Deckelung, Trailing zieht nach/niemals zurück,
   Trailing überlebt Neustart (Watermark aus DB), EngineManaged-Trigger,
   Cleanup nach Close.

Abnahme: Solution baut, Tests grün; docs/COPY_TPSL_SMOKETEST.md beschreibt den
manuellen Testnet-Durchstich (Master-SL verschieben → Child folgt binnen
Tracking-Latenz).
```

---

## Prompt US-7 — Copy-Journal & Monitoring-UI (CryptoManager + Seeker read-only)

```
Teil A — Repository CryptoManager.Net:
Kontext: US-1–US-6 umgesetzt. Lies FEATURE (US-7) und ARCHITEKTUR Abschnitt 3.3.

1. API vervollständigen: GET /Copy/trades?groupId=&status=&page=… (inkl. Live-Feldern:
   aktueller Kurs aus den Ticker-Daten, unrealisierte PnL berechnet),
   POST /Copy/trades/{id}/close (manueller Child-Close über den Executor-Pfad).
2. WS-Topic CopyEvents am bestehenden /ws-Mechanismus ergänzen (nur authentifizierter
   User-Stream, Muster der vorhandenen User-Subscriptions): pushes bei
   Journal-Einträgen des Users (leichtgewichtiges DTO: EventType, GroupId,
   TradeId, Timestamp, Kurztext).
3. UI (CryptoManager.Net.UI), Bereich Copytrading ausbauen:
   - Dashboard: Gruppen-Kacheln (Status, Fehlerindikator = letzte Error-Events,
     letzter Sync) mit Live-Update über CopyEvents.
   - Journal-Seite: MudTable server-paged, Filter (Gruppe, EventType, Zeitraum),
     Detail-Dialog mit RejectDetail (Ist/Soll) und Order-Referenzen; Button
     "Trotzdem kopieren" bei Rejected (Force-Copy-Endpoint).
   - Offene Copy-Trades: Tabelle mit Entry/Kurs/TP/SL/PnL je Child, Close-Button
     mit Bestätigungsdialog.

Teil B — Repository CryptoSeeker (Ausbaustufe read-only):
4. CryptoManagerRestClient um GetCopyGroupsAsync/GetCopyTradesAsync/
   GetCopyJournalAsync/ForceCopyAsync erweitern (DTOs aus dem Server-Code
   übernehmen, nicht raten).
5. Neue Seite CopyTradingControl.razor (Radzen, Stil bestehender Seiten):
   Gruppenliste, Journal, offene Trades, Force-Copy-Button; KEINE
   Konfigurationsfunktionen (Hinweis-Link "Verwaltung im CryptoManager");
   Offline-Modus → Platzhalter. Navigation ergänzen.

Tests: PnL-Berechnung der Trades-Liste, Force-Copy aus dem UI-Pfad (Mock),
Seeker-ViewModel-Aufbereitung.

Abnahme: Beide Solutions bauen; im CryptoManager sind alle US-7-Akzeptanzkriterien
manuell nachvollziehbar (in docs/COPY_UI_SMOKETEST.md dokumentieren); Seeker zeigt
dieselben Daten read-only.
```

---

## Prompt US-8 — Telegram-Freigabe (Ausbaustufe)

```
Kontext: Repository CryptoManager.Net, US-1–US-7 umgesetzt; insbesondere existiert
der Force-Copy-Pfad (US-5) und das maschinenlesbare RejectDetail. Lies FEATURE
(US-8) und ARCHITEKTUR Abschnitte 2 (PendingApproval, UserTelegramLink) und 3.4.
Hinweis: Der Seeker enthält unter services/NotifyService eine einfache
Telegram-Anbindung (Console-App) — nur als Referenz lesen, Implementierung hier
erfolgt serverseitig neu und eigenständig.

Aufgabe:
1. Datenbank: PendingApproval und UserTelegramLink nach ARCHITEKTUR Abschnitt 2,
   Migration "TelegramApproval".
2. TelegramApprovalService (IBackgroundService), Bot-Token aus Konfiguration
   "Telegram:BotToken" (leer → Dienst loggt einmalig "disabled" und beendet sich
   sauber; Feature ist strikt optional):
   - Long-Polling über die Telegram Bot API (getUpdates; HttpClient direkt oder
     etabliertes NuGet Telegram.Bot — prüfe, was besser zur Repo-Konvention passt,
     und begründe die Wahl im Commit).
   - /start <LinkToken> → UserTelegramLink anlegen (Token aus der UI, s. u.),
     Bestätigung senden; unbekanntes Token → höfliche Fehlermeldung.
   - CallbackQuery-Handler: OneTimeToken validieren (existiert, nicht beantwortet,
     nicht abgelaufen) → bei "Ja" Force-Copy-Methode der Engine aufrufen und
     Ergebnis (Copied inkl. Menge/Preis ODER Fehlergrund) als Antwort-Nachricht
     senden; bei "Nein" Status endgültig Rejected; abgelaufen/doppelt →
     answerCallbackQuery "abgelaufen". Buttons nach Antwort aus der Nachricht
     entfernen (editMessageReplyMarkup).
3. Versand-Hook in der CopyEngine: bei Reject mit RuleCode aus
   {MaxSlExceeded, MinProfitRateNotMet, MinProfitAmountNotMet, NoTpDefined,
   NoSlDefined} UND vorhandener Telegram-Verknüpfung des Users:
   PendingApproval anlegen (ExpiresAt = jetzt + Telegram:ApprovalTimeoutMinutes,
   Default 15) und Nachricht senden:
   "⚠️ Trade nicht kopiert: {ChildLabel} {Side} {Qty} {Symbol}@{Exchange} —
   Grund: {Klartext mit Ist/Soll}. Trotzdem kopieren?"
   Inline-Keyboard [Ja, kopieren]/[Nein] (CallbackData = OneTimeToken) +
   Link "📈 TradingView-Chart":
   https://www.tradingview.com/chart/?symbol={EXCHANGE}:{BASE}{QUOTE}
   (Exchange-Name in TradingView-Notation über eine kleine Mapping-Tabelle:
   Binance→BINANCE, Bybit→BYBIT, OKX→OKX, Bitget→BITGET; unbekannt → Link ohne
   Exchange-Präfix). Keine API-Keys, Kontostände oder Tokens in Nachrichten.
4. Timeout-Behandlung: ablaufende PendingApprovals im Minutentakt schließen
   (Answer=Timeout, Journal ApprovalAnswer, Buttons entfernen).
5. UI: Einstellungs-Sektion "Telegram" (Verknüpfen-Button erzeugt LinkToken +
   Deep-Link https://t.me/{botname}?start={token} als QR/Link; Status verbunden/
   trennen).
6. Tests: Token-Lebenszyklus (einmalig, Timeout, Doppelklick-Idempotenz),
   Versand-Hook nur bei verknüpftem Chat + regelbasierten Rejects (nicht bei
   MinOrderSize/InsufficientBalance — technische Rejects sind nicht überstimmbar),
   TradingView-Link-Bildung; Telegram-HTTP-Aufrufe gegen gemockten Handler.

Abnahme: Solution baut, Tests grün; docs/COPY_TELEGRAM_SMOKETEST.md beschreibt den
manuellen Durchstich mit einem Test-Bot (verknüpfen → Reject provozieren →
Nachricht mit Buttons + Chart-Link → "Ja" → Trade wird kopiert und bestätigt).
```

---

### Hinweise

- **Reihenfolge strikt einhalten** (US-1 ist Fundament; US-3–US-6 bilden die Engine und teilen sich den Fake-Exchange aus US-4).
- Live-Tests ausschließlich mit **Testnet-Accounts** bzw. Kleinstbeträgen; die Tages-Limit-Notbremse (US-4) vor jedem echten Test aktiv lassen.
- Bei Abweichungen zwischen Prompt und realem Code (Shared-Client-Interfaces, vorhandene Subscription-Infrastruktur): Repo-/NuGet-Code ist die Wahrheit — nachschlagen statt raten.
- Das Feature ist für **eigene Accounts desselben Users** ausgelegt; das Handeln fremder Konten kann regulatorische Pflichten auslösen und ist bewusst nicht Teil des Designs.
