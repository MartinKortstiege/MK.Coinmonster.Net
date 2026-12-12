# Claude Code Prompts: Dynamischer DCA-Bot (Bausteine, Levels, Vergleich statisch/dynamisch)

Stand 28.10.2026, nach Release 2026.10.28.1146. Ergänzt `CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md`
(D0–I4, alle umgesetzt). Grundlage sind die Konzepte ARCHITEKTUR §9.7 (Impuls-Trailing am TP, Wiedereinstieg nach
Rücksetzer) und §9.8 (TP/SL an VWAP- und POC-Levels, Einstand bei RR 1:1) mit den Entscheidungen vom 28.10.2026.
Ziel des Benutzers: Jede Optimierung des Bot-Verhaltens ist **ein- und ausschaltbar**. Der Optimierer zeigt bei den
Finalisten **statisch gegen dynamisch**, damit der Benutzer entscheiden kann, wie er einen Bot laufen lässt.

**Basis-Dokumente** (Ordner `doc/Architeture/Feature DCA-Futures-Bot/`):
- `FEATURE_DCA-Futures-Bot_Userstories.md` Abschnitt 7: DCA-16 bis DCA-24, ein Prompt je Story
- `ARCHITEKTUR_DCA-Futures-Bot.md`: E1, E2, §4, §5.3/§5.4/§5.7, §6, §9.4–§9.8
- `PLAN_Bot-Optimierer.md`: §3 (Suchraum, Bedingungs-Slots), §6 (Robustheit), §8 (Datenhaltung)
- `doc/AI/Architecture.md`, Abschnitt „DCA bots“: **Pflichtlektüre jeder Session**

**Reihenfolge:**

```
Y0 ─► Y1 ─► Y2 ─► Y3 ─► Y4 ─► Y5 ─► Y6 ─► Y7 ─► Y8
                               │
                               └──────────────► Y9 (braucht Y5; Y6 für die RR-Prüfung)
```

| Prompt | Story | Inhalt |
|---|---|---|
| Y0 | – | Kontext & Plan, nichts implementieren |
| Y1 | DCA-16 | Grundlage: Block `dynamics`, Hauptschalter, effektive Konfiguration, Lauf-Schlüssel, Panel-Bereich |
| Y2 | DCA-17 | Impuls-Trailing am TP |
| Y3 | DCA-18 | Wiedereinstieg nach Rücksetzer |
| Y4 | DCA-19 | Optimierer: Bausteine im Suchraum, statischer Zwilling je Finalist, Vergleich |
| Y5 | DCA-20 | Levels: Volumenprofil, POC Tag/Woche, Anchored VWAP ohne Blick in die Zukunft |
| Y6 | DCA-21 | TP am Level, RR-Startprüfung |
| Y7 | DCA-22 | SL am Level, Einstand bei RR 1:1 mit Level-Nachziehen |
| Y8 | DCA-23 | Option „Leiter bis zum Level“ |
| Y9 | DCA-24 | Einstieg nach Level-Retest |

- **Y4 kommt bewusst früh:** Schon mit den ersten zwei Bausteinen lässt sich prüfen, ob „dynamisch“ etwas bringt.
  Jeder spätere Baustein (Y6–Y9) trägt seine Suchdimensionen über die Mechanik aus Y4 selbst ein und erscheint
  automatisch im Vergleich.
- **Y6/Y7 vor Y5** sind möglich, mit den vorhandenen VWAPs (Tag/Woche/Monat). POC und Anchored VWAPs kommen dann
  nachträglich als weitere Level-Familien dazu.
- **Unabhängig von Stufe 2:** Server-Code wird nicht geändert. Jede Engine-Änderung gilt automatisch auch live (E1). Was
  der Live-Adapter zusätzlich braucht (nachgeführte Stops, Drosselung), wird in ARCHITEKTUR §8 notiert.

**Regeln für jede Session** – wie in den bisherigen Prompt-Dateien, zusätzlich:
- **Nicht committen**, der User committet selbst (Release-Commits über den Skill `release-commit`). Die Bibliotheken
  (Bots, Bots.Indicators, Indicators, Trading) haben kein Versionsschema. CoinMonsterMaui.Net bekommt seine
  Versionsnummer beim Release-Commit (gleiche Nummer wie Server und Web-UI, siehe Skill `release-commit`).
- Jede Änderung **live in der App prüfen** (Skill `run-coinmonstermaui`). `AppSettings.json` vorher sichern und danach
  zurückspielen. Nie eine Order im TRADE-Panel absenden, nie einen Server starten. Testläufe bleiben in `bots.db`,
  dem User melden, nicht löschen.
- **CryptoManager.Net.Bots bleibt ohne Paket- und Projektverweise (E2).** Rechnungen mit Kerzen (Volumenprofil,
  Anchored VWAP) gehören nach `CryptoManager.Net.Indicators` und werden über `CryptoManager.Net.Bots.Indicators` geliefert.
- **Schema-Version 2 (entschieden 28.10.2026):** Y1 hebt `DcaConfigSchema.CurrentVersion` auf 2. Das ändert **einmal**
  alle Config-Hashes und Lauf-Schlüssel. Der User hat das freigegeben, weil es nur Testläufe gibt. v1-Konfigurationen
  werden beim Lesen auf v2 gehoben (Upgrade-Schritt v1 → v2 ohne Bausteine). Eine ältere App oder ein Server ohne v2
  lehnt v2-Konfigurationen ab, statt die Bausteine still zu ignorieren.
