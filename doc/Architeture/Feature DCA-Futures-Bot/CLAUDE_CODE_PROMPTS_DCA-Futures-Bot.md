# Claude Code Prompts: DCA-Futures-Bot (Ausbaustufe 1 + 2)

**Basis-Dokumente:** Alle liegen im Ordner `doc/Architeture/Feature DCA-Futures-Bot/`, und jeder Prompt verweist darauf.
- `FEATURE_DCA-Futures-Bot_Userstories.md`: Stories, Einstellungstabelle, Validierungsregeln V01–V12
- `ARCHITEKTUR_DCA-Futures-Bot.md`: Entscheidungen E1–E10, **Rechenkern §5 (verbindlich)**, Engine §6, Stufe 1 §7, Stufe 2 §8, Stufe-3-Vorkehrungen §9
- `images/bitsgap-*.png`: Referenz-UI
- `doc/AI/Architecture.md`: **Pflichtlektüre jeder Session**. Enthält die Konventionen: `IBackgroundService`/`AddAsSingletonAndBackgroundService`, DTO-Mirroring, `IChildTradingClient`-Seam + Fake-Pattern, NUnit/`TestDbContextFactory`, `RequiresManualSync`-Prinzip, Notify-Flags, Charts-Abstraktionen, CoinMonsterMaui-Spezifika.

**Reihenfolge:**
- Stufe 1: **P0 → P1 → P2 → P3 → P4 → P5 → P6 → P7 → P8** (P3 kann parallel zu P2 laufen).
- Stufe 2: **P9 → P10 → P11 → P12 → P13 → P14 → P15**. Stufe 2 setzt die Abnahme von Stufe 1 (P8) voraus.
- Für Ausbaustufe 3 gibt es bewusst **keine** Prompts. Ihre Vorkehrungen sind in P1–P4 und P9–P11 enthalten (Architektur §9).
  Nachtrag 25.10.2026: Binance-Datenbasis, Optimierer und eigene Indikatoren haben eigene Prompts in
  `CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md` (D0–D3, O1–O4, I1–I4), unabhängig von Stufe 2.

**Regeln für jede Session:**
- Nach jedem Prompt bauen, alle Tests ausführen, committen. Ein Prompt = ein (oder wenige) Commit(s).
- **Versionsbump vor jedem Commit** nur in den betroffenen versionierten Projekten, Format `Year.Month.Day.HourMinute` aus einer echten Uhrzeit:
  - Server → `CryptoManager.Net.csproj`
  - Migration → zusätzlich `CryptoManager.Net.Database.csproj`
  - Web-UI → `CryptoManager.Net.UI.csproj`
  - CoinMonsterMaui.Net und die neuen Bibliotheken haben kein Versionsschema.
- **Code ist die Wahrheit:** CryptoClients.Net-/SharedApis-Interfaces, `IChildTradingClient`, TradingChartPage-Interna im (NuGet-)Quellcode nachschlagen, nicht raten. Weicht der Code von den Dokumenten ab, die Abweichung benennen und begründet entscheiden.
- **Echtgeld:** Live-Tests nur gegen Testnet/Demo oder im Paper-Modus. Die LaptopMK-Echtgeld-Instanz wird **nie** automatisiert deployt oder beschrieben.
- **Build-Hinweise:**
  - CoinMonsterMaui für Windows bauen: `dotnet build CoinMonsterMaui.Net/CoinMonsterMaui.Net.csproj -f net10.0-windows10.0.22621.0`
  - Server: `dotnet build CryptoManager.Net.Server.sln`
  - Tests: `dotnet test <Testprojekt>`
- Doku-Sprache Deutsch, Code und Code-Kommentare Englisch (Hauskonvention).

---

## Prompt P0 — Kontext & Plan (Stufe 1)

```
Kontext: Repository CryptoManager.Net. Wir bauen Ausbaustufe 1 des Features
"DCA-Futures-Bot": Konfiguration + lokaler Backtest in CoinMonsterMaui.Net auf Basis
einer neuen, abhängigkeitsfreien Bibliothek CryptoManager.Net.Bots.

Lies vollständig:
- doc/AI/Architecture.md (vor allem den Abschnitt "Charts / Indicators subsystem" und
  "CoinMonsterMaui.Net app specifics")
- doc/Architeture/Feature DCA-Futures-Bot/FEATURE_DCA-Futures-Bot_Userstories.md
- doc/Architeture/Feature DCA-Futures-Bot/ARCHITEKTUR_DCA-Futures-Bot.md
- die Screenshots in doc/Architeture/Feature DCA-Futures-Bot/images/

Verschaffe dir danach einen Überblick im Code:
- CoinMonsterMaui.Net: MauiProgram.cs, AppConfiguration.cs, Pages/Home.razor,
  Components/Layout/NavMenu.razor, Data/CandleCache.cs, Data/TradingViewIndicatorCache.cs
- CryptoManager.Net.Charts: TradingChartPage.razor(.cs), Components/OrderPanel.razor(.cs),
  Abstractions/*
- CryptoManager.Net.Trading: DirectExchangeTradingClient.cs
- CryptoManager.Net.Charts.Tests (Testkonventionen)

Aufgabe: NICHTS implementieren. Fasse in höchstens 15 Zeilen zusammen:
1. wie du Stufe 1 schneidest (P1–P8),
2. welche Abweichungen zwischen Dokumenten und Code dir auffallen,
3. welche offenen Fragen du vor P1 beantwortet haben möchtest.
Warte danach auf mein OK.
```

---

## Prompt P1 — Strategie-Kern: Konfiguration, Planner, Validierung (DCA-1)

