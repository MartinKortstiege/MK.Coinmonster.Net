# Feature: DCA-Futures-Bot (Konfigurieren, lokal Backtesten, Live-Betrieb)

> Stand: 2026-10-22 · Status: geplant, nichts davon ist umgesetzt.

**Betrifft:**
- **Ausbaustufe 1:** CoinMonsterMaui.Net (Konfiguration + lokaler Backtest) und die neue geteilte Bibliothek `CryptoManager.Net.Bots`.
- **Ausbaustufe 2:** CryptoManager.Net Server (Live-Betrieb) und CoinMonsterMaui.Net (Steuerung/Monitoring).
- **Ausbaustufe 3:** automatische Optimierung, Marktphasen und KI. Sie ist hier nur als Ausblick beschrieben, die Architektur sieht sie aber bereits vor.

**Zugehörige Dokumente:**
- `ARCHITEKTUR_DCA-Futures-Bot.md`: Bausteine, Rechenkern (verbindlich), Datenmodell, Phase-3-Vorkehrungen.
- `CLAUDE_CODE_PROMPTS_DCA-Futures-Bot.md`: ein Umsetzungs-Prompt je Story.
- `CLAUDE_CODE_PROMPTS_Dynamischer-DCA-Bot.md`: Prompts Y0–Y9 für Abschnitt 7 (DCA-16 bis DCA-24, Stand 2026-10-28).
- `doc/AI/Architecture.md`: Ist-Stand Server/UI 2026.8.10.1559, plus der Charts/CoinMonsterMaui-Abschnitt vom 2026-09-14.
- `doc/Architeture/CoinMonsterMaui-Trading-Modes.md`: Standalone- vs. ServerAccount-Modus.
- `images/bitsgap-*.png`: Referenz-UI (Bitsgap „DCA-Futures Bot erstellen").

Fachliche Vorlage ist der [DCA-Futures-Bot von Bitsgap](https://bitsgap.com/de/helpdesk/article/18014869918108-Was-ist-der-DCA-Futures-Bot). Bitsgap dokumentiert keine Formeln, Default-Werte und Schwellen. Alle Rechenregeln in diesem Feature sind deshalb **eigene Festlegungen** in Anlehnung an Bitsgap/3Commas. Sie sind verbindlich im Rechenkern der Architektur beschrieben.

---

## 1. Feature-Beschreibung

Ein **DCA-Futures-Bot** (Dollar Cost Averaging) eröffnet auf einem USDT-Perpetual eine Long- oder Short-Position mit einer **Basisorder**. Läuft der Kurs gegen die Position, kauft er (Long) bzw. verkauft er (Short) über vorab geplante **mittelwertbildende Orders** in festgelegten Preisabständen nach. Das senkt bzw. hebt den **Durchschnittspreis**. Der **Take Profit** bezieht sich auf diesen Durchschnittspreis. Ein kleiner Rücklauf reicht dadurch, um den ganzen **Zyklus** mit Gewinn zu schließen. Danach startet der Bot einen neuen Zyklus. Optional begrenzen ein **Stop Loss** und Risikoregeln (Pump/Dump-Schutz, Gesamtgewinn-Ziel, max. Verlust, Preisspanne) das Risiko.

Die drei Ausbaustufen:

| Stufe | Ziel | Laufzeit |
|---|---|---|
| **1 — Konfigurieren & Backtesten** | Bots im Bitsgap-Stil konfigurieren, die Order-Leiter im Chart sehen, auf echten historischen Perpetual-Kursen lokal backtesten, Konfigurationen und Backtest-Läufe speichern und vergleichen. | CoinMonsterMaui.Net, ohne Server |
| **2 — Live-Betrieb** | Eine getestete Konfiguration auf dem CryptoManager.Net-Server als echten Bot starten, überwachen, anpassen und stoppen. Der Bot läuft unabhängig davon, ob die App offen ist. | Server-Hintergrunddienst, Steuerung aus CoinMonsterMaui.Net (ServerAccount-Modus) |
| **3 — Optimieren & KI** (Ausblick) | Parameter automatisch durchtesten und bewerten; Marktphasen und die Volumen-Strategie (Wellenanker, Anker-VWAPs, Geldfluss/CVD, Liquidation Levels) als Start-/Nachkauf-Filter; eine KI, die Marktphasen einordnet und Konfigurationen vorschlägt. | MAUI und/oder Server-Worker |

**Leitprinzip:** Backtest und Live-Bot verwenden **denselben Strategie-Kern** (Zustandsautomat in `CryptoManager.Net.Bots`). Ein Backtest ist damit eine echte Vorhersage dessen, was der Live-Bot mit derselben Konfiguration getan hätte, keine zweite Implementierung, die davon abweicht. Auf diesem Prinzip baut Ausbaustufe 3 auf.

## 2. Begriffe

| Begriff | Bedeutung |
|---|---|
| **Bot** | Eine Konfiguration plus ihr Laufzustand: ein Symbol, eine Richtung, ein Account (ab Stufe 2). Läuft in Zyklen. |
| **Zyklus** (Deal) | Von der Basisorder bis zum vollständigen Schließen der Position (TP, SL, Stop, Liquidation). |
| **Basisorder** | Erste Order eines Zyklus, Limit oder Markt. |
| **Mittelwertbildende Order (MO)** | Nachkauf-Order (Long) bzw. Nachverkauf-Order (Short) unterhalb bzw. oberhalb des Basispreises. Bildet zusammen mit der Basisorder die **Order-Leiter**. |
| **Anfängliche Marge** | Eingesetztes Kapital **ohne** Hebel = Betrag Basisorder + Betrag aller MOs. |
| **Positionswert (Notional)** | Marge × Hebel. Darauf beziehen sich Menge, Gebühren und GuV. |
| **Durchschnittspreis** | Mengengewichteter Einstand aller gefüllten Orders des Zyklus. |
| **Max. gewichteter Durchschnittspreis** | Durchschnittspreis, **wenn alle MOs gefüllt wären**. Er steht beim Zyklusstart fest und ist die Bitsgap-Bezugsgröße für den Stop Loss. |
| **Abdeckung** | Abstand Basispreis → letzte MO in %. Legt fest, welchen Gegenlauf die Leiter abfängt. |
| **Gate** | Freigabe-Regel, die den Zyklusstart (und optional MOs) erlaubt oder sperrt: Pump/Dump-Schutz, Min/Max-Preis, ab Stufe 3 Marktphase/Volumen-Strategie/KI. |
| **Backtest-Lauf** | Reproduzierbare Simulation: Konfiguration + Datenzeitraum + Annahmen (Gebühren, Slippage, Funding, Intrabar-Modell) + Engine-Version → Ergebnis. |
| **Preset** | „Schnelle Einrichtung" (Kurz-/Mittel-/Langfristig): datengetriebene Startwerte, die in Stufe 3 durch optimierte Werte ersetzt werden können. |

## 3. Einstellungen (fachliche Spezifikation)

Labels wie in den Bitsgap-Screenshots. Die Feldnamen sind die Eigenschaften von `DcaBotConfig` (siehe Architektur §4). Zahlenwerte bei „Default" sind Startwerte und per Backtest zu kalibrieren.

| Bereich | UI-Label | Feld | Default | Validierung / Bedeutung |
|---|---|---|---|---|
| Markt | Exchange | `Exchange` | aus Chart | Stufe 1: jede Börse mit USDT-Perpetuals über CryptoClients.Net. Stufe 2: zunächst nur Bybit (gehärtet), Bitget danach. |
| Markt | Währungspaar | `Symbol` | aus Chart | Das USDT-Perpetual muss auf der Börse existieren, sonst ein Hinweis „nicht als Perpetual verfügbar". |
| Strategie | Long / Short | `Direction` | Long | – |
| Kapital | Anfängliche Marge, USDT | `InitialMargin` (abgeleitet) | 100 | = `BaseOrderMargin` + `AveragingOrdersMargin`. Eingabe oder Slider (% des verfügbaren Guthabens) skaliert beide Teile proportional. |
| Kapital | Hebel | `Leverage` | 10 | 1 … Symbol-Maximum; > 10 = Warnung. |
| Kapital | Margin-Modus | `MarginMode` | Cross | Cross / Isolated |
| Bot-Einstellungen | Basisorder platzieren | `StartCondition` | Sofort | Stufe 1/2: nur „Sofort". „Nach Indikator-/Strategie-Signal" kommt in Stufe 3 (Gate-Schnittstelle ist vorbereitet). |
| Bot-Einstellungen | Betrag Basisorder, USDT | `BaseOrderMargin` | 25 % der Marge | > 0; Mindestordergröße der Börse nach Rundung |
| Bot-Einstellungen | Limit / Markt | `BaseOrderType` | Limit | Limit = zum aktuellen Preis. Nicht gefüllt nach `BaseOrderLimitTimeoutSec` (Default 120 s) → neu bepreisen, nach 3 Versuchen Markt. |
| Mittelwertbildende Orders | Betrag mittelwertb. Orders, USDT | `AveragingOrdersMargin` | 75 % der Marge | ≥ 0; Summe aller MO-Margen |
| Mittelwertbildende Orders | Menge mittelwertb. Orders | `AveragingOrderCount` | 5 | 0 … 50 |
| Mittelwertbildende Orders | Schritt, % | `AveragingStepPct` | 1.5 | > 0; Abstand der 1. MO vom Basispreis |
| Mittelwertbildende Orders | Schritt-Multiplikator | `StepMultiplier` | 1.0 | 1.0 … 3.0; jeder weitere Abstand × Faktor |
| Mittelwertbildende Orders | Betrags-Multiplikator | `AmountMultiplier` | 1.0 | 1.0 … 3.0 (> 2.0 = Martingale-Warnung); jede weitere MO-Marge × Faktor |
| Mittelwertbildende Orders | Limit aktiver Orders | `MaxActiveAveragingOrders` | = Anzahl | 1 … Anzahl; nur die **nächsten K** MOs liegen gleichzeitig im Orderbuch, die Marge der übrigen bleibt frei |
| Position-TP | Regulär / Trailing | `TakeProfit.Mode` | Regulär | – |
| Position-TP | Preisänderung, % | `TakeProfit.Pct` | 1.0 | > 0; muss die Round-Trip-Gebühren decken, sonst Warnung |
| Position-TP | Prozent von | `TakeProfit.Reference` | Durchschnittspreis | Durchschnittspreis / Basisorderpreis |
| Position-TP | Limit / Markt | `TakeProfit.OrderType` | Limit | – |
| Position-TP | Auslöser Trailing, % | `TakeProfit.TrailingActivationPct` | 1.0 | nur bei Trailing |
| Position-TP | Preisabweichung, % | `TakeProfit.TrailingDeviationPct` | 0.3 | nur bei Trailing; < Auslöser |
| Position-TP | GuV (Anzeige) | – | – | ≈ Positionswert × TP-% (Bitsgap-Anzeige, brutto); zusätzlich netto nach geschätzten Gebühren |
| Position-SL | Stop Loss (Schalter) | `StopLoss.Enabled` | aus | – |
| Position-SL | Preisänderung, % | `StopLoss.Pct` | 5.0 | > 0; muss vor dem Liquidationspreis liegen (Fehler) und sollte hinter der letzten MO liegen (Warnung) |
| Position-SL | Prozent von | `StopLoss.Reference` | Max. gewichteter Durchschnitt | Max. gewichteter Durchschnitt (fix ab Zyklusstart) / Durchschnittspreis (wandert mit) |
| Position-SL | Regulär / Trailing | `StopLoss.Mode` | Regulär | Trailing-SL folgt dem Kurs in Gewinnrichtung und storniert MOs, die dahinter liegen. |
| Position-SL | Nach Stop Loss | `StopLoss.AfterHit` | Bot stoppen | Bot stoppen / neuen Zyklus starten |
| Risikomanagement | Schutz vor Pump/Dump | `Risk.PumpDump.Enabled` | an | Sperrt den Zyklusstart, wenn sich der Kurs in `WindowMinutes` (15) um ≥ `ThresholdPct` (3 %) bewegt hat; danach `CooldownMinutes` (30) Sperre. Die Schwellen sind eigene Festlegung. |
| Risikomanagement | Ziel Gesamtgewinn | `Risk.TotalProfitTarget` | aus | % der anfänglichen Marge oder USDT; bei Erreichen (realisiert + unrealisiert) Position schließen, Bot stoppen |
| Risikomanagement | Erlaubter max. Verlust | `Risk.MaxTotalLoss` | aus | % der anfänglichen Marge oder USDT; bei Erreichen Position schließen, Bot stoppen |
| Risikomanagement | Max. Preis | `Risk.MaxPrice` | aus | Kein Zyklusstart über diesem Preis; MOs oberhalb werden nicht platziert (Short-Leiter) |
| Risikomanagement | Min. Preis | `Risk.MinPrice` | aus | Kein Zyklusstart unter diesem Preis; MOs unterhalb werden nicht platziert (Long-Leiter) |
| Risikomanagement | Gewinn reinvestieren | `Risk.ReinvestProfit` | aus | Order-Margen eines neuen Zyklus × (Marge + realisierter Gewinn) / Marge |
| Zyklus | Wartezeit zwischen Zyklen | `CycleCooldownSeconds` | 0 | ≥ 0 |
| Backtest | Zeitraum (Kalender) | `BacktestSettings.From/To` | letzte 30 Tage | bis 365 Tage; Daten müssen lückenlos ladbar sein, sonst „nicht durchführbar". Start/Ende auch minutengenau per Rechtsklick auf eine Kerze im Chart („Bot Startzeitpunkt/Endzeitpunkt festlegen“) |
| Backtest | Gebühren Maker/Taker | `BacktestSettings.Fees` | Börsen-Default (Bybit 0.02 % / 0.055 %) | editierbar |
| Backtest | Slippage Markt-/Stop-Orders | `BacktestSettings.SlippageBps` | 2 bps | ≥ 0 |
| Backtest | Funding | `BacktestSettings.Funding` | historisch (wenn ladbar), sonst aus | historisch / konstant / aus |
| Backtest | Kontokapital (nur Cross) | `BacktestSettings.AccountEquity` | = anfängliche Marge | ≥ Marge; Cross-Liquidation rechnet mit diesem Kapital |
| Backtest | Intrabar-Modell | `BacktestSettings.IntrabarModel` | TradingView-Heuristik | TradingView-Heuristik / Pessimistisch |

**Schnelle Einrichtung (Presets).** Die Presets sind Daten (JSON), kein Code. Abgeleitet werden: der Schritt aus der Abdeckung (Formel in Architektur §5.2) und die Aufteilung der Marge. Werden die Werte über die Leiter hinweg gültig, führt der Validator die Liquidationsprüfung aus und bietet bei einem Verstoß den Fix „Hebel auf X reduzieren" an. Er passt nie still etwas an.

| Preset | Basis-Anteil | MO-Anzahl | Abdeckung | Schritt-Mult. | Betrags-Mult. | Aktive MOs | TP |
|---|---|---|---|---|---|---|---|
| Kurzfristig | 40 % | 3 | 3 % | 1.0 | 1.0 | 3 | 0.8 % |
| Mittelfristig | 25 % | 5 | 6 % | 1.2 | 1.3 | 5 | 1.2 % |
| Langfristig | 15 % | 8 | 12 % | 1.3 | 1.5 | 4 | 2.0 % |

**Validierungsregeln.** Fehler blockieren Backtest/Start, Warnungen nicht. Jede Regel hat einen Code, damit UI, Server und Optimierer dieselben Meldungen verwenden.

| Code | Stufe | Regel | Schwere | Fix (One-Click, falls sinnvoll) |
|---|---|---|---|---|
| `V01` | 1 | Pflichtfelder/Bereiche (Schritt > 0, Multiplikatoren ≥ 1, Limit aktiver Orders 1…N usw.) | Fehler | – |
| `V02` | 1 | Jede Order erreicht nach Rundung Mindestmenge/Mindest-Notional der Börse | Fehler | „Anzahl MOs reduzieren" / „Marge erhöhen" |
| `V03` | 1 | Hebel ≤ Symbol-Maximum; > 10; Symbol-Maximum unbekannt („nicht prüfbar") | Fehler / Warnung / Warnung | „Hebel auf Maximum setzen" |
| `V04` | 1 | Geschätzter Liquidationspreis (alle MOs gefüllt) liegt mit Puffer (Default 1 %) hinter der letzten MO | Isolated: Fehler; Cross: Warnung | „Hebel auf X reduzieren" |
| `V05` | 1 | SL liegt vor dem Liquidationspreis (Fehler); SL liegt hinter der letzten MO (Warnung: MOs hinter dem SL füllen nie) | Fehler / Warnung | – |
| `V06` | 1 | Min. Preis < Max. Preis; aktueller Preis innerhalb (sonst startet der Bot nicht) | Fehler / Warnung | – |
| `V07` | 1 | TP-% deckt die geschätzten Round-Trip-Gebühren | Warnung | „TP auf Mindestwert" |
| `V08` | 1 | Betrags-Multiplikator > 2.0 (Martingale-Risiko) | Warnung | – |
| `V09` | 2 | Höchstens **ein aktiver Bot je Account + Symbol** („Es ist nicht möglich, mehrere Bots für dasselbe Trading-Paar zu starten.") | Fehler | – |
| `V10` | 2 | **Account-Exklusivität:** Der Account wird von keiner Copy-Gruppe (weder Master noch Child) und keinem Signal-Link verwendet. Umgekehrt lehnen Copytrading und Signal-Trading Accounts mit aktivem Bot ab. Auf dem Symbol gibt es keine fremde offene Position und keine fremde Order. Grund: EquityGuard, SignalGuard und die Reconciliation-Dienste arbeiten auf ganzen Positionen bzw. dem ganzen Account und würden Bot-Positionen sonst schließen oder „korrigieren". | Fehler | – |
| `V11` | 2 | Verfügbares Futures-Guthaben ≥ anfängliche Marge | Fehler | „Marge auf verfügbares Guthaben setzen" |
| `V12` | 2 | Symbol ist im One-Way-Modus oder lässt sich beim Start darauf umstellen (Bybit stellt den Positionsmodus je Symbol ein; umstellen geht nur ohne Position und ohne Orders). Der Margin-Modus der Konfiguration entspricht dem des Kontos (auf Bybit-UTA gilt er kontoweit und wird vom Bot **nicht** umgestellt). | Fehler | – |

---

## 4. User Stories — Ausbaustufe 1 (CoinMonsterMaui.Net, lokal)

### DCA-1 — Strategie-Kern: Konfiguration, Order-Plan, Validierung
**Als** Entwickler **möchte ich** eine UI-freie, deterministische Bibliothek mit Konfigurationsmodell, Order-Leiter-Berechnung, Liquidationsschätzung, Presets und Validierung, **damit** UI, Backtest, Server und später der Optimierer exakt dieselbe Rechenlogik verwenden.

Akzeptanzkriterien:
1. Neue Bibliothek `CryptoManager.Net.Bots` (net10.0) **ohne** Abhängigkeit zu Blazor, Charts, CryptoClients.Net oder EF. Neues Testprojekt `CryptoManager.Net.Bots.Tests` (NUnit).
2. `DcaBotConfig` ist ein unveränderlicher, versionierter Record (`SchemaVersion`), JSON-serialisierbar, mit stabilem `ConfigHash` (kanonisches JSON → SHA-256).
3. `DcaPlanner.Plan(config, referencePrice, SymbolTradingRules)` liefert die vollständige Leiter: Preis, Marge, Menge (gerundet), Notional je Order, kumulierter Durchschnittspreis nach jeder Stufe, TP-/SL-Preis je Stufe, max. gewichteter Durchschnitt, Liquidationspreis je Stufe, benötigte Gesamtmarge. Alle Formeln exakt nach Architektur §5.
4. `DcaConfigValidator` liefert die Regeln `V01`–`V08` als Liste `(Code, Severity, Message, Fix?)`.
5. `DcaPresetFactory` erzeugt die drei Presets aus einer JSON-Ressource und einer anfänglichen Marge.
6. Parameter-Metadaten (`ParameterDescriptor`: Min/Max/Schritt/Einheit/optimierbar) beschreiben jedes numerische Feld. Die UI verwendet sie für Eingabegrenzen, Stufe 3 als Suchraum.
7. Unit-Tests mit von Hand nachgerechneten Beispielen (Long/Short, Multiplikatoren 1.0 und > 1, Rundung auf Tick/Step, Isolated/Cross-Liquidation, alle Validierungsregeln).

### DCA-2 — Perpetual-Marktdaten für Backtests
**Als** Benutzer **möchte ich**, dass Backtests auf echten historischen **Perpetual**-Kerzen (nicht Spot) mit den echten Handelsregeln des Kontrakts laufen, **damit** die Ergebnisse dem Live-Verhalten entsprechen.

Akzeptanzkriterien:
1. 1m-Perpetual-Kerzen (`TradingMode.PerpetualLinear`) für einen beliebigen Zeitraum bis 365 Tage werden direkt von der Börse geladen (öffentliche Endpunkte über CryptoClients.Net, **ohne** Server und ohne API-Key). Das gilt für **jede** Börse, die CryptoClients.Net mit USDT-Perpetuals anbietet, nicht nur für Bybit. Die Seitengröße je Request kommt aus den SharedApis-Optionen der jeweiligen Börse.
2. Gespeichert werden sie dauerhaft in einer eigenen SQLite-Datei `backtest.db`, **ohne** Retention-Pruning (der Chart-Cache `candles.db` hält 1m nur 2 Tage und ist dafür ungeeignet). Fehlende Lücken werden nachgeladen, vorhandene Daten nie doppelt.
3. Handelsregeln je Symbol werden geladen und gecacht: Tick-Size, Mengen-Schritt, Mindestmenge, Mindest-Notional, Max-Hebel, Maintenance-Margin-Rate. Was eine Börse nicht liefert, wird durch sichtbare Annahmen ersetzt:
   - MMR → Default 1.0 %
   - Gebühren → generisch Maker 0.02 % / Taker 0.06 %
   - Max-Hebel unbekannt → `V03` wird zur Warnung „nicht prüfbar"
4. Historische Funding-Raten werden geladen, falls die Börse sie liefert, sonst wird das als Hinweis im Ergebnis vermerkt.
5. Fortschrittsanzeige („Lade Kursdaten … 12/44"), abbrechbar; ein abgebrochener Download hinterlässt nur vollständige Seiten.
6. Datenlücken (Börsenausfall, Listing nach Startdatum) werden erkannt und im Backtest-Ergebnis ausgewiesen. Das Listing-Datum begrenzt den wählbaren Zeitraum. Reicht die 1m-Historie einer Börse weniger weit zurück als gewählt, erscheint „Daten erst ab X verfügbar".

### DCA-3 — Zyklus-Engine (gemeinsamer Zustandsautomat)
**Als** System **möchte ich** einen deterministischen, ereignisgetriebenen Zustandsautomaten, der aus Marktereignissen und Order-Rückmeldungen Order-Kommandos ableitet, **damit** Backtest und Live-Bot dieselbe Entscheidungslogik ausführen.

Akzeptanzkriterien:
1. `DcaEngine.Handle(DcaBotState, BotEvent) → (DcaBotState, IReadOnlyList<BotCommand>)`: rein, keine Uhr, kein I/O, keine Zufallszahlen. Die Zeit kommt immer aus dem Ereignis.
2. Unterstützt den vollständigen Zyklus: Gates → Basisorder → MOs mit Limit aktiver Orders → TP-Nachführung nach jeder Füllung → TP/Trailing-TP/SL/Trailing-SL → Abschluss → Cooldown → neuer Zyklus; dazu Gesamtgewinn-Ziel, Max-Verlust, Min/Max-Preis, Reinvest und Stop-Anforderungen (Position schließen / Position behalten).
3. Gates sind austauschbar (`IEntryGate`). Stufe 1 liefert `PumpDumpGate` und `PriceRangeGate`. Jede Gate-Entscheidung wird mit Begründung als Journal-Kommando ausgegeben.
4. Konfigurationsänderungen während des Laufs werden nach Feldklasse angewendet: Risikofelder (TP/SL/Ziele) sofort, Leiter-Felder erst ab dem nächsten Zyklus (Vorbereitung für Stufe 3: Konfigurationswechsel je Marktphase).
5. Teilfüllungen werden korrekt verbucht (live relevant; im Backtest füllen Orders vollständig).
6. Deterministische Order-Referenzen `{BotId}-{Zyklus}-{Rolle}{Index}-{Revision}`, aus denen Stufe 2 die ClientOrderIds bildet.
7. Der Zustand ist vollständig serialisierbar (Snapshot), damit Stufe 2 nach einem Neustart fortsetzen kann.
8. Umfangreiche Szenario-Tests (Tabelle in Architektur §6.4).

### DCA-4 — Backtest-Simulator & Kennzahlen
**Als** Benutzer **möchte ich** eine Konfiguration über einen gewählten Zeitraum backtesten und aussagekräftige Kennzahlen sehen, **damit** ich vor dem Live-Einsatz einschätzen kann, wie profitabel und wie riskant sie ist.

Akzeptanzkriterien:
1. `BacktestRunner` treibt die Engine aus DCA-3 mit 1m-Kerzen. Ein `SimulatedVenue` füllt Orders anhand eines dokumentierten Intrabar-Pfads (O→H→L→C bzw. O→L→H→C, TradingView-Heuristik; optional pessimistisch). Limit-Orders füllen zum Limit (Maker), auch bei Kurssprüngen; Markt-/Stop-Orders zum Pfadpreis ± Slippage (Taker), Stops bei einem Kurssprung zum ersten Preis danach; Liquidation zum Bankrottpreis.
2. Gebühren, Funding (historisch/konstant/aus) und Liquidation (Formel Architektur §5.5, Isolated mit Bot-Marge, Cross mit Kontokapital) werden simuliert.
3. Ergebnis `BacktestResult`: Netto-Gewinn (USDT/% der Marge), annualisiert, Anzahl Zyklen, Gewinnquote, Ø/max. Zyklusdauer, max. Drawdown (inkl. unrealisiert), max. erreichte MO-Tiefe plus Histogramm, Zeit im Markt, max. gebundene Marge, min. Abstand zur Liquidation, Gebühren, Funding, Profit-Faktor, Beendigungsgrund, offene Position am Ende, Anzahl mehrdeutiger Kerzen (TP und SL in derselben Kerze), Datenlücken.
4. Equity-Kurve (realisiert + unrealisiert, für die Anzeige verdichtet), Zyklusliste und Füllungsliste.
5. Performance: 30 Tage 1m (≈ 43 200 Kerzen) < 0.5 s, 365 Tage < 5 s auf dem Desktop; läuft im Hintergrund-Thread, ist abbrechbar und meldet Fortschritt.
6. Reproduzierbar: gleiche Eingaben (Config-Hash, Daten-Fingerprint, Annahmen, Engine-Version) → bitidentisches Ergebnis.
7. „Durchführbar"-Anzeige wie bei Bitsgap: Daten für den Zeitraum vollständig vorhanden **und** keine Validierungsfehler.

Nachtrag (nach der Abnahme von Stufe 1): Jedes Ergebnis vergleicht den Bot mit „alles zum Start kaufen bzw. verkaufen und halten“ – eine Order über die gesamte anfängliche Marge mit Hebel und Margin-Modus des Bots: Netto-Gewinn, maximaler Drawdown, Liquidation ja/nein, Equity-Kurve daneben.

Nachtrag D1/D2 (26.10.2026, ARCHITEKTUR §12.1a): Backtests rechnen immer mit 1m-Kerzen und Funding aus dem Binance-Archiv (Zip-Dateien, bis 5 Jahre), Handelsregeln und Gebühren kommen von der gewählten Börse. Ergebnis und Vergleich nennen beides („Kurse: Binance BTCUSDT (Archiv) · Regeln/Gebühren: Bybit“). Ohne Binance-Gegenstück mit gleicher Preis-Einheit ist kein Backtest möglich; die Fußzeile sagt warum.

Nachtrag D3 (26.10.2026): Die Liquidation wird am Mark-Preis geprüft (Binance-Mark-Kerzen aus dem Archiv), wie die Börsen liquidieren – ein Docht nur im Last-Preis liquidiert nicht. Offene Positionen werden dann zum Mark-Preis bewertet, Funding zum Mark-Preis abgerechnet. Ergebnis und Vergleich nennen „Liquidation am Mark-Preis“.

### DCA-5 — Bot-Konfigurationspanel (Bitsgap-Stil)
**Als** Benutzer **möchte ich** einen DCA-Futures-Bot in einem Seitenpanel neben dem Chart so konfigurieren wie bei Bitsgap, **damit** ich schnell und ohne Rechenfehler eine plausible Konfiguration erhalte.

Akzeptanzkriterien:
1. Neue Seite `/bots` („DCA-Bots") in der Navigation. Sie zeigt den Chart (Perpetual-Kerzen) links, das Panel „DCA-Futures Bot erstellen" rechts und die Bot-Liste darunter (Screenshot `bitsgap-01`). Die Watchlist lässt sich auf dieser Seite einklappen. Auf schmalen Bildschirmen wird das Panel als Vollbild-Ansicht umgeschaltet.
2. Panel-Aufbau wie in den Screenshots `bitsgap-02` bis `bitsgap-05`: Fehler-/Warnbox oben; Exchange und Währungspaar (**in beide Richtungen** mit dem Chart gekoppelt: Auswahl im Panel schaltet den Chart um, Auswahl in Chart/Watchlist aktualisiert das Panel); Long/Short; anfängliche Marge mit Slider (% des verfügbaren Guthabens; ohne verbundenes Konto: frei eingebbar); Schnelle Einrichtung; Hebel; Margin-Modus; „Manuelle Anpassung" mit den drei aufklappbaren Bereichen Bot-Einstellungen, Position-TP & -SL und Risikomanagement; „Verfügbar für die Bot-Nutzung"; fixe Fußzeile mit Zeitraum + Kalender + „Backtest" + „Speichern".
3. Jede Eingabe berechnet die Leiter und die Validierung sofort neu (Debounce ≤ 150 ms). Die GuV-Schätzung beim TP wird live angezeigt. Fixes sind per Klick anwendbar.
4. Keine Rechenlogik in Razor-Komponenten: Das Panel arbeitet nur über `DcaPlanner`/`DcaConfigValidator`/`DcaPresetFactory` und einen testbaren Editor-Zustand.
5. Info-Icons (ⓘ) erklären jedes Feld in einem Satz (Texte aus §3).
6. Darstellung im bestehenden dunklen MudBlazor-Theme (`AppTheme.Dark`), Formatierung de-CH.

### DCA-6 — Chart-Vorschau & Backtest-Visualisierung
**Als** Benutzer **möchte ich** die geplante Order-Leiter und die Backtest-Trades im Chart sehen, **damit** ich Abstände, TP/SL und das Verhalten des Bots visuell beurteilen kann.

Akzeptanzkriterien:
1. Live-Vorschau beim Konfigurieren: Linien für Basisorder (Referenzpreis), jede MO (mit Label „MO n · Menge"), TP, SL und geschätzte Liquidation (alle MOs gefüllt). Sie wird beim Ändern jedes Feldes aktualisiert.
2. Nach einem Backtest: Marker je Füllung (Basis, MO n, TP, SL, Liquidation) an der echten Kerze; je Zyklus zeitlich begrenzte Segmente für Durchschnittspreis und TP (keine Linien über die ganze Breite). Ein Klick in der Zyklusliste springt zum Zyklus.
3. Equity-Kurve und Drawdown als eigener Ergebnis-Tab bzw. Dialog.
4. Die Chart-Erweiterung geschieht über eine neue, host-unabhängige Overlay-Schnittstelle in `CryptoManager.Net.Charts` (Architektur §7.3). Die bestehende Chart-Funktionalität und `CryptoManager.Net.UI` bleiben unverändert lauffähig.

### DCA-7 — Konfigurationen & Backtest-Läufe verwalten und vergleichen
**Als** Benutzer **möchte ich** Konfigurationen benennen, speichern, duplizieren und ihre Backtest-Läufe nebeneinander vergleichen, **damit** ich systematisch die beste Variante finde und sie später live starte.

Akzeptanzkriterien:
1. Lokale Speicherung in `bots.db` (SQLite, mit Schema-Version): Konfigurationen (Name, Symbol, Richtung, Config-JSON, Hash, Notiz, erstellt/geändert) und Backtest-Läufe (Konfig-Snapshot, Zeitraum, Annahmen, Engine-Version, Daten-Fingerprint, Kennzahlen, komprimierte Details).
2. Bot-Liste unter dem Chart mit den Tabs „Konfigurationen" und „Backtests" (Stufe 2 ergänzt „Laufende Bots" und „Verlauf"). Spalten im Stil von Bitsgap: Bot (Symbol, Hebel, Margin-Modus, Richtung), Netto-Gewinn %, Max. Drawdown, Zyklen, Ø Zyklusdauer, MO-Tiefe, Status (durchführbar/Fehler).
3. Laden, Umbenennen, Duplizieren, Löschen; ein Backtest-Lauf kann seine Konfiguration wieder ins Panel laden.
4. Vergleichsansicht für 2–5 Läufe: Kennzahlen-Tabelle plus überlagerte Equity-Kurven. Sortierung über einen einfachen Default-Score (`IBacktestScorer`, Architektur §9).
5. Export/Import einer Konfiguration als JSON (Grundlage für Stufe 2: „auf Server übertragen").

---

## 5. User Stories — Ausbaustufe 2 (Live auf dem CryptoManager.Net Server)

### DCA-8 — Bot-Datenmodell & API auf dem Server
**Als** Benutzer **möchte ich** eine lokal getestete Konfiguration auf meinem Server-Konto als Bot für einen meiner API-Keys anlegen, **damit** sie dort dauerhaft laufen kann.

Akzeptanzkriterien:
1. Entities `DcaBot`, `DcaBotCycle`, `DcaBotOrder`, `DcaBotJournalEntry`, `DcaBotStateSnapshot` (Architektur §8.2) plus Migration.
2. `DcaBotsController` (JWT, UserId-gescoped, Konventionen wie `CopyController`): CRUD, Start, Stop (`ClosePosition` | `KeepPosition`), Pause/Resume (keine neuen Zyklen), Konfiguration ändern (nur nach Feldklasse erlaubte Felder), Zyklen/Orders/Journal paged, Kennzahlen.
3. Der Server validiert **mit demselben** `DcaConfigValidator` plus `V09`–`V12`. Die Client-Validierung ist nur Komfort.
4. Die Konfiguration wird als `ConfigJson` + `SchemaVersion` + `ConfigHash` gespeichert, jede Änderung als neue Zeile in der Konfigurationshistorie (Grundlage für DCA-12 und Stufe 3). Eine neuere Schema-Version vom Client, die der Server nicht kennt, wird abgelehnt (409).
5. `V09` wird zusätzlich in der Datenbank erzwungen: gefilterter Unique-Index auf (API-Key, Symbol) für aktive Bots.
6. Neue `ApiErrors`-Codes schließen an den letzten belegten Code an (heute -10073, also ab -10074).
7. DTO-Mirroring-Konvention: Server-DTOs und ihre Spiegel in CoinMonsterMaui.Net werden immer gemeinsam angelegt.

### DCA-9 — Server-Bot-Runtime
**Als** Benutzer **möchte ich**, dass mein Bot auf dem Server rund um die Uhr exakt nach der Konfiguration handelt, **damit** er unabhängig von der App läuft.

Akzeptanzkriterien:
1. `DcaBotEngineService` (Konvention `IBackgroundService`) hält je aktivem Bot einen `DcaBotRunner`. Dieser führt die **unveränderte** Engine aus DCA-3 aus und setzt ihre Kommandos über eine schmale Exchange-Schnittstelle um. Basis ist der bestehende `IChildTradingClient`-Seam, gezielt erweitert (reduce-only Limit, Margin-Modus, Max-Hebel/MMR) und Fake-testbar.
2. Alle Ereignisse eines Bots laufen seriell über eine Mailbox, auch API-Aktionen wie Stop, Pause und Konfigurationsänderung. Es gibt keinen zweiten Ausführungspfad am Runner vorbei.
3. Outbox-Prinzip: Engine-Zustand, beabsichtigte Orders und Journal werden in **einer** DB-Transaktion gespeichert, **bevor** die Börse aufgerufen wird.
4. ClientOrderIds nach dem Schema `DCA-{botId:x8}-{zyklus:x}-{rolle}{index}r{rev}` (≤ 36 Zeichen). Vor jedem Platzieren wird geprüft, ob die Order schon existiert (Neustart-Idempotenz). `MasterOrderClassifier` ignoriert `DCA-`-Orders (Absicherung zusätzlich zur Account-Exklusivität `V10`).
5. Füllungen (inkl. Teilfüllungen) werden über den bestehenden User-Futures-Data-Tracker erkannt (WebSocket + 30-s-Backup-Poll, Muster `SdkMasterEventSource`). Preise kommen per Batch-Abfrage alle 2 s, Kerzenschlüsse aus 1m-Klines. Das reine Kurzzeit-Polling von `SignalTradeExecutor` (5 × 500 ms) ist für ruhende Limit-Orders ungeeignet und wird **nicht** übernommen.
6. Der SL liegt immer **nativ an der Börse** (Positions-Stop) und schützt deshalb auch bei Server-Ausfall. Ein TP mit Limit wird als reduce-only Limit-Order gelegt, ein TP mit Markt als Positions-TP. Trailing-TP/-SL führt die Engine, der native SL bleibt als Netz.
7. Neustart: Der Snapshot wird geladen und mit der Börse abgeglichen (offene `DCA-`-Orders, Position, Füllungen seit dem Snapshot). Abweichungen werden als Ereignisse in die Engine gespeist. Ist der Abgleich nicht eindeutig, geht der Bot auf `RequiresManualSync` statt zu raten.
8. Beim Start werden One-Way-Modus und Hebel für das Symbol gesetzt und geprüft, der Margin-Modus nur geprüft (`V12`). Bybit stellt den Positionsmodus je Symbol ein; die bekannte SDK-Schwäche bei `GetPositionMode` ist zu beachten. Bei One-Way wird `positionSide = null` übergeben, nie Long/Short.
9. **Paper-Modus:** Ein Bot kann statt gegen die Börse gegen den `SimulatedVenue` aus DCA-4 mit Live-Kursen laufen (Forward-Test ohne Risiko, gleiche Tabellen, Kennzeichen `IsPaper`).
10. Reihenfolge der Inbetriebnahme: Paper → Testnet/Demo → Live. Live erfordert eine explizite Bestätigung im UI („Echtgeld").
11. Heartbeat und Staleness-Überwachung über die bestehende Reliability-Infrastruktur (`ServiceHeartbeatNames`, `ReliabilityMonitoringOptions`).

### DCA-10 — Sicherheitsnetz, Limits & Benachrichtigungen
**Als** Benutzer **möchte ich** Schutzmechanismen und Benachrichtigungen, **damit** ein Fehler oder ein Extremmarkt mein Konto nicht unbemerkt schädigt.

Akzeptanzkriterien:
1. `DcaBotReconciliationService` (periodisch, Muster `PositionReconciliationService`) vergleicht den Engine-Zustand mit der Börse (Position, offene Orders, SL vorhanden). Er korrigiert **nie automatisch** durch Orders, sondern setzt `RequiresManualSync` und schreibt ins Journal.
2. Notbremsen: max. Orders je Bot und Stunde (Default 60), max. Zyklen je Tag (Default 100). Eine Überschreitung pausiert den Bot und schreibt einen Alarm ins Journal.
3. Kill-Switch „Alle Bots stoppen" (je Account und global) mit Wahl „Positionen schließen / behalten".
4. Benachrichtigungen per Telegram/E-Mail:
   - „Zyklus geschlossen" über die neuen Flags `NotifyBotCycleEmail`/`NotifyBotCycleTelegram` (Default aus, sonst viel Rauschen bei vielen Zyklen).
   - „SL ausgelöst", „Bot gestoppt (Grund)" und „Fehler/`RequiresManualSync`" über die bestehenden Alert-Flags.
5. Journal-Warnungen und -Fehler werden über das bestehende Telegram-Decorator-Muster gespiegelt.
6. Manuelle Eingriffe im Futures-Dashboard (Position schließen, TP/SL setzen, Trailing-TP) auf einem Bot-Symbol werden mit einem Hinweis „Position gehört Bot X" abgelehnt. Mit expliziter Bestätigung sind sie erlaubt; der Bot geht dann auf `RequiresManualSync`. `FuturesTrailingTpService` lässt Bot-Symbole aus.

### DCA-11 — Bot-Steuerung & Monitoring in CoinMonsterMaui.Net
**Als** Benutzer **möchte ich** meine Server-Bots in der App sehen und steuern, **damit** ich wie bei Bitsgap alles an einem Ort habe.

Akzeptanzkriterien:
1. Die Bot-Liste erhält die Tabs „Laufende Bots" und „Verlauf" mit den Bitsgap-Spalten Bot, Strategie, Aktueller Wert (+ Risiko-Anzeige = Abstand zur Liquidation), Gesamt-GuV (realisiert + unrealisiert), Bot-Profit (realisiert), Tägl. Mittel, Status (Active/Paused/Stopped/Error, TP/SL aktiv). Darüber stehen die Summen (Summe aktueller Wert, Summe Gesamt-GuV, Gesamter Bot-Profit).
2. „Fortfahren" im Panel öffnet die Zusammenfassung: API-Key-Auswahl (nur Futures-fähige Keys des Server-Kontos, Live/Demo gekennzeichnet), Prüfung `V09`–`V12` gegen den Server, Echtgeld-Bestätigung, Start.
3. Aktionen je Bot: Bearbeiten (nur erlaubte Felder), Pausieren/Fortsetzen, Stoppen (Position schließen / behalten), Neu starten aus dem Verlauf, Journal und Zyklen ansehen.
4. Ist ein laufender Bot ausgewählt, zeigt der Chart seine aktuelle Leiter (gefüllte/offene MOs, Durchschnittspreis, TP, SL, Liquidation) über dieselbe Overlay-Schnittstelle wie DCA-6 (vgl. `bitsgap-01`: „DCA"-Linie und „Take Profit"-Linie).
5. Aktualisierung per Polling (Default 10 s, nur bei sichtbarer Liste). Ein WebSocket-Push ist eine optionale Erweiterung über den bestehenden `/ws`-Mechanismus.
6. Nur im ServerAccount-Modus verfügbar. Im Standalone-Modus erscheint ein Hinweis mit Link zur Kontoseite.

### DCA-12 — Live-vs-Backtest-Abgleich
**Als** Benutzer **möchte ich** für einen laufenden oder beendeten Bot sehen, was der Backtest im selben Zeitraum vorhergesagt hätte, **damit** ich den Backtests vertrauen kann und Abweichungen (Slippage, Teilfüllungen, Ausfälle) erkenne.

Akzeptanzkriterien:
1. Aus der Bot-Detailansicht wird ein Backtest mit der tatsächlich verwendeten Konfigurationshistorie über die Laufzeit des Bots gestartet (lokal in der App).
2. Gegenüberstellung je Zyklus: Start/Ende, Füllpreise, Anzahl MOs, PnL live vs. simuliert; Abweichungen werden markiert.
3. Kennzahl „Backtest-Treue" (z. B. Korrelation der Zyklus-PnL, Abweichung Gesamt-PnL in %) wird gespeichert. In Stufe 3 dient sie als Qualitätsmaß für Optimierungsergebnisse.

---

## 6. Ausblick — Ausbaustufe 3 (nur Architektur-Vorsorge, keine Prompts)

### DCA-13 — Automatische Parameter-Optimierung
**Als** Benutzer **möchte ich**, dass das System viele Konfigurationsvarianten automatisch backtestet und nach Gewinn **und** Risiko bewertet, **damit** ich robuste statt zufällig gute Einstellungen finde.

**Stand 27.10.2026 – teilweise umgesetzt** ([PLAN_Bot-Optimierer.md](PLAN_Bot-Optimierer.md), Prompts O1–O3):
- **AK 1:** Suchraum aus dem Katalog; Latin Hypercube, Successive Halving und evolutionär.
- **AK 2:** Ziele „Ausgewogen“, „max. Gewinn“, „min. Drawdown“, harte Grenzen und Strafen.
- **AK 3 teilweise:** Mindestzahl Zyklen. Walk-Forward, versetzte Starts und Stabilität folgen mit O4.
- **AK 4:** Jede Auswertung steht in `bots.db` (Schema 2). Gespeicherte bzw. verglichene Kandidaten werden normale
  Backtest-Läufe. Dedupliziert wird über den `BacktestRunKey`.
- **AK 5:** Presets je Symbol nicht in diesem Umfang.
- **App:** Dialog „Optimieren“, Reiter „Optimierung“, Export JSONL/CSV für eine KI-Auswertung.

Ziel-Akzeptanzkriterien (vorläufig):
1. Suchraum aus den `ParameterDescriptor`s (DCA-1); Suchverfahren Grid, Random und später evolutionär/Bayes.
2. Bewertung über austauschbare `IBacktestScorer` mit mehreren Zielen (Netto-Gewinn, Drawdown, Liquidationsabstand, Kapitaleffizienz, Zyklusdauer).
3. Robustheit: Walk-Forward (In-Sample/Out-of-Sample), mehrere Startzeitpunkte je Konfiguration, Mindestanzahl Zyklen, Strafterm für Parameter-Instabilität.
4. Ergebnisse als normale Backtest-Läufe in `bots.db`, Deduplizierung über Config-Hash + Daten-Fingerprint + Engine-Version.
5. Optimierte Presets je Symbol/Marktphase ersetzen die statischen Preset-Daten.

### DCA-14 — Marktphasen & Volumen-Strategie als Filter
**Als** Benutzer **möchte ich**, dass Zyklusstarts und Nachkäufe die Marktphase und meine Volumen-Strategie berücksichtigen, **damit** der Bot nicht gegen den Markt nachkauft.

**Stand 27.10.2026 – erster Teil umgesetzt** (Prompts I1/I2, ARCHITEKTUR §9.4/§9.5):
- **Zyklusstart:** Er kann an Indikator-Bedingungen hängen, selbst gerechnet, ohne Look-ahead, Backtest = Live: Schwelle
  (z. B. RSI(14)@1h < 35), Kurs vs. EMA/DEMA/VWAP, Kreuzung.
- **Panel und Ergebnis:** Panel-Bereich „Einstiegsbedingungen“, im Ergebnis „Start gesperrt durch …“.
- **Server:** Dort gesperrt bis P11 (Host-Fähigkeit).
- **Offen:** bedingte Nachkäufe (I3), Marktphasen und Volumen-Strategie (AK 1–4 unten), Optimierer-Parameter (I4).

Ziel-Akzeptanzkriterien (vorläufig):
1. `IMarketContextProvider` liefert je Zeitpunkt einen `MarketContext` (Phase, Trend-/Volatilitäts-Regime, VWAP-Lage, Geldfluss/CVD, Wellenanker-Signale, Liquidation Levels). Ausschließlich Werte, die zum Kerzenschluss **bekannt** waren (kein Look-ahead, Repaint-Prüfung).
2. Neue Gates (`MarketPhaseGate`, `VolumeStrategyGate`) über dieselbe `IEntryGate`-Schnittstelle wie in Stufe 1; Start-Bedingung „Nach Signal" nutzt sie.
3. Regime-Policy: je Marktphase eine Konfigurations-Variante oder „keine neuen Zyklen"; der Wechsel greift an Zyklusgrenzen (Engine-Fähigkeit aus DCA-3).
4. **Voraussetzung:** Eine schriftliche Spezifikation der Volumen-Strategie liegt vor. Im Repo existiert heute nur das Wellenanker-Handbuch (`doc/ebooks/Wellenanker - Trademania.pdf`) und die TradingView-Anbindung.

**Nachtrag 28.10.2026:** Die Spezifikation der Volumen-Strategie liegt vor (ARCHITEKTUR §9.8: TP/SL an VWAP- und
POC-Levels, Einstand bei RR 1:1). Umgesetzt wird sie als dynamischer Bot in DCA-20 bis DCA-24 (Abschnitt 7).

### DCA-15 — KI-Analyst
**Als** Benutzer **möchte ich** eine KI, die Marktphasen einordnet, Optimierungsergebnisse erklärt und Konfigurationen vorschlägt, **damit** meine Bots effizienter werden, ohne dass ich jedes Detail selbst analysieren muss.

Ziel-Akzeptanzkriterien (vorläufig):
1. Die KI ist **Berater, nie Ausführer**: Sie platziert keine Orders und erhöht nie Risikolimits. Ihre Ausgaben sind schema-validiertes JSON.
2. Jede KI-Einschätzung wird als Zeitreihe gespeichert (Eingabe-Features, Modell, Prompt-Version, Ergebnis). Backtests können diese Einschätzungen deterministisch nachspielen.
3. Automatisch wirken nur risikomindernde Empfehlungen (z. B. „keine neuen Zyklen"). Alles andere braucht eine Freigabe in der App oder per Telegram (Muster der Copytrading-Freigabe).
4. Fällt die KI aus, gilt „keine Änderung" (deterministischer Fallback).

## 7. User Stories — Dynamischer DCA-Bot (Stufe 3, Teil 2)

> Stand: 2026-11-01 · Status: DCA-16 bis DCA-18 umgesetzt (Y1–Y3), DCA-19 bis DCA-24 geplant. Konzepte: ARCHITEKTUR §9.7 (Impuls-Trailing,
> Wiedereinstieg) und §9.8 (Levels, Einstand). Prompts: `CLAUDE_CODE_PROMPTS_Dynamischer-DCA-Bot.md` (Y0–Y9).

**Statisch und dynamisch.** „Statisch“ ist der DCA-Bot, wie er heute umgesetzt ist: TP und SL in festen Prozent,
neuer Zyklus nach der Wartezeit. „Dynamisch“ heißt, dass einer oder mehrere **Dynamik-Bausteine** eingeschaltet sind:

| Baustein | Story | Konzept |
|---|---|---|
| Impuls-Trailing am TP | DCA-17 | §9.7 A/B |
| Wiedereinstieg nach Rücksetzer | DCA-18 | §9.7 C |
| TP am Level (VWAP/POC) mit RR-Startprüfung | DCA-21 | §9.8 B/C |
| SL am Level, Einstand bei RR 1:1 | DCA-22 | §9.8 C/D |
| Leiter bis zum Level | DCA-23 | §9.8 C |
| Einstieg nach Level-Retest | DCA-24 | §9.8 E |

Jeder Baustein lässt sich einzeln ein- und ausschalten. Ein Hauptschalter stellt den ganzen Bot auf „Statisch“, ohne die
Einstellungen der Bausteine zu verlieren. Der Optimierer vergleicht bei den Finalisten jede dynamische Konfiguration mit
ihrem **statischen Zwilling** (DCA-19). So kann der Benutzer entscheiden, ob er einen Bot statisch oder dynamisch
laufen lässt.

### DCA-16 — Dynamik-Bausteine schaltbar, Modus „Statisch“/„Dynamisch“
**Als** Benutzer **möchte ich** jede Optimierung des Bot-Verhaltens einzeln und alle zusammen ein- und ausschalten
können, **damit** ich denselben Bot statisch oder dynamisch backtesten, vergleichen und später laufen lassen kann.

**Status:** umgesetzt 28.10.2026 (Y1 Grundlage, Y2 Panel, Anzeige und Filter). Offen aus AK 6: die Anzeige in der
Rangliste des Optimierers, sie kommt mit DCA-19 (Y4).

Akzeptanzkriterien:
1. Die Bausteine liegen in einem optionalen Block `DcaBotConfig.Dynamics`, mit Hauptschalter `enabled` und je Baustein
   ein eigener Unterblock mit `enabled`. Fehlt der Block (null), verhält sich der Bot wie heute.
   **Schema-Version 2** (entschieden 28.10.2026, es gibt nur Testläufe): Alle Hashes und Lauf-Schlüssel ändern sich
   einmal. v1-Konfigurationen werden beim Lesen auf v2 gehoben. Eine ältere App lehnt v2 ab, statt Bausteine zu
   ignorieren. Ab v2 bleiben Hash und Lauf-Schlüssel ohne aktive Bausteine stabil (Test).
2. Die Prozent-Werte von TP und SL bleiben immer in der Konfiguration. Sie gelten statisch, und dynamisch dienen sie als
   Ersatz, wenn ein Baustein keinen Wert findet.
3. `DcaDynamics` (Bots, rein):
   - `Effective(config)` entfernt ausgeschaltete Bausteine (Hauptschalter aus = alle).
   - `ToStatic(config)` liefert den statischen Zwilling.
   - `IsDynamic(config)` und `ActiveBlocks(config)` geben Auskunft über die aktiven Bausteine.
   - Engine, Backtest, Validator und Optimierer rechnen nur mit der effektiven Konfiguration.
   - Der Lauf-Schlüssel nutzt den Hash der effektiven Konfiguration. Ein ausgeschalteter Baustein ergibt also denselben
     Lauf wie gar keiner, und der Backtest kommt „aus Speicher“.
4. Gespeicherte Konfigurationen behalten ausgeschaltete Bausteine mit ihren Werten, Export und Import ebenso.
5. Panel: Bereich **„Dynamik“** mit dem Hauptschalter (Statisch / Dynamisch) und einer Karte je verfügbarem Baustein
   (Schalter plus Einstellungen). Ist der Hauptschalter aus, sind die Karten ausgegraut, aber erhalten.
6. Sichtbarkeit:
   - Vorschau, Ergebnis, Backtest-Liste, Vergleich und Rangliste zeigen „Statisch“ bzw. „Dynamisch: Impuls-Trailing,
     Wiedereinstieg …“.
   - Die Bot-Liste lässt sich danach filtern.
7. Der Validator prüft nur aktive Bausteine. Die Fehler stehen an der Karte des Bausteins.

### DCA-17 — Impuls-Trailing am Take Profit
**Als** Benutzer **möchte ich**, dass der Bot bei einem impulsiven Anstieg am TP nicht sofort verkauft, sondern dem
Kurs folgt und erst realisiert, wenn der Impuls abflacht, **damit** ich in starken Bewegungen mehr Gewinn mitnehme.

**Status:** umgesetzt 28.10.2026 (Y2, Engine 1.3.0, ARCHITEKTUR §9.7 G). Die Hilfe beschreibt den Baustein in
Abschnitt 3.5 „Dynamik“ statt in Kapitel 9.2 (AK 6). Messungen: ARCHITEKTUR §7.4, Nachtrag Y2.

Akzeptanzkriterien (Regeln ARCHITEKTUR §9.7 A/B):
1. Impuls-Erkennung **Momentum** (Vorgabe): Anstieg ≥ X % in W Minuten, Ende mit Hysterese unter Y %. Alternative ist
   eine Indikator-Bedingung wie in §9.5.
2. Ablauf:
   - Ohne Impuls füllt der Limit-TP wie heute.
   - Mit Impuls in der Annäherungszone wird der Limit-TP aus dem Buch genommen. Endet der Impuls vor dem TP, wird er
     neu platziert.
   - Ab dem TP beginnt der Ritt: Der Bot folgt dem besten Kurs, die MOs werden **storniert**, der Boden-Stop liegt an der
     Börse.
   - Ausstieg bei Rücklauf um `dev`, abflachendem Impuls, Boden-Stop oder maximaler Ritt-Dauer.
3. Boden: **TP minus Puffer**, Puffer einstellbar, Vorgabe 0,3 % (0 % = genau am TP; entschieden 28.10.2026).
4. Backtest-Kennzahlen:
   - Impuls-Ritte.
   - Mehrgewinn gegenüber dem regulären TP (nach den Taker-Mehrkosten).
   - Ausstiege je Auslöser.
5. Szenariotests ARCHITEKTUR §9.7 E 1–5, 7 und 8. Ohne den Baustein sind Ereignisse und Kennzahlen identisch.
6. Hilfe: Kapitel 9.2 wird von „Geplant“ zur echten Beschreibung, mit Screenshot der Karte.

### DCA-18 — Wiedereinstieg nach Rücksetzer
**Als** Benutzer **möchte ich**, dass der Bot nach einer Gewinnmitnahme erst wieder einsteigt, wenn der Kurs
zurückgesetzt hat und dreht, **damit** er nicht am Hoch kauft.

**Status:** umgesetzt 01.11.2026 (Y3, Engine 1.4.0, ARCHITEKTUR §9.7 H). Hilfe: Abschnitt 3.5 „Dynamik“, Kapitel 9
entfällt. Messungen: ARCHITEKTUR §7.4, Nachtrag Y3.

Akzeptanzkriterien (Regeln ARCHITEKTUR §9.7 C):
1. Gilt nur nach einem Schluss mit Gewinn: Rücksetzer ≥ P % unter dem Verkaufspreis, dann Drehung ≥ R % über dem Tief.
   Statt R % ist auch eine Indikator-Bedingung möglich.
2. Zeitlimit: Vorgabe **weiter warten**, wahlweise „nach der Wartezeit normal starten“.
3. Einstiegsbedingungen, Pump/Dump-Schutz und Preisbereich gelten zusätzlich.
4. Journal und Vorschau zeigen den Zustand („wartet auf Rücksetzer 2 %“, „bereit, wartet auf Drehung“).
5. Kennzahlen: Wiedereinstiege, mittlere Wartezeit, Zeitlimit-Starts, verpasste Bewegung (Kurs stieg ohne
   Rücksetzer).
6. Szenariotest §9.7 E 6 (Long und Short), Snapshot im Wartezustand.

### DCA-19 — Optimierer: statisch gegen dynamisch
**Als** Benutzer **möchte ich** in der Optimierung bei den Finalisten sehen, was die Dynamik gegenüber dem statischen
Bot bringt, **damit** ich entscheiden kann, ob ich den Bot statisch oder dynamisch laufen lasse.

Akzeptanzkriterien:
1. Suchraum:
   - Jeder in der Vorlage aktive Baustein bekommt eine Dimension „an/aus“ plus seine Zahlen (wie die Bedingungs-Slots
     in I4). Ausgeschaltete Bausteine werden nicht gesucht.
   - Damit enthält die Suche statische und dynamische Kandidaten.
2. **Statischer Zwilling je Finalist:**
   - Jeder dynamische Finalist wird zusätzlich als `ToStatic` gerechnet, auf denselben Teilen wie seine Prüfungen
     (Walk-Forward-Abschnitte, Prüfabschnitt, versetzte Starts).
   - Neue Stufe `StaticTwin`, außerhalb des Budgets, ohne Nachbarn.
   - Dasselbe gilt für „Ihre Einstellung“, wenn die Vorlage dynamisch ist.
3. Rangliste:
   - Neue Spalten „Statisch“ (Prüfwert und Netto des Zwillings) und „Dynamik-Vorteil“ (Differenz von Prüfwert und
     Netto).
   - Statische Finalisten zeigen „statisch“.
   - Ein Tooltip nennt die aktiven Bausteine.
4. Karte „Statisch gegen Dynamisch“ über der Rangliste:
   - Bester statischer gegen besten dynamischen Kandidaten. Platzierte Finalisten zählen zuerst, sonst der beste Score
     der Suche.
   - Dazu Anzahl, Score, Netto, Drawdown, Zyklen und Prüfwert.
   - Filter der Rangliste: Alle / Statisch / Dynamisch, kombinierbar mit dem MO-Filter.
5. „Vergleichen“ kann einen Finalisten und seinen Zwilling nebeneinander zeigen, beide als volle Backtests über den
   ganzen Zeitraum.
6. Speicherung:
   - `bots.db` Schema 6: Variante und aktive Bausteine je Kandidat, Zwilling je Finalist.
   - Der Export nennt Stufe `StaticTwin` und die Spalten `cand.variant` und `cand.dynamics`.
7. Tests:
   - Zwilling = `ToStatic`, gleiche Teile.
   - Die Suche ist ohne aktive Bausteine unverändert, eine Vorlage ohne Dynamik ergibt dieselbe Suche wie heute.
   - Determinismus mit 1 und 8 Threads.

### DCA-20 — Levels für den Bot: VWAP, POC, Anchored VWAP
**Als** Benutzer **möchte ich**, dass der Bot dieselben Levels kennt, mit denen ich handle, **damit** TP und SL daran
ausgerichtet werden können.

Akzeptanzkriterien (ARCHITEKTUR §9.8 A):
1. VWAP Tag, Woche und Monat gibt es (I1). Neu:
   - **Volumenprofil** in `CryptoManager.Net.Indicators` (Volumen je Kerze gleichmäßig über Low–High verteilt, Stufen
     `max(Tick, Spanne/200)`), POC und wahlweise VAH/VAL.
   - Features `poc(day)` und `poc(week)` (abgeschlossene Vorperiode).
   - `avwap(ath)` und `avwap(swinglow|swinghigh, p)`.
2. Kein Blick in die Zukunft:
   - Der Anchored VWAP vom Swing gilt erst ab der Bestätigungskerze.
   - Der POC einer Periode gilt erst nach ihrem Ende.
   - Getestet: Der Wert zur Zeit T ändert sich nicht, wenn Kerzen nach T fehlen.
3. Der ATH-Anker nutzt 1h-Kerzen aus dem Archiv. Liegt das ATH vor dem Archivbeginn, gilt das höchste Hoch im Archiv
   mit Hinweis.
4. Clustering naher Levels zu Zonen (`clusterPct`).
5. Der Chart zeigt POC-Linien (Tag/Woche) als Indikator. Die Anchored VWAPs des Charts bleiben unverändert, der
   Unterschied zum Bot ist in der Hilfe erklärt.
6. POC Vormonat und POC der letzten Schwankung folgen später (nicht in dieser Story).

### DCA-21 — Take Profit am Level mit RR-Startprüfung
**Als** Benutzer **möchte ich**, dass der TP am nächsten VWAP oder POC liegt statt bei festen Prozent und ein Zyklus
nur bei ausreichendem Chance-Risiko-Verhältnis startet, **damit** der Bot wie mein Trading arbeitet.

Akzeptanzkriterien (ARCHITEKTUR §9.8 B/C):
1. TP:
   - Das nächste Level über `A` im Bereich `minTp`–`maxTp`, mit RR ≥ `rrMin`, knapp davor (`bufferPct`).
   - Neu bestimmt bei jedem 1m-Schluss und nach jeder MO-Füllung, gedrosselt versetzt, kein Hinterherjagen beim
     Tages-VWAP-Sprung.
2. `rrMin` ist einstellbar (Vorgabe 2). Ohne passendes Level startet **kein Zyklus** (Vorgabe, entschieden
   28.10.2026). Wahlweise gilt Prozent-TP als Ersatz.
3. Startprüfung mit der Basisorder allein (ungünstigster Fall), als Gate „RR zu klein“ im Journal und in
   „Start gesperrt durch“.
4. Welche Level-Familien zählen, wählt der Benutzer (Häkchen).
5. Mit Impuls-Trailing (DCA-17) ist der Boden am Level-TP das Level.
6. Vorschau: Kandidaten-Levels als dünne Linien, der gewählte TP beschriftet („TP · Wochen-VWAP · RR 2,3“).
7. Kennzahlen: TP-Level je Zyklus, RR beim Start, Trefferquote je Level-Familie.

### DCA-22 — Stop Loss am Level und Einstand bei RR 1:1
**Als** Benutzer **möchte ich**, dass der SL knapp unter einem VWAP oder POC liegt und bei RR 1:1 so nachgezogen wird,
dass die Position nicht mehr in den Verlust gehen kann, **damit** Verluste begrenzt und Gewinne gesichert sind.

Akzeptanzkriterien (ARCHITEKTUR §9.8 C/D):
1. SL:
   - Das nächste Level hinter der Leiter, minus `bufferPct`.
   - Abstand zu `A_max` ≤ `maxPct`, vor der Liquidation (V05).
   - Rückt nur in Gewinnrichtung.
2. Einstand bei RR 1:1 (`triggerRr` einstellbar):
   - Liegt ein brauchbares Level zwischen Einstieg und Kurs, kommt der SL knapp unter das höchste davon (über dem
     Einstand, mindestens `minGap` unter dem Kurs).
   - Sonst gilt Einstand plus Gebühren plus kleiner Puffer.
   - Die MOs werden storniert, der native Stop wird nachgezogen.
3. Die Regel gilt **fortlaufend**: Der SL rückt unter jedes weitere brauchbare Level nach, nie zurück. Vorgaben sind
   `minGap` 0,3 % und Einstands-Puffer 0,1 % (entschieden 28.10.2026).
4. Das Impuls-Trailing am TP bleibt bestehen.
5. Kennzahlen: Einstand ausgelöst, Ausstiege auf Einstand, gesicherter Mindestgewinn.
6. Szenariotests §9.8 G 5–8.

### DCA-23 — Leiter bis zum Level (Option)
**Als** Benutzer **möchte ich** wählen können, dass die Nachkauf-Orders nur bis zur Unterstützung reichen und der SL
darunter liegt, **damit** der Bot nicht unter einer Unterstützung nachkauft.

Akzeptanzkriterien:
1. Option `ladder: Fixed | ToLevel`, Vorgabe „Fixed“ (wie heute).
2. Bei `ToLevel`:
   - Abdeckung je Zyklus = Abstand zum SL-Level minus Puffer.
   - Schritt nach §5.2, Validierung V02/V04 beim Zyklusstart.
   - Passt die Leiter nicht, startet kein Zyklus (Journal).
3. Vorschau und Ergebnis zeigen die Leiter des jeweiligen Zyklus.

### DCA-24 — Einstieg nach Level-Retest
**Als** Benutzer **möchte ich**, dass ein Zyklus nach einem (impulsiven) Durchbruch durch ein Level erst beim Retest
von oben startet, **damit** der Bot wie ich einsteigt.

Akzeptanzkriterien (ARCHITEKTUR §9.8 E):
1. Neue Gate-Art `LevelRetest`:
   - Durchbruch durch das Level innerhalb von N Kerzen, optional impulsiv (Momentum wie DCA-17).
   - Danach berührt ein Tief das Level mit Toleranz `z`, und die Kerze schließt über dem Level.
2. Kombinierbar mit den Einstiegsbedingungen (UND) und der RR-Startprüfung (DCA-21). Short gespiegelt.
3. Panel-Karte in „Einstiegsbedingungen“, Optimierer-Zahlen (N, z, Momentum) wie I4.
