# Claude Code Prompts: Binance-Datenbasis, Bot-Optimierer, eigene Indikatoren

Stand 26.10.2026 (nach D0). Ergänzt `CLAUDE_CODE_PROMPTS_DCA-Futures-Bot.md` (P0–P15). Grundlage sind die
Entscheidungen vom 25. und 26.10.2026: Backtests und Optimierer rechnen **immer** mit Binance-Kerzen aus den
Zip-Dateien, Regeln und Gebühren kommen von der gewählten Börse, Indikatoren werden nur selbst berechnet
(`RECHERCHE_Historische-Kursdaten.md` §5).

**Basis-Dokumente** (Ordner `doc/Architeture/Feature DCA-Futures-Bot/`):
- `RECHERCHE_Historische-Kursdaten.md`: §2.3 Binance-Archiv, §5 Idee und Messungen Binance gegen Bybit
- `PLAN_Bot-Optimierer.md`: Suchraum, Verfahren, Robustheit, Architektur
- `RECHERCHE_TradingView-Indikatordaten.md`: §3 Empfehlung, §4 Anbindung an den Bot
- `ARCHITEKTUR_DCA-Futures-Bot.md`: E1, E2, §5, §6.4, §7, §9; `ABNAHME_Stufe1.md`
- `doc/AI/Architecture.md`, Abschnitt „DCA bots“: **Pflichtlektüre jeder Session**

**Reihenfolge:**
- Datenbasis: **D0 → D1 → D2 → D3**. D3 (Mark-Preis-Liquidation) ist entschieden und kommt vor dem Optimierer, weil
  sie ändert, welche Kandidaten als „liquidiert“ ausscheiden.
- Optimierer: **O1 → O2 → O3 → O4**, setzt D1–D3 voraus.
- Indikatoren: **I1 → I2 → I3**, brauchen nur D1. **I4** setzt O2–O4 und I2 voraus.
- Unabhängig von Stufe 2 (P9–P15): Alles läuft in CryptoManager.Net.Bots, CryptoManager.Net.Trading und
  CoinMonsterMaui.Net; der Server wird nicht berührt. Engine-Änderungen (I2, I3) übernimmt Stufe 2 automatisch, weil
  Backtest und Live dieselbe Engine nutzen (E1).

**Regeln für jede Session** – wie in der Haupt-Prompt-Datei, zusätzlich:
- **Nicht committen**, der User committet selbst. Die betroffenen Projekte haben kein Versionsschema.
- Jede Änderung **live in der App prüfen** (Skill `run-coinmonstermaui`); `AppSettings.json` vorher sichern und danach
  zurückspielen.
- **CryptoManager.Net.Bots bleibt ohne Paket- und Projektverweise (E2).** Indikatoren kommen über ein eigenes
  Brückenprojekt (I1), nachdem CryptoManager.Net.Indicators von CryptoManager.Net.Charts getrennt ist.
- **Bestehende Lauf-Schlüssel dürfen sich nicht ändern.** `DcaConfigSchema.SerializerOptions` schreibt null-Werte mit
  (`JsonIgnoreCondition.Never`), und `BacktestRunKey` serialisiert die `BacktestSettings`. Neue optionale Felder dort
  daher mit `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]`, null = bisheriges Verhalten – mit Test.
- Wer die Engine anfasst, erhöht `DcaEngine.EngineVersion` (heute `1.0.0`).

**Entscheidungen und Vorgaben** (Vorgaben gelten, bis der User etwas anderes sagt):

| Frage | Festlegung |
|---|---|
| Kerzen für Backtest und Optimierer | **Entschieden 26.10.:** immer Binance (USDⓈ-M-Perpetual), **nur aus den Zip-Dateien** – für jede gewählte Börse. Keine REST-Kerzen und keine Gegenprobe mit den Kursen anderer Börsen. Der Zeitraum endet mit der letzten veröffentlichten Tagesdatei. |
| Regeln und Gebühren | **Entschieden 26.10.:** von der gewählten Börse (Tick, Mengenschritt, Mindestmengen, Max-Hebel, Wartungsmarge, Gebühren) |
| Funding | Binance: vergangene Monate aus den Zip-Dateien; der laufende Monat über Binance-REST (für Funding gibt es keine Tagesdateien, geprüft 26.10.) |
| Symbol nicht auf Binance | kein Backtest, klare Meldung |
| Chart beim Ergebnis | **Entschieden 26.10.:** zeigt die Binance-Kerzen, mit denen gerechnet wurde; Symbol und Panel bleiben bei der gewählten Börse. Die Vorschau ohne Ergebnis zeigt die gewählte Börse. |
| Längster Backtest-Zeitraum | 5 Jahre (1 826 Tage); früheste Daten = erste Binance-Monatsdatei (BTCUSDT: 2020-01) |
| Liquidation im Backtest | **Entschieden 26.10.:** Mark-Preis (D3), Mark-Kerzen aus den Binance-Zip-Dateien |
| Indikator-Berechnung | **Entschieden 26.10.:** CryptoManager.Net.Indicators von CryptoManager.Net.Charts trennen (ARCHITEKTUR §9.3 Punkt 4) und über ein Brückenprojekt nutzen; keine zweite Implementierung in Bots |
| Optimierer-Ziel | „Ausgewogen“ = heutiger `DefaultBacktestScorer` |
| Hebel im Optimierer | fest (Eingabe des Users) |
| Aufwand | Schnell 200 / Gründlich 1 000 / Intensiv 3 000 Läufe |
| Mindestzahl Zyklen | 10 |
| Presets je Symbol | nicht in diesem Umfang |
| Indikatoren | EMA, DEMA, RSI, MACD, VWAP (wie im Chart); WaveTrend optional, nie „Wellenanker“ genannt |

---

## Prompt D0 — Kontext & Plan

Erledigt 26.10.2026; Ergebnis in der Tabelle „Entscheidungen und Vorgaben“ oben und in den Prompts D1–I2 eingearbeitet.

