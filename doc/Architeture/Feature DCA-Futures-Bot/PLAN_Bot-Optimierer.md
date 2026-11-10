# Plan: Automatischer Bot-Optimierer

Stand 27.10.2026. O1–O4 umgesetzt (Runner-Optionen, Suchbereiche, Optimierer-Kern in der Bots-Bibliothek, App mit
Dialog, Reiter, Datenhaltung und Export, Abschnitt 8; Robustheit, Abschnitt 6). Konkretisiert ARCHITEKTUR §9.2 (Zielbild
Stufe 3, „Automatische Parameter-Optimierung“, Story DCA-13) für die App.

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

**Umgesetzt (I4 = O5, `ConditionSlot` in `Optimization/ConditionSearch.cs`): Indikator-Bedingungen.** Die Struktur legt
der User im Panel fest: Art, Indikator, Vergleich bzw. Seite, Gültigkeit einer Kreuzung, Modus der Nachkauf-Bedingung.
Der Optimierer variiert nur Zahlen. Jede Einstiegsbedingung und die Nachkauf-Bedingung der Vorlage bringen Dimensionen
nach den 17 des Katalogs mit:

| Dimension | Werte | Bemerkung |
|---|---|---|
| an/aus | aus, an | aus = Bedingung entfällt; ihre übrigen Werte sind dann ohne Wirkung (gleiche Konfiguration) |
| Intervall | 15m, 1h, 4h (`IndicatorCatalog.TimeframeChoices`) + das der Vorlage | eine Kreuzung mit zweitem Indikator: beide |
| Periode | feste Liste je Indikator (`IndicatorDescriptor.PeriodChoices`) + die der Vorlage: RSI 7/14/21/28, EMA 20/50/100/200, DEMA 10/20/50/100, MACD (12,26,9)/(8,17,9)/(5,35,5), WaveTrend (10,21)/(9,18)/(12,26) | VWAP und Schlusskurs haben keine. MACD-Linie × Signal bzw. WT1 × WT2 variieren gemeinsam; bei EMA 50 × EMA 200 nur der erste, nie auf den zweiten. |
| Wert | Suchbereich je Indikator (`IndicatorDescriptor.ThresholdSearch`) + der der Vorlage: RSI 10–90 (5), WaveTrend −100–100 (10) | nicht für Indikatoren in Preis-Einheiten (EMA, MACD …): deren Größenordnung hängt vom Paar ab |

Ohne MOs entfällt eine Nachkauf-Bedingung (sonst V01). Die Vorlage bleibt ein Punkt des Raums; `ToConfig(FromConfig(c))`
ergibt `c` (getestet über 400 Vektoren mit Schwelle, MACD-Kreuzung und Nachkauf-Bedingung). Die Rangliste zeigt die
gewählten Bedingungen in der Konfigurationsspalte („Einstieg: rsi(21)@4h < 30“). „Abweichung zur Vorlage“ zeigt sie
als Text, der Export in `p.entryConditions` und `p.averagingCondition`.

**Merkmale einmal je Job (`IFeatureContextSource`):**
- `ParameterSpace.FeatureUniverse(template)` sind alle Merkmale, die ein Kandidat irgendwo im Raum lesen kann. Bei
  `rsi(14)@1h < 35` sind das 4 Perioden × 3 Intervalle = 12, eine Kreuzung mit Versätzen entsprechend mehr.
- Der Job lädt die Historie für das längste davon und berechnet sie einmal (`IndicatorMarketContextProvider`, parallel).
- Jeder Lauf liest eine Sicht darauf (`For(features)`), mit denselben Werten und derselben Identität, also demselben
  `RunKey` wie ein Backtest mit diesen Merkmalen über dieselbe Historie.
- „Als Backtest speichern“ rechnet deshalb mit den Merkmalen des Jobs. So liest der Kandidat genau die Werte der
  Optimierung. Eine eigene, kürzere Historie gäbe nach der Aufwärmregel Werte, die nur bis 1e-6 gleich sind.
