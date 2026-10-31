# Improvements — Gesamtübersicht

Zentraler Index über alle Feature-`IMPROVEMENTS.md`-Dateien (und einzelne andere Docs mit offenen Punkten,
die noch keine eigene Improvements-Datei haben). Die Tasks selbst leben weiterhin in ihrer jeweiligen
Feature-Datei — hier steht nur ein sortierter Link-Index. Offene Punkte sind nach Wichtigkeit gruppiert:

1. Sicherheit und Stabilität
2. Richtigkeit der angezeigten Daten
3. Erweiterungen für andere Börsen
4. Erweiterung für Metatrader
5. Nice to have

## Offene Tasks

### Sicherheit und Stabilität

- [Portfolio-weite Aktionen bei Config-Änderungen auf bereits offenem Buch](Feature%20Copytrading/IMPROVEMENTS.md#-open--improvement-idea-portfolio-wide-actions-when-copytrading-config-changes-on-an-already-open-book) *(Copytrading)* — Factor-Rescale als Bulk-Aktion, EquityGuard-Live-Vorschau vor dem Speichern, Leverage-Risikoanzeige, Catch-up-Sync nach Pause/Reaktivierung.
- [US-3 — MasterTrackerService: bekannte Lücken](Feature%20Copytrading/IMPROVEMENTS.md#us-3--mastertrackerservice) *(Copytrading, älterer Katalog — vor Verwendung auf Aktualität prüfen)* — u. a. kein Bootstrap für Spot-Positionen vor Tracking-Start, kein Retention-Job, keine Behandlung von Teilausführungen.
- [US-4 — CopyEngineService: bekannte Lücken](Feature%20Copytrading/IMPROVEMENTS.md#us-4--copyengineservice) *(Copytrading, älterer Katalog — vor Verwendung auf Aktualität prüfen)* — u. a. konfigurierte Copy-Regeln (MinProfitRatePct/MaxSlPct) werden nie ausgewertet, sequentielles statt paralleles Link-Fanout.
- [WebSocket-Stack evtl. auf SignalR umstellen](WebSocket-Stack-SignalR-Evaluation.md) — betrifft alle Apps im Namespace `CryptoManager.*` und `CoinMonster*` (Server, Blazor-Web-UI, MAUI-App). Der handgeschriebene Stack (≈1200 Zeilen) hat festes 5-s-Retry statt Backoff, doppelte Reconnect-Logik und keinen Transport-Fallback. **Nicht betroffen:** Cryptoseeker (reine POC-App, wird nie produktiv) und die TradingView-Anbindung (fremder Server, `ClientWebSocket` zwingend). Empfehlung: erst Abbrüche im Betrieb messen, dann Backoff/Jitter nachrüsten, SignalR nur bei echtem Bedarf.
- [Production-Readiness: optionaler Umzug nach Azure](Production-Readiness.md#remaining-for-an-azure-production-move-planned-not-done---all-real-world-actions-none-of-them-run-automatically) — Beta-Go-Live war am 01.09.2026 auf dem Laptop LaptopMK (vor allem Copytrading). Die Azure-Schritte (Prod-Resourcegroup anlegen, `*.Prod.ps1`-Skripte ausführen, neues `jwtSecret` generieren) sind vorbereitet, aber nicht umgesetzt und keine Voraussetzung für den Betabetrieb. Unabhängig davon für den Laptop-Betrieb wichtig: echten Telegram-Bot-Token/Chat-ID eintragen und einen externen Uptime-Monitor auf `/System/reliability` setzen.

### Richtigkeit der angezeigten Daten

_Aktuell keine offenen Punkte in dieser Kategorie._

### Erweiterungen für andere Börsen

_Aktuell keine offenen Punkte in dieser Kategorie._ `CheckExchangeApiImplementation.md` dokumentiert, dass
Bitunix noch keine Copytrading-Anbindung hat — als Fakt festgehalten, aber (noch) nicht als geplanter Task.

### Erweiterung für Metatrader

- [Manuelle Schritte vor M2 (Blocker)](Feature%20MT5%20Integration/CLAUDE_CODE_PROMPTS_MT5_Gateway.md#manuelle-schritte-vor-m2-nicht-durch-claude-code-automatisierbar) — MT5-Terminal + Demo-Account installieren, `MtApi5.dll` besorgen, beide PoC-Harnesses und die 4 Chaos-Szenarien durchlaufen, ADR-001 mit echten Messwerten füllen. Blockiert alles Weitere.
- [Prompt M2 – M9: restliche Implementierungsphasen](Feature%20MT5%20Integration/CLAUDE_CODE_PROMPTS_MT5_Gateway.md) — BrokerAccounts CRUD → Gateway-Service → Read-only-Dashboard → Command-Queue → Symbol-Mapping → Copytrading-Child → Production-Hardening → Scaling. Noch nicht begonnen (verifiziert: keine Implementierung im Code, nur das Phase-0-PoC-Scaffold unter `tools/Mt5Poc/`).
- [MT5-2 – MT5-9 Userstories](Feature%20MT5%20Integration/FEATURE_MT5_Gateway_Userstories.md) — Akzeptanzkriterien zu den obigen Prompts.
- [Umsetzungsplan Phase 1–4 / Gate 2–4](Feature%20MT5%20Integration/UMSETZUNGSPLAN_MT5_Anbindung.md) — noch nicht erreicht, nur Phase 0/Gate 1 (PoC) läuft, blockiert wie oben.

### Nice to have

- [Copytrading PnL ist brutto, nicht netto](Feature%20Copytrading/IMPROVEMENTS.md#nice-to-have) *(Copytrading)* — `MasterTrade.RealizedPnl`/`CopyTrade.RealizedPnl` ziehen keine Trading-Gebühren ab (im Gegensatz zum bereits gefixten Futures-Dashboard). Betrifft alle Börsen, nicht nur Bitget.
- [Cross-cutting / pre-existing repo notes](Feature%20Copytrading/IMPROVEMENTS.md#cross-cutting--pre-existing-repo-notes-not-caused-by-this-work-but-discovered-along-the-way) *(Copytrading)* — reine Code-Qualitäts-/Tech-Debt-Hinweise ohne Nutzerauswirkung (nicht befüllter `PriceStep`, doppelte `IBackgroundService`-Interfaces, ungenutzter `AccountResolver`).
- [Navigation-Cleanup: versteckte, aber nicht gelöschte Seiten/Controller](Navigation-Cleanup-TODO.md) — alte Dashboard/Home, QuickView, Trading (Assets/Symbols/Exchanges), Open/Closed Orders + Backing-Controller warten auf einen finalen "bestätigt ungenutzt, dann löschen"-Durchgang.
- [E-Mail-Bestätigung aktuell deaktiviert](Auth-Email-Confirmation-And-Password-Reset.md#status-email-confirmation-is-currently-off-requireemailconfirmation-false) — `RequireEmailConfirmation` wieder auf `true` stellen, sobald SendGrid in einer Umgebung mit echtem API-Key läuft (aktuell nirgends konfiguriert, E-Mails werden nur geloggt statt versendet).

## Geschlossene Tasks

Jede Feature-Datei führt ihre eigenen erledigten Punkte in voller Länge in ihrem eigenen
"Geschlossene Tasks"-Kapitel. Hier nur die Links dorthin:

- [Feature Copytrading](Feature%20Copytrading/IMPROVEMENTS.md#geschlossene-tasks) — 63 erledigte Einträge (Bugfixes, Features, UX-Verbesserungen; zuletzt: Copy-Regeln-Engine MinProfitRatePct/MinProfitAmount/MaxSlPct + Force-Copy, 2026-08-07).
- [Feature Equityguard](Feature%20Equityguard/IMPROVEMENTS.md#geschlossene-tasks) — 1 erledigter Eintrag.
- [Feature Profile](Feature%20Profile/IMPROVEMENTS.md#geschlossene-tasks) — 1 erledigter Eintrag.
- [Feature Stop-Copying](Feature%20Stop-Copying/IMPROVEMENTS.md#geschlossene-tasks) — 1 erledigter Eintrag.
- [Feature TP-SL Fallback](Feature%20TP-SL%20Fallback/IMPROVEMENTS.md#geschlossene-tasks) — 1 erledigter Eintrag.
- [Feature Reliability Monitoring](Feature%20Reliability%20Monitoring/IMPROVEMENTS.md#geschlossene-tasks) — 1 erledigter Eintrag (Heartbeat-Tracking + Telegram-Watchdog, 2026-08-07 umgesetzt).

`Feature MT5 Integration` hat aktuell keine geschlossenen Punkte (noch komplett offen, siehe oben).