```
Kontext: Repository CryptoManager.Net. Stufe 1 des DCA-Futures-Bots ist abgenommen
(ABNAHME_Stufe1.md). Entschieden am 25.10.2026: Backtests und der geplante Optimierer
rechnen mit Binance-Kursen (USDⓈ-M-Perpetuals) und nur mit selbst berechneten
Indikatoren. Die Live-Börse bleibt Bybit (später Bitget).

Lies vollständig (Ordner doc/Architeture/Feature DCA-Futures-Bot/):
- CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md (alle Prompts, Regeln,
  Vorgaben-Tabelle)
- RECHERCHE_Historische-Kursdaten.md (vor allem §2.3 und §5)
- PLAN_Bot-Optimierer.md
- RECHERCHE_TradingView-Indikatordaten.md (§3, §4)
- ARCHITEKTUR_DCA-Futures-Bot.md: E1, E2, §5.5, §5.7, §7.1, §7.2, §7.4, §9
- doc/AI/Architecture.md, Abschnitt "DCA bots"

Verschaffe dir danach einen Überblick im Code:
- CryptoManager.Net.Bots: Market/IPerpMarketDataSource.cs, Market/MarketContext.cs,
  Core/CandleSeries.cs, Backtesting/* (BacktestRunner, SimulatedVenue, BacktestSettings,
  BacktestRunKey, BacktestAssumptions, HoldBenchmark), Parameters/*, Gates/*,
  Dca/DcaEngine*.cs, Dca/DcaConfigSchema.cs
- CryptoManager.Net.Trading/ExchangePerpMarketDataSource.cs
- CoinMonsterMaui.Net: Data/BacktestDataStore.cs, Data/BotStore.cs,
  Services/Bots/BacktestService.cs, Services/Bots/BacktestPeriod.cs,
  Pages/Bots.razor(.cs), Components/Bots/*
- CryptoManager.Net.Indicators/IndicatorMath.cs

Aufgabe: NICHTS implementieren. Fasse in höchstens 15 Zeilen zusammen:
1. wie du D1–D3, O1–O4 und I1–I4 schneidest und was du anders schneiden würdest,
2. welche Abweichungen zwischen Dokumenten und Code dir auffallen,
3. welche offenen Fragen du vor D1 beantwortet haben möchtest.
Warte danach auf mein OK.
```

---

## Prompt D1 — Binance-Zip-Dateien als einzige Kerzenquelle, Zeitraum bis 5 Jahre

Umgesetzt 26.10.2026 (nicht committet); Ergebnis in ARCHITEKTUR §7.1 „Nachtrag D1“ und SMOKETEST_Backtestdaten.md.

```
Kontext: Repository CryptoManager.Net, D0 ist besprochen. Lies die Tabelle „Entscheidungen
und Vorgaben“ im Kopf dieser Prompt-Datei, RECHERCHE_Historische-Kursdaten.md §2.3 und §5
sowie ARCHITEKTUR §7.1.

Entschieden (26.10.2026): Backtest-Kerzen kommen IMMER von Binance und NUR aus den
Zip-Dateien – keine REST-Kerzen im Backtest. In D1 gilt das für Konfigurationen mit
Börse Binance; D2 erweitert es auf alle Börsen.

Ist-Zustand:
- BacktestDataStore lädt fehlende Bereiche fensterweise über IPerpMarketDataSource
  (REST, eine Seite je Aufruf). Abdeckung über die Coverage-Tabelle, ein Fenster = eine
  Transaktion, Abbruch lässt nur vollständige Fenster zurück. Derselbe Store versorgt
  den Bot-Chart (PerpChartDataProvider, alle Intervalle, REST der gewählten Börse) –
  das bleibt so.
- Binance-Dateien (geprüft 25./26.10.2026):
  https://data.binance.vision/data/futures/um/{monthly|daily}/klines/{SYMBOL}/1m/
  {SYMBOL}-1m-{YYYY-MM | YYYY-MM-DD}.zip, dazu je Datei .zip.CHECKSUM (SHA-256).
  Funding nur monatlich: .../monthly/fundingRate/{SYMBOL}/{SYMBOL}-fundingRate-YYYY-MM.zip
  (keine Tagesdateien – der laufende Monat kommt über Binance-REST).
  ZIP mit einer CSV; open_time in ms UTC; neuere Dateien mit Kopfzeile, ältere (2020)
  ohne. Funding-Spalten: calc_time, funding_interval_hours, last_funding_rate.
  Monatsdatei ab ~2. des Folgemonats, Tagesdatei am nächsten Morgen (~08:30 UTC).
  1m ≈ 1,8 MB je Monat (gezippt). BTCUSDT: Listing 2019-09-08, Archiv erst ab 2020-01.
  Die S3-Auflistung ist veraltet (endet 2025-01) → Dateinamen bilden, nicht auflisten.

Aufgabe:
1. Bots/Market: Schnittstelle für Zip-Archive, z. B. IPerpArchiveSource (Kerzen und
   Funding je Monat bzw. Tag; null = Datei nicht vorhanden). CryptoManager.Net.Trading/
   BinanceArchiveSource: HttpClient, System.IO.Compression, CSV-Parser (Kopfzeile
   erkennen; Zeitstempel > 10^14 als µs behandeln), Prüfsumme prüfen (Abweichung →
   einmal neu laden, dann MarketDataException), HTTP 404 → null. Keine neuen Pakete.
2. Eigener Speicherschlüssel für Archivdaten (z. B. Börse „Binance-Archiv“ oder eigene
   Kind/Spalte), damit sich REST-Kerzen des Charts nie mit Archiv-Kerzen mischen. Der
   Daten-Fingerprint eines Backtests beruht damit nur auf Zip-Daten.
3. BacktestDataStore: Archiv-Bereich sicherstellen (neue Methode oder Option an
   EnsureRangeAsync), Aufteilung in ganze Monate → Monatsdatei, sonst Tage → Tagesdatei.
   Ganze Datei speichern und als abgedeckt eintragen; eine Datei = eine Transaktion inkl.
   Coverage. 404 heißt „noch nicht veröffentlicht“ → nie als abgedeckt eintragen.
   Fortschritt "Lade Binance-Archiv … 12/36". Abbruch wie bisher.
4. Zeitgrenzen aus den Dateien bestimmen (nicht raten):
   - Ende: letzte veröffentlichte Tagesdatei (meist gestern, vor ~08:30 UTC vorgestern),
     per HEAD-Abfrage, kurz gecacht. Kalender, Chips („Letzte 30 Tage“ …) und
     BacktestPeriod enden dort; die Fußzeile zeigt „Daten bis …“.
   - Anfang: erste vorhandene Monatsdatei (HEAD, binäre Suche, je Symbol gespeichert) →
     „Daten erst ab …“ wie bisher.
5. Funding: vergangene Monate aus den Funding-Zip-Dateien, der laufende Monat über die
   vorhandene REST-Abfrage von Binance. Erscheint später die Monatsdatei, ersetzt sie die
   REST-Werte (Abweichung protokollieren).
6. BacktestService: Bei Börse Binance Kerzen + Funding nur noch über Punkt 3–5.
7. Zeitraum bis 5 Jahre: BacktestPeriod.MaxDays 365 → 1 826; Kalender und Chips (z. B.
   1 J / 2 J / 3 J / 5 J), Grenze in Fußzeile und ⓘ-Texten. Prüfen und messen:
   Arbeitsspeicher (CandleSeries ~90 Byte je Kerze → 5 Jahre ≈ 240 MB), Simulationszeit,
   Chart „Zum Zeitraum springen“ (RevealMaxBars), Ergebnisansicht, Vergleich, Größe von
   bots.db. Was nicht trägt, begründet begrenzen und in der UI anzeigen.
8. Stichprobe zur Information: einen Tag Zip gegen Binance-REST vergleichen (OHLC; der
   Fingerprint enthält kein Volumen) und das Ergebnis in SMOKETEST_Backtestdaten.md
   notieren.
9. Tests (Bots.Tests, rein): Aufteilung Monat/Tag als reine Hilfsklasse (z. B. neben
   CoverageCalculator), Ende-/Anfangsbestimmung mit simulierten HEAD-Antworten,
   CSV-Parser mit und ohne Kopfzeile, ms/µs, Funding-CSV.
10. Doku: RECHERCHE §5 Status, ARCHITEKTUR §7.1 Nachtrag, SMOKETEST: 3 Jahre BTCUSDT aus
    den Zip-Dateien laden, Dauer und Zeilenzahl.

Abnahme in der App: Backtest Binance BTCUSDT über 3 Jahre läuft Ende-zu-Ende nur mit
Zip-Daten; Ladedauer notiert; ein zweiter Lauf lädt nichts nach; ein abgebrochener
Download setzt korrekt fort; „Daten bis …“ stimmt mit der letzten Tagesdatei überein;
alle Tests grün.
```

