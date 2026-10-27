# Plan: Automatischer Bot-Optimierer

Stand 27.10.2026. O1–O3 umgesetzt (Runner-Optionen, Suchbereiche, Optimierer-Kern in der Bots-Bibliothek, App mit
Dialog, Reiter, Datenhaltung und Export, Abschnitt 8); Robustheit (O4) offen. Konkretisiert ARCHITEKTUR §9.2 (Zielbild Stufe 3, „Automatische
Parameter-Optimierung“, Story DCA-13) für die App.

## 1. Ziel

Der Benutzer gibt **Zeitraum, Long/Short und Hebel** an. Alle übrigen Einstellungen werden in vielen Backtest-Läufen
automatisch so gewählt, dass der Bot im Zeitraum möglichst gut und robust abschneidet. Ergebnis ist eine Rangliste, aus
der eine Konfiguration ins Panel übernommen wird.

## 2. Eingaben

| Eingabe | Herkunft |
|---|---|
| Zeitraum | Dialog (Vorgabe: Zeitraum der Fußzeile) |
| Long / Short, Hebel | Dialog (Vorgabe: Panel) |
| Börse, Paar, anfängliche Marge, Margin-Modus | Panel, fest |
| Backtest-Annahmen (Gebühren, Slippage, Funding, Kontokapital, Intrabar) | Fußzeile, fest |
| Aufwand | Schnell ~200 / Gründlich ~1 000 / Intensiv ~3 000 Läufe |
| Ziel | Ausgewogen (Standard) / max. Gewinn / min. Drawdown |
| Grenzen (optional) | max. Drawdown %, Mindestabstand Liquidation %, Mindestzahl Zyklen |
| Absicherung | Walk-Forward an/aus (Standard an) |

## 3. Suchraum

Grundlage ist `DcaParameterCatalog` (Grenzen, Schritte, `Optimizable`). Seine Grenzen sind **Prüfgrenzen**; für die Suche
hat jedes direkt gesuchte Feld zusätzlich einen **Suchbereich** (`ParameterDescriptor.Search` = `SearchRange(Min, Max, Step)`,
seit O1). Basis-Anteil und Abdeckung sind abgeleitete Dimensionen (`DcaParameterCatalog.DerivedSearch`); die Felder, die
daraus berechnet werden, tragen `SearchVia`. Die Tabelle ist im Test `DcaSearchSpaceTests` hinterlegt – Katalog und
Tabelle müssen übereinstimmen.

| Parameter | Suchbereich (Schritt) | Bemerkung |
|---|---|---|
| Basis-Anteil an der Marge | 10–60 % (5) | abgeleitet → `baseOrder.margin`, `averaging.margin`; Basis + Nachkauf = anfängliche Marge (fest) |
| Anzahl MOs | 0–15 (1) | |
| **Abdeckung** (Abstand letzte MO) | 2–30 % (0,5) | abgeleitet → `averaging.stepPct` nach §5.2: `s = C / Σ m_s^j` – entkoppelt Anzahl und Weite |
| Schritt-Multiplikator | 1,0–2,0 (0,05) | |
| Betrags-Multiplikator | 1,0–2,5 (0,05) | > 2 = Martingale-Warnung (V08) |
| Limit aktiver Orders | 1–15 (1) | höchstens Anzahl MOs (O2 begrenzt) |
| Take Profit | 0,3–5 % (0,05) | Modus regulär/Trailing als Kategorie (`takeProfit.mode` optimierbar) |
| Trailing-Auslöser / -Abweichung | 0,5–5 % (0,05) / 0,1–2 % (0,05) | nur bei Trailing; Abweichung < Auslöser |
| Stop Loss | an/aus (`stopLoss.enabled`); 2–30 % (0,5) | muss hinter der letzten MO und vor der Liquidation liegen |
| Wartezeit zwischen Zyklen | 0–3 600 s (60) | |
| Pump/Dump-Schutz | an/aus; Fenster 5–60 min (5), Schwelle 1–8 % (0,5), Sperre 0–240 min (15) | |