```
Kontext: Repository CryptoManager.Net. Lies doc/AI/Architecture.md sowie im Ordner
doc/Architeture/Feature DCA-Futures-Bot/ die Story DCA-1 und §3 (Einstellungen,
Presets, Validierungsregeln) der Userstories sowie ARCHITEKTUR §1 (E1–E3, E7), §2.1,
§4 und §5 (Rechenkern, VERBINDLICH).

Aufgabe:
1. Neues Projekt CryptoManager.Net.Bots (net10.0, Nullable/ImplicitUsings wie die
   übrigen Bibliotheken, KEINE PackageReference, KEINE ProjectReference) und
   CryptoManager.Net.Bots.Tests (NUnit 4, gleiche Paketversionen wie
   CryptoManager.Net.Charts.Tests). Beide in CoinMonsterMaui.Net.slnx aufnehmen.
   Ordnerstruktur nach ARCHITEKTUR §2.1. In diesem Prompt nur Core/, Dca/ (ohne Engine),
   Parameters/ befüllen.
2. Core: Candle (readonly record struct, decimal OHLCV, DateTime OpenTime UTC),
   SymbolTradingRules (TickSize, QtyStep, MinQty, MinNotional, MaxLeverage,
   MaintenanceMarginRate?, MakerFee, TakerFee), Rundungshelfer (FloorToStep,
   CeilToStep, RoundPrice je Richtung nach §5).
3. Dca/DcaBotConfig: unveränderliche Records exakt nach dem JSON-Beispiel in
   ARCHITEKTUR §4.1 (Enums als Strings serialisiert), abgeleitete Eigenschaft
   InitialMargin. DcaConfigSchema: CurrentVersion = 1, ToCanonicalJson,
   ComputeHash (SHA-256 hex lowercase), Deserialize mit Versionsprüfung und
   Upgrade-Hook, Feldklassen-Zuordnung (Identity/Ladder/Risk) als Daten
   (z. B. Dictionary Pfad → Klasse), Methode
   ClassifyChanges(old, new) → IReadOnlyList<(Path, FieldClass)>.
4. DcaPlanner.Plan(config, referencePrice, rules) → DcaPlan: alle Orders
   (Rolle, Index, Abstand %, Preis, Marge, Menge, Notional), Ø-Preis und
   TP-Preis nach jeder Stufe, A_max, SL-Preis, Liquidationspreis je Stufe
   (Isolated und Cross mit übergebenem AccountEquity), gebundene Marge,
   Rundungsrest, GuV-Schätzung brutto/netto. Formeln EXAKT nach ARCHITEKTUR §5.1–§5.6.
   LiquidationEstimator als eigene statische Klasse. Entschieden (ARCHITEKTUR §12.1):
   Mengen immer abrunden, Rest anzeigen; MMR = null → 1.0 %.
5. DcaConfigValidator.Validate(config, plan, rules, ValidationContext) →
   IReadOnlyList<ValidationIssue(Code, Severity, Message(de), Fix?)> für V01–V08.
   Fix ist ein Daten-Objekt (z. B. ConfigFix(Description, Func<DcaBotConfig,
   DcaBotConfig> Apply)), nach dem Vorbild der OrderCheck-Fixes in
   CryptoManager.Net.Charts/OrderPanel/OrderCalculator.cs.
   ValidationContext enthält Platz für die Stufe-2-Regeln (Konto-Infos), die hier noch
   nicht ausgewertet werden.
6. DcaPresetFactory: Presets aus eingebetteter JSON-Ressource Presets/dca-presets.json
   (Werte aus der Preset-Tabelle der Userstories), Create(presetName, initialMargin,
   leverage, marginMode, direction, symbol, exchange) → DcaBotConfig; Schritt aus der
   Abdeckung nach §5.2. Keine stille Korrektur: Die Liquidationsprüfung macht der Validator.
7. Parameters: ParameterDescriptor + DcaParameterCatalog für alle numerischen und
   Enum-Felder (Min/Max/Step/Default aus der Einstellungstabelle, FieldClass,
   Optimizable, deutscher InfoText = ⓘ-Text).
8. Tests:
   - Testvektor TV-1 aus ARCHITEKTUR §5.8 Zahl für Zahl (Preise, Margen, Mengen,
     Notional, Ø, TP, A_max, SL, gebundene Marge, Liquidation ≈ 70266.93)
   - TV-1 gespiegelt als Short (Rundungsrichtungen!)
   - m_s = m_a = 1 (Gleichverteilung)
   - jede Validierungsregel V01–V08 positiv/negativ inkl. Fix-Anwendung
   - Hash-Stabilität (gleiche Config → gleicher Hash; Feldänderung → anderer Hash;
     Roundtrip JSON → Objekt → JSON identisch)
   - ClassifyChanges
   - Presets erzeugen valide Configs bei Hebel 3 Isolated; bei Hebel 20 Isolated meldet
     "Langfristig" V04 mit Fix

Abnahme: Build ohne Warnungen im neuen Projekt, alle Tests grün, keine Abhängigkeit
außer BCL (im csproj prüfen).
```

---

## Prompt P2 — Zyklus-Engine (DCA-3)

```
Kontext: Repository CryptoManager.Net, P1 ist umgesetzt. Lies im Ordner
doc/Architeture/Feature DCA-Futures-Bot/ die Story DCA-3 sowie ARCHITEKTUR §3, §5.3–§5.7
und §6 KOMPLETT (Vertrag, Zustände, Regeln 1–11, Szenarien).

Aufgabe:
1. Core/BotEvent.cs und Core/BotCommand.cs als abgeschlossene Record-Hierarchien
   exakt nach §6.1 (jedes Ereignis trägt Time). OrderRef als Record mit
   Format/Parse ("{Cycle}-{Role}{Index}r{Revision}"). IBotEngine<TState>.
2. Gates/: IEntryGate (Evaluate(GateContext) → GateDecision(Open|Blocked, Reason,
   BlockedUntil?)), GateContext (Zeit, letzter Preis, rollierendes 1m-Close-Fenster,
   MarketContext?), PumpDumpGate und PriceRangeGate nach §5.7. Market/MarketContext
   (Time, Phase = Unknown, Features als IReadOnlyDictionary<string,double>) +
   IMarketContextProvider + NullMarketContextProvider. Die Gate-Liste der Engine baut eine
   GateFactory aus config.risk + config.entryGates. Ein unbekannter entryGates-Typ ergibt
   einen Fehler (passend zu V01).
3. Dca/DcaBotState: vollständig serialisierbar (System.Text.Json, ohne Polymorphie-
   Fallen: Diskriminator für abgeleitete Typen), enthält Status, Config, PendingConfig,
   Totals, GateState, rollierendes Close-Fenster (Größe = max. Gate-Fenster),
   aktuellen Zyklus (Nr, Phase, Anker, Leiter, Orders nach Ref inkl. kumulativer
   Fills, Q, A, TP/SL, Trailing-Extrem, Timer, PnL, Gebühren, Funding).
4. Dca/DcaEngine: rein (keine Uhr, kein Random, kein I/O, keine statischen
   veränderlichen Felder), Version = "1.0.0". Regeln 1–11 aus §6.3 vollständig.
   Journal-Kommandos mit einer strukturierten DecisionTrace (z. B. Gate-Ergebnisse,
   alte/neue TP-Preise). Blockierte Gates werden nur beim Zustandswechsel journaliert.
5. Tests: Szenarien S1, S2, S5–S17 aus §6.4. Die Ereignisse werden direkt eingespeist,
   ohne Simulator. Erwartete Kommandos und Zustände explizit prüfen. S3/S4
   (Intrabar) folgen in P4. S16/S17 als generischer Helfer, der für jede Szenario-
   Ereignisfolge Determinismus und Serialisierungs-Roundtrip prüft.

Abnahme: Alle Tests grün; jede Regel aus §6.3 hat mindestens einen Test; ein kurzer
Abschnitt in der XML-Doku von DcaEngine beschreibt die Zustandsübergänge.
```

---

## Prompt P3 — Perpetual-Marktdaten & Backtest-Datenspeicher (DCA-2)