- **Ab v2 gilt wieder:** Eine Konfiguration ohne aktiven Baustein behält Config-Hash und Lauf-Schlüssel. Ein
  ausgeschalteter Baustein ändert den Lauf-Schlüssel nicht. Neue Felder sind optional, null = bisheriges Verhalten.
- **Kein Blick in die Zukunft:** Jeder Level- und Impuls-Wert gilt erst ab dem Schluss der Kerze, die ihn bestimmt.
  Jeder neue Wert bekommt einen Test „Wert zur Zeit T ändert sich nicht, wenn Kerzen nach T fehlen“.
- Wer das Engine-Verhalten ändert, erhöht `DcaEngine.EngineVersion` (heute `1.2.0`). Alle Lauf-Schlüssel ändern sich
  damit, gespeicherte Läufe werden für gleiche Eingaben neu gerechnet. Das gehört in die Doku.
- **Hilfe mitziehen:** Kapitel 9 der Hilfe (`Pages/Help.razor`, „Geplant“) beschreibt die Bausteine als geplant.
  Sobald einer umgesetzt ist, wird sein Teil zu einer echten Beschreibung im passenden Kapitel. Die
  „Geplant“-Kennzeichnung fällt für diesen Teil weg, Screenshots über `ss-at` (Skill).
- Jeder Baustein schreibt sein Ergebnis in ARCHITEKTUR §7.4 (Nachtrag mit Messwerten) und markiert den Prompt hier als
  „Umgesetzt <Datum>“.

**Entscheidungen und Vorgaben** (gelten, bis der User etwas anderes sagt):

| Frage | Festlegung |
|---|---|
| Schaltbarkeit | **Entschieden 28.10.:** Jeder Baustein einzeln ein/aus, dazu ein Hauptschalter „Statisch/Dynamisch“. Ausgeschaltete Bausteine behalten ihre Einstellungen. |
| Vergleich im Optimierer | **Entschieden 28.10.:** bei den Finalisten statisch gegen dynamisch (statischer Zwilling je dynamischem Finalisten, DCA-19) |
| Impuls-Erkennung | **Entschieden 28.10.:** Momentum (Anstieg in W Minuten) als Vorgabe, Indikator-Bedingung wählbar |
| MOs während des Impuls-Ritts | **Entschieden 28.10.:** stornieren |
| Zeitlimit beim Wiedereinstieg | **Entschieden 28.10.:** weiter warten (Vorgabe), „normal starten“ wählbar |
| POC-Ranges | **Entschieden 28.10.:** zuerst automatisch Tag und Woche (Vorperiode); Monat und letzte Schwankung später; keine von Hand gezogenen Ranges |
| Leiter | **Entschieden 28.10.:** „Leiter bis zum Level“ als Option, Vorgabe feste Leiter |
| RR | **Entschieden 28.10.:** `rrMin` einstellbar (Vorgabe 2); „kein Zyklusstart“ und Prozent-Ersatz beide einstellbar |
| Nach dem Einstand | **Entschieden 28.10.:** SL knapp unter ein Level zwischen Einstieg und Kurs, sonst Einstand plus kleiner Puffer; das Impuls-Trailing am TP bleibt |
| Konfigurationsort | Block `DcaBotConfig.Dynamics` mit einem Unterblock je Baustein (ersetzt die Feldlagen in §9.7 D/§9.8 F, Y1 passt die Konzepte an) |
| Boden beim Impuls-Ritt | **Entschieden 28.10.:** TP minus Puffer, Puffer einstellbar, Vorgabe 0,3 % (0 % = genau am TP) |
| Kein Level mit RR ≥ rrMin | **Entschieden 28.10.:** Vorgabe „kein Zyklusstart“, Prozent-TP/-SL als Ersatz wählbar |
| Nachziehen nach dem Einstand | **Entschieden 28.10.:** fortlaufend - der SL rückt unter jedes weitere brauchbare Level nach, nie zurück |
| `minGap` und Einstands-Puffer | **Entschieden 28.10.:** 0,3 % (Mindestabstand Level–Kurs) und 0,1 % (über Einstand plus Gebühren) |
| Schema-Version | **Entschieden 28.10. (nach Y0):** Y1 hebt sie auf 2; alle Hashes und Lauf-Schlüssel ändern sich einmal (nur Testläufe vorhanden) |
| Ausstieg über Boden/Einstand | **Entschieden 28.10. (nach Y0):** zählt als Gewinnmitnahme mit eigenem Schließgrund, nicht als Stop Loss; „Nach Stop Loss: Bot stoppen“ greift nicht |
| Hash bei ausgeschalteten Bausteinen | **Entschieden 28.10. (nach Y0):** Die gespeicherte Konfiguration behält sie (ihr Config-Hash enthält sie), der Lauf-Schlüssel nutzt nur die wirksame Konfiguration |
| Y5 | **Entschieden 28.10. (nach Y0):** geteilt in Y5 (Volumenprofil, POC Tag/Woche) und Y5b (Anchored VWAP ATH/Swing mit 1h-Dateien aus dem Archiv) |

**Offene Fragen:** keine (alle am 28.10.2026 entschieden). Neue Fragen aus Y0 kommen hierher.

---

