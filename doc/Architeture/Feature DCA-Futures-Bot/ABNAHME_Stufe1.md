# Abnahme Ausbaustufe 1 – DCA-Futures-Bot

Stand 25.10.2026 (Prompt P8), Branch `TradingviewPOC`. Grundlage: [FEATURE_DCA-Futures-Bot_Userstories.md](FEATURE_DCA-Futures-Bot_Userstories.md)
(DCA-1 bis DCA-7), [ARCHITEKTUR_DCA-Futures-Bot.md](ARCHITEKTUR_DCA-Futures-Bot.md) (§5 Formeln, §6 Engine, §7 Backtest,
§9.1 Vorkehrungen).

Pfade in den Fundstellen sind relativ zum Repository. Abkürzungen: `Bots/` = `CryptoManager.Net.Bots/`,
`Tests/` = `CryptoManager.Net.Bots.Tests/`, `App/` = `CoinMonsterMaui.Net/`, `Trading/` = `CryptoManager.Net.Trading/`,
`Charts/` = `CryptoManager.Net.Charts/`.

## 1. Ergebnis

**Ausbaustufe 1 ist abgenommen.** Alle Akzeptanzkriterien sind erfüllt oder die Abweichung ist unten begründet. Die
Handnachrechnung von zwei echten Backtest-Zyklen stimmt auf die letzte Stelle (Abschnitt 4).

| Prüfung | Ergebnis |
|---|---|
| `dotnet test CryptoManager.Net.Bots.Tests` | 216 bestanden, 0 fehlgeschlagen (dazu 1 `[Explicit]`-Benchmark) |
| `dotnet test CryptoManager.Net.Charts.Tests` | 36 bestanden |
| `CoinMonsterMaui.Net` (Windows), `CryptoManager.Net.UI` | bauen ohne Fehler; nur bekannte, ältere Warnungen |
| Live in der App (Run-Skill, CDP) | Annahmen-Karte, Prüfung, Persistenz, Backtest mit geänderten Annahmen, Füllungsliste |
| `CryptoManager.Net.Bots` ohne Abhängigkeiten | bestätigt (Abschnitt 6) |

In P8 behoben bzw. ergänzt:

- **Backtest-Annahmen einstellbar** (Nachtrag, Abschnitt 2).
- **ⓘ an jedem Feld** (DCA-5 AK 5): fehlten bei Exchange, Währungspaar, anfänglicher Marge, Hebel/Margin-Modus, den
  Auswahlfeldern und Umschaltern der drei Bereiche.
- **Füllungsliste in der Ergebnisansicht** (DCA-4 AK 4): Die Füllungen waren im Ergebnis, aber nur als Chart-Marker
  sichtbar. Jetzt zusätzlich als virtualisierte Liste („Zyklen | Füllungen“); ein Klick zeigt den Zyklus im Chart.
- **Funding-Historie mit spätem Beginn** (DCA-2 AK 4): Beginnt die Historie erst im Zeitraum, erscheint jetzt
  „Funding-Historie erst ab … – davor ohne Funding simuliert.“ Der Hinweis der Datenschicht wurde bisher verworfen.
- **Test für die Wartezeit zwischen Zyklen** (DCA-3 AK 2): `CycleCooldownSeconds > 0` war ungetestet.
- **Export/Import in die Bots-Bibliothek** (DCA-7 AK 5): `DcaConfigExport` mit Tests. Der Import ist live nicht
  bedienbar (nativer Dateidialog); Stufe 2 liest dasselbe Format auf dem Server.
- **Debounce der Annahmen-Felder** auf 150 ms (DCA-5 AK 3).
- **Eingefrorene UI bei einem Zeitraum ganz ohne Daten** (nach der Abnahme vom Benutzer gemeldet: Bitget,
  01.07.–31.07.2026 – die Datenquelle lieferte dafür keine Kerzen, siehe nächster Punkt). Ein Lauf mit 0 Kerzen wurde
  mit dem Zeitraum 01.01.0001 gespeichert. Danach warf `RevealRangeAsync` bei `from − padding` eine
  `ArgumentOutOfRangeException`, und die Exception aus dem Event-Handler stoppte Blazors Renderer (rote Fehlerleiste).
  Behoben an drei Stellen: Ohne Kerzen gibt es keinen Lauf mehr, sondern die Meldung „Für den gewählten Zeitraum liefert
  Bitget keine 1m-Kursdaten – kein Backtest möglich …“ (`App/Services/Bots/BacktestService.cs`). `RevealRangeAsync`
  rechnet sättigend (`Charts/TradingChartPage.Overlay.cs`). Die Seite fängt Fehler beim Anzeigen im Chart ab
  (`App/Pages/Bots.razor.cs`, `ShowRunAsync`). Ein schon gespeicherter leerer Lauf zeigt den Zeitraum als „–“ und lässt
  sich ohne Absturz öffnen und löschen. Live nachgestellt (Fehlerleiste) und nach der Korrektur geprüft.