```
Kontext: Repository CryptoManager.Net, P1 ist umgesetzt (P2 nicht zwingend). Lies im
Ordner doc/Architeture/Feature DCA-Futures-Bot/ die Story DCA-2 sowie ARCHITEKTUR §1
(E4) und §7.1. Wichtig zum Ist-Zustand:
- Der Chart lädt Spot-Kerzen über den Server (KlinesController = TradingMode.Spot).
- CandleCache prunt 1m nach 2 Tagen und ist dafür UNGEEIGNET.
- CryptoManager.Net.Trading referenziert bereits CryptoClients.Net 5.1.0.

Aufgabe:
1. Bots/Market/IPerpMarketDataSource exakt nach §7.1, dazu PerpSymbolInfo
   (Exchange, Symbol, BaseAsset, QuoteAsset, Rules, ListingTime?) und FundingPoint.
   Bots/Core/CandleSeries: unveränderlich, Arrays (Zeit als long Unix-Sekunden,
   OHLCV decimal), Indexzugriff, Slice ohne Kopie, Validierung (aufsteigend, Intervall
   lückenlos oder Lücken als Liste). Reine Hilfsklasse CoverageCalculator (welche
   Zeitbereiche fehlen bei gegebener Abdeckung) + Tests in Bots.Tests.
2. CryptoManager.Net.Trading/ExchangePerpMarketDataSource : IPerpMarketDataSource
   (ProjectReference auf Bots ergänzen):
   - Über die SharedApis von CryptoClients.Net mit TradingMode.PerpetualLinear und
     öffentlichen Endpunkten (kein API-Key). Exakte Interface-/Methodennamen für Klines,
     Futures-Symbole und Funding-Historie im NuGet-Quellcode nachschlagen.
   - MaxLeverage und MMR: falls nicht in SharedApis, für Bybit nativ (Instrument-Info /
     Risk-Limit) holen, sonst null → Default greift im Planner.
   - Gebühren-Defaults je Börse als Tabelle (Bybit 0.02 % / 0.055 %), überschreibbar;
     unbekannte Börse → generisch 0.02 % / 0.06 % mit Hinweis.
   - ALLE Börsen, die CryptoClients.Net mit USDT-Perpetuals anbietet (entschieden,
     ARCHITEKTUR §12.1), nicht nur Bybit. Seitengröße je Request aus den Optionen des
     Kline-Clients der jeweiligen Börse, nicht hart 1000. Reicht die Historie einer Börse
     nicht so weit zurück, das als Ergebnis melden ("Daten erst ab X"), nicht raten.
3. CoinMonsterMaui.Net/Data/BacktestDataStore: SQLite-Datei backtest.db im DataPath,
   Schema nach §7.1, PRAGMA user_version + Migrationsschritte (neu im Projekt:
   bestehende Caches haben keine Versionierung, hier bewusst schon).
   Muster der bestehenden Caches übernehmen: EnsureInitializedAsync mit SemaphoreSlim,
   neue Verbindung je Aufruf, Task.Run, Zeit als Unix-Sekunden. Preise aber als TEXT
   (decimal invariant) statt REAL, damit der Daten-Fingerprint exakt reproduzierbar ist.
   API: EnsureRangeAsync(exchange, symbol, from, to, IProgress<DataLoadProgress>, ct)
   lädt nur Lücken seitenweise (Seitengröße je Börse, kurze Pause), jede Seite
   transaktional;
   LoadSeriesAsync(...) → CandleSeries; Funding analog; GetRulesAsync mit Cache
   (24 h); DeleteSymbolAsync; GetStorageInfoAsync (Zeilen/MB je Symbol).
4. Symbol-Mapping-Helfer: Watchlist-Id "Bybit-BTC-USDT" → Perpetual über die
   Symbolliste (Basis/Quote); nicht gefunden → klarer Fehler "nicht als Perpetual
   verfügbar". Listing-Zeit begrenzt den Zeitraum.
5. DI in MauiProgram.cs: IPerpMarketDataSource (Singleton), BacktestDataStore (Singleton).
6. Tests: CoverageCalculator, CandleSeries-Validierung (Bots.Tests). Ein Live-Test
   gegen Bybit-Public-API als [Explicit] in Bots.Tests ist NICHT erlaubt (keine
   Abhängigkeit). Stattdessen eine kurze manuelle Smoke-Anleitung
   doc/Architeture/Feature DCA-Futures-Bot/SMOKETEST_Backtestdaten.md (30 Tage BTCUSDT
   laden, Abbruch/Wiederaufnahme, Zeilenzahl prüfen).

Abnahme: CoinMonsterMaui (Windows) und Trading bauen, Tests grün, Smoke-Anleitung
einmal selbst durchgeführt und Ergebnis notiert (falls in deiner Umgebung möglich,
sonst als "vom User auszuführen" markieren).
```

---

## Prompt P4 — Backtest-Simulator & Kennzahlen (DCA-4)

```
Kontext: Repository CryptoManager.Net, P1–P3 sind umgesetzt. Lies im Ordner
doc/Architeture/Feature DCA-Futures-Bot/ die Story DCA-4 sowie ARCHITEKTUR §1 (E1, E5),
§5.5, §5.6, §6.4 (S3, S4) und §7.2 KOMPLETT.

Aufgabe (alles in CryptoManager.Net.Bots/Backtesting, rein, ohne I/O):
1. BacktestSettings (Gebühren, SlippageBps, FundingMode Historical|Constant|Off +
   Rate, AccountEquity, IntrabarModel TradingView|Pessimistic, EquitySampling).
2. IntrabarPath: TradingView-Heuristik und pessimistisches Modell nach §7.2
   (pessimistisch = zuerst der für die aktuelle Positionsrichtung ungünstige Extremwert).
3. SimulatedVenue: führt BotCommands aus (Orders, Positions-Stops, Close), verwaltet
   Position/Margin/Gebühren/Funding, findet im Pfadsegment iterativ die nächste
   Auslösung, Fill-Regeln exakt nach §7.2 (Maker/Taker, Gap, marktfähiges Limit,
   Slippage), Liquidationsprüfung nach §5.5 an jedem Pfadpunkt, Zählung mehrdeutiger
   Kerzen. Der Venue darf KEINE Strategieentscheidung treffen: Er meldet nur Ereignisse.
4. BacktestRunner.Run(config, CandleSeries, FundingSeries?, rules, settings,
   IMarketContextProvider, IProgress<double>?, ct) → BacktestResult. Generisch über
   IBotEngine<TState> umsetzen (Vorbereitung für weitere Bot-Typen); DCA ist die
   einzige Implementierung. Abbruch über ct prüfen (je 10 000 Kerzen).
5. BacktestResult/BacktestMetrics: alle Kennzahlen aus DCA-4 AK3 + Formeln §5.6;
   Zyklusliste, Fill-Liste, verdichtete Equity-Kurve (je Stunde Close/Min/Max),
   Beendigungsgrund, Hinweise (z. B. "Funding nicht verfügbar").
   DataFingerprint (SHA-256 nach §7.2). IBacktestScorer + DefaultBacktestScorer
   (z. B. ROI · (1 − MaxDrawdown) mit Strafe 0 bei Liquidation; Formel in XML-Doku,
   ScorerVersion).
6. Tests:
   - S3, S4 aus §6.4
   - Gap-Fill, marktfähiges Limit, Slippage, Maker/Taker-Gebühren, Funding-Vorzeichen
     Long/Short
   - Liquidation Isolated vs. Cross (AccountEquity)
   - Max-Drawdown aus konstruierter Equity-Folge
   - Determinismus (zwei Läufe → identisches Ergebnis-JSON)
   - Paralleles Laufen von 8 Backtests auf derselben CandleSeries ohne Abweichung
   - Ein synthetischer Kursverlauf (Sinus + Trend über 30 Tage 1m) als End-to-End-Test
     mit von Hand plausibilisierten Kennzahlen
   - [Explicit] Benchmark: 30 Tage < 0.5 s, 365 Tage < 5 s (synthetische Daten),
     Messwerte im Test-Output ausgeben

Abnahme: Tests grün, Benchmark-Werte im Commit-Text notiert.
```

---

## Prompt P5 — Chart-Overlay-Infrastruktur (DCA-6, Teil a)