Fest bleiben: Richtung, Hebel, Margin-Modus, Marge, Paar, Ordertypen (Limit), Bezugspunkte von TP/SL, Modus des Stop
Loss, Start „Sofort“, Ziel Gesamtgewinn/max. Verlust, Min./Max. Preis, Reinvest. Der Hebel bleibt im Katalog optimierbar,
hat aber keinen Suchbereich (Vorgabe: fest, siehe §10).

**Umgesetzt (O2, `ParameterSpace`):** Ein Kandidat ist ein Vektor von Gitter-Indizes, eine Dimension je Zeile der
Tabelle (Reihenfolge des Katalogs, Ein/Aus und Modi mit allen Werten, 17 Dimensionen). Aus dem Vektor entsteht die
Konfiguration so:
- Basis = Marge × Anteil (auf Cent gerundet), der Rest ist Nachkauf-Marge. Ohne MOs ist die ganze Marge die Basis-Order.
- Der Schritt kommt aus der Abdeckung (§5.2, mindestens 0,01 %). Aktive Orders sind höchstens so viele wie MOs.
- Bei Trailing liegt die Abweichung unter dem Auslöser, sonst gilt der größte Gitterwert darunter.
- Felder ohne Wirkung stehen auf dem Standardwert: SL-Abstand bei SL aus, Trailing-Werte bei regulärem TP, Pump/Dump-Werte
  bei Schutz aus, Multiplikatoren bei weniger als zwei MOs (seit O3; live gefunden: Mit einer MO füllten 50 Varianten,
  die sich nur dort unterschieden, die Rangliste, und ein Betrags-Multiplikator über 2 kostete die Martingale-Strafe V08).
  Solche Vektoren ergeben dieselbe Konfiguration und werden nur einmal gerechnet.

Was der Validator ablehnt, wird auf dem Gitter repariert:
- Order unter dem Börsenminimum (V02) oder Abdeckung ≥ 100 % → eine MO weniger.
- Isolated-Liquidation vor der letzten MO (V04) → kleinere Abdeckung, dann weniger MOs.
- Stop Loss vor MOs oder hinter der Liquidation (V05) → nächster Gitterwert ohne V05, sonst SL aus.

Nicht Reparierbares bleibt ungültig, z. B. ein Hebel über dem Maximum des Symbols. Ungültige Kandidaten werden gemeldet
und nicht gerechnet. Die Vorlage-Konfiguration ist selbst ein Punkt des Raums und wird immer mitgerechnet.

## 4. Nebenbedingungen und Bewertung

- **Ungültige Kandidaten werden nicht gerechnet:** `DcaConfigValidator` mit Fehlern (V01–V06, z. B. Liquidation vor der
  letzten MO bei Isolated) → verworfen. Warnungen (Cross-V04, V07, V08) → Strafterm statt Ausschluss.
- **Bewertung:** Standard `DefaultBacktestScorer` (Rendite × (1 − Drawdown), Liquidation = letzter Platz). Zusätzlich
  wählbar „max. Gewinn“ (Rendite, Drawdown nur als Grenze) und „min. Drawdown“ (Drawdown bei Mindestrendite).
- **Harte Grenzen** aus dem Dialog: Überschreiten = Ausschluss.
- **Mindestzahl Zyklen** (Standard 10): Wenige Zyklen sind Zufall.
- Immer mitgeführt: Vergleich mit „alles zum Start kaufen/verkaufen und halten“ (`HoldBenchmark`) und die
  Gewinn-gegen-Drawdown-Front (Pareto), damit der Benutzer den Kompromiss selbst wählen kann.

**Umgesetzt (O2, `OptimizationObjective`):**
- Ausgeschlossen werden: liquidierte Läufe, Läufe über den Grenzen (Drawdown, Liquidationsabstand) und Läufe mit
  zu wenigen Zyklen. Auf einem Teil des Zeitraums gilt der entsprechende Teil der Mindestzyklen, aufgerundet: auf
  einem Drittel 4 von 10. Der Grund steht deutsch beim Kandidaten.
- „Ausgewogen“ = Score des `IBacktestScorer`, „max. Gewinn“ = Rendite %, „min. Drawdown“ = −Drawdown % und
  ausgeschlossen unter der Mindestrendite.