## Prompt Y0 — Kontext & Plan

```
Kontext: Repository CryptoManager.Net. Stufe 1 und Stufe 3 Teil 1 (D1–D3, O1–O4, I1–I4) sind
umgesetzt, Release 2026.10.28.1146. Geplant ist der dynamische DCA-Bot: schaltbare Bausteine
(Impuls-Trailing am TP, Wiedereinstieg nach Rücksetzer, TP und SL an VWAP-/POC-Levels, Einstand
bei RR 1:1, Leiter bis zum Level, Level-Retest) und im Optimierer der Vergleich statisch gegen
dynamisch bei den Finalisten.

Lies vollständig (Ordner doc/Architeture/Feature DCA-Futures-Bot/):
- CLAUDE_CODE_PROMPTS_Dynamischer-DCA-Bot.md (alle Prompts, Regeln, Vorgaben, offene Fragen)
- FEATURE_DCA-Futures-Bot_Userstories.md Abschnitt 7 (DCA-16 bis DCA-24)
- ARCHITEKTUR_DCA-Futures-Bot.md: E1, E2, §4, §5.3, §5.4, §5.7, §6, §9.4–§9.8
- PLAN_Bot-Optimierer.md §3, §6, §8
- doc/AI/Architecture.md, Abschnitt "DCA bots"

Verschaffe dir danach einen Überblick im Code:
- CryptoManager.Net.Bots: Dca/* (DcaBotConfig, DcaConfigSchema, DcaConfigValidator, DcaPlanner,
  DcaPriceRules, DcaEngine, DcaEngineStep, DcaConfigEditor), Gates/*, Features/*,
  Backtesting/* (BacktestRunner, SimulatedVenue, BacktestRunKey, BacktestMetrics),
  Optimization/* (ParameterSpace, ConditionSearch, OptimizationRunner, Robustness)
- CryptoManager.Net.Bots.Indicators, CryptoManager.Net.Indicators/IndicatorMath.cs
- CoinMonsterMaui.Net: Components/Bots/*, Data/BotStore*.cs, Services/Bots/*, Pages/Bots.razor(.cs),
  Pages/Help.razor

Aufgabe: NICHTS implementieren. Fasse in höchstens 15 Zeilen zusammen:
1. wie du Y1–Y9 schneidest und was du anders schneiden würdest,
2. wo die Konzepte (§9.7, §9.8) und der Code nicht zusammenpassen (z. B. nativer Stop neben
   einem aktiven SL, Lage der Konfigurationsfelder, Intrabar-Modell),
3. welche zusätzlichen Fragen du vor Y1 beantwortet haben möchtest (die bisherigen sind alle
   entschieden, siehe Tabelle).
Warte danach auf mein OK.
```

---

## Prompt Y1 — Grundlage: Dynamik-Bausteine schaltbar, Modus „Statisch“/„Dynamisch“

Umgesetzt 28.10.2026 (committet); Ergebnis in ARCHITEKTUR §4.2 und doc/AI/Architecture.md („How to add a
dynamics block“).
- `DynamicsSettings` und `DcaDynamics` (Effective, ToStatic, IsDynamic, ActiveBlocks, RunHash) sind gebaut, die Liste
  `Blocks` ist noch leer.
- Config-Schema 2 mit Upgrade von v1; `bots.db` Schema 5 schreibt die gespeicherten Konfigurationen neu.
- Tests: 333 Bots (7 neu), 62 Brücke, 36 Charts.
- **Abweichung:** Panel-Bereich „Dynamik“, Anzeige „Statisch/Dynamisch“ und Filter kommen mit Y2. Ohne Baustein gibt es
  nichts zu schalten oder zu unterscheiden, und die Teile wären in der App nicht prüfbar.
- **Live geprüft:**
  - Die Migration schrieb die 4 gespeicherten Konfigurationen als v2.
  - Eine geladene Konfiguration rechnet unter ihrem Namen, die Hash-Verknüpfung stimmt also. Der erste Lauf wurde neu
    gerechnet, der zweite kam „aus Speicher“.
  - Ein Lauf vom 25.10. öffnet unverändert.
  - Danach wurden auf Wunsch des Users alle 54 Backtest-Läufe und alle 22 Optimierungs-Jobs gelöscht. Die
    Konfigurationen und `backtest.db` blieben.
- **Dabei gefunden und behoben:** „Konfiguration ins Panel laden“ einer anderen Paarung wechselte Chart und Markt nicht.
  Der Fehler bestand seit P7: Das Panel zeigte z. B. BTCUSDT, rechnete aber mit Preis und Regeln von NEAR.