```
Kontext: Repository CryptoManager.Net. Lies doc/AI/Architecture.md (Charts-Abschnitt:
Abstraktionen, OrderPanel-Linien über ApplyOrderLevelAsync, SeriesMarkers,
"LevelsChanged"-Endlosschleifen-Guard) sowie im Ordner
doc/Architeture/Feature DCA-Futures-Bot/ ARCHITEKTUR §7.3 und die Story DCA-6.
Ist-Zustand:
- TradingChartPage hat KEINE öffentliche API für Linien und Marker.
- IndicatorSeries.ReferenceLines werden nur beim Erzeugen gezeichnet.
- Für zeitlich begrenzte Levels ist CreatePriceLine ungeeignet (volle Breite).

Aufgabe (nur CryptoManager.Net.Charts + Charts.Tests, KEINE Referenz auf Bots):
1. Abstractions/IChartOverlaySource + Records ChartOverlay, OverlayPriceLine,
   OverlaySegment, OverlayMarker, OverlayLineStyle, OverlayMarkerShape exakt nach §7.3.
2. Reine Klasse ChartOverlayDiff (alt, neu) → Add/Update/Remove je Kategorie
   (Schlüssel: Key bei Linien/Segmenten; Marker als Ganzes ersetzen) + Tests.
3. TradingChartPage:
   - Parameter Overlay, SidePanel (RenderFragment, Platzierung wie das OrderPanel),
     SymbolChanged (EventCallback<string>), öffentliche Methode RevealRangeAsync(from, to)
   - öffentliche Methode SelectSymbolAsync(symbol): Panel → Chart, gleicher Ablauf wie
     OnSymbolChangedAsync, OHNE SymbolChanged erneut auszulösen (keine Schleife).
     Entschieden: Währungspaar in beide Richtungen gekoppelt (ARCHITEKTUR §12.1)
   - Parameter WatchlistCollapsible (Default false): Einklapp-Knopf am Watchlist-
     Resize-Griff, Zustand in ChartDisplaySettings.WatchlistCollapsed (persistiert über
     den vorhandenen SettingsStore). Home übergibt ihn nicht und bleibt unverändert
   - Rendering: PriceLines diff-basiert über CreatePriceLine/ApplyOptions/
     RemovePriceLine (Muster ApplyOrderLevelAsync)
   - Segmente als Linienserie(n) je Stil/Farbe mit Whitespace-Punkten zwischen den
     Segmenten
   - Marker mit Text über ein eigenes SeriesMarkers-Plugin auf der Kerzenserie (mehrere
     Plugins je Key sind dort bereits erprobt, siehe _labelMarkerPlugins /
     SetOrderLevelMarkerAsync)
   - Changed-Event abonnieren/abmelden (Dispose)
   - Gegen Render-Schleifen absichern (Wertgleichheits-Guard wie bei LevelsChanged)
   - Beim Symbol-/Intervallwechsel Overlay neu anwenden
4. Ohne Overlay/SidePanel verhält sich der Chart exakt wie bisher (CoinMonsterMaui Home
   und CryptoManager.Net.UI /symbol/{id} manuell prüfen).
5. Kleine Demo zur manuellen Prüfung: in CoinMonsterMaui eine Debug-only
   Test-Overlay-Quelle (3 Linien, 2 Segmente, 5 Marker) per Feature-Flag, NICHT im
   Release aktiv. Nach P6 wieder entfernen.

Abnahme: Charts.Tests grün, beide Hosts bauen, manuelle Prüfung mit Screenshot-
Beschreibung im Commit-Text (Linien aktualisieren sich, Segmente sind zeitlich begrenzt,
Marker mit Text sichtbar).
```

---

## Prompt P6 — Seite /bots & Konfigurationspanel mit Live-Vorschau (DCA-5, DCA-6)

```
Kontext: Repository CryptoManager.Net, P1–P5 sind umgesetzt. Lies im Ordner
doc/Architeture/Feature DCA-Futures-Bot/ die Stories DCA-5 und DCA-6 (AK1), die
Einstellungstabelle und die Validierungsregeln der Userstories, ARCHITEKTUR §7.4
sowie die Screenshots images/bitsgap-01 bis -05 GENAU (Aufbau, Reihenfolge, Texte).

Aufgabe:
1. CryptoManager.Net.Bots/Dca/DcaConfigEditor (rein, testbar):
   - hält die aktuelle Config + Kontext (Referenzpreis, Rules, verfügbares Kapital)
   - Operationen:
     - SetInitialMargin bzw. SetMarginPercent (proportionale Verteilung auf Basis/MOs)
     - ApplyPreset
     - Setter je Feld mit Clamping über DcaParameterCatalog
     - ApplyFix
     - Undo der letzten Preset-Anwendung
   - liefert nach jeder Operation DcaPlan + ValidationIssues + "Durchführbar"-Status
   - Tests für Slider-Mathematik, Preset + Fix, Clamping
2. Services/Bots/PerpChartDataProvider : IChartDataProvider:
   - 1m aus BacktestDataStore (EnsureRange für den sichtbaren Bereich), andere
     Intervalle direkt über IPerpMarketDataSource + Store
   - Live-Preis per Poll alle 5 s
   - Watchlist-Ids per Mapping-Helfer aus P3
3. Services/Bots/DcaOverlaySource : IChartOverlaySource mit Modus Preview
   - Linien: Basis (Referenzpreis), MO n mit Label "MO n · Menge", TP, SL, Liquidation
     (alle gefüllt)
   - Farben aus AppTheme
   - ChartOverlay.Symbol immer setzen (ARCHITEKTUR §7.3, Umsetzung P5)
4. Pages/Bots.razor (@page "/bots"), NavMenu-Eintrag "DCA-Bots":
   - TradingChartPage mit PerpChartDataProvider, AppWatchlistProvider,
     AppIndicatorDataProvider, Overlay = DcaOverlaySource, SidePanel = DcaBotPanel,
     WatchlistCollapsible = true
   - Währungspaar in beide Richtungen: SymbolChanged → Panel; Auswahl im Panel →
     TradingChartPage.SelectSymbolAsync (über @ref)
   - darunter Platzhalter für BotListPanel (folgt in P7)
5. Components/Bots/DcaBotPanel + Sektionen, exakt wie die Screenshots:
   - Fehler-/Warnbox mit Fix-Buttons, Exchange, Währungspaar, Long/Short
   - anfängliche Marge + Slider + "≈ … USDT", Schnelle Einrichtung, Hebel, Margin-Modus
   - "Manuelle Anpassung" mit aufklappbaren Sektionen:
     - Bot-Einstellungen (Basisorder platzieren, Betrag Basisorder, Limit/Markt,
       Mittelwertbildende Orders: Betrag, Menge mit −/+, Schritt %, Schritt-Multiplikator,
       Betrags-Multiplikator, Limit aktiver Orders)
     - Position-TP & -SL (Regulär/Trailing, Preisänderung % mit −/+, Prozent von,
       Limit/Markt, GuV ≈ …; Stop Loss mit Schalter und Feldern)
     - Risikomanagement (Schalter + Felder)
   - "Verfügbar für die Bot-Nutzung" (Stufe 1: editierbares Backtest-Kapital, in
     AppConfiguration gespeichert)
   - fixe Fußzeile BacktestFooter (Zeitraum-Chips 7/30/90/180/365 + Kalender, Status
     "Durchführbar"/"Daten werden geladen"/"Konfigurationsfehler", Buttons
     "Backtest" (in P7 verdrahtet) und "Speichern" (in P7))
   - ⓘ-Texte aus DcaParameterCatalog, de-CH-Formatierung, AppTheme.Dark
   - Debounce der Neuberechnung ≤ 150 ms
   - KEINE Rechenlogik in .razor/.razor.cs, nur DcaConfigEditor aufrufen
   - Mobil (Breakpoint.Sm): Panel/Chart umschaltbar
6. Debug-Demo-Overlay aus P5 entfernen: Services/ChartAdapters/DemoChartOverlaySource.cs,
   AppFeatures.ChartOverlayDemo und die Verdrahtung in Pages/Home.razor (Overlay,
   SymbolChanged, IDisposable).

Abnahme: App startet, /bots zeigt Chart (Perpetual) + Panel; jede Eingabe aktualisiert
Leiter-Linien und Validierung sofort; Presets und Fixes funktionieren; Editor-Tests grün;
Home-Seite unverändert.
```

---

## Prompt P7 — Backtest ausführen, visualisieren, speichern, vergleichen (DCA-4, DCA-6, DCA-7)

