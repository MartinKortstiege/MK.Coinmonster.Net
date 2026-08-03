# Feature: MT5 Execution Gateway für den CryptoManager

**Betrifft:** CryptoManager.Net (Server, UI, Datenbank) + neues Deployable `Mt5Gateway` (Windows-Host mit MT5-Terminals).
Zugehörige Dokumente: `UMSETZUNGSPLAN_MT5_Anbindung.md`, `CLAUDE_CODE_PROMPTS_MT5_Gateway.md`, `doc/AI/Architecture.md`, Architekturstudie MT5.

## 1. Feature-Beschreibung

MetaTrader-5-Brokerkonten werden als vollwertige Konten in den CryptoManager integriert: sichtbar im Futures Dashboard (Kontostand, Positionen, Closed-PnL-Historie) und einsetzbar als **Copytrading-Child** — Master-Trades (z. B. Bybit Futures) werden auf MT5-Konten gespiegelt, inklusive TP/SL-Synchronisation, EquityGuard und Reconciliation.

Da MT5 keine Server-API wie eine Krypto-Börse bietet, läuft pro Broker-Konto eine isolierte, quasi-headless MT5-Terminal-Instanz auf einem Windows-Host. Ein **Mt5Gateway**-Dienst kapselt das Terminal (Bridge laut PoC-Entscheidung: MtApi oder eigenes MQL5-EA-Gateway), verbindet sich **outbound** zum CryptoManager-Server (keine offenen Inbound-Ports auf dem MT5-Host) und verarbeitet Commands aus einer persistenten Queue idempotent — Korrelation über MT5 `magic`/Order-Comment, Reconciliation vor jedem Retry.

Serverseitig dockt MT5 am bestehenden `IChildTradingClient`-Seam an: Copytrading-Engine, `PositionReconciliationService`, `EquityGuardService` und Futures Dashboard bleiben unverändert und behandeln ein MT5-Konto wie jedes andere Child-Konto.

## 2. Abgrenzung

- Kein MT4, keine MT5 Manager-API (kein Broker-/Manager-Zugang), keine kommerzielle Bridge, kein ZeroMQ in V1.
- Semantik-Lücken (Netting-Konten, nicht verfügbare Symbole, Stops-Level-Konflikte) führen zu dokumentierter Ablehnung bzw. `RequiresManualSync` — niemals zu stiller Näherung.
- Echtgeld erst nach Gate 4 (Runbook, Dauerlauf, Chaos-Tests); bis dahin ausschließlich Demo-Konten.
- MT5 als **Master**-Quelle (Trades vom MT5-Konto auf Börsen spiegeln) ist bewusst Ausbaustufe, nicht V1.

---

## 3. User Stories

### MT5-1 — PoC & Technologieentscheidung (Phase 0)
**Als** Architekt **möchte ich** MtApi und die MT5-Python-API gegen ein echtes Demo-Konto messen, **damit** die Bridge-Entscheidung auf Fakten statt Annahmen beruht.

Akzeptanzkriterien:
1. Reproduzierbares Setup-Skript installiert und startet ein MT5-Terminal quasi-headless (`/config`, eigenes Verzeichnis, dokumentierte Allowlist-Pflege).
2. PoC-Harness misst für beide Bridges: Login, AccountInfo, Positionen, Deals-History, Market-Order mit TP/SL, Modify, Close — inkl. Round-Trip-Latenzen und Verhalten bei Terminal-Kill/Reconnect.
3. SymbolInfo-Vollständigkeit ist geprüft (Contract Size, Volume Step/Min/Max, Stops Level, Filling Modes, Margin-Modus des Kontos).
4. Ergebnis ist ein ADR (Bridge- und Broker-Wahl, Messwerte, Go/No-Go, Abbruchkriterien) im Repo.
*→ Prompt M1.*

### MT5-2 — MT5-Brokerkonten verwalten (Phase 1)
**Als** Benutzer **möchte ich** MT5-Konten (Broker-Server, Login, Label, Demo/Live) im CryptoManager registrieren, **damit** sie wie andere Konten verwaltet werden.

Akzeptanzkriterien:
1. Neue Entity `BrokerAccount` (Typ MT5) mit Environment demo/live; Terminal-Passwort liegt **nicht** in der Server-DB, sondern verschlüsselt in der Gateway-Host-Konfiguration (DPAPI); der Server speichert nur Referenzdaten.
2. CRUD-UI unter `/config` (eigener Tab neben API-Keys, MudBlazor, DTO-Mirroring-Konvention beachtet).
3. Löschen ist blockiert, solange das Konto in einem CopyLink oder mit offenen Positionen verwendet wird (409 mit Begründung).
4. Jedes Konto zeigt seinen Gateway-Status (verbunden/getrennt, letzter Heartbeat).
*→ Prompt M2.*