```
Kontext: Repository CryptoManager.Net, Y0 ist besprochen. Lies DCA-16, ARCHITEKTUR §4 (§4.2 Hash),
DcaConfigSchema, BacktestRunKey, BacktestService, DcaConfigEditor, DcaBotPanel, Bots.razor.cs
(ConfigHash-Vergleich beim Speichern) und ParameterSpace.ConditionSlot (Vorbild für Bausteine).

Aufgabe:
1. Konfiguration: optionaler Block DcaBotConfig.Dynamics { Enabled } als Rahmen, in den Y2–Y9 je
   einen Unterblock mit eigenem Enabled hängen; kanonische Normalisierung in
   DcaConfigSchema.Deserialize. Die Prozent-Werte von TP/SL bleiben Pflicht (statisch und Ersatz).
   Schema-Version 2: DcaConfigSchema.CurrentVersion = 2, Upgrade-Schritt v1 → v2 (ohne Bausteine).
   bots.db-Migration: gespeicherte Konfigurationen bekommen ihren v2-Hash. Alte Backtest-Läufe
   bleiben lesbar, gelten aber wie nach einem Engine-Wechsel als „ältere Version“ und werden für
   gleiche Eingaben neu gerechnet.
2. DcaDynamics (Bots, rein):
   - Effective(config): ohne ausgeschaltete Bausteine (Hauptschalter aus = alle)
   - ToStatic(config): der statische Zwilling
   - IsDynamic(config), ActiveBlocks(config)
   - eine kleine Registry für Bausteine (Schlüssel, Anzeigename, Effective-Beitrag,
     Validator-Regeln; die Suchdimensionen kommen in Y4), damit Y2–Y9 sich nur eintragen
3. Engine, BacktestService, Validator, Planner und Optimierer arbeiten mit Effective(config).
   BacktestRunKey nimmt den Hash der effektiven Konfiguration. Begründe, welcher Hash wo gilt
   (gespeicherte Konfiguration behält ausgeschaltete Bausteine, ihr ConfigHash darf sie enthalten;
   „Speichern“/„Überschreiben“-Erkennung bleibt korrekt).
4. Panel: Bereich „Dynamik“ mit Hauptschalter (Statisch / Dynamisch) und Platz für die Karten der
   Bausteine. Solange es keinen Baustein gibt, ist der Bereich ausgeblendet (begründen, falls
   anders). Anzeige „Statisch“ bzw. „Dynamisch: …“ in Ergebnis, Backtest-Liste und Vergleich;
   Filter Statisch/Dynamisch in der Backtest-Liste.
5. Kein EngineVersion-Bump, solange sich kein Verhalten ändert.
6. Tests:
   - v1-JSON wird zu v2 gehoben und ergibt dieselbe Konfiguration (bis auf schemaVersion);
     v3-JSON wird abgelehnt; der v2-Hash einer Konfiguration ohne Dynamics ist stabil
     (Hash als Testdatum festgehalten)
   - ein ausgeschalteter Block (über einen Test-Baustein) ändert den Lauf-Schlüssel nicht,
     ToStatic(ToStatic(c)) == ToStatic(c), Roundtrip JSON mit ausgeschalteten Blöcken
   - bots.db-Migration: gespeicherte Konfigurationen haben danach den v2-Hash, ein Lauf von vorher
     öffnet weiter
7. Doku: ARCHITEKTUR §4 (Block dynamics), §9.7 D und §9.8 F (Konfiguration jetzt unter
   dynamics), doc/AI/Architecture.md („how to add a dynamics block“).

Abnahme: alle Tests grün; in der App öffnet ein gespeicherter Backtest von vorher unverändert;
eine gespeicherte Konfiguration lädt als v2, ihr erster Lauf wird neu gerechnet, ein zweiter
Lauf kommt „aus Speicher“, ebenso ein Lauf mit ausgeschaltetem Hauptschalter.
```

---

## Prompt Y2 — Impuls-Trailing am Take Profit

Umgesetzt 28.10.2026 (committet). Ergebnis in ARCHITEKTUR §9.7 G (Felder, Engine, Abweichungen), §8.5
(Live-Adapter) und §7.4 „Nachtrag Y2“ (Panel, Messungen).
- Baustein `dynamics.impulseTrailing`, Engine 1.3.0. Alle Lauf-Schlüssel ändern sich damit, alte Läufe gelten als
  „ältere Version“.
- Tests: 344 Bots (11 neu: 10 `ImpulseTrailingTests`, 1 `ParameterSpaceTests`), 62 Brücke, 36 Charts.
- **Live geprüft:**
  - BTCUSDT 1 Jahr statisch und dynamisch: identisch. Die Vorlage liquidiert um den 04.11.2025, vor jedem Ritt.
    Die Abnahme ist also erfüllt, sagt aber nichts über den Baustein.
  - Zusätzlich NEARUSDT 90 Tage: statisch +787,04 %. Dynamisch mit den Vorgaben +752,16 %, 73 Ritte, Mehrgewinn
    −40,52 USDT, davon 43 Ausstiege am Boden.
- **Dabei gefunden und behoben:** Mit aktivem Baustein wäre jeder Optimierer-Kandidat mit Trailing-TP oder TP ≤
  Boden-Puffer ungültig gewesen. `ParameterSpace` hält den TP jetzt regulär und über dem Puffer.
- **Abweichung:** Die Hilfe beschreibt den Baustein im neuen Abschnitt 3.5 „Dynamik“. Kapitel 9 behält nur den
  Wiedereinstieg.

