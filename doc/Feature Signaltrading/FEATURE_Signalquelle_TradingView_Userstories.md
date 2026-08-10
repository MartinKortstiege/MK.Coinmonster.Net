# Feature: TradingView als Signalquelle

**Teil des Epics** `EPIC_Signal-Trading.md` (setzt ST-1/ST-2 voraus).
Zugehörige Prompts: `CLAUDE_CODE_PROMPTS_Signal_Trading.md` (V1–V3).

## 1. Feature-Beschreibung

TradingView-Alerts (aus Strategien oder Indikator-/Preis-Alerts) werden per **Webhook** als Signale angebunden: TradingView sendet beim Auslösen eines Alerts einen HTTP-POST mit einer vom Benutzer definierten JSON-Payload an eine quellen-spezifische URL des CryptoManager-Servers. Die Payload nutzt TradingViews Platzhalter (z. B. `{{ticker}}`, `{{strategy.order.action}}`, `{{strategy.order.id}}`, `{{strategy.market_position}}`, `{{close}}`) und wird gegen ein dokumentiertes Schema validiert und in das normalisierte Signalmodell (ST-2) übersetzt.

Die Open/Close-Korrelation ist bei Strategie-Alerts besonders sauber lösbar: `{{strategy.order.id}}` bzw. Entry-/Exit-Paare liefern eine stabile `SourceRef`/`RefSourceRef`-Kette; `{{strategy.market_position}}`/`{{strategy.prev_market_position}}` erlauben zusätzlich eine Plausibilitätsprüfung (z. B. „flat → long" = Open Long).

**Betriebsvoraussetzung (ehrlich benannt):** Webhooks erfordern, dass der selbst gehostete Server per **HTTPS aus dem Internet erreichbar** ist (Port-Freigabe/Reverse-Proxy) — im Unterschied zur Telegram-Quelle (Long-Polling, outbound). Die Einrichtung dokumentiert das explizit; die Absicherung erfolgt über ein URL-Token je Quelle, eine Pflicht-Passphrase in der Payload und optional eine IP-Allowlist der offiziellen TradingView-Webhook-Adressen. Zudem gilt: TradingView-Webhooks setzen ein entsprechendes TradingView-Abo voraus und bieten keine Zustellgarantie — verpasste Alerts werden nicht nachgeliefert; das System macht Lücken sichtbar, statt sie zu verschleiern.

## 2. Abgrenzung

- Keine TradingView-„Integration" über inoffizielle APIs oder Scraping — ausschließlich der offizielle Alert-Webhook-Mechanismus.
- Kein Rückkanal zu TradingView (keine Order-Bestätigungen an die Strategie).
- Chart-/Strategie-Erstellung bleibt in TradingView; der CryptoManager liefert Payload-Vorlagen zum Kopieren, keine Alert-Fernkonfiguration.

---

## 3. User Stories

### TV-1 — Webhook-Endpoint mit Quellen-Sicherheit
**Als** Benutzer **möchte ich** je TradingView-Quelle eine eindeutige, abgesicherte Webhook-URL erhalten, **damit** nur echte Alerts meiner Quelle Signale erzeugen.

Akzeptanzkriterien:
1. Endpoint `POST /signals/tradingview/{sourceToken}` (`[AllowAnonymous]`, da TradingView keine Header-Auth kann): `sourceToken` ist ein pro Quelle generiertes, rotierbares Secret; unbekanntes Token ⇒ 404 ohne Detailinfo.
2. Pflicht-Passphrase als Feld in der JSON-Payload (zweiter Faktor neben der URL); Mismatch ⇒ 401, journaliert mit Quell-IP.
3. Optionale IP-Allowlist (vorbefüllt mit den dokumentierten TradingView-Webhook-IPs, editierbar, abschaltbar); Rate-Limit pro Quelle (Default 60/min) gegen Missbrauch.
4. Antwortzeit-Budget: Der Endpoint persistiert die Roh-Payload und antwortet sofort 200 („accept then process"); Parsing/Ausführung laufen asynchron über die ST-2-Pipeline — TradingViews Webhook-Timeout wird nie durch die Ausführung gerissen.
5. Einrichtungs-UI zeigt die fertige URL, die Passphrase (write-only nach Erstellung) und eine Kopiervorlage; Token-Rotation invalidiert die alte URL sofort.

### TV-2 — Payload-Schema, Vorlagen und Validierung
**Als** Benutzer **möchte ich** dokumentierte Payload-Vorlagen für meine Alerts kopieren können, **damit** die Übersetzung in Signale eindeutig und fehlertolerant ist.

Akzeptanzkriterien:
1. Dokumentiertes JSON-Schema (Versionfeld!) mit Pflichtfeldern (passphrase, action, symbol) und optionalen Feldern (side, qtyPercent/qty, entry, tp, sl, orderId, marketPosition, prevMarketPosition, alertTime); Übersetzung in das ST-2-Signalmodell als reine, testbare Klasse.
2. UI liefert Kopiervorlagen für die zwei Hauptfälle: Strategie-Alert (mit `{{strategy.*}}`-Platzhaltern) und einfacher Indikator-/Preis-Alert (statische Felder je Alert); inklusive Kurzanleitung „Alert in TradingView anlegen".
3. Symbol-Normalisierung: TradingView-Ticker (`BYBIT:BTCUSDT.P`, `BTCUSD`) → System-Symbol über Normalisierungsregeln + optionale Alias-Tabelle je Quelle; nicht auflösbar ⇒ Unparsed-Journal-Eintrag, keine Ausführung.
4. Schema-Verstöße erzeugen präzise Fehler im Journal (fehlendes Feld, falscher Typ, unbekannte Version) samt Roh-Payload; keine „Best-Effort"-Ausführung kaputter Payloads.
5. `alertTime` wird gegen das Frische-Fenster (Default 10 min, wie TG-2) geprüft — verspätet zugestellte Alerts werden journaliert, nicht ausgeführt.

### TV-3 — Strategie-Korrelation & Ingest-Diagnose
**Als** System/Benutzer **möchte ich** Entry- und Exit-Alerts derselben Strategie-Position sicher verketten und jeden Webhook nachvollziehen können, **damit** Open→Close exakt funktioniert und Fehlkonfigurationen schnell auffallen.

Akzeptanzkriterien:
1. `SourceRef` = orderId (falls gesetzt) sonst deterministischer Hash aus (Quelle, Symbol, alertTime, action); Exit-Alerts referenzieren per orderId-Konvention (z. B. gleiche Id für Entry/Exit-Paar oder explizites `refOrderId`-Feld) → `RefSourceRef`; ohne Referenz greift der ST-4-Fallback.
2. Plausibilitätsprüfung mit `marketPosition`/`prevMarketPosition`, wenn vorhanden: Widerspruch zwischen gemeldetem Positionsübergang und abgeleiteter Aktion ⇒ Journal-Warnung; Ausführung nur, wenn Aktion eindeutig bleibt.
3. Ingest-Log je Quelle im UI: jeder empfangene Webhook mit Zeitstempel, Quell-IP, Validierungs-/Parse-Ergebnis, erzeugtem Signal bzw. Ablehnungsgrund; Roh-Payload einsehbar; fehlgeschlagene Payloads sind nach Korrektur der Konfiguration **manuell re-playbar** (erneut durch Parser + Pipeline, Dedupe respektierend).
4. „Test-Webhook"-Button in der Einrichtung sendet eine Beispiel-Payload durch den kompletten Pfad (ohne Ausführung — als Dry-Run gekennzeichnet) und zeigt das Ergebnis.
5. Fixture-Tests: Strategie-Entry/Exit-Kette, Indikator-Alert ohne Referenz (Fallback), Passphrase-Fehler, Stale-Alert, Symbol-Normalisierungsfälle.