- **Bitget-Kursdaten unvollständig** (an der öffentlichen API nachgemessen, 25.10.2026). Bitget hat die Daten, nur
  kamen sie nicht an:
  - Bitget.Net (auch 4.10) nutzt in den SharedApis nur den Endpunkt `candles`. Der reicht bei 1m nur ~31 Tage zurück
    und behandelt die Startzeit **exklusiv**, deshalb fehlte jedem Download-Fenster seine erste Kerze. Das ergab die
    „Datenlücken“ im 30-Tage-Lauf: einzelne Minuten im Abstand von genau 999 Minuten, keine echten Lücken. Jetzt holt
    `ExchangePerpMarketDataSource` den fehlenden Anfang eines Fensters über `history-candles` nach (Startzeit inklusiv,
    1m-Historie > 400 Tage, 200 Kerzen je Abfrage).
  - Die Listing-Erkennung des Stores sucht den ersten Tag mit Daten über Tageskerzen. Bitgets Tageskerzen beginnen um
    16:00 UTC (Mitternacht UTC+8). Die Kerze, die den Start abdeckt, beginnt also davor und wurde weggefiltert, und die
    ersten 16 Stunden jedes Zeitraums galten als „keine Daten“ (daher „Daten erst ab 25.09.2026 16:01“). Jetzt gilt nur
    als sicher leer, was einen ganzen Tag vor der ersten Tageskerze liegt.
  - Funding: Bitget blättert seine Historie nur seitenweise, neueste zuerst. Die Datenquelle holte nur die erste Seite
    (~33 Tage) und blättert jetzt weiter. Bitget liefert öffentlich höchstens 270 Abrechnungen (~90 Tage); davor meldet
    das Ergebnis „Funding-Historie erst ab …“.
  - `backtest.db` Schema 2 vergisst die bisherige Abdeckung (Kerzen und Funding bleiben gespeichert), damit falsch als
    „abgedeckt“ markierte Bereiche neu geladen werden.
  - Live geprüft: Juli 2026 = 44 640 Kerzen (vollständig), 19 Zyklen; 30 Tage = 43 200 Kerzen ohne Lücken und ohne
    „Daten erst ab“.

Offen zur Entscheidung: **Befund B1** (Abschnitt 4.4): Die Basisorder des Folgezyklus nimmt im Backtest den letzten
Pfadpreis vor der TP-Füllung.

## 2. Nachtrag: Backtest-Annahmen einstellbar

| Anforderung | Umsetzung |
|---|---|
| Gebühren Maker/Taker, Standard: Börse | Schalter „Gebühren der Börse“, sonst eigene Werte; Anzeige der Börsenwerte (`App/Components/Bots/BacktestAssumptionsCard.razor:9-27`) |
| Slippage 2 bps, ≥ 0 | `BacktestAssumptions.Normalize` begrenzt auf 0…100 bps (`Bots/Backtesting/BacktestAssumptions.cs:29`) |
| Funding historisch / konstant (mit Rate) / aus | Auswahl + Rate je 8 h, begrenzt auf ±1 % (`BacktestAssumptionsCard.razor:36-50`) |
| Kontokapital nur Cross, Standard = Marge, ≥ Marge | Feld nur bei Cross aktiv; `Validate` meldet „mindestens die anfängliche Marge“ als Fehler (`BacktestAssumptions.cs:43`); leer = Marge |
| Intrabar TradingView / pessimistisch | `ChoiceButtons` (`BacktestAssumptionsCard.razor:61-63`) |
| Eingabe bei der Fußzeile, aufklappbar wie der Kalender | Button „Tune“ neben dem Kalender, Punkt bei geänderten Werten, „Standard“ setzt zurück (`App/Components/Bots/BacktestFooter.razor:46`) |
| Grenzen/Prüfung in einer reinen, getesteten Bots-Klasse | `BacktestAssumptions` (Normalize, Validate, ForRun, CrossAccountEquity), 8 Tests (`Tests/BacktestAssumptionsTests.cs`) |
| Persistiert in `AppConfiguration` | `BotBacktestSettings` (`App/AppConfiguration.cs:107`) |
| In jeden Backtest übernommen, Teil des Lauf-Schlüssels | `BacktestAssumptions.ForRun` (`App/Pages/Bots.razor.cs:341`); Fehler blockieren den Lauf (`:336`) und erscheinen in der Fehlerbox (`App/Components/Bots/DcaBotPanel.razor.cs:126`). Gleichwertige Annahmen (Kontokapital = Marge, Isolated) ergeben denselben `RunKey` (`Tests/BacktestAssumptionsTests.cs:83`). |
| Kontokapital auch für Vorschau/V04 bei Cross | `DcaConfigEditor.SetAccountEquity` (`Bots/Dca/DcaConfigEditor.cs:106`), nach jeder Änderung von Annahmen oder Konfiguration (`Bots.razor.cs:308`) |
| Ergebnis zeigt die Annahmen mit Werten | Zeile „Annahmen: …“ mit den tatsächlich verwendeten Gebühren aus `Info.Rules` (`App/Components/Bots/BacktestResultView.razor:213`) |

Live geprüft (Bitget BTCUSDT, Standard-Konfiguration Long 10x Cross, Fenster 1067×631 und 1906×986 CSS-px):

- Kontokapital 50 < Marge 100 → Fehlerbox „Backtest-Annahmen: …“, Status „Konfigurationsfehler“, Backtest gesperrt.
- Hebel 50x: mit Kontokapital 2 000 nur die V03-Warnung; ohne Kontokapital zusätzlich die V04-Warnung „Liquidationspreis
  (76’758.8) … hinter der letzten MO“. Vorschau und Prüfung rechnen also mit den Annahmen.
- Taker 0.1 %, Slippage 5 bps, Funding konstant 0.02 %, Kontokapital 1 000, pessimistisch → Ergebniszeile
  „Gebühren angepasst (Maker 0.02 %, Taker 0.1 %) · Slippage 5 bps · Funding konstant 0.02 % je 8 h · Kontokapital
  1’000.00 USDT · Intrabar pessimistisch …“.
- Nach einem Neustart der App sind die Werte erhalten. „Standard“ setzt alles zurück. Bei Isolated ist das
  Kontokapital gesperrt.
- Dabei gefunden und behoben: Die Fußzeile mit geöffneter Karte schob das Panel in einem niedrigen Fenster über die
  Bot-Liste. Jetzt gibt nur die Karte nach und scrollt (`App/Components/Bots/DcaBotPanel.razor.css`, `.dca-footer`).

## 3. Akzeptanzkriterien DCA-1 bis DCA-7

Status: ✅ erfüllt · ⚠️ erfüllt mit begründeter Abweichung.