```
Kontext: Y1 ist umgesetzt. Boden entschieden: TP minus Puffer, Vorgabe 0,3 %. Lies DCA-17,
ARCHITEKTUR §9.7 A, B, D, E, F, §5.3, §6.3 Regel 5, DcaEngineStep (UpdateTrailingTakeProfit,
IssueClose), SimulatedVenue (Intrabar-Modell, Positions-Stops), PumpDumpGate (RecentCloses).

Aufgabe:
1. Baustein dynamics.impulseTrailing { enabled, detection: momentum { windowMinutes, risePct,
   fadePct } | gate (IndicatorGateSpec wie §9.5), approachPct, deviationPct, maxRideMinutes?,
   floorBufferPct (Vorgabe 0,3; 0 = Boden genau am TP) }.
2. Engine (EngineVersion erhöhen):
   - TakeProfitPhase Resting → Watching → Riding: Limit-TP stornieren und mit neuer Revision
     wieder platzieren, nie zwei TP-Orders
   - Ritt über die vorhandene Trailing-Mechanik (Extrem, dev); ungefüllte MOs stornieren
   - Boden als nativer Positions-Stop (SetPositionStop); klären und testen, wie er einen aktiven SL
     ersetzt
   - Ausstieg: Rücklauf um dev, Impuls abgeflacht (bei Kerzenschluss, Hysterese), Boden, maximale
     Ritt-Dauer; CloseReason.ImpulseTrailing; Journal je Wechsel mit stabilem Text
3. Validator: fadePct < risePct, 0 < deviationPct, takeProfit.mode Trailing zusammen mit dem
   Baustein = V01, Indikator-Variante braucht IndicatorsAvailable.
4. Backtest-Kennzahlen: Impuls-Ritte, Mehrgewinn gegenüber dem regulären TP (nach Taker-
   Mehrkosten), Ausstiege je Auslöser; ohne Baustein null (alte Kennzahlen-JSON gleich).
5. Panel: Karte „Impuls-Trailing am TP“ im Bereich Dynamik mit ⓘ-Texten (DcaInfoTexts); Vorschau
   kennzeichnet den TP („Impuls-Trailing möglich“); Ergebnis-Abschnitt; Zeilen im Vergleich.
   Aus Y1 übernommen: Bereich „Dynamik“ mit Hauptschalter (Statisch / Dynamisch, über
   DcaDynamics.ToStatic bzw. Enabled), Anzeige „Statisch“ bzw. „Dynamisch: …“ (DcaDynamics.ActiveBlocks)
   in Ergebnis, Backtest-Liste und Vergleich, Filter Statisch/Dynamisch in der Backtest-Liste.
6. Tests: Szenarien ARCHITEKTUR §9.7 E 1–5, 7, 8 (Long und Short); ohne Baustein identische
   Ereignisse und Kennzahlen.
7. Hilfe: Kapitel 9.2 wird echte Beschreibung (Abschnitt TP/SL oder eigener Abschnitt „Dynamik“),
   Screenshot der Karte; Kapitel 9 behält nur noch die übrigen geplanten Bausteine.
8. Stufe 2: in ARCHITEKTUR §8 notieren, was der Live-Adapter braucht (Preisstrom, gedrosselte
   Stop-Nachführung, Abgleich nach Neustart).

Abnahme in der App: BTCUSDT 1 Jahr, dieselbe Konfiguration statisch und mit Impuls-Trailing;
Zyklen, Netto, Ritte und Mehrgewinn in ARCHITEKTUR §7.4 notiert.
```

---

## Prompt Y3 — Wiedereinstieg nach Rücksetzer

Umgesetzt 01.11.2026 (nicht committet). Ergebnis in ARCHITEKTUR §9.7 H (Felder, Engine, Abweichungen), §8.5
(Live-Adapter) und §7.4 „Nachtrag Y3“ (Panel, Messungen).
- Baustein `dynamics.reentry`, Engine 1.4.0. Alle Lauf-Schlüssel ändern sich damit.
- Tests: 356 Bots (12 neu in `ReentryTests`), 62 Brücke, 36 Charts.
- **Live geprüft:**
  - BTCUSDT 1 Jahr statisch: liquidiert am 04.11.2025 (2 Zyklen). Nur Wiedereinstieg: 5 Zyklen, 4 Wiedereinstiege,
    liquidiert erst um den 20.11.2025. Mit Impuls-Trailing dazu: gleich (kein Ritt).
  - Zusätzlich SUIUSDT 90 Tage (Aufwärtstrend): statisch +355,33 %, mit Wiedereinstieg +120,70 % (4 Zyklen, wartet
    ab 18.09. bis zum Ende), mit Start nach 24 h +117,37 %, mit RSI-Drehung +171,15 %.
- **Dabei gefunden und behoben:** `ParameterSpace.FeatureUniverse` kannte die Bedingungen der Dynamik-Bausteine
  nicht (Y2-Lücke bei der Impuls-Bedingung im Optimierer).
- **Dabei gesehen, behoben 08.11.2026:** Nach dem Laden einer Konfiguration mit anderer Paarung landete ein
  BTC-Tickerkurs in der letzten SUI-Kerze (ARCHITEKTUR §7.4, Nachtrag Y3).
- **Abweichungen:** Die Hilfe beschreibt den Baustein in Abschnitt 3.5; Kapitel 9 entfällt, weil nichts Geplantes
  mehr darin steht. `reversalGate` heißt `reversalCondition` (wie `condition` beim Impuls). Das Panel bietet nur
  „Nach Wartezeit normal starten“; „Zeitlimit + weiter warten“ hätte nur einen Journal-Eintrag.

