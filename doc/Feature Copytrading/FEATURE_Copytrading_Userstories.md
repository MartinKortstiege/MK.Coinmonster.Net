# Feature: Copytrading (Master → Child Accounts)

**Betrifft:** CryptoManager.Net (Server + UI, primäre Laufzeit) und Crypto Seeker (Anzeige/Bedienung).
Zugehörige Dokumente: `ARCHITEKTUR_Copytrading.md`, `CLAUDE_CODE_PROMPTS_Copytrading.md`.

## 1. Feature-Beschreibung

Ein Benutzer kann einen seiner konfigurierten Börsen-Accounts als **Master-Account** definieren. Alle Trades dieses Accounts werden kontinuierlich getrackt und auf **1–N Child-Accounts** dupliziert. Pro Child ist ein **Volumen-Faktor** einstellbar (z. B. 2× → doppeltes Volumen). Änderungen an Take-Profit (TP) und Stop-Loss (SL) des Masters werden fortlaufend auf die Childs übertragen.

Optional können pro Child **Kopier-Regeln** definiert werden — sind sie nicht gesetzt, werden Trades 1:1 (mal Faktor) übernommen:

| Regel | Bedeutung (Definition v1) | Wirkung bei Verletzung |
|---|---|---|
| Min. Gewinnrate | Erwarteter Gewinn in % = Abstand Entry → TP relativ zum Entry-Preis | Trade wird **nicht kopiert** („min. TP unterschritten") |
| Min. Gewinnbetrag | Erwarteter Gewinn absolut (Quote-Währung) beim Child-Volumen: (TP − Entry) × Child-Menge | Trade wird **nicht kopiert** |
| Max. SL | Maximales Risiko in % = Abstand Entry → SL relativ zum Entry-Preis | Trade wird **nicht kopiert** („max. SL überschritten") |
| Trailing SL | Trailing-Abstand in %; der SL des Child-Trades folgt dem Kurs automatisch nach | Kein Filter — Verhalten des Child-Trades |

> Begriffsklärung: „Gewinnrate" ist hier bewusst als *erwartete Gewinnspanne des einzelnen Trades* definiert (nicht als historische Win-Rate des Masters). Fehlt dem Master-Trade ein TP, gelten Min.-Gewinnrate/-betrag als nicht erfüllbar → Trade wird abgelehnt, sofern die Regel gesetzt ist. Fehlt ein SL und Max.-SL ist gesetzt → Ablehnung.

**Ausbaustufe Telegram:** Wird ein Trade wegen einer Regel nicht kopiert, erhält der Benutzer eine Telegram-Nachricht („Trade kann aufgrund von XY nicht kopiert werden — trotzdem kopieren?") mit **Ja/Nein-Buttons**. Bei „Ja" wird der Trade nachträglich kopiert. Die Nachricht enthält einen **Link zum TradingView-Superchart** des Coins.

**Geltungsbereich v1:** Spot-Trading (das ist der heutige Funktionsumfang des CryptoManager). TP/SL werden — da Spot-APIs dies uneinheitlich unterstützen — von der Copy-Engine als eigene Orders bzw. engine-überwacht auf den Childs geführt (Details in der Architektur). Master und Childs können auf derselben oder auf unterschiedlichen Börsen liegen; v1 verlangt lediglich, dass das Symbol auf der Child-Börse handelbar ist.

## 2. Rollen & Grundbegriffe

- **Trading-Account:** benannter API-Key (Label + Börse + Key). Ein User kann künftig **mehrere Accounts pro Börse** anlegen (heutige Beschränkung: einer — wird aufgehoben, siehe US-1).
- **Copy-Gruppe:** 1 Master-Account + N Child-Links. **Ein Account kann nicht gleichzeitig Master und Child** (auch nicht über verschiedene Gruppen) sein; ein Child gehört zu genau einer Gruppe.
- **Copy-Link:** Verknüpfung Child ↔ Gruppe inkl. Faktor + optionalen Regeln.
- **Copy-Trade:** Kopie eines Master-Trades auf einem Child inkl. Lebenszyklus (Pending → Copied → Rejected → AwaitingApproval → Closed → Error).

---

## 3. User Stories

### US-1 — Mehrere Trading-Accounts verwalten
**Als** Benutzer **möchte ich** mehrere benannte Accounts (API-Keys) pro Börse hinterlegen können, **damit** ich Master- und Child-Accounts — auch auf derselben Börse — getrennt verwalten kann.

Akzeptanzkriterien:
1. Ich kann pro Börse beliebig viele Accounts mit eindeutigem Label anlegen, validieren und löschen.
2. Bestehende Funktionen (Balances, Orders, Trades) funktionieren unverändert; ohne explizite Account-Angabe wird der als „Standard" markierte Account der Börse verwendet (Migration: vorhandener Key = Standard).
3. Balances/Orders/Trades sind optional pro Account filterbar.
4. Ein Account, der in einer Copy-Gruppe verwendet wird, kann nicht gelöscht werden (Fehlermeldung nennt die Gruppe).

### US-2 — Copy-Gruppe konfigurieren
**Als** Benutzer **möchte ich** einen Account als Master setzen und 1–N Childs mit je einem Volumen-Faktor zuordnen, **damit** Trades automatisch dupliziert werden.

Akzeptanzkriterien:
1. Anlegen/Bearbeiten/Pausieren/Löschen einer Copy-Gruppe (Name, Master, Status Active/Paused).
2. Childs mit Faktor > 0 (Default 1.0) hinzufügen/entfernen; Validierung: Master ≠ Child, keine Doppelrollen (siehe Grundbegriffe), Symbol-Kompatibilität wird erst zur Kopierzeit geprüft.
3. Pausieren stoppt das Kopieren neuer Trades sofort; bereits kopierte Trades laufen weiter und werden weiter synchronisiert (TP/SL), bis sie geschlossen sind.
4. Alle Änderungen werden auditiert (wer/wann/was) im Copy-Journal.

### US-3 — Master-Trades kontinuierlich tracken
**Als** System **möchte ich** neue Orders/Trades sowie TP/SL-Änderungen des Master-Accounts nahezu in Echtzeit erkennen, **damit** Kopien zeitnah und vollständig erfolgen.

Akzeptanzkriterien:
1. Neue Master-Entries (gefüllte Orders) werden im Regelfall < 5 s nach Fill erkannt (User-Data-Websocket; Polling-Fallback ≤ 30 s, konfigurierbar).
2. Änderungen an TP/SL-Orders des Masters (neu/verschoben/storniert) werden als Events erkannt.
3. Vom Copytrading selbst erzeugte Orders auf Childs werden **niemals** als Master-Events interpretiert (Erkennung über ClientOrderId-Schema `CPY-…`).
4. Verbindungsabbrüche: automatischer Reconnect + Aufholen über REST (kein Event geht dauerhaft verloren, Dedupe über Order-/Trade-IDs).
5. Jedes erkannte Event landet im Copy-Journal.

### US-4 — Trades auf Childs duplizieren (Faktor)
**Als** Benutzer **möchte ich**, dass erkannte Master-Trades mit dem eingestellten Faktor auf allen aktiven Childs ausgeführt werden, **damit** meine Konten dem Master folgen.

Akzeptanzkriterien:
1. Child-Volumen = Master-Volumen × Faktor, gerundet auf die Symbol-Regeln der Child-Börse (LotSize/Steps/MinNotional); Unterschreitung der Mindestordergröße → Ablehnung mit Grund.
2. Entry-Ausführung: Market-Order zum Kopierzeitpunkt (v1); die Abweichung zum Master-Entry-Preis wird gespeichert (Slippage-Transparenz).
3. Nicht handelbares Symbol auf der Child-Börse, unzureichendes Guthaben oder API-Fehler → Copy-Trade-Status Rejected/Error mit Grund; andere Childs sind davon unabhängig.
4. Jede Child-Order trägt eine ClientOrderId nach Schema `CPY-{linkId8}-{tag}`; Idempotenz: dasselbe Master-Event erzeugt pro Child höchstens einen Copy-Trade (auch nach Neustart).
5. Schließt der Master seine Position (Sell), wird auf den Childs anteilig (Faktor) geschlossen.

### US-5 — Kopier-Regeln (optional) anwenden
**Als** Benutzer **möchte ich** pro Child optional min. Gewinnrate, min. Gewinnbetrag und max. SL definieren, **damit** nur Trades kopiert werden, die meinen Kriterien entsprechen.

Akzeptanzkriterien:
1. Alle Regeln optional; ohne Regeln 1:1-Übernahme (× Faktor). Regeln pro Child-Link einstellbar.
2. Bewertungsgrundlage sind Entry-Preis, TP und SL des Master-Trades zum Kopierzeitpunkt (Definitionen siehe Tabelle oben, inkl. Verhalten bei fehlendem TP/SL).
3. Ablehnungen erzeugen einen Copy-Journal-Eintrag mit maschinenlesbarem Grund (RuleCode + Ist/Soll-Werten) — Grundlage für die Telegram-Ausbaustufe.
4. Regeländerungen wirken nur auf künftige Trades.

### US-6 — TP/SL synchronisieren + Trailing SL
**Als** Benutzer **möchte ich**, dass TP-/SL-Änderungen des Masters auf die Childs übertragen werden und optional ein Trailing SL greift, **damit** das Risikomanagement des Masters (oder mein strengeres) auf allen Konten wirkt.

Akzeptanzkriterien:
1. Verschiebt der Master TP oder SL, werden die entsprechenden Child-Orders binnen der Tracking-Latenz angepasst (Preise ggf. × Faktor unverändert — Preise werden 1:1 übernommen, nur Mengen skalieren).
2. Ist auf dem Child „Max. SL" gesetzt und der Master verschiebt den SL darüber hinaus, bleibt der Child-SL beim erlaubten Maximum stehen (Journal-Eintrag „SL gedeckelt").
3. Trailing SL (falls gesetzt): Engine zieht den Child-SL bei neuen Höchstkursen im Abstand X % nach; niemals rückwärts; Master-SL-Verschiebungen nach oben werden übernommen, wenn sie enger sind als der Trailing-Stand.
4. Auf Börsen ohne native Spot-TP/SL-Orders führt die Engine TP/SL synthetisch (Preisüberwachung + Market-Close) — im UI als „engine-managed" gekennzeichnet.
5. Wird der Master-Trade geschlossen (TP/SL/manuell), werden offene Child-TP/SL-Orders aufgeräumt.

### US-7 — Copy-Journal & Monitoring-UI
**Als** Benutzer **möchte ich** eine Übersicht aller Copy-Aktivitäten, **damit** ich nachvollziehen kann, was, wann, warum (nicht) kopiert wurde.

Akzeptanzkriterien:
1. Gruppen-Dashboard: Status, Master, Childs mit Faktor/Regeln, letzter Sync, Fehlerindikator.
2. Journal: filterbare Liste aller Events (erkannt, kopiert, abgelehnt+Grund, TP/SL-Sync, Fehler) mit Master-/Child-Order-Referenzen.
3. Offene Copy-Trades mit Live-Status (Entry, aktueller Kurs, TP/SL, PnL) je Child.
4. Manuelle Aktionen: abgelehnten Trade nachträglich kopieren („Force Copy" — nutzt denselben Pfad wie die Telegram-Ja-Antwort), Copy-Trade auf einem Child schließen.
5. Verfügbar in der CryptoManager-UI; der Seeker erhält dieselbe Ansicht read-only + Force-Copy (Ausbaustufe, gleiche API).

### US-8 (Ausbaustufe) — Telegram-Freigabe mit Ja/Nein-Buttons
**Als** Benutzer **möchte ich** bei abgelehnten Trades eine Telegram-Nachricht mit Begründung, TradingView-Link und Ja/Nein-Buttons erhalten, **damit** ich unterwegs entscheiden kann, ob trotzdem kopiert wird.

Akzeptanzkriterien:
1. Einmaliges Verknüpfen des Telegram-Chats über einen Deep-Link/Code (`/start <token>`); trennbar in den Einstellungen.
2. Nachricht bei Ablehnung: Symbol, Börse, Child-Label, Richtung, Volumen, Ablehnungsgrund (RuleCode aus US-5 in Klartext), Link `https://www.tradingview.com/chart/?symbol={EXCHANGE}:{BASE}{QUOTE}`, Inline-Buttons „Ja, kopieren" / „Nein".
3. „Ja" → Trade wird über den Force-Copy-Pfad kopiert (Regeln übersprungen, Faktor/Rundung gelten weiter); Antwort im Chat bestätigt Ausführung oder meldet Fehler. „Nein"/Timeout (konfigurierbar, Default 15 min) → Status endgültig Rejected.
4. Buttons sind einmalig gültig (Idempotenz auch bei Doppelklick/Telegram-Retry); nach Timeout reagieren sie mit „abgelaufen".
5. Sicherheit: Callback wird gegen Chat-Verknüpfung + Einmal-Token geprüft; keine sensiblen Daten (Keys, Kontostände) in Nachrichten.