### DCA-1 – Strategie-Kern

| AK | Status | Fundstelle (Code · Test) | Bemerkung |
|---|---|---|---|
| 1 Bibliothek ohne Abhängigkeiten, NUnit-Testprojekt | ✅ | `Bots/CryptoManager.Net.Bots.csproj:9-17` · `Tests/CryptoManager.Net.Bots.Tests.csproj:14` | Abschnitt 6 |
| 2 Record, `SchemaVersion`, JSON, stabiler Hash | ✅ | `Bots/Dca/DcaBotConfig.cs:17`, `Bots/Dca/DcaConfigSchema.cs:80` · `Tests/DcaConfigSchemaTests.cs:23, 36` | Der Hash ist eine Funktion (`ComputeHash`), kein Feld des Records – sonst hinge der Hash von sich selbst ab. |
| 3 `DcaPlanner.Plan` mit vollständiger Leiter | ✅ | `Bots/Dca/DcaPlanner.cs:18` · `Tests/DcaPlannerTests.cs:10` | |
| 4 `DcaConfigValidator` V01–V08 | ✅ | `Bots/Dca/DcaConfigValidator.cs` · `Tests/DcaConfigValidatorTests.cs:37-319` | Statt eines Fixes eine Liste (V02 bietet zwei an). |
| 5 Presets aus JSON-Ressource | ✅ | `Bots/Dca/Presets/dca-presets.json`, `Bots/Dca/DcaPresetFactory.cs:48` · `Tests/DcaPresetFactoryTests.cs:9` | |
| 6 `ParameterDescriptor` für jedes Feld, UI nutzt sie | ⚠️ | `Bots/Parameters/ParameterDescriptor.cs:28`, `Bots/Parameters/DcaParameterCatalog.cs:17`; genutzt in `Bots/Dca/DcaConfigEditor.cs` (Clamp), `App/Components/Bots/DcaNumberField.razor` · `Tests/DcaParameterCatalogTests.cs:13` | `risk.maxPrice`/`risk.minPrice` haben keinen festen Schritt: Er ist die Tick-Size des Symbols und steht damit nicht im Katalog. |
| 7 Handgerechnete Tests | ✅ | Long `Tests/DcaPlannerTests.cs:10`, Short `:48`, Multiplikatoren 1.0 `:66` und > 1 `:10`, Rundung `Tests/DecimalRoundingTests.cs:11-29`, Isolated `DcaPlannerTests.cs:10, 142`, Cross `:82`, V01–V08 `Tests/DcaConfigValidatorTests.cs` | |

### DCA-2 – Perpetual-Marktdaten

| AK | Status | Fundstelle | Bemerkung |
|---|---|---|---|
| 1 1m-Perpetual-Kerzen bis 365 Tage, jede Börse, ohne Server/API-Key, Seitengröße aus SharedApis | ✅ | `Trading/ExchangePerpMarketDataSource.cs:94, 102-111, 130-207`, `App/Services/Bots/BacktestPeriod.cs:12` | Von Hand geprüft für Bybit, OKX und Bitget ([SMOKETEST_Backtestdaten.md](SMOKETEST_Backtestdaten.md)); der Datenpfad hat keine automatischen Tests. Bitget brauchte einen Sonderweg über `history-candles` (Abschnitt 1). |
| 2 `backtest.db` ohne Pruning, Lücken nachladen, nichts doppelt | ✅ | `App/Data/BacktestDataStore.cs:63, 143, 216` (`INSERT OR REPLACE`), Primärschlüssel `:598` · `Tests/MarketDataTests.cs:13, 21, 33` | Gelöscht wird nur auf Wunsch („Daten verwalten“, `App/Data/BacktestDataStore.cs:432`). Fenster, für die die Börse nichts liefert, gelten als abgedeckt und werden nicht erneut angefragt (gewollt). |
| 3 Handelsregeln laden und cachen, sichtbare Annahmen | ⚠️ | `Trading/ExchangePerpMarketDataSource.cs:304-343`, `App/Data/BacktestDataStore.cs:382` · `Tests/DcaPlannerTests.cs:142`, `Tests/DcaConfigValidatorTests.cs:189` | MMR 1 %, unbekannter Max-Hebel (V03 „kann nicht geprüft werden“) und generische Gebühren erscheinen als Hinweis im Ergebnis. Für Bybit, Binance, OKX und Bitget kommen die Gebühren aus einer VIP-0-Tabelle (`Trading/ExchangePerpMarketDataSource.cs:44-50`) ohne eigenen Hinweis. Sie stehen aber in der Annahmen-Zeile jedes Ergebnisses und in der Annahmen-Karte; ⓘ „Gebühren“ nennt die Herkunft. |
| 4 Historisches Funding oder Hinweis | ✅ | `Trading/ExchangePerpMarketDataSource.cs:209-245`, `App/Services/Bots/BacktestService.cs:80-97`, `Bots/Backtesting/BacktestRunner.cs:285-289` · `Tests/BacktestTests.cs:333, 343` | Neu in P8: Hinweis bei spät beginnender Historie (`BacktestDataStore.cs:308-312`); seitenweise Funding-Historien (Bitget) werden bis zum Zeitraum zurückgeblättert. |
| 5 Fortschritt, abbrechbar, nur vollständige Seiten | ✅ | `App/Services/Bots/BacktestService.cs:70` („Lade Kursdaten … 12/44“), `App/Data/BacktestDataStore.cs:166, 212-242` (eine Transaktion je Seite) | Abbruch nach 10/44 Seiten ergab 9 990 Kerzen (Smoketest). |
| 6 Datenlücken erkennen und ausweisen; Listing-Datum begrenzt den Zeitraum | ⚠️ | Lücken: `Bots/Core/CandleSeries.cs`, `Bots/Backtesting/BacktestRunner.cs:105-109`, Kachel `App/Components/Bots/BacktestResultView.razor:199` · `Tests/MarketDataTests.cs:94`. „Daten erst ab …“: `App/Data/BacktestDataStore.cs:670-680` | Das Listing-Datum begrenzt den Kalender **nicht**: Die SharedApis liefern kein Listing-Datum (`PerpSymbolInfo.ListingTime` bleibt null). Stattdessen meldet der Lauf „Daten erst ab …“, wenn die Historie der Börse später beginnt. Liegt der ganze Zeitraum davor, bricht der Backtest mit einer Meldung ab, statt einen leeren Lauf zu speichern. (Das in P8 zunächst bei Bitget gesehene „Daten erst ab 25.09.2026 16:01“ war ein Fehler der Listing-Erkennung, behoben – Abschnitt 1.) |