```
Kontext: Repository CryptoManager.Net, P1–P6 sind umgesetzt. Lies im Ordner
doc/Architeture/Feature DCA-Futures-Bot/ die Stories DCA-4 (AK5–7), DCA-6 (AK2–3),
DCA-7 sowie ARCHITEKTUR §7.2 (Reproduzierbarkeit) und §7.4.

Aufgabe:
1. Data/BotStore (SQLite bots.db im DataPath, getrennt von backtest.db, PRAGMA
   user_version + Migrationen, Muster BacktestDataStore aus P3):
   - Tabellen BotConfigs (Id, Name, Exchange, Symbol, Direction, ConfigJson,
     SchemaVersion, ConfigHash, Note, CreatedAt, UpdatedAt) und BacktestRuns (alle
     Reproduzierbarkeits-Felder aus §7.2, MetricsJson, Score, ScorerVersion,
     DetailsGz BLOB, DurationMs, CreatedAt; Index auf ConfigHash +
     DataFingerprint)
   - CRUD, Duplizieren, Export/Import JSON (eine Konfiguration)
2. Services/Bots/BacktestService:
   - RunAsync(config, settings, from, to, IProgress, ct)
     1. EnsureRangeAsync (Fortschritt "Lade Kursdaten …")
     2. Task.Run(BacktestRunner) (Fortschritt "Simuliere …")
     3. Ergebnis speichern
   - Gibt es denselben Lauf schon (Hash + Fingerprint + EngineVersion + Settings), wird
     das gespeicherte Ergebnis geladen statt neu gerechnet
   - Abbruch jederzeit; Ereignis RunCompleted
3. BacktestFooter: "Backtest" startet den Lauf (Button → Abbrechen während des Laufs),
   "Speichern" speichert die Konfiguration (Name-Dialog). Vorhanden aus P6: beide
   Buttons (deaktiviert), der Zeitraum als Services/Bots/BacktestPeriod (Resolve → [from, to))
   in Pages/Bots.razor.cs und der Platzhalter der Bot-Liste in Pages/Bots.razor.
4. Components/Bots/BacktestResultView (im Panel unter der Fußzeile bzw. als Tab):
   - Kennzahlen-Kacheln (Netto %, USDT, Max. Drawdown, Zyklen, Gewinnquote, Ø/Max.
     Zyklusdauer, Max. MO-Tiefe, Zeit im Markt, min. Liquidationsabstand, Gebühren,
     Funding, mehrdeutige Kerzen, Hinweise)
   - Zyklusliste (Klick → TradingChartPage.RevealRangeAsync)
   - Equity/Drawdown-Chart (vorhandene Chart-Bausteine oder einfache SVG-Komponente;
     KEINE neue Chart-Bibliothek)
5. DcaOverlaySource Modus Result:
   - Marker je Fill (Basis, MO n, TP, SL, Liquidation; Text kurz)
   - je Zyklus Segmente Ø-Preis und TP
   - Umschalten Preview ↔ Result, sobald die Config geändert wird
6. Components/Bots/BotListPanel unter dem Chart (Splitter):
   - Tabs "Konfigurationen" | "Backtests"
   - Spalten nach DCA-7 AK2
   - Aktionen: Laden ins Panel, Umbenennen, Duplizieren, Löschen, Export
   - BacktestCompareDialog für 2–5 Läufe: Kennzahlen-Tabelle + überlagerte Equity-Kurven,
     Sortierung nach Score
7. Einstellungsseite oder Dialog "Daten verwalten": Belegung von backtest.db je Symbol,
   Löschen je Symbol.

Abnahme: Ein 30-Tage-Backtest BTCUSDT läuft Ende-zu-Ende (Laden → Simulieren →
Anzeigen → Speichern → in Liste → Vergleich zweier Konfigurationen); ein erneuter Lauf
mit identischen Eingaben kommt aus dem Store; die App bleibt während des Laufs bedienbar.
```

---

## Prompt P8 — Abnahme Stufe 1

```
Kontext: Repository CryptoManager.Net, P1–P7 sind umgesetzt. Lies alle Dokumente im
Ordner doc/Architeture/Feature DCA-Futures-Bot/.

Aufgabe:
0. Nachtrag aus P7 (2026-10-25): Backtest-Annahmen einstellbar machen. P7 rechnet immer mit
   den Standardwerten von BacktestSettings; die Userstories (§3, Bereich „Backtest") sehen
   sie als einstellbar vor:
   - Gebühren Maker/Taker (Default: Börse, sonst editierbar), Slippage Markt-/Stop-Orders
     (2 bps, ≥ 0), Funding (historisch / konstant mit Rate / aus), Kontokapital (nur Cross,
     Default = anfängliche Marge, ≥ Marge), Intrabar-Modell (TradingView / pessimistisch)
   - Eingabe im Panel bei der Fußzeile (aufklappbar wie der Kalender), Grenzen und Prüfung
     in einer reinen, getesteten Klasse in CryptoManager.Net.Bots, dauerhaft gespeichert
     (AppConfiguration), in jeden Backtest übernommen (Teil des Lauf-Schlüssels)
   - Das Kontokapital gilt auch für Vorschau und Validierung (V04 bei Cross), sonst weichen
     Panel und Backtest voneinander ab
   - Die Ergebnisansicht zeigt die verwendeten Annahmen mit ihren Werten
1. Gehe jede Akzeptanzkriterien-Zeile von DCA-1 bis DCA-7 durch und liste Abweichungen
   mit Datei:Zeile auf. Behebe sie oder begründe, warum nicht.
2. Rechne zwei Backtest-Zyklen eines realen 30-Tage-Laufs von Hand nach (Ø-Preis, TP,
   PnL inkl. Gebühren) und dokumentiere das in
   doc/Architeture/Feature DCA-Futures-Bot/ABNAHME_Stufe1.md.
3. Prüfe die Stufe-3-Vorkehrungen aus ARCHITEKTUR §9.1 einzeln: existiert, wird benutzt,
   Fundstelle.
4. Ergänze doc/AI/Architecture.md um einen englischen Abschnitt "DCA bots (CoinMonsterMaui
   + CryptoManager.Net.Bots)" im Stil der bestehenden Abschnitte (Projekte, Datenflüsse,
   Stores, Erweiterungspunkte, "how to add a gate"). Die veraltete Beschreibung des
   CandleCache ("1-minute candles only", Aggregation) korrigieren: In Wahrheit wird jedes
   Intervall direkt gecacht, mit Retention je Intervall. Ebenso den gleichlautenden
   Kommentar in CoinMonsterMaui.Net/CoinMonsterMaui.Net.csproj korrigieren.
5. Prüfe, dass CryptoManager.Net.Bots weiterhin keine Paketabhängigkeiten hat.

Abnahme: ABNAHME_Stufe1.md vollständig, Architecture.md aktualisiert, alle Tests grün.
```

---

## Prompt P9 — Server: Datenmodell, Validierung & API (DCA-8)

> **Nachtrag I2 (27.10.2026):** Der Validator kennt jetzt Einstiegsbedingungen mit Indikatoren. Der Server validiert
> mit `DcaValidationContext.Default` (`IndicatorsAvailable = false`), dadurch sind solche Bedingungen dort ein V01-Fehler.
> Das ist so gewollt, bis P11 den Indikator-Provider füttert (ARCHITEKTUR §8.5). Konfigurationen aus der App mit
> Bedingungen werden beim Anlegen abgelehnt, mit dieser Meldung.