---

## Prompt D2 — Binance-Kerzen für jede Börse, Regeln und Gebühren der gewählten Börse

Umgesetzt 26.10.2026 (nicht committet); Ergebnis in ARCHITEKTUR §7.4 „Nachtrag D2“ und SMOKETEST_Backtestdaten.md.

```
Kontext: Repository CryptoManager.Net, D1 ist umgesetzt. Lies die Tabelle
„Entscheidungen und Vorgaben“ im Kopf dieser Prompt-Datei, RECHERCHE_Historische-
Kursdaten.md §5 (Messungen Binance gegen Bybit) und ARCHITEKTUR §7.2 und §12.1
(Kopplung Chart ↔ Panel). Ist-Zustand: DcaBotConfig.Exchange/Symbol ist die gewählte
(spätere Live-)Börse. BacktestService lädt Kerzen, Funding und Regeln von genau dieser
Börse.

Entschieden (26.10.2026): Kerzen und Funding kommen IMMER von Binance aus den
Zip-Dateien (D1). Handelsregeln (Tick, Mengenschritt, Mindestmengen, Max-Hebel,
Wartungsmarge) und Gebühren kommen von der gewählten Börse. Keine Auswahl, keine
Gegenprobe mit Kursen anderer Börsen. Die Konfiguration bleibt unverändert, denn sie
läuft später live.

Aufgabe:
1. Symbol-Zuordnung gewählte Börse → Binance über Basis/Quote (PerpSymbolResolver,
   Binance-Symbolliste). Die Preis-Einheit absichern: Multiplikator-Präfixe (1000PEPE,
   1000000MOG, …) unterscheiden sich je Börse → Plausibilitätsprüfung (z. B. letzter
   Tagesschluss beider Börsen; Abweichung > 2 % → MarketDataException mit klarem
   deutschen Text). Gibt es das Symbol nicht auf Binance: kein Backtest, Meldung
   „XYZUSDT gibt es nicht als Binance-Perpetual – Backtest nicht möglich“.
2. BacktestService und HoldBenchmark: Kerzen + Funding aus dem Binance-Archiv, Regeln +
   Gebühren von der gewählten Börse (BacktestRunner.EffectiveRules bleibt der Weg für
   Gebühren-Überschreibungen). BacktestRunInfo um DataExchange/DataSymbol ergänzen
   (null bei alten Läufen = Börse der Konfiguration, so wie bisher geladen). Alle Stellen,
   die Kerzen eines gespeicherten Laufs nachladen (EnsureBenchmarkAsync,
   Bots.ShowRunAsync, Vergleich, Chart), nehmen die Datenquelle des Laufs. Alte Läufe
   bleiben unverändert anzeigbar.
3. Anzeige: Ergebnis und Vergleich zeigen „Kurse: Binance BTCUSDT (Archiv) ·
   Regeln/Gebühren: Bybit“. ⓘ-Text in DcaInfoTexts erklärt warum (RECHERCHE §5).
4. Chart: Ein Ergebnis wird auf den Binance-Kerzen gezeigt, mit denen gerechnet wurde.
   Umsetzung als interner Kerzen-Wechsel im PerpChartDataProvider: Das Symbol bleibt
   z. B. „Bybit-BTC-USDT“, das Panel bleibt unberührt, SymbolChanged feuert nicht. Die
   Vorschau ohne Ergebnis zeigt die gewählte Börse. Den Wechsel sichtbar machen
   (Hinweis am Chart, z. B. „Kerzen: Binance-Archiv“), zurück beim Ändern der
   Konfiguration (wie Preview ↔ Result heute).
5. Chart der gewählten Börse (nur Vorschau): Bitget-Abfragefenster höchstens 90 Tage
   (beide Endpunkte, sonst Fehler 40017; betrifft 4h/1d-Historie), bei alten Zeiträumen
   den immer leeren `candles`-Aufruf überspringen (RECHERCHE §1.3).
6. Tests: Zuordnung inklusive Präfix-Fall und Plausibilitätsprüfung (reine
   Hilfsklasse); Regeln/Gebühren der gewählten Börse landen im Ergebnis und im
   Lauf-Schlüssel; ein Lauf von vor D2 wird über seinen Lauf-Schlüssel gefunden.
7. Doku: ARCHITEKTUR §7.1/§7.2/§7.4 Nachtrag, Userstory DCA-4 (Datenquelle).

Abnahme in der App: Bybit-Konfiguration BTCUSDT über 3 Jahre mit Binance-Kerzen und
Bybit-Gebühren; der Ergebnis-Chart zeigt Binance-Kerzen, Panel und Symbol bleiben bei
Bybit; ein Symbol, das es nicht auf Binance gibt, ergibt die Meldung; ein gespeicherter
Lauf von vor D2 öffnet sich wie bisher.
```