```
Kontext: Y2 ist umgesetzt. Lies DCA-18, ARCHITEKTUR §9.7 C, D, E, §6.2 (WaitingForStart),
§6.3 Regel 1, DcaEngineStep (Zyklusstart, Cooldown, Gates).

Aufgabe:
1. Baustein dynamics.reentry { enabled, pullbackPct, reversalPct | reversalGate, maxWaitMinutes?,
   onTimeout: Wait (Vorgabe) | Start }.
2. Engine (EngineVersion erhöhen): Unterzustand ReentryWatch { ExitPrice, Armed, Extreme, Since }
   nur nach einem Schluss mit Gewinn; Rücksetzer → Armed → Drehung → Zyklusstart über Regel 1
   (Gates, Pump/Dump, Preisbereich gelten zusätzlich); Zeitlimit nach onTimeout; Journal je
   Wechsel („wartet auf Rücksetzer 2 %“, „bereit, wartet auf Drehung“, „Drehung – neuer Zyklus“).
3. Validator: reversalPct < pullbackPct, Werte > 0.
4. Backtest-Kennzahlen: Wiedereinstiege, mittlere Wartezeit, Zeitlimit-Starts, verpasste Bewegung
   (der Kurs stieg ohne Rücksetzer über den Verkaufspreis um mehr als pullbackPct).
5. Panel: Karte „Wiedereinstieg nach Rücksetzer“; Vorschau zeigt den Wartezustand mit
   Rücksetzer-Level; Ergebnis und Vergleich.
6. Tests: §9.7 E 6 (Long und Short), Snapshot im Wartezustand, kein Einfluss nach SL/Stop.
7. Hilfe: Kapitel 9.3 wird echte Beschreibung.

Abnahme in der App: BTCUSDT 1 Jahr statisch, nur Wiedereinstieg, Wiedereinstieg + Impuls-
Trailing; Werte in ARCHITEKTUR §7.4.
```

---

## Prompt Y4 — Optimierer: statisch gegen dynamisch

```
Kontext: Y2 und Y3 sind umgesetzt. Lies DCA-19, PLAN_Bot-Optimierer.md §3 (Bedingungs-Slots I4),
§6, §8, ParameterSpace (ConditionSlot, DimensionsOf, FromConfig, ToConfig, Changes),
OptimizationRunner (FinalistChecks, CompareTemplate), Robustness (CandidateRobustness),
BotStore.Optimization.cs, OptimizationTab, OptimizationExport.

Aufgabe:
1. Suchraum: Die Registry aus Y1 bekommt je Baustein Suchdimensionen (Bereiche in einem Katalog
   wie IndicatorCatalog; Vorschläge ARCHITEKTUR §9.7 D/§9.8 F „Optimierer“). Ein in der Vorlage
   aktiver Baustein bringt eine Dimension „an/aus“ plus seine Zahlen, ein inaktiver keine.
   Behandlung wie ConditionSlot (I4): FromConfig/ToConfig/Changes/Text.
2. Runner: neue Stufe StaticTwin. Jeder dynamische Finalist wird zusätzlich als ToStatic auf
   denselben Teilen wie FinalistChecks.Basic gerechnet (Walk-Forward-Abschnitte, Prüfabschnitt,
   versetzte Starts), ohne Nachbarn, außerhalb des Budgets, deterministisch. Ebenso die Vorlage
   (CompareTemplate), wenn sie dynamisch ist. CandidateRobustness/FinalistSummary bekommen die
   Werte des Zwillings (Prüfwert, schlechtester Start, Netto, Drawdown).
3. bots.db Schema 6 (5 hat Y1 belegt): Variante (static/dynamic) und aktive Bausteine je Kandidat;
   Zwillings-Werte je Finalist. Alte Jobs bleiben lesbar.
4. Reiter „Optimierung“:
   - Spalten „Statisch“ (Prüfwert und Netto des Zwillings) und „Dynamik-Vorteil“ (Differenz);
     statische Finalisten zeigen „statisch“; Tooltip mit den aktiven Bausteinen
   - Karte „Statisch gegen Dynamisch“ über der Rangliste (bester statischer gegen besten
     dynamischen; platzierte Finalisten zuerst, sonst bester Score der Suche)
   - Filter Variante (Alle / Statisch / Dynamisch), kombinierbar mit dem MO-Filter
   - „Vergleichen“ für Finalist + Zwilling (volle Backtests über den ganzen Zeitraum)
   - Zeile „Ihre Einstellung“ mit Zwilling, wenn die Vorlage dynamisch ist
5. Export: Stufe StaticTwin, Spalten cand.variant und cand.dynamics (Format-Version erhöhen).
6. Dialog: Schätzung rechnet die Zwillings-Läufe ein; Hinweis, welche Bausteine gesucht werden.
7. Tests: Vorlage ohne aktive Bausteine ergibt dieselbe Suche wie heute (Trace wie in
   TemplateComparisonTests); Zwilling = ToStatic auf denselben Teilen; 1 und 8 Threads gleich.
8. Hilfe: Abschnitt 6.2 um Spalten, Karte und Filter ergänzen, Screenshot.

Abnahme in der App: BTCUSDT 1 Jahr, Walk-Forward, Vorlage mit Impuls-Trailing und Wiedereinstieg;
Karte, Spalten und Filter geprüft; Ergebnis (bester statisch gegen bester dynamisch, Dynamik-
Vorteil der Top 3) in PLAN_Bot-Optimierer.md notiert.
```

---

## Prompt Y5 — Levels: Volumenprofil, POC Tag/Woche, Anchored VWAP