```
Kontext: Repository CryptoManager.Net, Stufe 1 ist abgenommen. Lies doc/AI/Architecture.md
(Controller-Konventionen ApiController/UserId, ApiResult, ApiErrors, DTO-Mirroring,
Entity-Konventionen) sowie im Ordner doc/Architeture/Feature DCA-Futures-Bot/ die
Story DCA-8, die Validierungsregeln V09–V12 und ARCHITEKTUR §1 (E6, E9), §8.2, §8.7
und §8.8.
Ist-Fakten:
- 90 Migrationen, die neueste ist 20260827211757_AddFuturesTrailingTp.
- Der letzte ApiErrors-Code ist -10073.
- Entity-Konventionen: Precision 28,8 / 9,4 / 9,2, Enums als int, UTC, *Json-Spalten.

Aufgabe:
1. CryptoManager.Net.Bots als ProjectReference ins Server-Hauptprojekt und in
   CryptoManager.Net.Server.sln aufnehmen (die Bibliothek hat keine Pakete, also keine
   Versionskonflikte).
2. Entities nach §8.2:
   - DcaBot, DcaBotConfigVersion, DcaBotCycle, DcaBotOrder, DcaBotJournalEntry,
     DcaBotStateSnapshot
   - gefilterter Unique-Index (UserApiKeyId, Symbol) WHERE IsActive = 1
   - Delete-Verhalten
   - User-Flags NotifyBotCycleEmail/NotifyBotCycleTelegram (Default false)
   - Migration "DcaBots"
3. DcaBotsController (Route /DcaBots) nach §8.8. In diesem Prompt nur CRUD, validate,
   config (inkl. Konfigurationshistorie und Feldklassen über
   DcaConfigSchema.ClassifyChanges: Identity → 409, Ladder → als nächste Version mit
   AppliedFromCycleNo = null, Risk → sofort), cycles/orders/journal (paged), summary.
   start/pause/resume/stop/kill-switch zunächst nur als Statuswechsel in der DB mit
   TODO auf P11 (Runner).
4. Server-Validierung: DcaConfigValidator (V01–V08) + neue Klasse
   DcaBotServerValidator für V09–V12:
   - Exklusivität: neue Methode IAccountResolver.FindBlockingBotNameAsync; bestehende
     FindBlockingCopyGroupNameAsync/FindBlockingSignalGroupNameForChildAsync nutzen;
     Copy-MASTER-Rolle zusätzlich prüfen
   - Guthaben über GetAccountBalanceSummaryAsync
   - Positionsmodus über GetPositionModeAsync (nativ, wegen der bekannten Bybit.Net-
     .Single()-Schwäche nicht die Shared-Variante)
   - fremde offene Position/Order auf dem Symbol
   - Margin-Modus über die neue Lesemethode aus P10; hier vorerst nur als Hinweis
   Unbekannte SchemaVersion → 409. Neue ApiErrors ab -10074.
5. Request/Response-DTOs unter Models/Requests bzw. Models/Response; DTO-Spiegel in
   CryptoManager.Net.Trading (Ordner Bots/) + IBotRuntimeClient/ServerBotRuntimeClient
   (benannter HttpClient "CryptoManagerServer", Muster ServerTradingClient), noch ohne UI.
6. Tests (NUnit, TestDbContextFactory, FakeAccountResolver/FakeChildTradingClient):
   - CRUD, Feldklassen-Regeln, Konfigurationshistorie
   - Unique-Index-Verhalten (aktiv vs. gestoppt)
   - V09–V12 einzeln
   - SchemaVersion-Ablehnung, Benutzer-Scoping (fremder Bot → 404)

Abnahme: Migration läuft (lokale Runtime), Server-Solution baut, alle Server-Tests
grün, bestehende Funktionen unverändert.
```

---

## Prompt P10 — Exchange-Erweiterungen, BotOrderIds & Fake (Vorbereitung DCA-9)

```
Kontext: Repository CryptoManager.Net, P9 ist umgesetzt. Lies doc/AI/Architecture.md
(Exchange integration, IChildTradingClient-Seam, Fake-Pattern) sowie im Ordner
doc/Architeture/Feature DCA-Futures-Bot/ ARCHITEKTUR §8.4 und §8.7.
Ist-Fakten:
- PlaceLimitOrderAsync hat reduceOnly fest auf false.
- Margin-Modus kann man nicht setzen oder einzeln lesen.
- SymbolRules haben kein MaxLeverage und keine MMR.
- MasterOrderClassifier.IsOwnedByEngine filtert nur CPY- und MKO-.
- FakeExchangeState füllt Limit-Orders nicht preisgetrieben und führt keine Position/
  keinen Ø-Preis.

Aufgabe:
1. IChildTradingClient erweitern (alle Implementierungen: SdkChildTradingClient,
   Simulator-, Bitunix- und Fake-Client; Mapping-/Dispatching-Wrapper durchreichen):
   - PlaceLimitOrderAsync(..., bool reduceOnly = false, bool postOnly = false)
     (Bybit nativ wie bei Market, sonst Shared-Parameter, wo unterstützt; sonst
     NotSupported-Fehler statt still ignorieren)
   - GetMarginModeAsync(base, quote) (nur lesen; Bybit-UTA kontoweit, dokumentieren)
   - GetOrderByClientOrderIdAsync(base, quote, clientOrderId)
   - SymbolRules um MaxLeverage? und MaintenanceMarginRate? ergänzen (Bybit nativ:
     Instrument-Info/Risk-Limit; andere Börsen null)
   Bestehende Aufrufer unverändert lassen (Default-Parameter); jede Bybit-native
   Erweiterung bekommt einen [Explicit]-Test in CryptoManager.Net.Bybit.LiveTests
   (Testnet).
2. Bots/BotOrderIds (Server-Ordner Bots/): Build(botId, OrderRef) →
   "DCA-{botId:x8}-{cycle:x}-{role}{idx}r{rev}" (≤ 36 Zeichen), TryParse, IsOwnedBy
   + Tests (Längen-Grenzfälle).
3. MasterOrderClassifier.IsOwnedByEngine um "DCA-" und das fehlende "SIG-" erweitern;
   MasterOrderClassifierTests ergänzen.
4. BotExchangeAdapter (Server, Bots/): übersetzt BotCommands auf IChildTradingClient
   (One-Way: positionSide = null, TP/SL mit SharedPositionMode.OneWay; Rundung über
   VolumeCalculator; Limit-TP reduce-only; SL immer als Positions-Stop) und liefert
   Ergebnisse als BotEvents (OrderAccepted/Rejected). Keine Strategieentscheidungen
   im Adapter.
5. FakeExchangeState/FakeChildTradingClient: preisgetriebene Fills
   (AdvancePrice(symbol, price) füllt kreuzende Limit-Orders, löst Positions-Stops aus,
   führt Position und Ø-Preis, Teilfüllungen konfigurierbar). Prüfe, ob sich die
   Matching-Logik aus CryptoManager.Net.Bots/Backtesting/SimulatedVenue
   wiederverwenden lässt, und entscheide begründet (Kommentar im Code).
   Bestehende Tests dürfen sich nicht verändern.
6. Tests: Adapter-Kommando-Übersetzung je Kommandotyp, Fake-Fill-Semantik,
   reduceOnly-Limit über den Fake.

Abnahme: Server-Solution baut, alle bestehenden + neuen Tests grün, LiveTests (Testnet)
einmal manuell ausgeführt oder als "vom User auszuführen" markiert.
```

---

## Prompt P11 — Server-Bot-Runtime inkl. Paper-Modus (DCA-9)

> **Nachtrag I2 (27.10.2026):** Soll der Server Einstiegsbedingungen mit Indikatoren ausführen, braucht der Runner
> Folgendes (ARCHITEKTUR §8.5, §9.4, §9.5):
> - je Bot einen `IndicatorMarketContextProvider` aus `CryptoManager.Net.Bots.Indicators`;
> - beim Start die Historie ab `FeatureDefinition.HistoryStart` laden;
> - ab dann über ein Fenster rechnen, mit derselben Aufwärmlänge wie der Backtest;
> - jede `CandleClosed` mit ihrem `MarketContext` an die Engine geben.
>
> Erst danach validiert der Server mit `IndicatorsAvailable = true`. Ohne das bleiben die Bedingungen ein V01-Fehler.