- Strafe: je Warnung V04, V05, V07 oder V08 werden 5 % des Betrags vom Score abgezogen. V03 (Hebel) und V06
  (Preisbereich) kosten nichts, weil der Benutzer sie für alle Kandidaten gleich festlegt.
- `Version` (Ziel/Scorer/Strafe) wird mit dem Job gespeichert. Scores verschiedener Versionen sind nicht
  vergleichbar.
- Die Pareto-Front (`ParetoFront`) läuft über die Rangliste: Rendite % gegen Drawdown %, gleiche Punkte bleiben beide.

## 5. Suchverfahren

Alles in C# ohne Pakete (die Bots-Bibliothek bleibt abhängigkeitsfrei), mit festem Zufalls-Seed – gleiche Eingaben,
gleiches Ergebnis.

1. **Streuen:** Latin-Hypercube-Stichprobe über den Suchraum (~40 % des Budgets).
2. **Grob sieben (Successive Halving):** alle Kandidaten auf dem ersten Drittel des Zeitraums, das beste Drittel auf zwei
   Dritteln, das beste Drittel davon auf dem ganzen Zeitraum.
3. **Verfeinern (evolutionär):** aus den Besten durch Mutation (± ein bis zwei Schritte je Parameter) und Kreuzung neue
   Kandidaten, bis das Budget erschöpft ist (~60 % des Budgets).
4. Gleiche Konfiguration (Config-Hash) wird nie zweimal gerechnet (Cache über den `BacktestRunKey`).

Später austauschbar über `IOptimizationStrategy` (z. B. Bayes/TPE).

**Umgesetzt (O2, `DefaultOptimizationStrategy`):**
- **Budget:** Jeder Backtest zählt als ein Lauf, auch einer auf einem Drittel des Zeitraums. Wiederholungen und
  ungültige Kandidaten kosten nichts.
- **Ablauf bei 200 Läufen:** Latin-Hypercube mit 80 Kandidaten (40 % des Budgets, mindestens 6) plus die Vorlage.
  Successive Halving rechnet 81 × ⅓, 27 × ⅔ und 9 × ganz = 117 Läufe; behalten wird jeweils das beste Drittel. Die
  übrigen 83 Läufe sind Verfeinerung. In Rechenzeit sind das 54 Voll-Läufe für Streuen und Sieben gegen 83 fürs
  Verfeinern, also etwa die geplanten 40/60.
- **Verfeinern (`EvolutionaryStrategy`):**
  - Population sind die 8 Besten; Läufe auf dem ganzen Zeitraum stehen vor gekürzten.
  - Eltern per Turnier aus zwei; bei der Hälfte der Kinder Kreuzung je Dimension.
  - 1–3 Mutationen um ±1–2 Gitterschritte.
  - Bekannte Konfigurationen (Config-Hash) werden nie vorgeschlagen.
- **Zufall:** eigener Generator `DeterministicRandom` (xoshiro256**, Startwert über SplitMix64). `System.Random(seed)`
  garantiert keine gleiche Folge über .NET-Versionen. Die ersten Werte sind im Test festgeschrieben.
- **Deterministisch:** Der Runner arbeitet in Batches fester Größe (16), unabhängig von der Thread-Zahl. Ergebnisse
  werden nach Position gesammelt und in Vorschlagsreihenfolge zurückgemeldet. Gleicher Seed ergibt gleiche Kandidaten,
  Ids und Rangliste, mit 1 wie mit 8 Threads (getestet).
- **Cache:** Schlüssel ist der `BacktestRunKey` des Zeitabschnitts. Für den ganzen Zeitraum ist er derselbe wie beim
  normalen Backtest dieser Konfiguration (getestet). Gekürzte Abschnitte schneiden Funding und Mark-Preise am Ende mit
  ab.
- **Abbruch:** Ein abgebrochener Batch wird verworfen; das Ergebnis enthält alle vollständigen Batches mit dem bis
  dahin besten Kandidaten.
- **Fortschritt:** Läufe, Budget, Kandidaten, Bester, verstrichene Zeit und Restzeit (Zeit je Lauf × verbleibende
  Läufe) nach jedem Batch, dazu die neuen Auswertungen des Batches (die App speichert sie).

