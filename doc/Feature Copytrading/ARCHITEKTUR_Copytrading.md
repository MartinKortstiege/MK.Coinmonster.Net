# Architektur: Copytrading

Basis: `FEATURE_Copytrading_Userstories.md`. Fügt sich in die bestehende Zielarchitektur ein (`ARCHITEKTUR_CryptoSeeker_CryptoManager_Integration.md`): Die Copy-Engine läuft **serverseitig im CryptoManager.Net** — nur dort ist kontinuierliches Tracking unabhängig vom Client möglich. Seeker und CryptoManager-UI sind reine Bedienoberflächen derselben API.

## 1. Einordnung & Vorbedingungen

```
┌──────────────────────────── CryptoManager.Net Server ─────────────────────────────┐
│                                                                                   │
│  ★V1 Trading-Accounts (mehrere benannte API-Keys pro Börse — hebt die heutige     │
│     1-Key-pro-Börse-Beschränkung auf; UserApiKey → TradingAccount mit Label)      │
│                                                                                   │
│  Copytrading-Modul                                                                │
│  ┌─────────────────┐   Events    ┌──────────────────┐   Orders   ┌─────────────┐  │
│  │ MasterTracker   │ ──────────► │ CopyEngine       │ ─────────► │ Child-      │  │
│  │ Service         │  (Channel)  │  RuleEvaluator   │  (REST via │ Accounts    │  │
│  │ (WS je Master + │             │  VolumeCalc      │   Shared-  │ CPY-…       │  │
│  │  REST-Aufholen) │             │  TpSlSync        │   Clients) │ Client-     │  │
│  └─────────────────┘             │  TrailingWorker  │            │ OrderIds    │  │
│         ▲                        └───────┬──────────┘            └─────────────┘  │
│         │ Master-Account                 │ Journal/State                          │
│         │ (Fills, TP/SL-Orders)          ▼                                        │
│         │                        CopyGroups / CopyLinks / CopyTrades /            │
│         │                        CopyJournal / PendingApprovals  (SQL)            │
│         │                                │                                        │
│  ┌──────┴───────┐                        │              ┌──────────────────────┐  │
│  │ Börsen       │                        └────────────► │ TelegramApproval-    │  │
│  │ (CryptoCli-  │      CopyController (REST, JWT)       │ Service (Ausbaustufe)│  │
│  │ ents.Net)    │      + WS-Topic CopyEvents            └──────────────────────┘  │
│  └──────────────┘                                                                 │
└───────────────────────────────────────────────────────────────────────────────────┘
          ▲                                      ▲
   CryptoManager.Net.UI                   Crypto Seeker (read-only + Force-Copy)
   „Copytrading"-Bereich                  via CryptoManagerClient
```

**Kritische Vorbedingung (US-1):** Der heutige `UserApiKey` erlaubt genau einen Key pro Börse (`AddAsync` blockt Duplikate, Auflösung per `SingleOrDefault`). Master/Child auf derselben Börse ist damit unmöglich. Lösung: `TradingAccount` (Id, UserId, Label, Exchange, Environment, Key/Secret/Pass, IsDefault, Invalid). Migration: bestehende Keys werden zu Accounts mit `IsDefault=true`; alle bestehenden Key-Auflösungen (Orders/Balances/Trades/ApiKeys-Controller, `IExchangeUserClientProvider`-Cache-Key) werden auf `accountId?` mit Default-Fallback erweitert — API-kompatibel für die bestehende UI.

## 2. Datenmodell (neu)

```
TradingAccount        s. oben (ersetzt UserApiKey; View/Alias für Übergang)

CopyGroup             Id, UserId, Name, MasterAccountId, Status (Active|Paused),
                      CreatedAt, UpdatedAt
CopyLink              Id, CopyGroupId, ChildAccountId, Factor (decimal, >0),
                      MinProfitRatePct?, MinProfitAmount?, MaxSlPct?, TrailingSlPct?,
                      Enabled
                      Constraints: Child ≠ Master; ein Account global nur in EINER
                      Rolle (DB-Check über beide Tabellen bei Insert/Update)

CopyTrade             Id, CopyLinkId, MasterOrderId, MasterTradeIds (json),
                      Symbol, Side, MasterQty, MasterEntryPrice,
                      ChildQty, ChildEntryPrice?, ChildEntryOrderId?,
                      ChildTpOrderId?, ChildSlOrderId?, TpPrice?, SlPrice?,
                      TrailingHighWatermark?, SlMode (Native|EngineManaged),
                      Status (Pending|Copied|Rejected|AwaitingApproval|Closed|Error),
                      RejectReasonCode?, RejectDetailJson?, CreatedAt, ClosedAt?
                      Unique-Index (CopyLinkId, MasterOrderId)   ← Idempotenz

CopyJournalEntry      Id, UserId, CopyGroupId, CopyTradeId?, Timestamp, Level,
                      EventType (MasterFill|Copied|Rejected|TpSlSynced|SlCapped|
                      TrailingMoved|Closed|Error|ForceCopy|ApprovalSent|ApprovalAnswer),
                      MessageJson (maschinenlesbar: RuleCode, Ist/Soll, OrderIds)

PendingApproval       Id, CopyTradeId, OneTimeToken, TelegramMessageId?,
(Ausbaustufe)         ExpiresAt, Answer? (Yes|No|Timeout), AnsweredAt?
UserTelegramLink      UserId, ChatId, LinkedAt, LinkToken (für /start-Verknüpfung)
```