```
Kontext: Repository CryptoManager.Net, P9 und P10 sind umgesetzt. Lies doc/AI/
Architecture.md (Background services, MasterTrackerService/SdkMasterEventSource,
Reliability-Heartbeats) sowie im Ordner doc/Architeture/Feature DCA-Futures-Bot/ die
Story DCA-9 und ARCHITEKTUR §1 (E8), §6 und §8.1–§8.6, §8.10 KOMPLETT.
Wichtige Ist-Fakten:
- BackgroundServiceManager: ExecuteAsync darf NIE werfen.
- Signal-Trading erkennt Fills nur per Kurzzeit-Poll. NICHT übernehmen.
- Controller-Aktionen dürfen den Runner nicht umgehen.

Aufgabe:
1. Bots/DcaBotRunner:
   - Mailbox Channel<BotEvent>, ein einziger Konsument
   - Schritt je Ereignis: Engine.Handle → EINE Transaktion (Snapshot EventSeq+1,
     DcaBotOrder Intended, Zyklus-Updates, Journal) → Kommandos über
     IBotVenue (BotExchangeAdapter | PaperVenueAdapter) → Ergebnisse zurück in die
     Mailbox
   - Timer über fällige Zeitpunkte im Zustand (bei Preis-Ticks prüfen)
   - Fehler → Bot Error + Journal, Runner beendet sich sauber
2. Bots/DcaBotCommandBus: API-Aktionen (start/pause/resume/stop/config/kill-switch)
   werden als Ereignisse in die Mailbox gelegt; läuft kein Runner, erfolgt eine
   DB-Statusänderung nach denselben Regeln. Die TODOs aus P9 im Controller damit
   ersetzen.
3. Bots/BotAccountSession je API-Key (Muster MasterTrackerService.StartSessionAsync,
   IMasterEventSourceFactory/User-Futures-Data-Tracker, WS + 30-s-Backup-Poll):
   - Order-Updates per BotOrderIds dem Bot zuordnen; kumulative Fills
     (Filled UND PartiallyFilled) als OrderFilled
   - Positions-Updates → PositionChangedExternally, wenn die Position nicht zum
     Engine-Zustand passt (nativer SL, Liquidation, manueller Eingriff)
   - ConnectedChanged → Sofort-Abgleich
4. PriceFeed (GetLastPricesAsync-Batch je Börse alle 2 s) und KlineFeed (1m je
   Symbol, Vorladen des Gate-Fensters beim Start).
5. Start-Ablauf nach §8.6 inkl. EnsureMarketSetup (One-Way prüfen/setzen nur wenn flat,
   Hebel setzen, Margin-Modus prüfen). Neustart-Ablauf nach §8.6 inkl. Outbox-Abgleich
   über GetOrderByClientOrderIdAsync; nicht eindeutig → RequiresManualSync + Alert,
   keine neuen Orders.
6. DcaBotEngineService (IBackgroundService):
   - 10-s-Abgleich aktiver Bots ↔ Runner
   - Heartbeat ServiceHeartbeatNames.DcaBotEngine + Staleness-Schwelle in
     ReliabilityMonitoringOptions
   - Konfiguration unter "DcaBots:" in appsettings (Intervalle, Notbremsen-Defaults)
7. PaperVenueAdapter: SimulatedVenue aus der Bots-Bibliothek, gespeist aus
   PriceFeed/KlineFeed; IsPaper-Bots laufen ohne jeden Börsen-Schreibzugriff (per Test
   absichern: Fake-Client erhält bei Paper-Bots keine Schreibaufrufe).
8. Tests (Fake aus P10, InMemory-DB, Muster SignalEngineServiceTests mit WaitForAsync):
   - kompletter Zyklus Long mit 2 MO-Fills und TP
   - Teilfüllungen
   - Absturz zwischen Persistenz und Börsenaufruf (Outbox-Wiederanlauf ohne Doppelorder)
   - Neustart mit Fills während der Downtime
   - nicht eindeutiger Abgleich → RequiresManualSync
   - Stop ClosePosition/KeepPosition über die API (seriell über die Mailbox)
   - Paper-Bot
   - nativer SL ausgelöst (Fake) → Zyklus StopLoss
9. doc/Architeture/Feature DCA-Futures-Bot/SMOKETEST_Live.md: Durchstich Paper →
   Bybit-Demo/Testnet (Bot starten, MO-Fill erzwingen über engen Schritt, TP, Stop,
   Server-Neustart mitten im Zyklus).

Abnahme: Tests grün; Smoke gegen Paper vollständig, gegen Demo/Testnet einmal
durchgeführt oder als "vom User auszuführen" markiert. KEIN Live-Konto.
```

---

## Prompt P12 — Sicherheitsnetz, Exklusivität & Benachrichtigungen (DCA-10)

```
Kontext: Repository CryptoManager.Net, P11 ist umgesetzt. Lies doc/AI/Architecture.md
(PositionReconciliationService, EquityGuardService.NotifyAsync, Notify-Flag-Konvention,
Telegram-Decorator) sowie im Ordner doc/Architeture/Feature DCA-Futures-Bot/ die Story
DCA-10, V10 und ARCHITEKTUR §8.6, §8.7 und §8.9.

Aufgabe:
1. DcaBotReconciliationService (IBackgroundService, Default 60 s, Heartbeat):
   - Engine-Zustand ↔ Börse (Position, Ø, offene DCA-Orders, nativer SL)
   - Abweichung → RequiresManualSync + Journal + Alert
   - fehlender SL → einmalig nachsetzen (risikomindernd), sonst nie automatisch handeln
2. Notbremsen (Orders/Stunde, Zyklen/Tag aus "DcaBots:"-Konfiguration) → Pause + Alert.
   Kill-Switch-Endpunkt (je Account/global, Mode) über den CommandBus.
3. Exklusivität in beide Richtungen nach §8.7:
   - CopyController/SignalController lehnen Accounts mit aktivem Bot ab (409 mit
     Bot-Namen)
   - ApiKeysController blockiert das Löschen
   - FuturesController close/set-tpsl/trailing-tp auf Bot-Symbol → 409, außer force=true
     (dann RequiresManualSync am Bot)
   - FuturesTrailingTpService lässt Bot-Symbole aus
4. IDcaBotJournal + DcaBotJournalTelegramDecorator (Muster SignalJournal + Decorator).
   Benachrichtigungen:
   - Zyklus geschlossen (NotifyBotCycle*)
   - SL, Stop (Grund), Error/RequiresManualSync (NotifyAlert*)
   - kleiner Helper nach Muster EquityGuardService.NotifyAsync (fire-and-forget,
     try/catch je Kanal)
5. Web-UI (CryptoManager.Net.UI) ProfilePage: zwei neue Toggles in der bestehenden
   Notify-Tabelle + UpdateNotificationPreferencesAsync erweitern (DTO-Mirroring!).
6. Tests:
   - Reconciliation-Fälle (inkl. SL nachsetzen)
   - Notbremsen
   - jede Exklusivitätssperre
   - force-Pfad
   - Decorator-Spiegelung
   - Notify-Flags (aus = kein Versand)
   - Hinweis: neue Konstruktor-Abhängigkeiten an allen new-Aufrufstellen in Tests
     anpassen (nach dem Typnamen greppen)

Abnahme: Alle Tests grün, Web-UI baut, Versionsbump Server/Database/UI.
```