**Beobachtet in O3 (BTCUSDT Long 10x, 1 Jahr, „Gründlich“, fallender Markt):**
- **Wenige Überlebende:** Successive Halving ließ von 401 Kandidaten nur 9 auf ⅔ und 1 auf den ganzen Zeitraum. Die
  übrigen waren liquidiert oder hatten zu wenige Zyklen. Die Verfeinerung trug fast alles: 589 Läufe, Bester ab etwa
  Lauf 700.
- **Batchgröße:** Probeweise 32 statt 16 dauerte 41 s statt 173 s, der Beste fiel aber von +308 % auf −5 %. Mit halb so
  vielen Batches hat die Verfeinerung nur halb so viele Generationen. Die Batchgröße bleibt deshalb 16.
- **Für O4:** Das Ergebnis hängt stark vom Suchweg ab. Robustheit über mehrere Seeds ist eine Aufgabe für O4 (oder ein
  Grund für „Intensiv“).

## 6. Robustheit gegen Überanpassung

- **Walk-Forward:** Zeitraum in z. B. 4 Abschnitte; auf Abschnitt k optimieren, auf k+1 prüfen. Angezeigt wird das
  Ergebnis im **Prüfabschnitt**; die Rangliste sortiert danach.
- **Mehrere Startzeitpunkte:** DCA hängt am Verlauf; jeder Finalist wird zusätzlich mit 3–5 versetzten Starts gerechnet
  (schlechtester Wert zählt).
- **Keine Liquidation** in irgendeinem Abschnitt oder Startzeitpunkt.
- **Stabilität:** Bevorzugt werden Einstellungen, deren Nachbarn (± ein Schritt je Parameter) ähnlich gut sind –
  Spitzen, die nur mit genau einem Wert funktionieren, fallen zurück.
- Hinweis in der Oberfläche: Die Vergangenheit garantiert nichts; Ergebnisse gelten für Börse, Paar und Zeitraum.

## 7. Rechenaufwand

Gemessen (Release, ARCHITEKTUR §7.2): 30 Tage 1m ≈ 0,22 s, 365 Tage ≈ 1,35 s je Lauf und Kern. `CandleSeries` wird
einmal geladen und von allen Läufen geteilt (parallel getestet, `EightParallelRuns_OnOneSeries_AgreeExactly`).

| Szenario (8 Kerne) | Läufe | Dauer ca. |
|---|---|---|
| 30 Tage, Schnell | 200 | < 10 s |
| 1 Jahr, Gründlich | 1 000 | 3–4 min |
| 1 Jahr, Gründlich + Walk-Forward + Startzeitpunkte | ~1 500 | 5–6 min |
| 3 Jahre, Gründlich | 1 000 | ~10 min |

Beschleunigung (umgesetzt in O1, `BacktestRunOptions`):
- **Nur-Kennzahlen-Modus** (`MetricsOnly`): keine Füllungs-, Zyklus- und Equity-Listen; die Kennzahlen sind bitgleich zum
  vollen Lauf (Test über fünf Konfigurationen, zwei Verläufe, Last- und Mark-Preis).
- **Früher Abbruch:** `MaxDrawdownPct` (Endgrund `DrawdownLimit`, Hinweis „Drawdown-Grenze … erreicht“) und
  `StopAtLiquidation` (Endgrund `Liquidated`; die DCA-Engine stoppt ohnehin selbst) – geprüft nach jeder Kerze.
- Successive Halving (Abschnitt 5) spart den Großteil der Volläufe.

**Gemessen (O1, 26.10.2026, Release, synthetisch 1 Jahr 1m, Standard-Konfiguration, Rechner mit 32 Kernen,
Benchmark-Test `Benchmark_FullVsMetricsOnly_OneYear_SerialAndParallel`):**

| | ein Lauf | 8 parallel auf einer Serie |
|---|---|---|
| voll | 1 028–1 206 ms | 1 622–1 758 ms (≈ 200–220 ms je Lauf) |
| nur Kennzahlen | 999–1 037 ms | 1 605–1 611 ms (≈ 200 ms je Lauf) |
| Halten-Engine (Runner + Venue ohne DCA-Logik) | 581 ms | – |