---

## Prompt D3 — Liquidation auf dem Mark-Preis

Umgesetzt 26.10.2026 (nicht committet); Ergebnis in ARCHITEKTUR §7.2 und §7.4 „Nachtrag D3“ und SMOKETEST_Backtestdaten.md.

```
Kontext: Repository CryptoManager.Net, D1 und D2 sind umgesetzt. Entschieden am
26.10.2026: Im Backtest wird auf dem Mark-Preis liquidiert. Lies ARCHITEKTUR §5.5 und
§7.2. Ist-Zustand: SimulatedVenue prüft die Liquidation am Intrabar-Pfad der
Last-Preis-Kerzen. Börsen liquidieren auf dem Mark-Preis; ein Docht im Last-Preis kann
im Backtest eine Liquidation auslösen, die es live nicht gegeben hätte. Binance liefert
1m-Mark-Preis-Kerzen als Monats- und Tagesdateien (.../{monthly|daily}/markPriceKlines/
{SYMBOL}/1m/..., Volumen-Spalten 0; geprüft vollständig, ab 2020-01).

Aufgabe:
1. backtest.db Schema 3 (falls D1 noch keine Migration brauchte): Mark-Preis-Kerzen aus
   den Zip-Dateien speichern (eigene Art, eigene Coverage), Migration nach dem
   bestehenden Muster; Archiv-Weg aus D1 wiederverwenden (gleiche Zeitgrenzen).
2. BacktestSettings.LiquidationTrigger (LastPrice | MarkPrice; null = LastPrice wie
   bisher, WhenWritingNull). Neue Läufe immer MarkPrice; fehlen Mark-Kerzen für einen
   Teil des Zeitraums, dort Last-Preis mit Hinweis (Anzahl Minuten).
3. SimulatedVenue/BacktestRunner: Liquidation gegen den Mark-Preis prüfen. Entwirf eine
   deterministische, konservative Regel für die Reihenfolge innerhalb einer Kerze
   (Mark-Extrem gegenüber Füllungen, TP und SL am Last-Pfad) und dokumentiere sie in
   ARCHITEKTUR §7.2. Stop Loss bleibt am Last-Preis. Der minimale Liquidationsabstand in
   den Kennzahlen bezieht sich dann auf den Mark-Preis.
4. HoldBenchmark rechnet mit derselben Regel.
5. Funding: Bei MarkPrice-Läufen das Funding mit dem Mark-Preis abrechnen (§7.2 nimmt
   heute das Open der Kerze).
6. Tests: Docht im Last-Preis ohne Mark-Docht → keine Liquidation; Mark erreicht die
   Liquidation → Liquidation zum Bankrottpreis; identische Ergebnisse, wenn Mark = Last;
   Lauf-Schlüssel bei null unverändert; fehlende Mark-Minuten → Last-Preis + Hinweis.

Abnahme in der App: Lauf mit Hebel 20x über einen Zeitraum mit starkem Docht (selbst
heraussuchen) zeigt den Unterschied Last gegen Mark; Kennzahlen in ARCHITEKTUR §7.4
notiert; alle Tests grün.
```

---

## Prompt O1 — Schnellerer Runner und Suchbereiche

Umgesetzt 26.10.2026 (nicht committet); Messwerte in PLAN_Bot-Optimierer.md §7, Suchbereiche in §3.