```
Kontext: Y4 ist umgesetzt. Lies DCA-20, ARCHITEKTUR §9.4 (Features, Aufwärmen, Lauf-Schlüssel),
§9.8 A, IndicatorMath (AllTimeHighAnchoredVwap, SwingAnchoredVwap, FindSwingPivots - die
Chart-Variante ist rückblickend!), FeatureDefinition, IndicatorCatalog, IndicatorMarketContextProvider,
TimeframeAggregator, BacktestService.LoadRunDataAsync.

Aufgabe:
1. CryptoManager.Net.Indicators: Volumenprofil (Volumen je Kerze gleichmäßig über Low–High,
   Stufen max(Tick, Spanne/200)), POC (Gleichstand: Stufe näher am Schluss), VAH/VAL (70 %).
   Deterministisch, Tests an Hand-Beispielen.
2. Features (Bots/Features + Brücke):
   - poc(day), poc(week): Profil der abgeschlossenen Vorperiode, gültig ab ihrem Ende
   - avwap(ath): Anker = höchstes Hoch der Historie, gerechnet auf 1h-Kerzen
   - avwap(swinglow,p), avwap(swinghigh,p): Anker = letzter bestätigter Zickzack-Pivot, Wert
     erst ab der Bestätigungskerze (nicht rückblickend wie im Chart)
   IndicatorFeatures.Version erhöhen; Aufwärmlängen und HistoryStart; Hinweis, wenn das ATH vor
   dem Archivbeginn liegt.
3. Daten: ATH und Anchored VWAP auf 1h-Kerzen aus dem Binance-Archiv, ohne Jahre von 1m zu laden
   (begründen, welche Dateien).
4. Level-Modell (Bots, rein): Level { Familie, Name, Preis }, Familien wählbar, Clustering zu Zonen
   (clusterPct, maßgeblich der dem Kurs zugewandte Rand).
5. Chart: POC Tag/Woche als Indikator-Linien (Indikator-Menü wie VWAP); die Anchored VWAPs des
   Charts bleiben unverändert.
6. Tests: kein Blick in die Zukunft für jedes neue Feature (Wert zur Zeit T unabhängig von Kerzen
   nach T); POC an konstruierten Profilen; Swing-Anker erst ab Bestätigung; Determinismus.
7. Hilfe: Begriffe (POC, Volumenprofil, Anchored VWAP) und der Unterschied Chart ↔ Bot.

Abnahme in der App: POC-Linien Tag/Woche im Chart plausibel gegen TradingView (Stichprobe BTCUSDT,
Abweichung notiert); Feature-Werte im Backtest-Journal sichtbar.
```

---

## Prompt Y6 — Take Profit am Level mit RR-Startprüfung

```
Kontext: Y5 ist umgesetzt (oder bewusst nur mit VWAP Tag/Woche/Monat). Entschieden: ohne Level
mit RR ≥ rrMin startet kein Zyklus (Vorgabe), Prozent-TP/-SL ist als Ersatz wählbar. Lies DCA-21, ARCHITEKTUR §9.8 B, C, F, G, §5.3, DcaPriceRules,
DcaEngineStep (TP setzen und nachführen), Gates (Muster für „RR zu klein“).

Aufgabe:
1. Baustein dynamics.levelTakeProfit { enabled, families, minPct, maxPct, bufferPct, rrMin,
   fallback: NoStart (Vorgabe) | Percent, Drosselung (n Ticks, j % je Kerze, Einfrieren z %) }.
2. Engine (EngineVersion erhöhen): TP = nächstes Level über A mit RR ≥ rrMin, minus Puffer; neu
   bestimmt bei jedem 1m-Schluss und nach jeder MO-Füllung, gedrosselt versetzt; Startprüfung mit
   der Basisorder allein als Gate „RR zu klein“ (Journal, GateBlocks); Fallback nach Einstellung.
   Mit Impuls-Trailing (Y2) ist der Boden das Level.
3. Validator: minPct deckt die Gebühren, rrMin > 0, Familien nicht leer, IndicatorsAvailable.
4. Kennzahlen: TP-Level je Zyklus, RR beim Start, Trefferquote je Level-Familie, Start gesperrt
   durch „RR zu klein“.
5. Panel: Karte „TP am Level“ (Familien-Häkchen, rrMin, Ersatz); Vorschau mit Kandidaten-Levels
   (dünne Linien) und beschriftetem TP („TP · Wochen-VWAP · RR 2,3“).
6. Optimierer: Suchdimensionen über die Registry (Familien an/aus, bufferPct, rrMin 1,5–3).
7. Tests: §9.8 G 1–4.
8. Hilfe: Kapitel 9 → echte Beschreibung für diesen Teil.

Abnahme in der App: BTCUSDT 1 Jahr, Prozent-TP gegen Level-TP (VWAP Woche/Monat, POC Tag/Woche),
mit und ohne Impuls-Trailing; Werte und Trefferquote je Familie in ARCHITEKTUR §7.4.
```

---

## Prompt Y7 — Stop Loss am Level und Einstand bei RR 1:1