Folgerung: Der Nur-Kennzahlen-Modus bringt kaum etwas (0–10 %, Schwankung der Messung ±15 %) – die Zeit steckt im
Simulieren selbst: Runner und Venue (Pfad, Auslösungen, Equity und Liquidationspreis je Segment in `decimal`) etwa
0,6 s je Jahr, die DCA-Engine (4 Ereignisse je Kerze) den Rest. Hebel für den Optimierer sind deshalb Parallelität
(8 Läufe ≈ 5× schneller als nacheinander), früher Abbruch und Successive Halving. 1 000 Läufe über 1 Jahr auf 8
Threads ≈ 3,5 min, über 3 Jahre ≈ 10 min – wie in der Tabelle oben geschätzt.

**Gemessen (O2, 26.10.2026):** Budget „Schnell“ (200 Läufe) über 30 Tage synthetisch dauert 4,4–4,8 s. Gemessen im
Test `TheOptimizer_FindsAClearlyBetterConfiguration_ThanTheDefault` (Debug, 32 Kerne). Das liegt unter den
geschätzten < 10 s. Successive Halving spart knapp ein Drittel der Rechenzeit: 137 Voll-Lauf-Äquivalente statt 200.

**Gemessen (O3, 27.10.2026, App, Debug, 16 Kerne mit SMT, 31 Threads):** BTCUSDT Long 10x über 1 Jahr, „Gründlich“
(1 000 Läufe), auf echten Daten mit Mark-Preis und Funding:
- **Dauer:** Die Suche brauchte 2 min 53 s.
- **Gerechnet:** Nur 196 Jahre wurden wirklich simuliert, von höchstens 688 Voll-Lauf-Äquivalenten. 856 Läufe endeten
  vorzeitig, weil der Bot liquidiert und gestoppt wurde.
- **Kosten je Lauf:** Ein Lauf brauchte unter Parallel-Last ~7 s Thread-Zeit je simuliertem Jahr. Insgesamt ergab das
  0,9 s Wanduhr je simuliertem Jahr, Warten auf den langsamsten Lauf jedes Batches eingeschlossen.
- **Parallelität:** Höchstens 16 Läufe gleichzeitig, die Batchgröße begrenzt das.

Die Dauer hängt also stark vom Markt ab. Der Dialog zeigt deshalb eine Spanne
(`OptimizationEfforts.EstimateDuration`):
- **Oberes Ende:** Alle Läufe rechnen ihren ganzen Teil.
- **Unteres Ende:** 25 % davon, wie hier.
- **Beispiele:** Für 1 Jahr „Gründlich“ „ca. 3–10 min“, für 30 Tage „Schnell“ „ca. 3–11 s“.

Nur Desktop; auf Mobilgeräten nicht anbieten.

## 8. Architektur

**Bots-Bibliothek (rein, getestet; Ordner `CryptoManager.Net.Bots/Optimization`, umgesetzt in O2 außer
`WalkForwardPlan`):**

| Baustein | Aufgabe |
|---|---|
| `ParameterSpace` | aus dem Katalog: optimierbare Felder, Suchbereiche, Kategorien; Vektor ↔ `DcaBotConfig` inkl. abgeleiteter Werte (Basis + Nachkauf = Marge, Schritt aus Abdeckung, aktive Orders ≤ Anzahl, Trailing-Abweichung < Auslöser) und Reparatur auf dem Gitter (§3) |
| `IOptimizationStrategy` | `Propose(n)` / `Report(ergebnisse)`; Implementierungen: `LatinHypercube` (Stichprobe), `SuccessiveHalvingStrategy`, `EvolutionaryStrategy`, zusammen `DefaultOptimizationStrategy` (§5) |
| `OptimizationObjective` | `IBacktestScorer` + Grenzen + Strafterme, Ziele aus §4 |
| `WalkForwardPlan` | Abschnitte und versetzte Starts (über `CandleSeries.Slice`, ohne Kopie) – **O4** |
| `OptimizationRunner` | `OptimizationJob` → `OptimizationResult` (alle Auswertungen, Rangliste, Pareto-Front); Batch parallel auf einer Serie, abbrechbar, `OptimizationProgress`, Cache, deterministisch |
| `ParetoFront` | nicht-dominierte Kandidaten (Gewinn gegen Drawdown) |
| `DeterministicRandom` | eigener Zufallsgenerator mit festem Seed (§5) |