```
Kontext: Repository CryptoManager.Net, D1–D3 sind umgesetzt. Lies PLAN_Bot-
Optimierer.md vollständig (vor allem §3 und §7) und ARCHITEKTUR §7.2.

Aufgabe:
1. BacktestRunner: Nur-Kennzahlen-Modus als Option – keine Fill-, Zyklus- und Equity-
   Listen sammeln. Die Kennzahlen müssen bit-identisch zum vollen Lauf sein (Test über
   mehrere Konfigurationen und Zeiträume).
2. Früher Abbruch als Option: Der Lauf endet, sobald der Drawdown eine Grenze
   überschreitet oder die Position liquidiert wird; das Ergebnis nennt den Grund
   („Drawdown-Grenze erreicht“). Normale Backtests nutzen das nicht.
3. ParameterDescriptor: Suchbereich je optimierbarem Feld (z. B. SearchMin, SearchMax,
   SearchStep; Werte aus PLAN §3). Die Prüfgrenzen Min/Max bleiben unverändert. Test:
   Suchbereich liegt innerhalb der Prüfgrenzen und passt zum Schritt. Leverage bleibt im
   Katalog optimierbar, der Optimierer variiert ihn aber nicht (Vorgabe: Hebel fest).
   Abweichung aus D0 beheben: Der Katalog setzt Ein-/Aus-Felder immer auf nicht
   optimierbar (Bool-Helfer) und den TP-Modus ebenfalls; PLAN §3 sucht aber über
   „Pump/Dump an/aus“, „Stop Loss an/aus“ und „Take Profit regulär/trailing“ →
   Katalog angleichen (Test: Katalog und PLAN §3 stimmen überein).
4. Benchmark ([Explicit], Release): 1 Jahr 1m synthetisch, voll gegen Nur-Kennzahlen,
   1 und 8 Läufe parallel auf einer Serie; Werte in PLAN §7 eintragen.

Abnahme: Tests grün, Benchmark-Werte in PLAN §7, normale Backtests unverändert (gleicher
Lauf-Schlüssel, gleiche Ergebnisse).
```

---

## Prompt O2 — Optimierer-Kern

Umgesetzt 26.10.2026 (nicht committet); Ergebnis in PLAN_Bot-Optimierer.md §3–§5, §7 (Laufzeit) und §8.

```
Kontext: Repository CryptoManager.Net, O1 ist umgesetzt. Lies PLAN_Bot-Optimierer.md §3–§6
und §8 (Bots-Bibliothek).

Aufgabe (alles in CryptoManager.Net.Bots/Optimization, rein, ohne I/O, ohne Pakete):
1. ParameterSpace aus DcaParameterCatalog, Vorlage-Konfiguration und Eingaben (Richtung,
   Hebel, Marge, Margin-Modus fest): Vektor ↔ DcaBotConfig inklusive abgeleiteter Werte
   (Basis-Anteil + Nachkauf = Marge; Schritt aus Abdeckung nach ARCHITEKTUR §5.2; aktive
   Orders ≤ Anzahl; Trailing-Abweichung < Auslöser; Stop Loss hinter der letzten MO und
   vor der Liquidation). Rundung auf den Suchschritt.
2. IOptimizationStrategy (Propose/Report) mit LatinHypercube, SuccessiveHalving
   (Drittel → zwei Drittel → ganzer Zeitraum, über CandleSeries.Slice) und Evolutionary
   (Mutation ±1–2 Schritte, Kreuzung). Fester Seed; das Ergebnis darf nicht von der
   .NET-Version abhängen (System.Random mit Seed ist das nicht garantiert → eigenen
   kleinen PRNG verwenden oder begründen).
3. OptimizationObjective: IBacktestScorer + harte Grenzen (max. Drawdown, Mindestabstand
   Liquidation, Mindestzahl Zyklen) + Strafterme für Validator-Warnungen. Validator-
   Fehler → Kandidat wird nicht gerechnet. Ziele „Ausgewogen“, „max. Gewinn“,
   „min. Drawdown“ (PLAN §4).
4. OptimizationRunner: Batch parallel auf einer Serie, abbrechbar, Fortschritt (Läufe,
   bester Kandidat, Restzeit-Schätzung), Cache über Config-Hash/BacktestRunKey,
   deterministisch unabhängig vom Parallelitätsgrad (Ergebnisse nach Kandidaten-Id
   ordnen, nicht nach Fertigstellung).
5. ParetoFront (Gewinn gegen Drawdown).
6. Tests:
   - Jeder vorgeschlagene Kandidat ist gültig (keine V-Fehler), abgeleitete Regeln
     eingehalten, Roundtrip Vektor ↔ Konfiguration stabil
   - Gleicher Seed → gleiche Kandidaten und Rangliste, auch bei 1 gegen 8 Threads
   - Identische Kandidaten werden nur einmal gerechnet
   - Abbruch liefert die bis dahin besten Kandidaten
   - Pareto-Front an konstruierten Punkten
   - Synthetischer Verlauf (Sinus + Trend wie in P4): Der Optimierer findet eine deutlich
     bessere Konfiguration als die Standard-Konfiguration

Abnahme: Tests grün; Laufzeit eines Budgets „Schnell“ (200) über 30 Tage synthetisch im
Test-Output.
```

---

## Prompt O3 — App: Optimieren-Dialog, Fortschritt, Rangliste

Umgesetzt 27.10.2026 (nicht committet); Ergebnis in ARCHITEKTUR §7.4 „Nachtrag O3“, PLAN_Bot-Optimierer.md §5, §7 und §8.