### MT5-3 — Gateway-Grundgerüst & Konnektivität (Phase 1)
**Als** System **möchte ich** einen Mt5Gateway-Dienst, der sich outbound authentifiziert mit dem Server verbindet und Terminal-Status meldet, **damit** der Server MT5-Konten sicher erreichen kann, ohne dass der MT5-Host Ports öffnet.

Akzeptanzkriterien:
1. Eigenes Deployable (.NET Worker, Windows): pro konfiguriertem BrokerAccount eine Terminal-Session (Bridge aus MT5-1), getrennte Terminal-Verzeichnisse.
2. Outbound-Verbindung zum Server (authentifizierter WebSocket + REST, technischer Gateway-User); Server-Seite: Command-/Event-Kanal + Registrierung „Gateway X bedient Konto Y".
3. Heartbeat alle 20 s mit funktionaler Probe (AccountInfo-Antwortzeit, Tick-Aktualität, AutoTrading-Status) — nicht nur „Prozess lebt"; Ausfall ⇒ Konto-Status „degraded" im UI.
4. Reconnect mit Backoff; ein Konto wird serverseitig nie von zwei Gateway-Instanzen gleichzeitig bedient (Lease; zweite Instanz erhält Ablehnung).
5. Secrets (Server-Login des Gateways, Terminal-Passwörter) niemals im Repo; Beispielkonfiguration dokumentiert.
*→ Prompt M3.*

### MT5-4 — Read-only: Konto, Positionen, Closed-PnL im Futures Dashboard (Phase 1)
**Als** Benutzer **möchte ich** meine MT5-Konten als Kacheln im Futures Dashboard sehen, **damit** ich Bestand, offene Positionen und PnL-Historie zentral verfolge — bevor irgendeine Order fließt.

Akzeptanzkriterien:
1. `Mt5ChildTradingClient` implementiert die Read-Seite von `IChildTradingClient` (Balance, Positionen, `GetClosedPnlAsync` aus MT5-Deals inkl. Kommission/Swap-Ausweis) über den Gateway-Kanal.
2. MT5-Konten erscheinen im Futures Dashboard (Live/Demo-Tabs nach Environment) mit dem bestehenden Sync-then-read-Muster; Watermark-Inkrementalsync analog `FuturesTradeSyncService`.
3. Zahlen stimmen im Side-by-side-Vergleich mit dem MT5-Terminal überein (dokumentierter Abgleich, wie beim Bybit-Closed-PnL geschehen); Abweichungslogik (brutto/netto) ist explizit dokumentiert.
4. Deals-Historie wird als durable Tabelle gespeichert (Wiederverwendung für Analysen, analog `FuturesTrade`-Entscheidung).
*→ Prompt M4.*

### MT5-5 — Command Queue mit Idempotenz (Phase 2)
**Als** System **möchte ich** alle MT5-Order-Aktionen als persistente, idempotente Commands verarbeiten, **damit** Retries, Reconnects und Neustarts niemals Doppel-Orders erzeugen.

Akzeptanzkriterien:
1. Persistente Command-Tabelle (CommandId, BrokerAccountId, Intent-Typ Submit/Modify/Close/SetTpSl, Payload, Status-Historie, Ergebnis/Retcode).
2. Jede MT5-Order trägt `magic` + Comment mit CommandId-Korrelation; das Gateway prüft vor jedem Submit-Retry per Positions-/Order-Abfrage, ob der Command bereits wirkte (Reconciliation-vor-Retry).
3. Command-Lebenszyklus ist im Server einsehbar (Status, Retcodes, Dauer); hängende Commands lösen einen Alarm aus.
4. Chaos-Test bestanden: Gateway-Kill bzw. Terminal-Kill mitten im Submit führt nach Neustart nachweislich zu genau einer Order.
*→ Prompt M5.*

### MT5-6 — Symbol-, Volumen- und Capability-Mapping (Phase 2)
**Als** System **möchte ich** Krypto-Symbole und Mengen deterministisch auf Broker-Symbole und Lots abbilden und Konto-Fähigkeiten prüfen, **damit** Kopien exakt oder gar nicht ausgeführt werden.