Jede Auswertung (`CandidateEvaluation`) enthält alles, was die Datenhaltung unten braucht: Id, Vektor, Zeitabschnitt,
Stufe (`Screening`, `Narrowing`, `Final`, `Refinement`), vollständige Konfiguration, Config-Hash, Lauf-Schlüssel,
Status (gerechnet / ausgeschlossen / ungültig), alle Kennzahlen, Score, Grund und Validator-Codes. Auch ausgeschlossene
und ungültige Auswertungen sind im Ergebnis.

**App (umgesetzt in O3, Details ARCHITEKTUR §7.4 „Nachtrag O3“):**

| Baustein | Aufgabe |
|---|---|
| `OptimizationService` | Daten einmal laden (`BacktestDataStore`), Job im Hintergrund, Ergebnisse speichern |
| Dialog „Optimieren“ (Knopf in der Fußzeile neben „Backtest“) | Eingaben aus Abschnitt 2 |
| Reiter „Optimierung“ in der Bot-Liste | Fortschritt mit Restzeit und bestem Kandidaten; Rangliste (Top 20, Kennzahlen, Prüfabschnitt); Streudiagramm Gewinn/Drawdown mit Pareto-Front; „Ins Panel übernehmen“, „Als Backtest speichern“, „Vergleichen“ |

**Datenhaltung (`bots.db`, Schema 2):**
- `OptimizationJobs`: Vorlage-Konfiguration, Datenquelle und Live-Börse, Symbol, Zeitraum, Suchraum, Annahmen
  (`BacktestSettings`), Ziel und Grenzen, Budget, Strategie, Seed, Engine- und Scorer-Version, Daten-Fingerprint,
  Status, Dauer.
- `OptimizationCandidates`: je Kandidat Config-Hash, **vollständige Konfiguration** (kanonisches JSON, auch die festen
  Felder), Parametervektor inklusive abgeleiteter Werte (Abdeckung, Basis-Anteil), Status (gerechnet / ungültig mit
  Regel-Codes / früh abgebrochen mit Grund), Score, Rang, Pareto-Zugehörigkeit.
- `OptimizationEvaluations`: **jede einzelne Auswertung** eines Kandidaten – Stufe (Sieben, Verfeinern, Walk-Forward,
  versetzter Start, Nachbar), Zeitabschnitt von–bis, **alle Kennzahlen** (`BacktestMetrics` vollständig, nicht nur der
  Score), „Halten“-Vergleich, Abbruchgrund, Rechenzeit.
- `OptimizationSegments`: Marktmerkmale je Zeitabschnitt (Rendite und Drawdown von „Halten“, Volatilität, Trend,
  Funding-Summe) – damit eine Auswertung über mehrere Jobs erkennen kann, welche Einstellungen in welcher Marktlage
  funktionieren.
- Vollständige Läufe (`BacktestRuns` mit Füllungen und Equity) nur für die Top-Kandidaten.

**Umgesetzt (O3):**
- **Schema:** Schema 2 mit genau diesen vier Tabellen.
- **„Halten“:** Der „Halten“-Vergleich steht je Zeitabschnitt in `OptimizationSegments`, nicht je Auswertung.
  Richtung, Hebel, Margin-Modus und Marge sind fest, also ist er für alle Kandidaten eines Jobs gleich.
- **Vollständige Läufe:** Sie entstehen erst, wenn ein Kandidat der Rangliste gespeichert oder verglichen wird.
- **Rangliste:** Sie zeigt 20 verschiedene Ergebnisse (gleiche Kennzahlen = „×n“).

Größe gemessen: 1 000 Auswertungen ergeben einen Export von 2,2 MB CSV bzw. 4,9 MB JSONL.

Größe: ~2 KB je Auswertung → ein Job mit 3 000 Läufen ≈ 6 MB.

