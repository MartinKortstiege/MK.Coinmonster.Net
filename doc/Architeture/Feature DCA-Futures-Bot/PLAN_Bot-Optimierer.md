# Plan: Automatischer Bot-Optimierer

Stand 25.10.2026. Plan, nichts umgesetzt. Konkretisiert ARCHITEKTUR §9.2 (Zielbild Stufe 3, „Automatische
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

## 4. Nebenbedingungen und Bewertung

- **Ungültige Kandidaten werden nicht gerechnet:** `DcaConfigValidator` mit Fehlern (V01–V06, z. B. Liquidation vor der
  letzten MO bei Isolated) → verworfen. Warnungen (Cross-V04, V07, V08) → Strafterm statt Ausschluss.
- **Bewertung:** Standard `DefaultBacktestScorer` (Rendite × (1 − Drawdown), Liquidation = letzter Platz). Zusätzlich
  wählbar „max. Gewinn“ (Rendite, Drawdown nur als Grenze) und „min. Drawdown“ (Drawdown bei Mindestrendite).
- **Harte Grenzen** aus dem Dialog: Überschreiten = Ausschluss.
- **Mindestzahl Zyklen** (Standard 10): Wenige Zyklen sind Zufall.
- Immer mitgeführt: Vergleich mit „alles zum Start kaufen/verkaufen und halten“ (`HoldBenchmark`) und die
  Gewinn-gegen-Drawdown-Front (Pareto), damit der Benutzer den Kompromiss selbst wählen kann.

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

Nur Desktop; auf Mobilgeräten nicht anbieten.

## 8. Architektur

**Bots-Bibliothek (rein, getestet):**

| Baustein | Aufgabe |
|---|---|
| `ParameterSpace` | aus dem Katalog: optimierbare Felder, Suchbereiche, Kategorien; Vektor ↔ `DcaBotConfig` inkl. abgeleiteter Werte (Basis + Nachkauf = Marge, Schritt aus Abdeckung, aktive Orders ≤ Anzahl, Trailing-Abweichung < Auslöser) |
| `IOptimizationStrategy` | `Propose(n)` / `Report(ergebnisse)`; Implementierungen: LatinHypercube, SuccessiveHalving, Evolutionary |
| `OptimizationObjective` | `IBacktestScorer` + Grenzen + Strafterme |
| `WalkForwardPlan` | Abschnitte und versetzte Starts (über `CandleSeries.Slice`, ohne Kopie) |
| `OptimizationRunner` | Batch parallel auf einer Serie, abbrechbar, Fortschritt, Cache, deterministisch |
| `ParetoFront` | nicht-dominierte Kandidaten (Gewinn gegen Drawdown) |

**App:**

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

Größe: ~2 KB je Auswertung → ein Job mit 3 000 Läufen ≈ 6 MB.

### 8.1 Auswertung mit einer KI

Alle Auswertungen bleiben gespeichert, auch die verworfenen – gerade sie zeigen, welche Bereiche schlecht sind.
- **Export** je Job oder über alle Jobs: JSONL (eine Zeile je Auswertung, Konfiguration und Kennzahlen ausgeschrieben)
  und CSV (flach, eine Spalte je Parameter und Kennzahl), dazu eine Schema-Beschreibung (Spalten, Einheiten, Bedeutung)
  in derselben Datei bzw. daneben. Damit lassen sich die Daten ohne App-Wissen auswerten.
- Die Ergebnisse sind reproduzierbar: Job-Daten + Config-Hash ergeben den `BacktestRunKey`.
- Vorschläge einer KI kommen später als **Kandidaten** zurück und werden wie alle anderen per Backtest geprüft
  (E10: KI berät, entscheidet nie selbst).

Später kann derselbe Kern auf dem Server oder in einem CLI-Worker laufen (Bots-Bibliothek ist host-unabhängig).

## 9. Voraussetzungen und Reihenfolge

| Schritt | Inhalt |
|---|---|
| O0 | Datenbasis: immer Binance-Kerzen aus den Zip-Dateien, Zeitraum bis 5 Jahre, Regeln und Gebühren der gewählten Börse, Liquidation auf dem Mark-Preis ([RECHERCHE_Historische-Kursdaten.md](RECHERCHE_Historische-Kursdaten.md) §5; Prompts D1–D3) |
| O1 | Runner: Nur-Kennzahlen-Modus, früher Abbruch; Suchbereiche im Parameterkatalog |
| O2 | Optimierer-Kern in Bots (Abschnitt 8) mit Tests: Vektor ↔ Konfiguration, Strategien deterministisch, Cache, Abbruch |
| O3 | App: `OptimizationService`, Dialog, Reiter mit Rangliste und „Ins Panel übernehmen“ |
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