```
Kontext: Repository CryptoManager.Net, O2 ist umgesetzt. Lies PLAN_Bot-Optimierer.md §2 und
§8 (App, Datenhaltung).

Aufgabe:
1. bots.db (BotStore) Schema 2: Tabellen OptimizationJobs, OptimizationCandidates,
   OptimizationEvaluations und OptimizationSegments nach PLAN §8, Migration nach dem
   Muster von BacktestDataStore. Gespeichert wird JEDE Auswertung, auch verworfene,
   ungültige (mit Regel-Codes) und früh abgebrochene: vollständige Konfiguration als
   kanonisches JSON, Parametervektor mit abgeleiteten Werten, alle Kennzahlen (nicht
   nur der Score), Stufe, Zeitabschnitt, Abbruchgrund. Vollständige Läufe (BacktestRuns
   mit Details) nur für die Top-Kandidaten. Schreiben gebündelt (eine Transaktion je
   Batch), damit das Speichern den Job nicht bremst.
2. Services/Bots/OptimizationService (Singleton): Daten einmal laden (BacktestDataStore,
   Datenquelle wie in D2), Job im Hintergrund, ein Job zur Zeit, Abbruch, Fortschritt,
   Ergebnisse speichern. Die Seite darf verlassen und wieder geöffnet werden; der Job
   läuft weiter und wird wieder angezeigt.
3. Dialog „Optimieren“ (Knopf in der Fußzeile neben „Backtest“): Eingaben nach PLAN §2,
   Vorgaben aus Panel und Fußzeile, Aufwand-Stufen mit geschätzter Dauer (aus der
   O1-Messung).
4. Reiter „Optimierung“ in der Bot-Liste: Fortschritt mit Restzeit und bestem Kandidaten;
   Rangliste Top 20 (Kennzahlen, Score, Abweichung zur Vorlage); Aktionen „Ins Panel
   übernehmen“ (über DcaConfigEditor), „Als Backtest speichern“ (voller Lauf über
   BacktestService, danach im Chart), „Vergleichen“ (BacktestCompareDialog); frühere
   Jobs auflisten und löschen.
5. Nur Desktop: Auf Mobilgeräten Knopf und Reiter ausblenden.
6. Hinweis in Dialog und Reiter: Die Vergangenheit garantiert nichts; das Ergebnis gilt
   für Datenquelle, Paar und Zeitraum.
7. Export für die Auswertung mit einer KI (PLAN §8.1): je Job und über alle Jobs als
   JSONL und CSV, mit Schema-Beschreibung (Spalten, Einheiten, Bedeutung). Marktmerkmale
   je Zeitabschnitt (OptimizationSegments) mit exportieren. Test: Export → Import der
   Konfiguration einer Zeile ergibt denselben Config-Hash.
8. Doku: ARCHITEKTUR §7.4/§9 Nachtrag, Userstory DCA-13 Status, doc/AI/Architecture.md.

Abnahme in der App: BTCUSDT Long 10x, 1 Jahr, „Gründlich“: Der Job läuft durch, die App
bleibt bedienbar, Abbruch und Neustart funktionieren; der beste Kandidat wird ins Panel
übernommen und als Backtest gespeichert, und dessen Kennzahlen stimmen mit der Rangliste
überein. Die Zahl der gespeicherten Auswertungen entspricht der Zahl der gerechneten
Läufe; der Export öffnet sich in einem Tabellenprogramm.
```

---

## Prompt O4 — Robustheit gegen Überanpassung

Umgesetzt 27.10.2026 (nicht committet); Walk-Forward verankert mit Prüfabschnitt (entschieden 27.10.); Ergebnis in
PLAN_Bot-Optimierer.md §6 „Umgesetzt (O4)“, §7 (Abnahme) und §8.

```
Kontext: Repository CryptoManager.Net, O3 ist umgesetzt. Lies PLAN_Bot-Optimierer.md §6.

Aufgabe:
1. WalkForwardPlan (Bots, rein): Zeitraum in N Abschnitte (Standard 4); auf Abschnitt k
   optimieren, auf k+1 prüfen; die Rangliste sortiert nach dem Prüfabschnitt. Über
   CandleSeries.Slice, ohne Kopie.
2. Versetzte Starts: Jeder Finalist wird zusätzlich mit 3–5 versetzten Startzeitpunkten
   gerechnet; der schlechteste Wert zählt.
3. Ausschluss bei Liquidation in irgendeinem Abschnitt oder Startzeitpunkt.
4. Stabilität: Nachbarn (± ein Schritt je Parameter) mitrechnen; Score aus eigenem Wert
   und Nachbarn (Formel in der XML-Doku, ScorerVersion erhöhen).
5. App: Walk-Forward an/aus (Standard an) im Dialog; die Rangliste zeigt Optimierungs-
   und Prüfwert getrennt; Streudiagramm Gewinn gegen Drawdown mit Pareto-Front (SVG wie
   die Equity-Kurve, keine neue Chart-Bibliothek); Klick auf einen Punkt wählt den
   Kandidaten.
6. Jede Walk-Forward-, Startversatz- und Nachbar-Auswertung als eigene Zeile in
   OptimizationEvaluations (mit Stufe und Zeitabschnitt) – auch für den KI-Export.
7. Tests: Abschnitte lückenlos und ohne Überlappung; der Prüfabschnitt fließt nie in die
   Optimierung ein (konstruierter Fall); versetzte Starts deterministisch;
   Stabilitäts-Score an konstruierten Nachbarn.

Abnahme in der App: Job mit und ohne Walk-Forward auf demselben Zeitraum; Unterschied der
Top-Kandidaten und ihrer Prüfwerte in PLAN_Bot-Optimierer.md notiert.
```

---

## Prompt I1 — Indikatoren von der Chart-Bibliothek trennen und dem Bot bereitstellen

Umgesetzt 27.10.2026 (nicht committet); Ergebnis in ARCHITEKTUR §2.1, §9.3 Punkt 4 und §9.4.