- **Gemessen:** 12 RSI-Reihen über 1 Jahr + 95 Tage Aufwärmzeit (662 400 Minuten) brauchen 5,3 MiB und 0,4 s. Ein Wert
  liegt je Kerze des Intervalls vor, nicht je Minute; je Minute wären es 182 MiB. Die Meldung des Jobs nennt Zahl und
  Größe.
- **Tests:** Geteilte Merkmale liefern dieselben Auswertungen, Scores und Kennzahlen wie ein Provider je Lauf.
  Deterministisch mit 1 und 8 Threads. Eine Sicht liest dieselben Werte wie ihre Quelle.

**Umgesetzt (Y4 = DCA-19, `DynamicsSlot` in `Optimization/DynamicsSearch.cs`, 10.11.2026): Dynamik-Bausteine.** Jeder
in der Vorlage wirkende Baustein bringt Dimensionen nach denen der Bedingungen mit; ausgeschaltete Bausteine und die
Bedingungen der Bausteine (Impuls, Drehung) sucht er nicht:

| Baustein | Dimensionen (Werte + der der Vorlage) |
|---|---|
| Impuls-Trailing | an/aus, Zeitfenster 5/15/30/60 min, „Impuls ab“ 0,5–5 % (0,5, nur über „Impuls vorbei unter“), Rücklauf 0,2–3 % (0,2); mit Impuls-Bedingung nur an/aus und Rücklauf |
| Wiedereinstieg | an/aus, Rücksetzer 0,5–10 % (0,5), Drehung 0,2–3 % (0,2; immer unter dem Rücksetzer), Zeitlimit aus/1 h/6 h/24 h; mit Drehungs-Bedingung ohne Drehung |

Ausgeschaltet behält ein Baustein die Zahlen der Vorlage (`enabled: false`), also eine Konfiguration. Damit enthält die
Suche statische und dynamische Kandidaten (`cand.variant`). **Statischer Zwilling** (§6): Jeder platzierte dynamische
Finalist wird nach seinen Prüfungen zusätzlich mit `DcaDynamics.ToStatic` auf denselben Teilen gerechnet (Stufe
`StaticTwin`, außerhalb des Budgets, ohne Nachbarn), eine dynamische Vorlage auf ihren beiden Teilen. Rangliste:
Spalten „Statisch“ und „Dynamik-Vorteil“, Karte „Statisch gegen Dynamisch“, Filter nach Variante. Eine Vorlage ohne
wirkende Bausteine sucht genau wie vorher (Test: gleiche Lauf-Schlüssel).