### DCA-3 – Zyklus-Engine

| AK | Status | Fundstelle | Bemerkung |
|---|---|---|---|
| 1 `Handle` rein, Zeit aus dem Ereignis | ✅ | `Bots/Dca/DcaEngine.cs:28` · `Tests/EngineHarness.cs:45` (Eingangszustand unverändert) | |
| 2 Vollständiger Zyklus inkl. Ziele, Reinvest, Stop | ✅ | `Bots/Dca/DcaEngineStep.cs:493` (Start), `:500` (Wartezeit), `:1288` | Szenarien S1–S15. Neu: `Tests/DcaEngineTests.cs:146` (Wartezeit 300 s). |
| 3 Austauschbare Gates, Entscheidung als Journal | ⚠️ | `Bots/Gates/IEntryGate.cs:37`, `PumpDumpGate`, `PriceRangeGate`, `GateFactory` · `Tests/DcaEngineTests.cs:255, 288`, `Tests/EngineBuildingBlocksTests.cs:48-82` | Journal nur bei **Änderung** der Entscheidung und nur, solange der Bot auf den Start wartet – so in ARCHITEKTUR §6.4 S8 („Journal einmalig“) festgelegt, sonst flutet jeder Kurs das Journal. |
| 4 Konfigurationsänderung nach Feldklasse | ✅ | `Bots/Dca/DcaConfigSchema.cs:11-21`, `Bots/Dca/DcaBotState.cs` (`PendingConfig`) · `Tests/DcaEngineTests.cs:370, 399` | |
| 5 Teilfüllungen | ✅ | `Bots/Core/BotEvent.cs:46` · `Tests/DcaEngineTests.cs:412, 447` | |
| 6 Deterministische Order-Referenzen | ⚠️ | `Bots/Core/OrderRef.cs:42` · `Tests/EngineBuildingBlocksTests.cs:15` | Format `{Zyklus}-{Rolle}{Index}r{Revision}` (z. B. `2-M1r0`) ohne BotId: ARCHITEKTUR §6.1 legt die BotId in die ClientOrderId des Live-Adapters (`DCA-{botId:x8}-…`, Stufe 2). Die Engine kennt ihre Id nicht, so bleibt der Zustand zwischen Backtest und Live gleich. |
| 7 Zustand serialisierbar | ✅ | `Bots/Dca/DcaBotState.cs` (`DcaBotStateSerializer`) · S17 nach jedem Ereignis jedes Szenarios (`Tests/EngineHarness.cs:110-118`) | |
| 8 Szenario-Tests nach §6.4 | ✅ | In `Tests/DcaEngineTests.cs`: S1 `:53`, S2 `:121`, S5 `:161, 186`, S6 `:201`, S7 `:229`, S8 `:255`, S9 `:288`, S10 `:310`, S11 `:332`, S12 `:348`, S13 `:370, 399`, S14 `:412, 447`, S15 `:472, 488`. In `Tests/BacktestTests.cs`: S3 `:204`, S4 `:219`, S16 `:260`. S16/S17 zusätzlich für jedes Engine-Szenario: `Tests/EngineHarness.cs:97-118` | Keine Zeile ohne Test. |

### DCA-4 – Backtest-Simulator & Kennzahlen

| AK | Status | Fundstelle | Bemerkung |
|---|---|---|---|
| 1 Runner, `SimulatedVenue`, Intrabar-Pfad, Füllregeln | ✅ | `Bots/Backtesting/BacktestRunner.cs:132-173`, `IntrabarPath.cs`, `SimulatedVenue.cs` · `Tests/BacktestTests.cs:73-130, 435` | |
| 2 Gebühren, Funding, Liquidation (Isolated/Cross) | ✅ | `SimulatedVenue.cs:89-100, 314-324`, `BacktestRunner.cs:304-324` · `Tests/BacktestTests.cs:144, 157, 239, 343, 356` | |
| 3 Kennzahlen | ✅ | `Bots/Backtesting/BacktestResult.cs:43-120` · `Tests/BacktestTests.cs:293` | „Mehrdeutige Kerzen“ zählt Kerzen mit Füllungen über **und** unter dem Open – eine Obermenge von „TP und SL in derselben Kerze“ (auch TP + MO, S4). |
| 4 Equity-Kurve, Zyklus- und Füllungsliste | ✅ | `BacktestResult.cs:137-143`, `EquityTracker.cs` · `Tests/BacktestTests.cs:417`; Anzeige `App/Components/Bots/BacktestResultView.razor:40-41` (Equity/Drawdown), `:96` (Füllungen, neu) | |
| 5 Performance, Hintergrund, abbrechbar, Fortschritt | ✅ | `App/Services/Bots/BacktestService.cs:120` (`Task.Run`), `BacktestRunner.cs:136-137` · `Tests/BacktestTests.cs:366`; Benchmark `:391` | Benchmark ist `[Explicit]`: 221 ms / 1 352 ms (30/365 Tage, Release, ARCHITEKTUR §7.2). Live in P8: 251 ms für 42 796 Kerzen (Debug). |
| 6 Reproduzierbar, bitidentisch | ✅ | `Bots/Backtesting/BacktestRunKey.cs:16`, `DataFingerprint.cs` · `Tests/BacktestTests.cs:260, 272`, `Tests/BacktestPersistenceTests.cs:61-103` | Gleicher Schlüssel → Ergebnis „aus Speicher“ (live geprüft in P7). |
| 7 „Durchführbar“ = Daten vollständig **und** keine Fehler | ⚠️ | `App/Components/Bots/DcaBotPanel.razor.cs:136` | Vor dem Lauf prüft das Panel Konfiguration und Annahmen. Ob die Börse den Zeitraum lückenlos liefert, zeigt erst der Download: Die Daten werden bei Bedarf geladen und liegen vorher nicht vor. Fehlende Daten erscheinen im Ergebnis als Hinweis und Kachel „Datenlücken“. Das ⓘ an „Durchführbar“ sagt das (`App/Components/Bots/DcaInfoTexts.cs`, `Feasible`). |