```
Kontext: Repository CryptoManager.Net, D1 ist umgesetzt. Entschieden am 26.10.2026: Die
Indikator-Berechnung wird von der Chart-Bibliothek getrennt (ARCHITEKTUR §9.3 Punkt 4)
und vom Bot mitbenutzt – keine zweite Implementierung in Bots. Lies RECHERCHE_
TradingView-Indikatordaten.md §3–§4, ARCHITEKTUR E2 und §9, Bots/Market/MarketContext.cs.
Ist-Zustand: CryptoManager.Net.Indicators (IndicatorMath: EMA, DEMA, RSI, MACD (Linie,
Signal, Histogramm), periodischer und ATH-verankerter VWAP; IndicatorChecks: RSI-Bereich,
MACD-Prüfungen; genutzt von AppIndicatorDataProvider) referenziert
CryptoManager.Net.Charts (Razor/Blazor) wegen Typen aus Charts.Abstractions (z. B.
ChartCandle). IMarketContextProvider liefert der Engine je geschlossener Kerze benannte
Features; heute immer NullMarketContextProvider. Bots bleibt ohne Projektverweise (E2).

Aufgabe:
1. Trennung: Die Typen, die Indicators aus Charts braucht, in eine neutrale Assembly
   ohne Razor/Blazor verschieben (Name begründen); in Charts per Type-Forward erhalten,
   damit Chart-Code und Charts.Tests unverändert bauen. Indicators referenziert danach
   nur noch die neutrale Assembly. Chart-Verhalten bleibt bitgenau gleich (bestehende
   Tests + Live-Blick auf einen Chart mit DEMA/RSI/MACD/VWAP).
2. Brückenprojekt (z. B. CryptoManager.Net.Bots.Indicators, referenziert Bots und
   Indicators, kein Blazor): später auch vom Server nutzbar.
   - Zeitrahmen aus 1m bilden (5m, 15m, 1h, 4h, 1d); ein Wert eines höheren Intervalls
     gilt erst ab dem Schluss seiner Kerze.
   - FeatureDefinition (Indikator, Parameter, Intervall, Ausgabe) mit stabilem Namen,
     z. B. "rsi(14)@1h". Fehlende Bausteine in Indicators ergänzen, nicht im
     Brückenprojekt nachbauen.
   - IndicatorMarketContextProvider : IMarketContextProvider, rechnet je Definition einmal
     über die ganze Serie (Batch über IndicatorMath) und liefert je Kerzenschluss die
     bekannten Werte.
   - Optional WaveTrend (offene Formel von LazyBear) in Indicators, nie „Wellenanker“
     genannt.
3. Parität Backtest ↔ Live (E1): Der Live-Bot rechnet später über ein Fenster der
   jüngsten Kerzen, der Backtest über die ganze Serie. Bei EMA/RSI hängt der Wert vom
   Startpunkt ab → feste Aufwärmlänge je Definition (z. B. ≥ 10 × Periode in Kerzen des
   Intervalls) festlegen und testen: Wert aus dem Fenster = Wert aus der langen Serie
   (relative Abweichung < 1e-6). Regel in ARCHITEKTUR §9 dokumentieren.
4. Aufwärmphase im Backtest: BacktestService lädt vor dem Zeitraum die nötige Historie
   (aus dem Binance-Archiv), füttert den Provider und simuliert ab dem Startzeitpunkt
   (CandleSeries.Slice). Reicht die Historie nicht: Hinweis, Feature bis dahin „nicht
   verfügbar“.
5. Reproduzierbarkeit: Indikator-Rechenversion in den Lauf-Schlüssel, nur wenn Features
   benutzt werden (bestehende Schlüssel bleiben gleich).
6. Tests (eigenes Testprojekt oder Bots.Tests mit Verweis auf das Brückenprojekt):
   - Kein Blick in die Zukunft: Der Wert zur Zeit T ändert sich nicht, wenn Kerzen nach T
     angehängt oder abgeschnitten werden; ein 1h-Wert ändert sich nur zu vollen Stunden
   - Fenster-Parität aus Punkt 3, Aufwärmphase, Lücken in den Daten, Determinismus
7. Doku: ARCHITEKTUR §2 (Projektstruktur), §9.3 Punkt 4 als erledigt, doc/AI/
   Architecture.md (Charts/Indicators und DCA bots).

Abnahme: Alle Tests grün (Charts.Tests unverändert grün); Chart zeigt dieselben
Indikatorwerte wie vorher; ein Backtest ohne Indikatoren hat denselben Lauf-Schlüssel wie
vorher. Noch keine Bot-UI – die kommt mit I2.
```

---

## Prompt I2 — Einstiegsbedingungen mit Indikatoren

Umgesetzt 27.10.2026 (nicht committet); Ergebnis in ARCHITEKTUR §7.4 „Nachtrag I2“, §8.5 und §9.5.

```
Kontext: Repository CryptoManager.Net, I1 ist umgesetzt. Lies ARCHITEKTUR §5.7 (E7) und §9,
Gates/*, DcaBotConfig.EntryGates (EntryGateDefinition: Kind + freie Settings), GateFactory
(wirft heute für jede Art) und DcaConfigValidator (V01).

Aufgabe:
1. Gate-Arten (Bots/Gates, rein, deterministisch):
   - IndicatorThreshold: Feature <, ≤, >, ≥ Wert (z. B. RSI(14)@1h < 35)
   - PriceVsIndicator: Schlusskurs über/unter Feature (z. B. unter EMA(200)@4h)
   - IndicatorCross: Feature A kreuzt Feature B oder einen Wert (z. B. MACD über Signal),
     gültig für N Kerzen nach dem Kreuz
   Mehrere Gates gelten mit UND (heutige Semantik). Die Reason-Texte bleiben stabil
   (IEntryGate-Vertrag: keine schwankenden Zeiten oder Werte).
2. GateFactory und V01 schalten die Arten frei; der Validator prüft die Parameter
   (Perioden, Intervalle, Schwellen) über einen Katalog wie DcaParameterCatalog. Eine
   unbekannte Art bleibt ein V01-Fehler.
3. Engine: DcaEngine.EngineVersion erhöhen; Gate-Entscheidungen ins Journal wie bisher;
   das Backtest-Ergebnis zählt „Start gesperrt durch …“ je Gate.
4. Backtest: BacktestService baut den IndicatorMarketContextProvider aus den Definitionen
   der Konfiguration (I1).
5. Panel: Bereich „Einstiegsbedingungen“ (Zeilen hinzufügen/entfernen; Indikator,
   Intervall, Vergleich, Wert; ⓘ-Texte in DcaInfoTexts). Export/Import und Config-Hash
   enthalten die Bedingungen. Optional: aktueller Zustand jeder Bedingung (offen/gesperrt)
   in der Vorschau.
6. Tests: jede Gate-Art offen/gesperrt an konstruierten Features; Engine-Szenario „Start
   erst, wenn RSI < 35“; Backtest Ende-zu-Ende auf synthetischen Daten; Roundtrip der
   Definitionen (JSON, Hash stabil).
7. Sperre für Stufe 2: Der Validator kommt aus Bots und gilt auch auf dem Server. Er
   bekommt eine Host-Fähigkeit (z. B. „Indikatoren verfügbar“); ohne sie bleiben
   Indikator-Gates ein Fehler. Die App setzt sie, der Server erst, wenn sein Runner den
   Provider füttert. In ARCHITEKTUR §8 und bei P9/P11 vermerken (Server-Code hier nicht
   ändern).
8. Doku: ARCHITEKTUR §9 und doc/AI/Architecture.md („how to add a gate“), Userstories.

Abnahme in der App: BTCUSDT 1 Jahr mit und ohne „RSI(14)@1h < 35“; Zyklenzahl, Drawdown und
Gewinn verglichen und in ARCHITEKTUR §7.4 notiert.
```