```
Kontext: Y6 ist umgesetzt. Entschieden: Nachziehen fortlaufend (nie zurück), minGap 0,3 %,
Einstands-Puffer 0,1 %. Lies DCA-22,
ARCHITEKTUR §9.8 C, D, G, H, §5.4, §6.3 Regel 6, DcaConfigValidator (V05), SimulatedVenue
(Positions-Stop).

Aufgabe:
1. Baustein dynamics.levelStopLoss { enabled, families, bufferPct, maxPct, breakEven { triggerRr,
   bufferPct, minGapPct } }.
2. Engine (EngineVersion erhöhen):
   - SL = nächstes Level hinter der Leiter minus Puffer, Abstand zu A_max ≤ maxPct, vor der
     Liquidation; rückt nur in Gewinnrichtung; RR-Startprüfung aus Y6 rechnet mit diesem SL
   - Einstand bei RR triggerRr: SL knapp unter das höchste brauchbare Level zwischen Einstieg und
     Kurs (über dem Einstand, mindestens minGap unter dem Kurs), sonst Einstand + Gebühren +
     Puffer; MOs stornieren; nativer Stop nachgezogen; danach fortlaufend bei jedem 1m-Schluss
     unter das nächste brauchbare Level, nie zurück (Vorgaben minGapPct 0,3, bufferPct 0,1)
   - das Impuls-Trailing am TP bleibt bestehen
3. Validator: V05 mit dem Level-SL beim Zyklusstart; bufferPct > 0, maxPct vor der Liquidation.
4. Kennzahlen: SL-Level je Zyklus, Einstand ausgelöst, Ausstiege auf Einstand (Nullrunden),
   gesicherter Mindestgewinn.
5. Panel: Karte „SL am Level und Einstand“; Vorschau mit SL-Level und Einstands-Auslöser.
6. Optimierer: Suchdimensionen (bufferPct, maxPct, triggerRr 0,7–1,5, minGapPct).
7. Tests: §9.8 G 5–8 inkl. Stop-Ausstieg nach dem Einstand ≥ 0 nach Gebühren.
8. Hilfe und Stufe 2 (§8: nachgezogener Stop live) wie in Y2.

Abnahme in der App: BTCUSDT 1 Jahr, statisch gegen Level-TP + Level-SL + Einstand; Ausstiege auf
Einstand und Trefferquote in ARCHITEKTUR §7.4.
```

---

## Prompt Y8 — Option „Leiter bis zum Level“

```
Kontext: Y7 ist umgesetzt. Lies DCA-23, ARCHITEKTUR §9.8 C (Tabelle „DCA-Leiter und Level-SL“),
§5.1, §5.2, DcaPlanner, DcaLadder, DcaConfigValidator (V02, V04).

Aufgabe:
1. Option dynamics.levelStopLoss.ladder: Fixed (Vorgabe) | ToLevel.
2. Bei ToLevel: Abdeckung je Zyklus = Abstand(P₀, SL-Level) − Puffer, Schritt nach §5.2;
   Planung und Validierung (V02/V04) beim Zyklusstart; passt die Leiter nicht, kein Start mit
   Journal „Leiter passt nicht über das Level“.
3. Vorschau und Ergebnis zeigen die Leiter des jeweiligen Zyklus (Abdeckung je Zyklus in der
   Zyklusliste).
4. Optimierer: ladder als Dimension.
5. Tests: Leiter liegt vollständig über dem Level, V02/V04 bestanden, Short gespiegelt.

Abnahme in der App: Level-SL mit fester Leiter gegen „Leiter bis zum Level“, BTCUSDT 1 Jahr.
```

---

## Prompt Y9 — Einstieg nach Level-Retest

```
Kontext: Y5 ist umgesetzt (Y6 für die RR-Prüfung). Lies DCA-24, ARCHITEKTUR §9.5, §9.8 E,
IndicatorGates (IndicatorCross als Vorbild), ConditionSlot (I4).

Aufgabe:
1. Gate-Art LevelRetest { family/level, validCandles N, impulse? (Momentum wie Y2), tolerancePct z }:
   Durchbruch von unten innerhalb der letzten N Kerzen, danach berührt ein Tief das Level mit
   Toleranz z und die Kerze schließt darüber. Short gespiegelt. Stabile Reason-Texte.
2. Kombinierbar mit Einstiegsbedingungen (UND) und RR-Startprüfung; als Baustein schaltbar
   (dynamics.levelRetest), damit er im Vergleich statisch/dynamisch erscheint.
3. Panel-Karte; Optimierer-Zahlen (N, z, Momentum) über die Registry.
4. Tests: konstruierte Durchbruch-/Retest-Folgen, kein Signal ohne Retest, Determinismus.
5. Hilfe: Abschnitt Einstiegsbedingungen.

Abnahme in der App: BTCUSDT 1 Jahr, Einstieg sofort gegen Einstieg nach Retest am Wochen-VWAP;
Zyklen, Netto und Drawdown in ARCHITEKTUR §7.4.
```

---

### Hinweise

- **Statisch bleibt die Referenz.** Jede Messung vergleicht mit derselben Konfiguration ohne Bausteine. Der Optimierer
  macht das ab Y4 automatisch, im Backtest über den Hauptschalter.
- **Timing-Parameter überanpassen leicht.** Bausteine nur mit Walk-Forward und Nachbarn optimieren (O4). Der
  Dynamik-Vorteil zählt im Prüfabschnitt, nicht in der Suche.
- **Parität bleibt das Herzstück.** Jede Engine-Änderung gilt für Backtest und Live gleichzeitig (E1). Was live
  zusätzlich nötig ist, steht in ARCHITEKTUR §8, bevor Stufe 2 die Bausteine freischaltet.