### DCA-5 – Konfigurationspanel

| AK | Status | Fundstelle | Bemerkung |
|---|---|---|---|
| 1 Seite `/bots`, Navigation, Chart + Panel + Liste, Watchlist einklappbar, Vollbild auf schmalen Bildschirmen | ✅ | `App/Pages/Bots.razor:1, 37-38, 49`, `App/Components/Layout/NavMenu.razor:3`, Umschaltung `Bots.razor:23-44` | |
| 2 Aufbau wie `bitsgap-02..05`, Kopplung in beide Richtungen | ✅ | `App/Components/Bots/DcaBotPanel.razor` (Fehlerbox `:14`, Exchange `:43`, Paar `:56`, Strategie `:64`, Marge + Slider `:70-84`, Presets `:86`, Hebel/Margin-Modus `:101-118`, Bereiche `:128-158`, „Verfügbar“ `:161`, Fußzeile `:178`); Kopplung `App/Pages/Bots.razor.cs:122-137` | „Verfügbar“ ist in Stufe 1 ein frei einstellbares Backtest-Kapital (kein Konto verbunden). |
| 3 Sofortige Neuberechnung (≤ 150 ms), GuV live, Fixes per Klick | ✅ | `DebounceInterval="150"` in `App/Components/Bots/DcaNumberField.razor:11, 21` und `DcaBotPanel.razor:71`; GuV `TpSlSection.razor:32-40`; Fix `DcaBotPanel.razor:21, 36` | Annahmen-Felder in P8 von 300 auf 150 ms. |
| 4 Keine Rechenlogik in Razor | ✅ | `Bots/Dca/DcaConfigEditor.cs:20` · `Tests/DcaConfigEditorTests.cs` (33 Tests) | |
| 5 ⓘ an jedem Feld | ✅ | Texte aus dem Katalog (`DcaInfoTexts.For`, `DcaParameterCatalog`) bzw. `App/Components/Bots/DcaInfoTexts.cs` | In P8 ergänzt (Abschnitt 1). |
| 6 Dunkles Theme, de-CH | ✅ | `App/Components/Layout/MainLayout.razor:7`, `App/Components/Bots/BotFormat.cs:8` | |

### DCA-6 – Chart-Vorschau & Backtest-Visualisierung

| AK | Status | Fundstelle | Bemerkung |
|---|---|---|---|
| 1 Vorschau: Basis, MO n · Menge, TP, SL, Liquidation; bei jeder Änderung | ✅ | `App/Services/Bots/DcaOverlaySource.cs:38, 90-112`; `Bots.razor.cs:290` (`OnEditorChanged`) | |
| 2 Marker je Füllung, zeitlich begrenzte Segmente je Zyklus, Klick springt | ✅ | `DcaOverlaySource.cs:47-78`, `Bots/Backtesting/BacktestCycleLevels.cs:18` · `Tests/BacktestPersistenceTests.cs:122-159`; Sprung `Bots.razor.cs:431`, `Charts/TradingChartPage.Overlay.cs:325` | |
| 3 Equity und Drawdown als Ergebnis-Tab bzw. Dialog | ✅ | `BacktestResultView.razor:40-41`, Vergleich `App/Components/Bots/BacktestCompareDialog.razor:42` | |
| 4 Host-unabhängige Overlay-Schnittstelle; Chart und `CryptoManager.Net.UI` lauffähig | ✅ | `Charts/Abstractions/ChartOverlay.cs:10, 21`, `Charts/Overlays/ChartOverlayDiff.cs:12`, `Charts/Overlays/OverlayLayout.cs:41` · `CryptoManager.Net.Charts.Tests` (36) | `CryptoManager.Net.UI` referenziert Charts und baut unverändert (P8); der Parameter `Overlay` ist optional. |

### DCA-7 – Konfigurationen & Läufe verwalten

| AK | Status | Fundstelle | Bemerkung |
|---|---|---|---|
| 1 `bots.db` mit Schema-Version, Konfigurationen und Läufen | ✅ | `App/Data/BotStore.cs:43, 331-342` (Tabellen, `PRAGMA user_version`) | Zum Lauf gehören zusätzlich die Handelsregeln (`RulesJson`) und der `RunKey`. |
| 2 Liste mit Tabs und Spalten im Bitsgap-Stil | ✅ | `App/Components/Bots/BotListPanel.razor:7-10, 99-109`, `BotCell.razor:5-8`; Status `BotListPanel.razor.cs:110` | Zusätzlich Tab „Ergebnis“. |
| 3 Laden, Umbenennen, Duplizieren, Löschen; Lauf-Konfiguration ins Panel | ✅ | `BotListPanel.razor.cs:149-172, 229-247`; `Bots.razor.cs:448` | Live geprüft in P7. |
| 4 Vergleich 2–5 Läufe, Kennzahlen + Equity, Default-Score | ✅ | `BotListPanel.razor:18`, `BacktestCompareDialog.razor:42, 66`, `Bots/Backtesting/IBacktestScorer.cs:24` · `Tests/BacktestTests.cs:459` | |
| 5 Export/Import als JSON | ✅ | `Bots/Dca/DcaConfigExport.cs:20, 37`; `BotListPanel.razor.cs:175, 200` · `Tests/DcaConfigExportTests.cs` (neu, 7 Tests) | Export live geprüft (P7). Den Import decken die Tests ab: Der Dateidialog ist per CDP nicht bedienbar. |