---

## Prompt I3 — Bedingte Nachkauf-Orders

Umgesetzt 27.10.2026 (nicht committet); Ergebnis in ARCHITEKTUR §6.3 Regel 12, §6.4 S18–S21, §7.4 „Nachtrag I3“, §8.5 und §9.6.

```
Kontext: Repository CryptoManager.Net, I2 ist umgesetzt. Lies ARCHITEKTUR §5 und §6 sowie
DcaEngine, DcaEngineStep und DcaLadder. Ist-Zustand: Nachkauf-Orders (MO) liegen als
Limit im Orderbuch, sobald der Zyklus startet (begrenzt durch „Limit aktiver Orders“).
Eine Limit-Order an der Börse kann keine Bedingung prüfen – die Engine muss sie
verwalten, live genauso wie im Backtest (E1).

Aufgabe:
1. Konfiguration: optionale Nachkauf-Bedingung (dieselben Definitionen wie I2) mit Modus
   - PlaceWhileTrue: Die nächste(n) MO liegen nur, solange die Bedingung bei Kerzenschluss
     erfüllt ist; sonst werden ungefüllte MOs storniert und später neu platziert.
   - MarketAfterLevel: MOs liegen nicht im Buch; ist das Level erreicht und die Bedingung
     bei Kerzenschluss erfüllt, wird zum Markt nachgekauft (Taker, Slippage).
   Ohne Bedingung bleibt alles wie heute (Config-Hash bestehender Konfigurationen
   unverändert – Test).
2. Engine: EngineVersion erhöhen; Stornieren und Neuplatzieren über die bestehenden
   Kommandos und Ereignisse; Journal-Einträge wie „MO 3 zurückgehalten (RSI-Bedingung)“
   mit stabilem Text. Szenario-Tests (Reihe S in ARCHITEKTUR §6.4 erweitern).
3. Planner, Vorschau, Validator: Der Worst Case bleibt „alle MOs gefüllt“ (Liquidations-
   und Margin-Prüfung unverändert); bedingte MOs im Chart unterscheidbar (z. B.
   gestrichelt).
4. Backtest: Kennzahlen „zurückgehaltene MOs“ und „verpasste Levels“.
5. Stufe 2: in ARCHITEKTUR §8 notieren, was der Live-Adapter zusätzlich können muss
   (Storno und Neuplatzierung bei Kerzenschluss, Rate-Limits).

Abnahme: Tests grün; in der App derselbe 1-Jahres-Lauf mit und ohne Nachkauf-Bedingung,
Unterschiede in ARCHITEKTUR §7.4 notiert.
```

---

## Prompt I4 — Indikator-Bedingungen im Optimierer

Umgesetzt 27.10.2026 (nicht committet); Ergebnis in PLAN_Bot-Optimierer.md §3 „Umgesetzt (I4 = O5)“ und §7 (Abnahme).

```
Kontext: Repository CryptoManager.Net, O2–O4 und I2 (bei Bedarf I3) sind umgesetzt. Lies
PLAN_Bot-Optimierer.md §3 und §9 (O5).

Aufgabe:
1. Der User legt die Struktur der Bedingungen fest (Gate-Art, Indikator); der Optimierer
   variiert nur Zahlen: Schwellen, Perioden aus einer festen Liste, Intervall
   (15m/1h/4h), Bedingung an/aus. Suchbereiche im Gate-Katalog (wie O1).
2. Leistung: Features je Definition einmal pro Job berechnen und zwischen allen Kandidaten
   teilen (vorberechnete Werte über die Serie statt eines Providers je Lauf);
   Speicherbedarf messen.
3. Robustheit wie O4; die Rangliste zeigt die gewählten Bedingungen lesbar.
4. Tests: Geteilte Features liefern dieselben Ergebnisse wie ein Provider je Lauf;
   Determinismus.

Abnahme in der App: Optimierung BTCUSDT 1 Jahr mit „RSI@1h < x“ (x und Intervall variabel)
gegen dieselbe Optimierung ohne Bedingung; Ergebnis in PLAN_Bot-Optimierer.md notiert.
```

---

### Hinweise

- **Datenquelle ≠ Live-Börse.** Binance liefert nur die Kerzen (aus den Zip-Dateien) für Backtest und Optimierer;
  gehandelt wird weiter auf Bybit (später Bitget), mit deren Regeln und Gebühren. Gemessene Abweichung im September
  2026: BTC im Mittel 0,005 %, Altcoins etwa ein Tick, einzelne Dochte bis 0,85 %; Funding 7–16 % Unterschied
  (RECHERCHE §5).
- **Keine TradingView-Daten im Bot.** Indikatoren werden selbst berechnet (Grenzen und Nutzungsbedingungen siehe
  RECHERCHE_TradingView-Indikatordaten.md).
- **Parität bleibt das Herzstück.** Jede Engine-Änderung gilt für Backtest und Live gleichzeitig (E1).