**Abnahme Y4 (10.11.2026, automatisiert: `e2e/maui/02-abnahme-y4.spec.ts`, Job #32):** BTCUSDT Long 2x, Marge 1000 USDT,
Vorlage „Mittelfristig“ mit Impuls-Trailing und Wiedereinstieg, 10.11.2025–09.11.2026, Walk-Forward, Gründlich: 1 404
Läufe in 5 min 42 s.

| | Ergebnis |
|---|---|
| Bester statisch | keiner bewertet: 0 von 109 statischen Kandidaten erreichten den Optimierungsteil. Fast alle schieden im Screening (erstes Viertel) mit „weniger als 3 Zyklen“ aus - die Long-Position blieb im fallenden Markt hängen. Gleich bei nur Impuls-Trailing (0 von 118). |
| Bester dynamisch | Score Suche 34,09, +47,39 %, Drawdown 24,29 %, 83 Zyklen: 3 MOs, Abdeckung 3,5 %, TP 0,55 %, Impuls-Trailing + Wiedereinstieg. Bewertet: 338 von 554 mit beiden Bausteinen, 52 von 168 nur mit Wiedereinstieg. |
| Finalisten | Alle 50 schieden in den Prüfungen aus (Liquidation in einem Abschnitt, zu wenige Zyklen im Prüfabschnitt) - keine Rangliste, daher kein Dynamik-Vorteil der Top 3. |
| Ihre Einstellung | Prüfabschnitt „weniger als 3 Zyklen“. Ihr statischer Zwilling: Prüfwert 6,77, +8,27 %, Drawdown 18,17 % - Dynamik-Vorteil beim Netto −7,2 %. |

Geprüft: Karte, Spalten „Statisch“/„Dynamik-Vorteil“, Filter Statisch/Dynamisch, „Vergleichen“ mit dem Zwilling, keine
Blazor-Fehler. Lesart: In diesem Jahr hat der Wiedereinstieg den Unterschied gemacht (nur damit kamen Kandidaten durch
das erste Viertel). Für die Top-3-Werte braucht es einen Zeitraum/Hebel, in dem Finalisten die Prüfungen bestehen.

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

**Umgesetzt (O4, `Optimization/Robustness.cs`, `OptimizationRunner`):**

Entschieden am 27.10.2026: **Walk-Forward verankert mit Prüfabschnitt.** Es gibt eine Suche, kein Neuoptimieren je
Fold. Sie läuft auf den Abschnitten 1–3 von 4. Die Finalisten werden auf Abschnitt 4 geprüft, den die Suche nie gesehen
hat. Das entspricht dem letzten Fold eines verankerten Walk-Forward. Rollierend mit einer Suche je Fold hätte etwa die
doppelte Rechenzeit gekostet.

| Baustein | Regel |
|---|---|
| `PeriodPart` | jetzt ein Bereich [s/b, e/b) statt nur ein Anfang. Text „1“, „1/3“ (wie gespeichert vor O4) und „3-4/4“ (letztes Viertel). Gekürzt (3/12 = 1/4), Grenzindex aufgerundet: zwei benachbarte Teile teilen ihren Grenzindex, also keine Lücke und keine Überlappung (getestet für 43 200, 43 201, 7 und 1 000 Kerzen). |
| `WalkForwardPlan` | Mit Walk-Forward ist der Optimierungsteil `Main` = Abschnitt 1–3. Successive Halving läuft dann genau auf Abschnitt 1, 1–2 und 1–3, die Verfeinerung auf 1–3. Abschnitte nach Kerzenzahl, über `CandleSeries.Slice` (keine Kopie). Ohne Walk-Forward ist `Main` der ganze Zeitraum wie in O3. |
| Versetzte Starts | `Main`, k/40 seiner Länge später gestartet (k = 1..4, also 2,5–10 %). Bei einem Jahr mit Walk-Forward sind das 7, 14, 21 und 27 Tage. |
| Finalisten | Die besten unterschiedlichen Ergebnisse der Suche (gleiche Kennzahlen zählen einmal), bis 10 bestanden haben. Wer durchfällt, wird durch das nächste Ergebnis ersetzt, höchstens 50 werden versucht. Live gefunden: Alle zehn Besten waren Varianten einer Einstellung, die 20 Tage später gestartet liquidiert wurde. Ohne Ersatz blieb die Rangliste leer. Je Kandidat erst die Prüfungen, die ausschließen (Abschnitte einzeln, Prüfabschnitt, versetzte Starts). Die ~20 Nachbarn nur für die, die bestanden haben. |
| Ausschluss | Liquidation in irgendeinem Abschnitt, versetzten Start oder im Prüfabschnitt. Versetzter Start und Prüfabschnitt zusätzlich über die Grenzen des Jobs (Drawdown, Liquidationsabstand, anteilige Mindestzyklen). Ein einzelner Trainingsabschnitt zählt nur bei Liquidation, denn ein Viertel allein kann wenige Zyklen haben. Grund z. B. „Start 16.11.2025: liquidiert“, „Prüfabschnitt: weniger als 3 Zyklen“. |
| Stabilität (`RobustScore`, Version `r1`) | S = ½ · s₀ + ½ · (1/m) · Σ min(vᵢ, s₀). s₀ ist der schlechteste Score aus eigenem Start und versetzten Starts („der schlechteste Wert zählt“). vᵢ ist der Score von Nachbar i auf `Main`; ein ausgeschlossener Nachbar zählt −\|s₀\| − 1. Ein Nachbar hebt nie (min). Ein Plateau behält s₀, eine Spitze zwischen schlechten Nachbarn verliert bis zur Hälfte. Ungültige Nachbarn zählen nicht. |
| Rangliste | Mit Walk-Forward nach dem **Prüfwert** (Score im Prüfabschnitt), dann Optimierungswert S, dann Id. Ohne Walk-Forward nach S. Ausgeschiedene Finalisten stehen danach mit Grund. Wird der Job in den Prüfungen abgebrochen, gilt die Rangliste der Suche. |
| Versionen | Bewertung im Job: `ScoringVersion` = Ziel/Scorer/Strafe + `r1` + Einstellungen, z. B. `Balanced/1.0/w0.05/r1/wf4/f10of50/s4/n`. Der Backtest-Scorer (`DefaultBacktestScorer` 1.0) bleibt, denn sein Score gespeicherter Backtests ändert sich nicht. |
| Budget | Die Prüfungen laufen zusätzlich zum Budget der Suche. Der Fortschritt zeigt „Läufe / (bisher + geplant)“ und die Phase „Prüfe die Finalisten …“. Ihre Batches sind so groß, wie die Threads erlauben (2 × Threads). Das ist ohne Rückkopplung, das Ergebnis hängt nicht davon ab: gleich mit 1 und 8 Threads (getestet). |

Tests (`RobustnessTests`): Abschnitte lückenlos ohne Überlappung. Der Prüfabschnitt fließt nie in die Suche ein:
Zwei Reihen haben dieselben ersten drei Viertel, im letzten Viertel fällt die zweite um 40 %. Ergebnis: dieselbe Suche,
dieselben ersten Finalisten, nur die Prüfwerte unterscheiden sich. Dazu versetzte Starts (Indizes, Determinismus mit 1 und
8 Threads), Stabilitäts-Score an konstruierten Nachbarn, Ausschlussregeln an konstruierten Auswertungen und die
Schätzung.

Beim Prüfen gefunden und behoben: `AnnualizedPct` warf bei kurzen Läufen mit großem Gewinn einen Überlauf. +400 % in
8 Tagen sind 10³⁰ % im Jahr, das passt in kein `decimal`, und der ganze Backtest brach ab. Über 10¹⁵ % ist die Kennzahl
jetzt null, alle anderen Werte sind bitgleich.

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

**Gemessen (O4, 27.10.2026, App, Debug, 31 Threads), Abnahme:** BTCUSDT Long 10x Cross, Marge 100 USDT, 1 Jahr
27.10.2025–26.10.2026, „Gründlich“, Ziel „Ausgewogen“, mindestens 10 Zyklen. Derselbe Job mit und ohne Walk-Forward.

| | mit Walk-Forward (Job #6) | ohne Walk-Forward (Job #7) |
|---|---|---|
| Suche auf | Abschnitt 1–3 (27.10.2025–27.07.2026) | ganzes Jahr |
| Läufe, Dauer | 1 441 (1 000 Suche + 441 Prüfungen), 2 min 58 s | 1 200 (1 000 + 200), 1 min 41 s |
| Bester der Suche | 1 MO, Abdeckung 8 %, TP 0,5 %, SL 9 %: +220,74 % auf Abschnitt 1–3, Drawdown 53,97 %, 280 Zyklen | 1 MO, Abdeckung 5 %, TP 0,95 %, SL 9 %: +112,33 %, Drawdown 49,81 %, 64 Zyklen |
| Prüfungen | 50 versucht, **5 bestanden**. Die 45 übrigen, alle Varianten des Besten, scheitern am Start 16.11.2025 (liquidiert oder weniger als 7 Zyklen). | 50 versucht, **keiner bestanden**. Alle scheitern am Start 14.11.2025 mit weniger als 10 Zyklen. |
| Rang 1 | 1 MO, Abdeckung 8,5 %, TP 0,5 %, SL 9 %: Abschnitt 1–3 +85,35 %, Drawdown 58,98 %. **Prüfwert 23,82** (Abschnitt 4: +26,55 %, Drawdown 10,29 %). Optimierungswert −166,89, ein versetzter Start verlor stark. | – |
| Ränge 2–5 | Prüfwert 22,82 / 21,58 / 21,57 / 16,75 (Abschnitt 4: +25,33 / +24,06 / +24,06 / +18,95 %) | – |

Gegenprobe mit normalen Backtests:
- **Letzte 90 Tage (29.07.–26.10.2026, etwa Abschnitt 4):**
  - Rang 1 mit Walk-Forward: +27,46 %, Drawdown 10,22 %. Passt zum gespeicherten Prüfwert auf dem genauen Abschnitt
    (+26,55 %, ab 27.07. 18:00).
  - Bester ohne Walk-Forward: +82,4 %. Er hat diese Tage aber in seiner Suche gesehen.
- **Ganzes Jahr, Rang 1 mit Walk-Forward:** wieder +85,35 %. Der Bot stoppt am 03.06.2026 an seinem Stop Loss (letzter
  Zyklus −90,91 USDT, Aktion „Bot stoppen“). Danach handelt er nicht mehr.

Folgerung:
- **Die Besten der Suche sind Startglück.** In diesem fallenden Jahr hängen sie stark vom Startzeitpunkt ab: 18–20 Tage
  später gestartet werden sie liquidiert oder bleiben in der Position stecken. Die versetzten Starts fangen das ab,
  mit und ohne Walk-Forward.
- **Was übrig bleibt, ist dieselbe Familie mit kleinen Unterschieden** (Abdeckung 8,5 statt 8 %). Sie verdient im
  ungesehenen letzten Viertel 19–27 % bei rund 10 % Drawdown. Ihr Schutz ist ein Stop Loss von 9 %: bei 10x etwa −90 %
  der Marge, danach stoppt der Bot.
- **Ohne Walk-Forward gibt es keine Prüfung auf ungesehenen Daten.** Die Gegenprobe auf den letzten 90 Tagen (+82 %)
  überschätzt, denn die Suche kannte diese Tage.

**Gemessen (I4, 27.10.2026), Abnahme:** derselbe Job wie #6 (mit Walk-Forward), aber mit der Einstiegsbedingung
`rsi(14)@1h < 35` in der Vorlage. Der Optimierer variiert an/aus, Intervall 15m/1h/4h, Periode 7/14/21/28 und Wert
10–90. Vergleich: Job #6 ohne Bedingung (die Suche ohne Bedingung ist seit I4 unverändert und deterministisch).

| | ohne Bedingung (Job #6) | mit `RSI@… < x` (Job #8) |
|---|---|---|
| Läufe, Dauer | 1 441, 2 min 58 s | 1 400, **17 min 04 s** |
| Bester der Suche (Abschnitt 1–3) | 1 MO, Abdeckung 8 %, TP 0,5 %, SL 9 %: +220,74 %, DD 53,97 %, 280 Zyklen | 5 MOs, Abdeckung 29,9 %, Trailing 1,2/0,95 %, SL aus, **Einstieg `rsi(28)@4h < 30`**: +44,92 %, DD 63,33 %, 10 Zyklen |
| Prüfungen | 5 von 50 bestanden, Prüfwert bis 23,82 (Abschnitt 4: +26,55 %) | **keiner** von 50 bestanden: alle mit „Start 23.11.2025: weniger als 7 Zyklen“ |
| Merkmale | – | 12 RSI-Reihen, einmal berechnet, 5,3 MB |

Folgerung:
- **Die Bedingung lenkt die Suche auf seltene Einstiege.** Sie wurde fast immer eingeschaltet gelassen und auf
  4h/28/30 verschärft. Dazu kommt eine breite Leiter ohne Stop Loss. Diese Kombination übersteht den Kursrutsch Ende
  2025 ohne Liquidation, macht aber nur 10 Zyklen in neun Monaten.
- **Zu wenige Zyklen für die Absicherung.** Ein späterer Start schafft die anteiligen Mindestzyklen (7) nicht mehr.
  Mit dieser Grenze bleibt die Rangliste leer. Mit weniger Mindestzyklen oder ohne Bedingung bleiben Kandidaten übrig
  (Job #6).
- **Rechenzeit ×5,7.** Kandidaten mit Bedingung werden selten früh liquidiert und rechnen ihren ganzen Teil. Ohne
  Bedingung endeten in diesem Jahr die meisten Läufe nach wenigen Wochen. Die Merkmale selbst kosten fast nichts
  (einmal 0,4 s).

Die Schätzung im Dialog („Gründlich“ mit Prüfungen: 5–13 min) liegt deutlich über den gemessenen 1:41–2:58 ohne
Bedingung und unter den 17 min mit Bedingung. Die Spanne nimmt 25 % früh endende Läufe an. Die
Prüfungen laufen mit 2 × Threads je Batch, nicht mit höchstens 16 Läufen gleichzeitig wie die Kalibrierung. Offen:
Mit Bedingungen sollte die Schätzung kaum frühe Abbrüche annehmen.

Die Dauer hängt also stark vom Markt ab. Der Dialog zeigt deshalb eine Spanne
(`OptimizationEfforts.EstimateDuration`):
- **Oberes Ende:** Alle Läufe rechnen ihren ganzen Teil.
- **Unteres Ende:** 25 % davon, wie hier.
- **Beispiele:** Für 1 Jahr „Gründlich“ „ca. 3–10 min“, für 30 Tage „Schnell“ „ca. 3–11 s“.

Nur Desktop; auf Mobilgeräten nicht anbieten.

## 8. Architektur

**Bots-Bibliothek (rein, getestet; Ordner `CryptoManager.Net.Bots/Optimization`, umgesetzt in O2, `WalkForwardPlan` in O4):**

| Baustein | Aufgabe |
|---|---|
| `ParameterSpace` | aus dem Katalog: optimierbare Felder, Suchbereiche, Kategorien; Vektor ↔ `DcaBotConfig` inkl. abgeleiteter Werte (Basis + Nachkauf = Marge, Schritt aus Abdeckung, aktive Orders ≤ Anzahl, Trailing-Abweichung < Auslöser) und Reparatur auf dem Gitter (§3) |
| `IOptimizationStrategy` | `Propose(n)` / `Report(ergebnisse)`; Implementierungen: `LatinHypercube` (Stichprobe), `SuccessiveHalvingStrategy`, `EvolutionaryStrategy`, zusammen `DefaultOptimizationStrategy` (§5) |
| `OptimizationObjective` | `IBacktestScorer` + Grenzen + Strafterme, Ziele aus §4 |
| `WalkForwardPlan` | Abschnitte, Prüfabschnitt und versetzte Starts (über `CandleSeries.Slice`, ohne Kopie) – O4, mit `RobustnessSettings`, `RobustScore`, `CandidateRobustness` (Abschnitt 6) |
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

**Umgesetzt (O4):**
- **Schema 3:** Nur Spalten ergänzt, gespeicherte Jobs bleiben lesbar.
  - `OptimizationJobs.RobustnessJson` und `MainPart` (Optimierungsteil, z. B. „3/4“).
  - Je Finalist in `OptimizationCandidates`: `IsFinalist`, `OptimizationScore`, `TestScore`, `TestEvaluationId`,
    `WorstStartScore`, `NeighborScore`, `Neighbors`, `RobustReason`.
  - `WholeScore` und `WholeEvaluationId` meinen seitdem den Optimierungsteil.
- **Auswertungen:** Jede Walk-Forward-, Prüf-, Startversatz- und Nachbar-Auswertung ist eine eigene Zeile in
  `OptimizationEvaluations`, mit Stufe `WalkForward`/`Test`/`StaggeredStart`/`Neighbor`, Teil und von/bis.
  `OptimizationSegments` hat Marktmerkmale und „Halten“ für jeden Teil (`WalkForwardPlan.Parts`).
- **Export `optimization-export-2`:** neue Stufen, Teil-Format „s-e/b“, Spalten `cand.finalist`,
  `cand.optimizationScore`, `cand.testScore`, `cand.worstStartScore`, `cand.neighborScore`, `cand.neighbors`,
  `cand.exclusion`.
- **Dialog:** Abschnitt „Absicherung“ mit Schalter „Walk-Forward: auf ¾ optimieren, auf dem letzten Viertel prüfen“
  (Vorgabe an). Die versetzten Starts und Nachbarn laufen immer. Die Schätzung enthält die Prüfungen.
- **Reiter:**
  - **Streudiagramm** „Netto-Gewinn gegen Drawdown“ (SVG wie die Equity-Kurve): alle Kandidaten des Optimierungsteils,
    die Pareto-Front verbunden, Finalisten umrandet, die ersten 10 Ränge beschriftet. Ein Klick wählt den Kandidaten:
    eine Leiste darüber mit Kennzahlen, „Ins Panel übernehmen“, „Als Backtest speichern“ und „Vergleichen“. Das geht
    auch außerhalb der Rangliste, die Zeile in der Rangliste wird markiert.
  - **Rangliste:** Spalten „Prüfwert“ (mit Netto und Drawdown im Prüfabschnitt), „Optimierungswert“ (ⓘ: s₀, Nachbarn)
    und „Score Suche“. Die Kennzahlen-Spalten sagen „(Abschnitt 1–3 von 4)“. Ausgeschiedene Finalisten sind blass und
    haben ihren Grund.
- **„Als Backtest speichern“** rechnet weiter den ganzen Zeitraum. Die Warnung „Kennzahlen weichen von der Rangliste
  ab“ gilt nur noch für Jobs ohne Walk-Forward, denn mit ihm deckt die Rangliste nur Abschnitt 1–3 ab.

**Umgesetzt (28.10.2026, Wünsche nach O4/I4; Details ARCHITEKTUR §7.4 „Nachtrag 2026-10-28“):**
- **„Ihre Einstellung“:** `OptimizationJob.CompareTemplate` rechnet die Vorlage exakt (Stufe `Template`, außerhalb
  des Budgets, vor der Suche) auf dem Optimierungsteil und im Prüfabschnitt. Die Rangliste zeigt sie oben angeheftet,
  das Streudiagramm als gelbes Quadrat. Sie tritt in der Rangliste an, die Suche lernt nicht von ihr.
- **Schema 4:** `OptimizationCandidates.IsTemplate`.
- **Beste je MO-Anzahl** und **Filter nach MO-Anzahl** über der Rangliste. Gemeldet wurde: „Es gewinnen immer nur
  MO = 0“. Gefiltert stehen auch Kandidaten ohne Robustheitsprüfung in der Liste. Nur Finalisten haben Prüf- und
  Optimierungswert.
- **Export:** gleiches Format, Stufe `Template` ergänzt (`eval.stage`).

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
| O4 | Robustheit: Walk-Forward, versetzte Starts, Stabilität, Pareto-Ansicht – **umgesetzt 27.10.2026** |
| O5 | Indikator-Bedingungen als Parameter ([RECHERCHE_TradingView-Indikatordaten.md](RECHERCHE_TradingView-Indikatordaten.md)) – **umgesetzt als I4, 27.10.2026** (Abschnitt 3) |

Prompts für die Umsetzung: [CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md](CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md)
(O1–O4; O5 = I1–I4).

## 10. Offene Entscheidungen

Vorgaben, bis anders entschieden: siehe Tabelle im Kopf der Prompt-Datei (Ziel „Ausgewogen“, Hebel fest, 200/1 000/3 000
Läufe, mindestens 10 Zyklen, keine Presets).

- Standard-Ziel: „Ausgewogen“ (heutiger Score) oder ein anderes Maß (z. B. annualisierte Rendite / max. Drawdown)?
- Soll der Optimierer auch den **Hebel** vorschlagen dürfen (Option), oder bleibt er immer fest?
- Budget-Stufen und Standard-Mindestzahl Zyklen.
- Ob optimierte Konfigurationen als **Presets je Symbol** gespeichert werden (ARCHITEKTUR §9.1 „Presets als Daten“).