## 4. Handnachrechnung zweier Backtest-Zyklen

### 4.1 Der Lauf

Gespeicherter Lauf #2 in `bots.db` („BTCUSDT Long 10x“), Bitget BTCUSDT, Zeitraum „30d“, Daten
25.09.2026 16:01 – 25.10.2026 08:00 UTC (42 677 Kerzen). Dass die Daten erst um 16:01 beginnen und 42 einzelne Minuten
fehlen, waren Fehler beim Laden der Bitget-Daten, die nach der Abnahme behoben wurden (Abschnitt 1). Die Nachrechnung
bleibt gültig: Sie prüft, dass die Engine auf den vorhandenen Kerzen richtig rechnet.
Ausgelesen nur lesend (`mode=ro`) aus `bots.db` (Konfiguration, Regeln, Füllungen, Zyklen) und `backtest.db`
(Kerzen, Funding-Raten).

| | Wert |
|---|---|
| Konfiguration (Standard) | Long, 10x, Cross; Basisorder 25 USDT Limit; MOs 75 USDT auf 5 Orders, Schritt 1.5 %, Multiplikatoren 1.0/1.0, alle 5 aktiv; TP 1 % vom Durchschnittspreis, Limit; SL aus; Pump/Dump an (15 min/3 %/30 min); keine Wartezeit |
| Handelsregeln | Tick 0.1, Mengenschritt 0.0001, Maker 0.02 %, Taker 0.06 %, MMR unbekannt → 1 % |
| Annahmen | Standard: Gebühren der Börse, Slippage 2 bps, Funding historisch, Intrabar TradingView-Heuristik |

Formeln (ARCHITEKTUR §5): Menge `q = floor_0.0001(Marge × 10 / Preis)`; MO-Preis `P_i = floor_0.1(P₀ × (1 − 1.5 % × i))`;
TP `= ceil_0.1(Ø × 1.01)`; Gebühr `= q × Preis × 0.0002` (alle Füllungen hier Limit = Maker); Funding je Abrechnung
`= −Position × Open der ersten Kerze ab Abrechnungszeit × Rate`; Netto `= Brutto − Gebühren + Funding`.
Intrabar-Pfad: Liegt das Hoch näher am Open als das Tief, gilt O→H→L→C, sonst O→L→H→C. Die drei Teilstrecken enden
bei +20 s, +40 s und +60 s; eine Füllung trägt die Endzeit ihrer Teilstrecke.

### 4.2 Zyklus 1 – nur Basisorder

Der Bot startet mit dem Open der ersten Kerze (25.09. 16:01, O 83 884.3 · H 83 900.0 · L 83 840.1). Die Basisorder
liegt als Limit zu 83 884.3. Das Hoch ist näher am Open, also O→H→L: Auf H→L wird 83 884.3 erreicht, Füllung
16:01:40.

| Größe | Handrechnung | Lauf |
|---|---|---|
| Menge Basisorder | floor(250 / 83 884.3 = 0.00298030…) = **0.0029** | 0.0029 |
| Gebühr Basis | 0.0029 × 83 884.3 = 243.26447 × 0.0002 = **0.048652894** | 0.048652894 |
| TP | ceil(83 884.3 × 1.01 = 84 723.143) = **84 723.2** | 84 723.2 |
| TP-Füllung | Kerze 27.09. 07:58 (O 84 721.6 · H 84 746.6 · L 84 705.0): Tief näher → O→L→H, auf L→H erreicht → **07:58:40** | 07:58:40 |
| Brutto | 0.0029 × (84 723.2 − 83 884.3) = 0.0029 × 838.9 = **2.43281** | 2.43281 |
| Gebühr TP | 0.0029 × 84 723.2 = 245.69728 × 0.0002 = **0.049139456** | 0.049139456 |
| Gebühren | 0.048652894 + 0.049139456 = **0.09779235** | 0.09779235 |
| Funding | 4 Abrechnungen (Tabelle 4.4) = **−0.04074104295** | −0.04074104295 |
| **Netto** | 2.43281 − 0.09779235 − 0.04074104295 = **2.29427660705** | 2.29427660705 |

### 4.3 Zyklus 2 – Basisorder + MO 1

Zyklus 2 startet mit der TP-Füllung (07:58:40). Die Basisorder liegt als Limit zu **84 705.0** (siehe Befund B1) und
füllt in der Kerze 08:00 (O 84 747.4 · H 84 764.0 · L 84 676.8; Hoch näher → O→H→L) um **08:00:40**. P₀ = 84 705.0.

MO-Leiter (Marge je MO 75 / 5 = 15 USDT):

| MO | Abstand | Preis | Menge | im Lauf |
|---|---|---|---|---|
| 1 | 1.5 % | floor(83 434.425) = 83 434.4 | floor(150 / 83 434.4 = 0.0017978) = 0.0017 | gefüllt 28.09. 02:39:40 zu 83 434.4, 0.0017 |
| 2 | 3.0 % | floor(82 163.85) = 82 163.8 | 0.0018 | nicht erreicht |
| 3 | 4.5 % | floor(80 893.275) = 80 893.2 | 0.0018 | nicht erreicht |
| 4 | 6.0 % | 79 622.7 | 0.0018 | nicht erreicht |
| 5 | 7.5 % | floor(78 352.125) = 78 352.1 | 0.0019 | nicht erreicht |