Akzeptanzkriterien:
1. Mapping-Tabelle CryptoSymbol ↔ Broker-Symbol je BrokerAccount (mit Auto-Vorschlag aus der Terminal-Symbolliste, manuell bestätigbar).
2. Mengenumrechnung Stück → Lots über SymbolInfo (Contract Size, VolumeStep/Min/Max), kaufmännisch dokumentierte Rundung; Unterschreitung MinLot ⇒ Ablehnung mit Grund.
3. Capability-Check pro Konto: Hedging vs. Netting, Filling Modes, Stops Level/Freeze Level; TP/SL-Preise, die das Stops-Level verletzen, werden abgelehnt statt verschoben.
4. Alle Ablehnungen laufen als `RequiresManualSync`/Journal-Einträge über die bestehenden Copytrading-Muster.
*→ Prompt M6.*

### MT5-7 — MT5-Konto als Copytrading-Child (Phase 2)
**Als** Benutzer **möchte ich** ein MT5-Demo-Konto als Child in einer Copy-Gruppe verwenden, **damit** Master-Trades automatisch auf MT5 gespiegelt werden — inkl. TP/SL und EquityGuard.

Akzeptanzkriterien:
1. `Mt5ChildTradingClient` implementiert `IChildTradingClient` vollständig (Order platzieren/ändern/schließen, TP/SL setzen/ändern) über die Command Queue; `CopyEngineService`, `PositionReconciliationService` und `EquityGuardService` bleiben unverändert.
2. Ein CopyLink auf ein MT5-Konto ist im UI anlegbar wie jedes andere Child (bestehende Copytrading-Seiten, keine Sonderpfade).
3. `[Explicit]`-LiveTest (analog `Copytrading.LiveTests`) gegen Bybit-Testnet-Master → MT5-Demo-Child: Open, TP/SL-Änderung, Teil-Close, Full-Close.
4. Dauerlauf mit `MasterSimulator` über 2 Wochen: keine Doppel-Order, kein verlorener Trade, EquityGuard löst bei Schwellwert nachweislich aus.
5. Positions-Reconciliation behandelt MT5-Eigenheiten (Position-Tickets, Netting) korrekt; nicht auflösbare Differenzen setzen `RequiresManualSync`, nie Auto-Korrektur.
*→ Prompt M7.*

### MT5-8 — Terminal-Lifecycle, Watchdog & Betriebshärtung (Phase 3)
**Als** Betreiber **möchte ich**, dass Terminals automatisch starten, überwacht und bei Hängern neu gestartet werden, **damit** der 24/7-Betrieb ohne manuelle Eingriffe läuft.

Akzeptanzkriterien:
1. Windows-Watchdog-Dienst startet Terminals per `/config` aus versionierten Setup-Verzeichnissen; Neustart bei ausbleibender funktionaler Probe; MT5-Auto-Updates nur im Wartungsfenster.
2. Gateway-Kern gemäß Gate-1-ADR gehärtet (eigenes MQL5-EA-Gateway mit EA-Heartbeat oder gehärteter MtApi-Fork); Austausch erfolgt hinter unveränderter Gateway-Schnittstelle.
3. Failover Active/Passive: Übernahme eines Kontos erzwingt vollständige Reconciliation vor dem ersten Submit.
4. Audit: jede Order-Entscheidung, Broker-Antwort und jeder Retcode unveränderbar journaliert; Warning/Error weiterhin per bestehendem Telegram-Decorator gespiegelt.
5. Runbook (Start/Stop/Failover/Broker-Dialog/Break-glass-RDP) und Alarm-Regeln (Heartbeat-Ausfall, Login-/Versions-Änderung) liegen vor; Chaos-Tests bestanden.
6. Deployment ist in die `ReleaseBuild.Runtime.ps1`-Pipeline integriert; die Echtgeld-Instanz (LaptopMK) wird weiterhin ausschließlich manuell durch den Benutzer bespielt.
*→ Prompt M8.*

### MT5-9 — Skalierung & Azure-Option (Phase 4, optional)
**Als** Betreiber **möchte ich** mehrere Terminal-Instanzen und optional Azure-VM-Betrieb, **damit** weitere Konten ohne Architekturänderung hinzukommen.

Akzeptanzkriterien:
1. Provisionierungs-Skripte legen neue Terminal-Instanzen (Verzeichnis, Config, EA, Allowlist-Checkliste) reproduzierbar an.
2. Mehrere Gateway-Hosts sind parallel möglich (Lease verhindert Doppel-Bedienung); Azure Windows VM/VMSS-Deployment ist dokumentiert (Health-Probe für Automatic Instance Repairs, Azure Monitor-Alarme), ohne Änderung am Server.
*→ Prompt M9.*