## 3. Komponenten

### 3.1 MasterTrackerService (US-3)

Ein Hintergrunddienst (Konvention `IBackgroundService`), der pro **aktiver Copy-Gruppe** eine Tracking-Session für den Master-Account hält:

- **Primär:** User-Data-Subscriptions über die Shared-Socket-Clients von CryptoClients.Net (Order-/UserTrade-Updates), Credentials des Master-Accounts.
- **Fallback/Aufholen:** REST-Poll der Orders/Trades (Intervall konfigurierbar, Default 30 s) — nach Reconnects wird der Zeitraum seit dem letzten verarbeiteten Event nachgeladen; Dedupe über Exchange-Order-/Trade-Ids.
- **Filter:** Orders mit ClientOrderId-Präfix `CPY-` (eigene Child-Orders, falls ein Account fälschlich doppelt verwendet würde) und `MKO-` (Bot-Framework) werden ignoriert — Copytrading und Bots kommen sich nicht in die Quere.
- **Event-Klassifizierung:** `MasterEntryFilled`, `MasterExitFilled`, `TpSet/Moved/Cancelled`, `SlSet/Moved/Cancelled`. TP/SL-Erkennung v1: offene Limit-/Stop-Orders des Masters auf demselben Symbol entgegen der Positionsrichtung (Heuristik dokumentiert; börsen-native TP/SL-Order-Typen werden genutzt, wo die Shared-Clients sie ausweisen).
- Ausgabe in einen `System.Threading.Channels`-Channel → CopyEngine (gleiches Muster wie die bestehende Publish/Process-Pipeline).

### 3.2 CopyEngine (US-4/US-5/US-6)

Verarbeitet Master-Events sequenziell **pro Gruppe** (Reihenfolge-Garantie), fächert pro Child auf:

1. **RuleEvaluator:** wertet MinProfitRate/MinProfitAmount/MaxSl gegen Entry/TP/SL aus → `Pass` oder `Reject(RuleCode, Ist, Soll)`. Nicht gesetzte Regeln = Pass (1:1-Prinzip).
2. **VolumeCalculator:** Child-Menge = Master-Menge × Faktor → Rundung auf Symbol-Regeln der Child-Börse (LotSize/MinNotional aus den Shared-Symbol-Daten; Cache). Unterschreitung → Reject(`MinOrderSize`).
3. **Executor:** Market-Entry auf dem Child (`CPY-{linkId8}-E{n}`), danach TP/SL-Orders gemäß Master-Zustand (`…-TP{n}` / `…-SL{n}`). `SlMode`: nativ, wenn die Child-Börse Spot-Stop-Orders über die Shared-Clients unterstützt, sonst `EngineManaged`.
4. **TpSlSync:** Master-TP/SL-Änderung → Child-Order canceln/neu platzieren; `MaxSlPct`-Deckelung (Journal `SlCapped`).
5. **TrailingWorker:** abonniert Ticker (bestehende Subscription-Infrastruktur) für Symbole mit aktivem Trailing; zieht SL bei neuen Hochs nach (nie rückwärts), persistiert `TrailingHighWatermark` (neustartfest).
6. **EngineManagedStopWorker:** überwacht Ticker für `EngineManaged`-TP/SL und schließt per Market-Order bei Trigger.

Alle Schritte idempotent (Unique-Index `CopyLinkId+MasterOrderId`; Order-Platzierung prüft vorher per ClientOrderId, ob die Order bereits existiert) und vollständig journaliert.

**Sicherheits-Leitplanken:** Kein Copy ohne aktive Gruppe; Pause wirkt vor jedem Executor-Schritt; pro Child ein konfigurierbares Tages-Limit an Copy-Trades (Default 50) als Notbremse gegen Fehlfunktionen; alle Ablehnungen sind endgültig, außer Force-Copy (US-7/US-8).

### 3.3 API & UI (US-2/US-7)

```
AccountsController (US-1)   GET/POST/PUT/DELETE /Accounts (+ /Accounts/{id}/validate)
CopyController              GET/POST/PUT/DELETE /Copy/groups, …/groups/{id}/links,
                            POST /Copy/groups/{id}/pause|resume,
                            GET /Copy/trades?groupId=&status=…,
                            GET /Copy/journal?groupId=&from=…,
                            POST /Copy/trades/{id}/force   (Force-Copy)
                            POST /Copy/trades/{id}/close   (Child-Position schließen)
WS-Topic CopyEvents         Live-Updates für die Dashboards (bestehender /ws-Mechanismus,
                            authentifizierter User-Stream)
```