MO 1 füllt in der Kerze 28.09. 02:39 (O 83 442.8 · H 83 448.3 · L 83 390.0; Hoch näher → O→H→L, auf H→L erreicht).

| Größe | Handrechnung | Lauf |
|---|---|---|
| Menge Basis | floor(250 / 84 705 = 0.0029514) = **0.0029** | 0.0029 |
| Gebühr Basis | 0.0029 × 84 705 = 245.6445 × 0.0002 = **0.0491289** | 0.0491289 |
| TP nach Basis (Rev. 0) | ceil(84 705 × 1.01 = 85 552.05) = 85 552.1 | (ersetzt) |
| Gebühr MO 1 | 0.0017 × 83 434.4 = 141.83848 × 0.0002 = **0.028367696** | 0.028367696 |
| Ø nach MO 1 | (245.6445 + 141.83848) / 0.0046 = 387.48298 / 0.0046 = **84 235.430434…** | 84 235.43043478261 |
| TP nach MO 1 (Rev. 1) | ceil(84 235.430434… × 1.01 = 85 077.7847…) = **85 077.8** | 85 077.8 (`2-T0r1`) |
| TP-Füllung | Kerze 30.09. 12:48 (O 84 878.1 · H 85 115.0 · L 84 878.0): Tief näher → O→L→H → **12:48:40** | 12:48:40 |
| Brutto | 0.0046 × 85 077.8 − 387.48298 = 391.35788 − 387.48298 = **3.8749** | 3.8749 |
| Gebühr TP | 391.35788 × 0.0002 = **0.078271576** | 0.078271576 |
| Gebühren | 0.0491289 + 0.028367696 + 0.078271576 = **0.155768172** | 0.155768172 |
| Funding | 9 Abrechnungen (Tabelle 4.4) = **−0.26324547521** | −0.26324547521 |
| **Netto** | 3.8749 − 0.155768172 − 0.26324547521 = **3.45588635279** | 3.45588635279 |

### 4.4 Funding

Rate aus `FundingRates` (Bitget, 8-h-Rhythmus); als Preis dient das Open der ersten 1m-Kerze ab der Abrechnungszeit.

| Zyklus | Abrechnung (UTC) | Rate | Open | Position | Betrag |
|---|---|---|---|---|---|
| 1 | 26.09. 00:00 | 0.000048 | 84 058.2 | 0.0029 | −0.01170090144 |
| 1 | 26.09. 08:00 | 0.000071 | 84 078.9 | 0.0029 | −0.01731184551 |
| 1 | 26.09. 16:00 | 0.000024 | 84 112.9 | 0.0029 | −0.00585425784 |
| 1 | 27.09. 00:00 | 0.000024 | 84 397.1 | 0.0029 | −0.00587403816 |
| | | | | **Summe Z1** | **−0.04074104295** |
| 2 | 27.09. 16:00 | 0.000007 | 84 429.5 | 0.0029 | −0.00171391885 |
| 2 | 28.09. 00:00 | 0.000012 | 84 436.3 | 0.0029 | −0.00293838324 |
| 2 | 28.09. 08:00 | 0.0001 | 82 959.8 | 0.0046 | −0.038161508 |
| 2 | 28.09. 16:00 | 0.0001 | 83 371.3 | 0.0046 | −0.038350798 |
| 2 | 29.09. 00:00 | 0.0001 | 83 462.1 | 0.0046 | −0.038392566 |
| 2 | 29.09. 08:00 | 0.0001 | 83 948.2 | 0.0046 | −0.038616172 |
| 2 | 29.09. 16:00 | 0.000074 | 83 077.8 | 0.0046 | −0.02827968312 |
| 2 | 30.09. 00:00 | 0.0001 | 83 649.6 | 0.0046 | −0.038478816 |
| 2 | 30.09. 08:00 | 0.0001 | 83 290.5 | 0.0046 | −0.038313630 |
| | | | | **Summe Z2** | **−0.26324547521** |

### 4.5 Gegenproben am ganzen Lauf

- **Volle Leiter (Zyklus 6, P₀ = 84 613.8):** MO 1–4 im Lauf zu 83 344.5 / 82 075.3 / 80 806.1 / 79 536.9 mit
  0.0017 / 0.0018 / 0.0018 / 0.0018, von Hand dieselben Werte; MO 5 von Hand 78 267.7 / 0.0019 (nicht erreicht).
- **Offene Position am Ende:** 0.0100 zu Ø 82 341.861; letzte Kerze 25.10. 07:59 schließt bei 80 645.3 →
  unrealisiert 0.01 × (80 645.3 − 82 341.861) = −16.96561 (Lauf: −16.96561).
- **Netto-Gewinn:** realisiert 23.88003 − Gebühren 1.124587084 + Funding −3.35005199657 + unrealisiert −16.96561 =
  **2.43978091943** = `NetProfit` des Laufs.

### 4.6 Befund B1 – Preis der Basisorder des Folgezyklus

Nach der TP-Füllung zu 84 723.2 startet Zyklus 2 sofort. Seine Basisorder liegt aber zu 84 705.0, dem Tief der Kerze,
also dem letzten Pfadpunkt **vor** der Füllung. Grund: Die Engine setzt `LastPrice` nur aus `BotStarted`,
`CandleClosed` und `PriceObserved` (`Bots/Dca/DcaEngineStep.cs:108, 237, 250`), nicht aus einer Füllung, und der Runner
meldet `PriceObserved` erst am Ende der Teilstrecke (`Bots/Backtesting/BacktestRunner.cs:252`).