---

## Prompt P13 — Bot-Steuerung & Monitoring in CoinMonsterMaui.Net (DCA-11)

```
Kontext: Repository CryptoManager.Net, P9–P12 sind umgesetzt. Lies im Ordner
doc/Architeture/Feature DCA-Futures-Bot/ die Story DCA-11, ARCHITEKTUR §8.8 und §8.11,
doc/Architeture/CoinMonsterMaui-Trading-Modes.md (ServerAccount-Modus) und
images/bitsgap-01-uebersicht-chart-botliste.png (Liste, Summenzeile, Chart-Linien "DCA"
und "Take Profit").

Aufgabe:
1. ServerBotRuntimeClient (aus P9) vervollständigen und in MauiProgram registrieren
   (nur sinnvoll im ServerAccount-Modus; im Standalone-Modus deaktivierter Hinweis mit
   Link /account).
2. BotListPanel um die Tabs "Laufende Bots" | "Verlauf" erweitern:
   - Summenzeile und Spalten nach DCA-11 AK1 (Risiko-Gauge = Abstand zur Liquidation)
   - Status-Chips (Active/Paused/Stopped/Error/ManualSync, TP/SL aktiv)
   - Polling 10 s, nur bei sichtbarem Tab
3. "Fortfahren" im Panel → Start-Dialog:
   - API-Key-Auswahl (GET Futures/apikeys, Live/Demo-Kennzeichen), Name, Paper-Schalter
   - POST /DcaBots/validate mit Anzeige der Issues (V09–V12 inkl. Klartext)
   - bei Live: Echtgeld-Bestätigung (Checkbox + Eingabe des Symbols)
   - danach anlegen + starten
   - "Verfügbar für die Bot-Nutzung" zeigt jetzt AvailableMargin des gewählten Keys
4. Bot-Detail:
   - Kennzahlen, Zyklen, Orders, Journal (paged)
   - Aktionen Bearbeiten (Panel im Bearbeiten-Modus; Identitätsfelder gesperrt;
     Hinweis "gilt ab nächstem Zyklus" für Leiterfelder), Pausieren/Fortsetzen,
     Stoppen (Dialog ClosePosition/KeepPosition), Neu starten aus dem Verlauf
5. DcaOverlaySource Modus Live: GET /DcaBots/{id}/live alle 3 s, solange der Bot
   ausgewählt und die Seite sichtbar ist (gefüllte/offene MOs, Ø als "DCA"-Linie, TP,
   SL, Liquidation laut Börse).
6. Fehlerbehandlung über das bestehende RestService-onError-Muster (Snackbar).

Abnahme: Gegen die lokale Runtime + Demo/Paper-Bot: starten, beobachten, bearbeiten,
pausieren, stoppen, neu starten. Alles funktioniert in der App; Standalone-Modus zeigt
den Hinweis.
```

---

## Prompt P14 — Live-vs-Backtest-Abgleich (DCA-12)

```
Kontext: Repository CryptoManager.Net, P13 ist umgesetzt. Lies im Ordner
doc/Architeture/Feature DCA-Futures-Bot/ die Story DCA-12 und ARCHITEKTUR §9.1
(Backtest-Treue als Stufe-3-Qualitätsmaß).

Aufgabe:
1. Server: GET /DcaBots/{id}/config-history (Versionen mit AppliedFromCycleNo und
   Zeitpunkten) und GET /DcaBots/{id}/cycles mit allen Fill-Details (falls noch nicht
   vollständig).
2. CoinMonsterMaui: Aktion "Mit Backtest vergleichen" im Bot-Detail
   - Laufzeit des Bots als Zeitraum
   - Konfigurationshistorie als Folge von ConfigChangeRequested-Ereignissen in den
     BacktestRunner einspeisen (Runner um geplante Ereignisse erweitern, falls nötig;
     rein in der Bots-Bibliothek)
   - Startpreis/-zeit = echter Bot-Start
3. Gegenüberstellung je Zyklus (Start/Ende, Füllpreise, Anzahl MOs, PnL live vs.
   simuliert, Abweichung markiert) + Kennzahl "Backtest-Treue" (Korrelation der
   Zyklus-PnL, Abweichung Gesamt-PnL %). Ergebnis als BacktestRun mit Verweis auf den
   Server-Bot in bots.db speichern.
4. Tests in Bots.Tests: Runner mit geplanten Konfigurationswechseln; Treue-Kennzahl.

Abnahme: Für einen Paper-Bot liegt die Abweichung der Gesamt-PnL unter 1 % (gleiche
Engine, gleiche Kurse). Für einen Demo-Bot ist die Abweichung dokumentiert und erklärt
(Slippage, Teilfüllungen, Latenz).
```

---

## Prompt P15 — Abnahme Stufe 2 & Inbetriebnahme

```
Kontext: Repository CryptoManager.Net, P9–P14 sind umgesetzt. Lies alle Dokumente im
Ordner doc/Architeture/Feature DCA-Futures-Bot/ sowie
.claude/skills/trading-docs/SKILL.md.

Aufgabe:
1. Jede Akzeptanzkriterien-Zeile von DCA-8 bis DCA-12 prüfen; Abweichungen mit
   Datei:Zeile auflisten, beheben oder begründen → ABNAHME_Stufe2.md.
2. Sicherheits-Review der neuen Server-Pfade:
   - Benutzer-Scoping jedes Endpunkts
   - keine Secrets in Journal/Logs/Benachrichtigungen
   - Exklusivitätssperren
   - Verhalten bei Server-Neustart mitten im Zyklus (Smoke aus P11 wiederholen)
3. doc/AI/Architecture.md um den Server-Teil erweitern (Bots/-Ordner, Runner/Mailbox/
   Outbox, Account-Exklusivität, neue DbSets, Migrationsstand, neue Background-Services,
   neue IChildTradingClient-Member) und die veraltete Migrationsanzahl korrigieren.
4. Neues deutsches Endbenutzer-Handbuch doc/DCA-Bot-Benutzerhandbuch.md im Stil der
   bestehenden Handbücher (ohne Code/Dateipfade; Konfiguration, Backtest lesen,
   Bot starten/stoppen, Risiken, bekannte Grenzen) und in der Tabelle von
   .claude/skills/trading-docs/SKILL.md registrieren.
5. Inbetriebnahme-Checkliste in ABNAHME_Stufe2.md:
   - Paper (≥ 7 Tage) → Demo/Testnet (≥ 7 Tage) → erster Live-Bot mit Kleinstbetrag
   - Den Live-Start führt der USER selbst durch, nie automatisiert und nie auf LaptopMK
     ohne seine Anweisung.
   - Vor dem Speichern von Risikowerten auf einem Live-Konto Position/PnL-Zustand prüfen.

Abnahme: Beide Abnahme-Dokumente vollständig, Handbuch und Architecture.md aktualisiert,
alle Tests grün, Release-Commit nach Hauskonvention (Skill release-commit) erst auf
Anweisung des Users.
```

---

### Hinweise

- **Parität ist das Herzstück.** Wer die Engine anfasst, erhöht `DcaEngine.Version`, und alle Engine- und Backtest-Tests müssen grün bleiben. Ein Fix „nur im Server" oder „nur im Backtest" ist ausgeschlossen (E1).
- **Stufe 3 nicht vorwegnehmen:** keine Optimierer-UI, kein KI-Client, keine Feature-Zeitreihen. Nur die in ARCHITEKTUR §9.1 genannten Schnittstellen bauen und **benutzen**.
- **Echtgeld:** Bots handeln mit Hebel. Jede neue Funktion durchläuft Paper → Demo/Testnet, bevor sie ein Live-Konto berührt.