CryptoManager-UI: Bereich „Copytrading" (Gruppen-Dashboard, Link-Editor mit Regel-Formular, Journal, offene Copy-Trades). Seeker (Ausbaustufe): `CopyTradingControl.razor` read-only + Force-Copy über den vorhandenen `CryptoManagerClient`.

### 3.4 TelegramApprovalService (US-8, Ausbaustufe)

- Eigener Hintergrunddienst; Bot-Token in Server-Konfiguration/Key Vault. Long-Polling (`getUpdates`) v1 — kein öffentlicher Webhook nötig.
- Verknüpfung: UI erzeugt `LinkToken` → Deep-Link `https://t.me/<bot>?start=<token>` → `/start`-Handler bindet ChatId an den User.
- Ablehnung mit gesetzten Regeln → `PendingApproval` + Nachricht mit Inline-Keyboard (CallbackData = OneTimeToken) + TradingView-Link `https://www.tradingview.com/chart/?symbol={EXCHANGE}:{BASE}{QUOTE}`.
- Callback „Ja" → Force-Copy-Pfad der CopyEngine (identisch zum UI-Button; Regeln übersprungen, Rundung/Faktor gelten); „Nein"/Timeout → endgültig Rejected. Token einmalig, Antworten idempotent.
- Kein Preisalarm-/Chart-Rendering im Bot — bewusst schlank.

## 4. Ablauf (Beispiel: Master kauft 0.5 ETH, Child-Faktor 2×, MaxSl 3 %)

```
1  Master-Fill 0.5 ETH @ 2000 → MasterTracker erkennt Fill (WS) → Event in Channel
2  CopyEngine, Child A (2×, MaxSl 3 %):
   Master-SL liegt bei 1900 → Risiko 5 % > 3 % → Reject(MaxSlExceeded, 5 %, 3 %)
   → Journal + (Ausbaustufe) Telegram: „Trotzdem kopieren? [Ja] [Nein] + TV-Link"
3  User antwortet „Ja" → Force-Copy: Market-Buy 1.0 ETH (CPY-ab12cd34-E1),
   SL-Order 1900 → gedeckelt auf 1940 (3 %) → Journal SlCapped
4  Master zieht SL auf 1950 → TpSlSync: Child-SL 1950 (enger als Deckel) → nachgezogen
5  Master verkauft alles @ 2100 → Child: Market-Sell 1.0 ETH, TP/SL-Orders storniert,
   CopyTrade Closed, PnL im Journal
```

## 5. Risiken & Festlegungen

| Thema | Festlegung |
|---|---|
| Doppel-Ausführung nach Neustart | Idempotenz über Unique-Index + ClientOrderId-Lookup vor jedem Place. |
| Endlos-Schleifen (Child-Fills als „neue Trades") | Master darf nie zugleich Child sein (DB-Constraint); `CPY-`/`MKO-`-Orders werden vom Tracker ignoriert. |
| Slippage Market-Entry | v1 bewusst Market (Einfachheit + sichere Ausführung); Abweichung wird gemessen und angezeigt. Limit-Entry mit Timeout = spätere Ausbaustufe. |
| Spot ohne native Stop-Orders | `EngineManaged`-Modus mit Ticker-Überwachung; Latenz/Gap-Risiko im UI transparent gekennzeichnet. |
| Teilfüllungen des Masters | v1: Kopie erst bei vollständigem Fill der Master-Order ODER nach konfigurierbarem Aggregationsfenster (Default 5 s) mit der bis dahin gefüllten Menge; Nachfüllungen erzeugen Folge-Kopien (E2, E3, …). |
| Verschiedene Quote-Währungen Master/Child-Börse | v1: nur identische Quote (z. B. USDT) — sonst Reject(`QuoteMismatch`); Umrechnung ist Ausbaustufe. |
| Guthabenmangel auf dem Child | Reject(`InsufficientBalance`) statt Teilmenge (deterministisch); Teilkopie optional später. |
| Telegram-Sicherheit | Einmal-Token, ChatId-Bindung, keine Keys/Bestände in Nachrichten, Timeout-Default 15 min. |
| Rechtlicher Rahmen | Feature ist für **eigene** Accounts des Users konzipiert (alle Keys gehören demselben CryptoManager-User). Das Verwalten fremder Konten kann regulatorische Pflichten auslösen — bewusst out of scope. |

## 6. Umsetzungsreihenfolge

US-1 (Accounts, Fundament) → US-2 (Gruppen/Links + API/UI-Gerüst) → US-3 (Tracker) → US-4 (Executor) → US-5 (Regeln) → US-6 (TP/SL-Sync + Trailing) → US-7 (Journal/UI komplett) → US-8 (Telegram, optional). US-3–US-6 bilden die Engine und werden gegen einen Fake-Exchange-Layer integrationsgetestet, bevor echte (Testnet-)Börsen angebunden werden.
