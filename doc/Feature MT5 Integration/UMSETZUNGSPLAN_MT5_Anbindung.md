# Umsetzungsplan: MT5-Anbindung an den CryptoManager (PoC → Produktion)

**Grundlagen:** `doc/AI/Architecture.md` (Ist-Stand CryptoManager, Version 2026.8.3.1510) und die Architekturstudie „.NET/Blazor TradingPlattform als Master, MT5 als Execution Gateway".
**Zugehörige Dokumente:** `FEATURE_MT5_Gateway_Userstories.md`, `CLAUDE_CODE_PROMPTS_MT5_Gateway.md`.

---

## 1. Leitentscheidungen (aus Studie + Ist-Architektur abgeleitet)

1. **MT5 wird nicht „REST-fähig gemacht", sondern als stateful Execution Gateway gekapselt** — pro Broker-Konto eine isolierte Terminal-Instanz (getrennte Installationsverzeichnisse, MT5-Vorgabe), quasi-headless per `/config` + Startup-EA + Watchdog. Kein Versuch, MT5 wie Bybit.Net zu behandeln.
2. **Integrationspunkt ist der bestehende `IChildTradingClient`-Seam.** Der CryptoManager hat mit Copytrading und Futures Dashboard bereits genau die Abstraktion, die die Studie als `ITradingVenueConnector` empfiehlt — bewusst schmal, fake-bar (`FakeChildTradingClient`), mit `PositionReconciliationService`, `EquityGuardService` und Idempotenz-Ledger dahinter. Eine `Mt5ChildTradingClient`-Implementierung macht MT5-Konten zu Copytrading-Childs und Futures-Dashboard-Kacheln, **ohne die Engine anzufassen**. Das voll-generische `ITradingVenueConnector`-Interface aus der Studie wird nicht neu gebaut — der vorhandene Seam ist das pragmatische Äquivalent und bereits produktionserprobt.
3. **Verbindungsrichtung: Gateway → Server (outbound).** Der CryptoManager ist self-hosted ohne Message-Broker; der Gateway-Host (Windows, MT5) verbindet sich per authentifiziertem outbound WebSocket/REST zum Server — keine offenen Inbound-Ports auf dem MT5-Host, kein Service Bus nötig. Die Studie fordert „no public inbound ports"; das erfüllt dieser Ansatz auch on-premise, Azure-VM bleibt eine spätere Deployment-Option, kein Architekturwechsel.
4. **Technologiepfad zweistufig:** PoC/MVP mit **MtApi (.NET-Bridge)** als erstem Kandidaten (C#-Stack, laut Studie priorisieren) und der offiziellen Python-API als Fallback-Messlatte; Produktion mit **eigenem, schlankem MQL5-EA-Gateway** oder gehärtetem MtApi-Fork — Entscheidung am Gate 1 per ADR, nicht vorab. Keine kommerzielle Bridge, kein ZeroMQ, solange kein Pub/Sub-Skalierungsbedarf besteht.
5. **Korrelation & Idempotenz über MT5 `magic` + Order-Comment** (Studien-Empfehlung), gespiegelt im vorhandenen `ProcessedMasterEvents`-/CommandId-Muster: jede Order trägt eine deterministische CommandId; nach Reconnect wird **erst reconciled, dann submitted**.
6. **Demo-first, Echtgeld zuletzt:** Alle Phasen bis zum Produktions-Gate laufen ausschließlich gegen Demo-Konten (`UserApiKeys.Environment`-Konvention `demo` wird für MT5-Konten übernommen). Die LaptopMK-Echtgeld-Instanz wird erst nach Gate 3 und nur durch den Benutzer selbst bespielt (bestehende Deployment-Regel).
7. **Semantik-Lücken explizit behandeln statt verstecken:** Lots statt Stückzahl (Contract Size), Broker-Symbolnamen (`BTCUSD` vs. `BTCUSDT`), Netting vs. Hedging, Handelszeiten/Swaps, Stops-Level — dafür gibt es eine Mapping-/Capability-Schicht pro Broker-Konto (MT5-4/MT5-6), keine stillen Annahmen. Copytrading/Futures Dashboard nehmen heute `PerpetualLinear`/Bybit an; die MT5-Adapter übersetzen in diese Welt, wo möglich, und lehnen ab, wo nicht (`RequiresManualSync`-Muster).

## 2. Phasenplan mit Gates

```
Phase 0          Phase 1            Phase 2              Phase 3               Phase 4 (opt.)
PoC & ADR   →    Read-only MVP  →   Execution auf   →    Produktions-     →    Skalierung /
(Demo-Konto)     (Dashboard)        Demo + Copy-         härtung (EA-          Multi-Instanz /
                                    trading-Child        Gateway, Echtgeld)    Azure
   Gate 1            Gate 2              Gate 3                Gate 4
```

### Phase 0 — PoC & Technologieentscheidung *(≈ 2–3 Wochen)*

Ziel: Belastbare Entscheidung MtApi vs. Python-Gateway, gemessen statt gemeint.

- Windows-Host (lokale Maschine oder VM) mit **einer** MT5-Installation + Demo-Konto eines Krypto-CFD-fähigen Brokers; Terminal-Start per `/config`, dokumentiertes Setup-Skript von Anfang an (wird später zum Terminal-Image).
- PoC-Harness (Konsole, außerhalb der CryptoManager-Solution): Login, `account_info`, Positionen, Deals-History, `order_send` (Market + TP/SL), Modify, Close — je über MtApi **und** Python-API; Messung: Round-Trip-Latenz, Verhalten bei Terminal-Neustart/Verbindungsabriss, Symbolinfo-Vollständigkeit (Contract Size, Stops Level, Filling Modes).
- MT5-Allowlist-Thema verifizieren (WebRequest/Socket-Ziele müssen manuell im Terminal gepflegt werden — betrifft die spätere EA-Variante).
- **Gate 1 (ADR):** Bridge-Wahl für MVP, Broker-Wahl, Go/No-Go. Abbruchkriterium ehrlich definiert: wenn kein Broker die benötigten Symbole/Konditionen liefert oder die Bridge instabil ist, endet das Vorhaben hier mit dokumentiertem Befund.

### Phase 1 — Read-only MVP *(≈ 3–4 Wochen)* → Stories MT5-2, MT5-3, MT5-4

Ziel: MT5-Konten erscheinen im CryptoManager, ohne dass eine einzige Order fließt.

- **Broker-Konten-Verwaltung:** `BrokerAccounts`-Tabelle (Typ MT5: Server, Login, Label, Environment demo/live; Passwort verschlüsselt bzw. nur auf dem Gateway-Host — Entscheidung in MT5-2), UI unter `/config` neben den API-Keys.
- **Mt5Gateway** (eigenes Deployable, .NET Worker auf dem Windows-Host): kapselt die Bridge aus Gate 1, verbindet sich outbound zum Server (authentifizierter WS + REST, eigener technischer User), meldet Heartbeat + Terminal-/Konto-Status; Server-Seite: `Mt5GatewayHub` (Command-/Event-Kanal) + `BrokerAccountsController`.
- **Read-only-Datenfluss:** AccountSnapshot, offene Positionen, Deals-History (inkl. Closed-PnL je Position aus den MT5-Deals) → Adapter `Mt5ChildTradingClient` implementiert zunächst nur die Read-Seite von `IChildTradingClient` (`GetClosedPnlAsync`, Balance, Positionen) → **MT5-Konto als Futures-Dashboard-Kachel** (Sync-then-read-Muster des Dashboards bleibt unverändert).
- **Gate 2:** Dashboard-Zahlen stimmen gegen das MT5-Terminal überein (Side-by-side, wie beim Bybit-Closed-PnL-Abgleich); Heartbeat/Health sichtbar; 1 Woche Dauerbetrieb read-only ohne manuellen Eingriff.

### Phase 2 — Execution auf Demo + Copytrading-Child *(≈ 4–6 Wochen)* → Stories MT5-5, MT5-6, MT5-7, MT5-8

Ziel: MT5-Demo-Konto handelt als vollwertiges Copytrading-Child.

- **Command Queue + Idempotenz:** persistente `Mt5Commands`-Tabelle (CommandId, BrokerAccountId, Intent, Status-Historie, magic/Comment-Korrelation); Gateway verarbeitet Commands exactly-once-nach-außen (Reconciliation vor Retry, niemals blindes Resubmit).
- **Symbol-/Volumen-Mapping:** Mapping-Tabelle CryptoSymbol ↔ Broker-Symbol + Lot-Umrechnung über SymbolInfo (Contract Size, VolumeStep/Min/Max, Stops Level); Capability-Check pro Konto (Hedging/Netting, Filling Mode) — nicht Abbildbares wird abgelehnt statt „ungefähr" ausgeführt.
- **`Mt5ChildTradingClient` komplett:** Order platzieren/ändern/schließen, TP/SL setzen/ändern — als `IChildTradingClient`, sodass `CopyEngineService`, `PositionReconciliationService` und `EquityGuardService` unverändert greifen; Reconciliation-Besonderheiten von MT5 (Position-Tickets statt Order-Ids, Netting) im Adapter kapseln; nicht auflösbare Differenzen → `CopyLink.RequiresManualSync` (bestehendes Muster, kein Auto-Korrigieren).
- Tests nach Hauskonvention: `FakeMt5Gateway` analog `FakeChildTradingClient`/`FakeExchangeState`; dazu ein `[Explicit]`-LiveTest-Projekt gegen das Demo-Konto (analog `Copytrading.LiveTests`) und Wiederverwendung des `MasterSimulator` für Dauerlauf Master(Bybit-Testnet) → Child(MT5-Demo).
- **Gate 3:** 2 Wochen Dauerlauf MasterSimulator → MT5-Demo ohne Doppel-Order, ohne verlorenes Command, EquityGuard-Auslösung nachweislich funktionsfähig; Latenz Master-Fill → MT5-Order dokumentiert.

### Phase 3 — Produktionshärtung *(≈ 4–6 Wochen)* → Story MT5-9

Ziel: 24/7-fähiger Betrieb, Echtgeld-Freigabe möglich.

- **Gateway-Kern härten gemäß Gate-1-ADR:** eigenes MQL5-EA-Gateway (Ausführung im Terminal-Kontext, EA-Heartbeat) oder gehärteter MtApi-Fork; funktionale Probe statt nur Prozess-Check (account_info-Antwort, Tick-Aktualität, AutoTrading-Status, Queue-Lag).
- **Watchdog + Terminal-Lifecycle:** Windows-Dienst startet/überwacht Terminal-Prozesse (`/config`, getrennte Verzeichnisse pro Konto), kontrollierte MT5-Updates nur im Wartungsfenster, versioniertes Terminal-Setup (Broker-Dateien, EA, Presets); Break-glass-Zugang (RDP) dokumentiert, nie Teil des Normalbetriebs.
- **Active/Passive pro Brokerkonto:** genau eine aktive Gateway-Instanz je Konto (Lease-Logik serverseitig, analog vorhandener Copytrading-Sicherungen); Failover erzwingt vollständige Reconciliation vor dem ersten Submit.
- **Audit & Monitoring:** jede Order-Entscheidung/Broker-Antwort/Retcode unveränderbar journaliert (CopyJournal-Erweiterung inkl. bestehender Telegram-Spiegelung für Warning/Error); Health-/Alarm-Regeln (Heartbeat-Ausfall, Login-Änderung, Terminal-Version).
- **Gate 4 (Echtgeld-Freigabe):** Runbook vorhanden (Start/Stop/Failover/Broker-Dialog-Notfall), 4 Wochen fehlerfreier Demo-Dauerbetrieb, Chaos-Tests bestanden (Terminal kill, Netzwerkabriss, Server-Neustart mitten im Command), Deployment in die bestehende Release-Pipeline integriert (`ReleaseBuild.Runtime.ps1`-Familie; LaptopMK weiterhin nur manuell durch den Benutzer).

### Phase 4 — Skalierung *(optional)* → Story MT5-10

Mehrere Terminal-Instanzen pro Host / mehrere Hosts, Provisionierungs-Skripte als Mini-Control-Plane, optional Azure Windows VM/VMSS mit Automatic Instance Repairs + Azure Monitor, wenn der Betrieb aus dem Heim-/Einzelhost herauswächst. Kein Umbau der Datenebene nötig — die outbound-Verbindung des Gateways funktioniert identisch aus Azure.

## 3. Risiken (Top 5, mit Gegenmaßnahme im Plan verankert)

| Risiko | Verankerung |
|---|---|
| Terminal „lebt", handelt aber nicht (hängender Prozess) | Funktionale Probes + EA-Heartbeat (Phase 3), Watchdog-Neustart, Alarm |
| Doppelte Order nach Retry/Reconnect | CommandId + magic/Comment, Reconciliation-vor-Submit, `ProcessedMasterEvents`-Muster (Phase 2) |
| Broker-Semantik ≠ Krypto-Börse (Lots, Netting, Stops-Level, Handelszeiten) | Capability-/Mapping-Schicht mit Ablehnung statt Näherung (MT5-6); Broker-Wahl ist Teil von Gate 1 |
| Multi-Tenant-/Konten-Vermischung | Eine Terminal-Instanz pro Konto, getrennte Verzeichnisse/Secrets/Logs (ab Phase 0 so aufgesetzt) |
| Echtgeld-Fehlfunktion | Demo-first bis Gate 4, EquityGuard greift auch für MT5-Childs, Tages-Limits, LaptopMK-Regel unangetastet |

## 4. Aufwands-/Reihenfolge-Übersicht

| Phase | Dauer (netto) | Ergebnis |
|---|---|---|
| 0 PoC | 2–3 Wo. | ADR Bridge+Broker, Setup-Skript, Messwerte |
| 1 Read-only | 3–4 Wo. | MT5-Konten im Futures Dashboard, Health sichtbar |
| 2 Execution | 4–6 Wo. | MT5-Demo als Copytrading-Child, Dauerlauf bestanden |
| 3 Produktion | 4–6 Wo. | EA-Gateway/gehärtete Bridge, Watchdog, Runbook, Echtgeld-Gate |
| 4 Skalierung | optional | Multi-Instanz/Azure |

Die Phasen 1–3 sind so geschnitten, dass jede für sich Nutzen stiftet (Dashboard read-only ist bereits ein Feature) und ein Abbruch an jedem Gate ohne Ruinen möglich ist.