### 8.1 Auswertung mit einer KI

Alle Auswertungen bleiben gespeichert, auch die verworfenen – gerade sie zeigen, welche Bereiche schlecht sind.
- **Export** je Job oder über alle Jobs: JSONL (eine Zeile je Auswertung, Konfiguration und Kennzahlen ausgeschrieben)
  und CSV (flach, eine Spalte je Parameter und Kennzahl), dazu eine Schema-Beschreibung (Spalten, Einheiten, Bedeutung)
  in derselben Datei bzw. daneben. Damit lassen sich die Daten ohne App-Wissen auswerten.
  **Umgesetzt (O3):** `OptimizationExport` schreibt drei Dateien nach Downloads.
  - **Spalten:** `job.*`, `eval.*`, `p.*` (tatsächlicher Parameterwert, leer ohne Wirkung), `m.*` (Kennzahlen), `seg.*`
    (Marktmerkmale und „Halten“ des Abschnitts).
  - **JSONL:** zusätzlich `config` und `metrics` als Objekte.
  - **CSV:** zusätzlich `config_json`. RFC 4180 mit dem Listentrennzeichen des Systems, Dezimalpunkt „.“, UTF-8 mit BOM.
  - **Schema:** `.schema.json` beschreibt Name, Typ, Einheit und Bedeutung je Spalte.
  - **Test:** Import der Konfiguration einer Zeile ergibt ihren Config-Hash (CSV mit „,“ und „;“, JSONL).
- Die Ergebnisse sind reproduzierbar: Job-Daten + Config-Hash ergeben den `BacktestRunKey`.
- Vorschläge einer KI kommen später als **Kandidaten** zurück und werden wie alle anderen per Backtest geprüft
  (E10: KI berät, entscheidet nie selbst).

Später kann derselbe Kern auf dem Server oder in einem CLI-Worker laufen (Bots-Bibliothek ist host-unabhängig).

## 9. Voraussetzungen und Reihenfolge

| Schritt | Inhalt |
|---|---|
| O0 | Datenbasis: immer Binance-Kerzen aus den Zip-Dateien, Zeitraum bis 5 Jahre, Regeln und Gebühren der gewählten Börse, Liquidation auf dem Mark-Preis ([RECHERCHE_Historische-Kursdaten.md](RECHERCHE_Historische-Kursdaten.md) §5; Prompts D1–D3) |
| O1 | Runner: Nur-Kennzahlen-Modus, früher Abbruch; Suchbereiche im Parameterkatalog – **umgesetzt 26.10.2026** |
| O2 | Optimierer-Kern in Bots (Abschnitt 8) mit Tests: Vektor ↔ Konfiguration, Strategien deterministisch, Cache, Abbruch – **umgesetzt 26.10.2026** |
| O3 | App: `OptimizationService`, Dialog, Reiter mit Rangliste und „Ins Panel übernehmen“ – **umgesetzt 27.10.2026** |
| O4 | Robustheit: Walk-Forward, versetzte Starts, Stabilität, Pareto-Ansicht |
| O5 | Später: Indikator-Bedingungen als Parameter ([RECHERCHE_TradingView-Indikatordaten.md](RECHERCHE_TradingView-Indikatordaten.md)) |

Prompts für die Umsetzung: [CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md](CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md)
(O1–O4; O5 = I1–I4).

## 10. Offene Entscheidungen

Vorgaben, bis anders entschieden: siehe Tabelle im Kopf der Prompt-Datei (Ziel „Ausgewogen“, Hebel fest, 200/1 000/3 000
Läufe, mindestens 10 Zyklen, keine Presets).

- Standard-Ziel: „Ausgewogen“ (heutiger Score) oder ein anderes Maß (z. B. annualisierte Rendite / max. Drawdown)?
- Soll der Optimierer auch den **Hebel** vorschlagen dürfen (Option), oder bleibt er immer fest?
- Budget-Stufen und Standard-Mindestzahl Zyklen.
- Ob optimierte Konfigurationen als **Presets je Symbol** gespeichert werden (ARCHITEKTUR §9.1 „Presets als Daten“).