- **Wirkung:** Bei Long liegt die neue Basisorder höchstens eine Teilstrecke tiefer als der Preis bei der TP-Füllung.
  Der Einstieg wird dadurch leicht günstiger, kommt aber später oder gar nicht (hier 2 Minuten später). Live liefert
  der PriceFeed alle 2 s einen Preis, der Unterschied ist dort kleiner.
- **Kein AK-Verstoß**, aber eine Abweichung zwischen Backtest und Live. Zu messen ist sie erst mit DCA-12.
- **Vorschlag:** Der Runner meldet vor den Füllereignissen eines Triggers `PriceObserved` zum Triggerpreis, oder die
  Engine übernimmt den Füllpreis als `LastPrice`. Beides ändert Ergebnisse und erfordert `DcaEngine.EngineVersion`
  1.0.1 (gespeicherte Läufe kommen dann nicht mehr „aus Speicher“). **Nicht umgesetzt – Entscheidung offen.**

## 5. Stufe-3-Vorkehrungen (ARCHITEKTUR §9.1)

| Vorkehrung | Existiert | Benutzt | Fundstelle |
|---|---|---|---|
| Reine Engine, allokationsarmer Simulator, unveränderliche `CandleSeries` | ja | Backtest; 8 Läufe parallel auf einer Serie getestet | `Bots/Dca/DcaEngine.cs:28`, `Bots/Core/CandleSeries.cs` · `Tests/BacktestTests.cs:272`, `Tests/MarketDataTests.cs:121`. „Allokationsarm“ ist relativ: je Kerze ein `CandleClosed`-Ereignis und unveränderliche Zustandskopien. |
| `ParameterDescriptor`-Katalog | ja | UI-Grenzen, V01, ⓘ-Texte; `Optimizable` noch ohne Nutzer | `Bots/Parameters/DcaParameterCatalog.cs:17`; `Bots/Dca/DcaConfigValidator.cs`, `Bots/Dca/DcaConfigEditor.cs` |
| Lauf mit Config-Hash, Daten-Fingerprint, Engine-Version, Annahmen, Kennzahlen | ja | Deduplizierung „aus Speicher“, Vergleich | `Bots/Backtesting/BacktestRunKey.cs:16`, `App/Data/BotStore.cs:334-341`, `App/Services/Bots/BacktestService.cs:110-115` |
| `IBacktestScorer` / `DefaultBacktestScorer` | ja | Score + Version je Lauf, Sortierung im Vergleich | `Bots/Backtesting/IBacktestScorer.cs:7, 24`, `BacktestService.cs:129`, `BacktestCompareDialog.razor:66` |
| `IEntryGate`, `entryGates` im Schema, `MarketContext` in `CandleClosed`, `IMarketContextProvider` | ja | Gates im Engine-Start (`DcaEngineStep.cs:566`); Kontext durchgereicht, in Stufe 1 null (`NullMarketContextProvider`, `BacktestRunner.cs:49`); `entryGates` lehnt V01 ab (`DcaConfigValidator.cs:189-192`) | `Bots/Gates/IEntryGate.cs:37`, `Bots/Dca/DcaBotConfig.cs:48, 230`, `Bots/Market/MarketContext.cs:26, 34` |
| Feldklassen + `PendingConfig` | ja | Engine; kein Host sendet in Stufe 1 `ConfigChangeRequested` (erst Stufe 2) | `Bots/Dca/DcaConfigSchema.cs:11-21`, `Bots/Dca/DcaEngineStep.cs:541` · `Tests/DcaEngineTests.cs:370` |
| Konfigurationshistorie, Zyklus-Historie, Journal mit `DecisionTrace` (Server-DB) | Vorstufen | Stufe 2: Server-Tabellen fehlen noch; die Engine erzeugt `Journal`/`DecisionTrace`/`CycleSummary` schon (`Bots/Core/BotCommand.cs:85, 105, 120`), der Backtest verwirft das Journal (`BacktestRunner.cs:212`) | – |
| Presets als Daten (JSON) | ja | Panel „Schnelle Einrichtung“ | `Bots/Dca/Presets/dca-presets.json`, `Bots/Dca/DcaPresetFactory.cs:48` |
| Schema-versionierte SQLite-Stores | ja | `bots.db` (`PRAGMA user_version` 1) und `backtest.db` (2 – der erste echte Migrationsschritt, siehe Abschnitt 1) mit Schritten `if (version < n)`; neuere Version wird abgewiesen | `App/Data/BotStore.cs:43, 317-342`, `App/Data/BacktestDataStore.cs:581-623` |

## 6. Abhängigkeiten von `CryptoManager.Net.Bots`

- `CryptoManager.Net.Bots.csproj` enthält keine `PackageReference` und keine `ProjectReference`, nur die eingebettete
  Preset-Ressource (Kommentar zu Entscheidung E2, Zeilen 9-13).
- `dotnet list … package --include-transitive`: „No packages were found“; `dotnet list … reference`: „no Project to
  Project references“.
- Kein `DateTime.Now`/`UtcNow`, kein `Random`, kein Datei- oder Umgebungszugriff im Code der Bibliothek. Deshalb nimmt
  `DcaConfigExport.Write` den Exportzeitpunkt als Parameter.

## 7. Testdaten und Hinweise

- Der Live-Test in P8 hat in `bots.db` den Lauf #4 (geänderte Annahmen) hinterlassen; P7 hinterließ „P7 Test Standard“
  und die Läufe #2/#3. Lauf #5 („BTCUSDT Long 10x 2026-07“, Zeitraum „–“, 0 Kerzen) ist der leere Juli-Lauf, der vor
  der Korrektur gespeichert wurde. Er kann in der Liste gelöscht werden. `AppSettings.json` wurde nach jedem Test
  wiederhergestellt.
- Die Abnahme ändert keine Engine-Logik, gespeicherte Läufe bleiben gültig (Engine-Version 1.0.0).
