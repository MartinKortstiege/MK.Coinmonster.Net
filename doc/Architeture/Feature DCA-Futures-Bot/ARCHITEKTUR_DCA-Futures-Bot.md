# Architektur: DCA-Futures-Bot

> Stand: 2026-10-22 · Status: geplant, noch nicht umgesetzt.
>
> **Grundlagen:**
> - `FEATURE_DCA-Futures-Bot_Userstories.md`: Stories DCA-1 bis DCA-15, Einstellungen, Validierungsregeln.
> - `doc/AI/Architecture.md`: Ist-Stand Server/UI 2026.8.10.1559 und Charts/CoinMonsterMaui-Abschnitt 2026-09-14. **Achtung:** Die Migrationsanzahl dort ist veraltet; heute sind es 90, die neueste ist `20260827211757_AddFuturesTrailingTp`.
> - `doc/Architeture/CoinMonsterMaui-Trading-Modes.md`.
>
> Die hier genannten Code-Fakten (Klassen, Signaturen, Lücken) wurden am 2026-10-22 im Repo recherchiert. Bei Abweichungen gilt der Code.

## 1. Zielbild & Leitentscheidungen

```
                    ┌──────────────────── CryptoManager.Net.Bots (net10.0, keine Abhängigkeiten) ────────────────────┐
                    │  DcaBotConfig ── DcaPlanner ── DcaConfigValidator ── DcaPresetFactory ── ParameterDescriptor   │
                    │  DcaEngine (rein: Handle(State, Event) → State', Commands)   IEntryGate ◄── MarketContext      │
                    │  BacktestRunner ── SimulatedVenue ── IntrabarPath ── Fee/Funding ── BacktestMetrics ── Scorer  │
                    └───────▲───────────────────────────────▲───────────────────────────────────▲────────────────────┘
                            │                               │                                   │
   Stufe 1  ┌───────────────┴────────────┐   Stufe 2 ┌─────┴──────────────────────────┐ Stufe 3 ┌┴───────────────────────────┐
   (MAUI)   │ CoinMonsterMaui.Net /bots  │  (Server) │ DcaBotEngineService            │ (MAUI/  │ Optimizer (Batch-Backtests) │
            │  Panel ─ Chart-Overlay     │           │  DcaBotRunner je Bot (Mailbox) │  Server)│ MarketContextProvider       │
            │  BacktestService           │           │  ─ dieselbe DcaEngine ─        │         │ (Volumen-Strategie, TV)     │
            │  backtest.db  bots.db      │◄── REST ──│  BotExchangeAdapter            │         │ KI-Berater → RegimePolicy   │
            └─────────────┬──────────────┘   (JWT)   │   └► IChildTradingClient (+Erw.)│         └─────────────────────────────┘
                          │ öffentliche Endpunkte    └───────────────┬────────────────┘
                          ▼ (CryptoClients.Net)                      ▼
                    Börse: Perpetual-Kerzen, Symbol-Regeln, Funding       Börse: Orders, Positionen, Fills (WS + Poll)
```

| # | Entscheidung | Begründung | Konsequenz |
|---|---|---|---|
| E1 | **Ein Strategie-Kern für Backtest und Live:** `DcaEngine` als reiner, deterministischer Zustandsautomat (Ereignis rein → Zustand + Kommandos raus). | Backtest und Live dürfen nicht auseinanderlaufen. Ohne Parität sind Stufe-3-Optimierungen wertlos. | Die Engine kennt weder Uhr noch I/O noch Börse. Backtest (`SimulatedVenue`) und Live (`BotExchangeAdapter`) sind nur unterschiedliche Ausführungsschichten. |
| E2 | **Neue Bibliothek `CryptoManager.Net.Bots` ohne Paketabhängigkeiten.** Sie enthält nur Rechnen und Entscheiden. Kein CryptoClients.Net, kein Blazor/Charts, keine Datenbank. | Die Bibliothek wird von MAUI, Server, Tests und später einem Optimierer referenziert, und jeder davon erbt ihre Abhängigkeiten. (1) Mit CryptoClients.Net wäre sie an eine Exchange-SDK-Version gebunden. Heute nutzen Server und MAUI zwar beide 5.1.0, aber jedes SDK-Update müsste dann überall gleichzeitig passieren, obwohl die Bot-Logik das SDK gar nicht braucht. (2) Mit Charts (z. B. für `ChartCandle`) müsste der Server eine Blazor-UI-Bibliothek laden. Genau das ist heute das Problem von `CryptoManager.Net.Indicators`. (3) Reine Logik ohne I/O ist schnell und deterministisch testbar. Gleiches Prinzip wie das bestehende `CryptoManager.Net.Trading.Abstractions`. | Eigene kleine Typen (`Candle`, `SymbolTradingRules`). Die Börsenanbindung bleibt, wo sie ist (MAUI: `CryptoManager.Net.Trading`; Server: `IChildTradingClient`), und übersetzt über dünne Adapter. |
| E3 | **Konfiguration = versioniertes, kanonisch serialisiertes Schema** (`DcaBotConfig`, `SchemaVersion`, `ConfigHash`). | Dieselbe JSON wandert MAUI → Server → Optimierer. Der Hash dedupliziert Backtests in Stufe 3. | Schema-Änderungen nur mit Versionssprung und Migrationsfunktion. |
| E4 | **Backtests auf Perpetual-1m-Kerzen direkt von der Börse** in einem eigenen, nicht prunenden Store (`backtest.db`). | Der Chart lädt Spot (`KlinesController` = `TradingMode.Spot`), und `CandleCache` hält 1m nur 2 Tage. | Neuer Datenpfad über CryptoClients.Net-Public-Endpunkte. Kein Server nötig, Standalone-fähig. |
| E5 | **Intrabar-Modell explizit** (TradingView-Heuristik, optional pessimistisch). Mehrdeutige Kerzen werden gezählt und ausgewiesen. | 1m-OHLC kennt die Reihenfolge von Hoch/Tief nicht. | Ergebnisqualität ist transparent statt scheinbar exakt. |
| E6 | **Konfigurationsänderungen nach Feldklassen:** Risikofelder wirken sofort, Leiterfelder ab dem nächsten Zyklus, Identitätsfelder nie. | Live-Bearbeitung (Stufe 2) und Regime-Wechsel (Stufe 3) brauchen saubere Übergänge. | Die Engine führt `PendingConfig`. Wechsel an der Zyklusgrenze ist eine eingebaute Fähigkeit. |
| E7 | **Erweiterungspunkte jetzt anlegen, Funktionen später:** `IEntryGate`, `MarketContext`/`IMarketContextProvider` (Null-Implementierung), `ParameterDescriptor`, `IBacktestScorer` (Default), reproduzierbare `BacktestRun`-Metadaten, Konfigurationshistorie, Entscheidungs-Journal. | Stufe 3 soll ohne Umbau andocken. | Jede Vorkehrung wird schon in Stufe 1/2 benutzt (UI-Grenzen, Pump/Dump-Gate, Sortierung), es gibt keinen toten Code. |
| E8 | **Live: Server-Runtime mit eigener Mailbox je Bot, Outbox-Persistenz, nativem SL an der Börse.** | Fills von ruhenden Limit-Orders müssen über Stunden/Tage verlässlich erkannt werden. Server-Ausfall darf keine ungeschützte Position hinterlassen. | `IChildTradingClient` wird gezielt erweitert. Fill-Erkennung über den User-Futures-Data-Tracker (WS + Poll) statt Kurzzeit-Polling. |
| E9 | **Account-Exklusivität:** Ein Bot-Account ist weder Copy-Master/-Child noch Signal-Child. Je Account + Symbol höchstens ein aktiver Bot, One-Way-Modus. | EquityGuard, SignalGuard, `PositionReconciliationService`, `SignalReconciliationService` und `FuturesTrailingTpService` arbeiten auf Positionen bzw. ganzen Accounts, nicht auf ClientOrderIds. | Gegenseitige Sperren in Bot-, Copy-, Signal- und ApiKeys-Controllern; ein `DCA-`-Präfix nur als zusätzliche Absicherung. |
| E10 | **KI ist Berater, nie Ausführer; alles, was sie liefert, ist eine gespeicherte Zeitreihe.** | Determinismus, Nachvollziehbarkeit, Kosten und Latenz. | Backtests können KI-Einschätzungen nachspielen. Ohne KI gilt „keine Änderung". |

## 2. Projekt- & Modulstruktur

### 2.1 Neu

```
CryptoManager.Net.Bots/                         net10.0, KEINE PackageReferences, keine ProjectReferences
  Core/         Candle.cs (readonly record struct) · CandleSeries.cs (unveränderlich, Arrays, thread-safe lesbar)
                SymbolTradingRules.cs · TradeDirection.cs (+ MarginMode) · DecimalRounding.cs · DecimalText.cs
                BotEvent.cs · BotCommand.cs (+ CycleSummary, DecisionTrace) · BotStatus.cs · OrderRef.cs · IBotEngine.cs
  Dca/          DcaBotConfig.cs (+ Sub-Records) · DcaConfigSchema.cs (Version, Kanonisierung, Hash, Feldklassen)
                DcaPlanner.cs · DcaPlan.cs · DcaLadder.cs · DcaPriceRules.cs · LiquidationEstimator.cs
                DcaConfigValidator.cs (+ ValidationIssue, ConfigFix, DcaValidationContext, DcaEvaluation)
                DcaPresetFactory.cs + Presets/dca-presets.json (EmbeddedResource)
                DcaEngine.cs · DcaEngineStep.cs · DcaBotState.cs (+ Serializer) · DcaConfigEditor.cs (P6)
  Gates/        IEntryGate.cs (+ GateContext, GateDecision, CloseSample) · PumpDumpGate.cs · PriceRangeGate.cs · GateFactory.cs
  Market/       MarketContext.cs (+ IMarketContextProvider, NullMarketContextProvider)
                IPerpMarketDataSource.cs (+ PerpSymbolInfo, FundingPoint, DataLoadProgress, MarketDataException)
                CoverageCalculator.cs (+ TimeRange) · PerpSymbolResolver.cs
  Backtesting/  BacktestRunner.cs (+ intern BacktestSimulation) · SimulatedVenue.cs (Gebühren, Funding, Liquidation) · IntrabarPath.cs
                BacktestSettings.cs · BacktestResult.cs (+ BacktestMetrics, BacktestFill, EquityPoint, BacktestRunInfo)
                EquityTracker.cs · DataFingerprint.cs · IBacktestScorer.cs (+ DefaultBacktestScorer)
                BacktestRunKey.cs · BacktestResultSerializer.cs (gzip-JSON) · BacktestCycleLevels.cs (P7)
  Parameters/   ParameterDescriptor.cs · DcaParameterCatalog.cs
  Optimization/ ParameterSpace · Strategien · OptimizationObjective · OptimizationRunner · ParetoFront · Export (O2/O3)
  Features/     FeatureDefinition.cs (+ FeatureTimeframe, FeatureKind, VwapPeriod) · IndicatorCatalog.cs (I1/I2)
  Gates/        … · IndicatorGates.cs (Schwelle, Kurs vs. Indikator, Kreuzung; I2)
CryptoManager.Net.Bots.Tests/                   NUnit 4 (wie CryptoManager.Net.Charts.Tests)

CryptoManager.Net.Charts.Abstractions/          net10.0, keine Verweise (I1): ChartCandle - per Type-Forward aus Charts
CryptoManager.Net.Bots.Indicators/              net10.0, Brücke Bots ↔ Indicators (I1), kein Blazor
                TimeframeAggregator.cs (5m/15m/1h/4h/1d aus 1m) · IndicatorFeatures.cs (+ FeatureSeries, Version)
                IndicatorMarketContextProvider.cs
                (FeatureDefinition, FeatureTimeframe und IndicatorCatalog seit I2 in Bots/Features)
CryptoManager.Net.Bots.Indicators.Tests/        NUnit 4
```

Aufnahme in `CoinMonsterMaui.Net.slnx` (Stufe 1) und `CryptoManager.Net.Server.sln` (Stufe 2).

**Abhängigkeiten seit I1:** `Indicators` → `Charts.Abstractions` (nicht mehr `Charts`); `Charts` → `Charts.Abstractions`;
`Bots.Indicators` → `Bots` + `Indicators`; `Bots` bleibt ohne Verweise (E2). Der Name `Charts.Abstractions` folgt dem
Namespace, den `ChartCandle` schon hatte: Ein Type-Forward verlangt denselben vollen Namen. So bauen Chart-Code und
Charts.Tests unverändert (wie `Trading.Abstractions` neben `Trading`).

### 2.2 Änderungen an bestehenden Projekten

| Projekt | Stufe | Änderung |
|---|---|---|
| `CryptoManager.Net.Trading` | 1 | `ExchangePerpMarketDataSource : IPerpMarketDataSource` (CryptoClients.Net, öffentliche Perpetual-Endpunkte). ProjectReference auf `CryptoManager.Net.Bots`. |
| `CryptoManager.Net.Trading` | 2 | `IBotRuntimeClient` + `ServerBotRuntimeClient` (HTTP, benannter Client `"CryptoManagerServer"` mit `JwtAuthDelegatingHandler`), DTO-Spiegel. |
| `CryptoManager.Net.Charts` | 1 | Overlay-Schnittstelle `IChartOverlaySource` + Records (`Abstractions/ChartOverlay.cs`), reine Klassen `Overlays/ChartOverlayDiff` + `Overlays/OverlayLayout` (getestet). `TradingChartPage`-Parameter `Overlay`, `SidePanel`, `SymbolChanged`, `WatchlistCollapsible`, öffentliche Methoden `SelectSymbolAsync`, `RevealRangeAsync` (Overlay-Teil in `TradingChartPage.Overlay.cs`). `ChartDisplaySettings.WatchlistCollapsed`, `ChartToolbar.ShowWatchlistToggle`. **Keine** Referenz auf `Bots`; der Host übersetzt in Overlay-Records. Umgesetzt mit P5 (§7.3). |
| `CoinMonsterMaui.Net` | 1 | Seite `/bots`, `Components/Bots/*`, `Data/BacktestDataStore.cs`, `Data/BotStore.cs`, `Services/Bots/*`, DI, NavMenu. |
| `CoinMonsterMaui.Net` | 2 | Tabs „Laufende Bots"/„Verlauf", Start-Dialog, Bot-Detail, Live-Overlay. |
| `CryptoManager.Net` (Server) | 2 | Ordner `Bots/`, `DcaBotsController`, Request/Response-DTOs, Erweiterungen an `IChildTradingClient`/`MasterOrderClassifier`/`IAccountResolver`/Copy-, Signal-, ApiKeys-, Futures-Controller/`FuturesTrailingTpService`, Benachrichtigungs-Flags. |
| `CryptoManager.Net.Database` | 2 | Entities `DcaBot*` + Migration `DcaBots`, neue `User`-Flags. |
| `CryptoManager.Net.UI` (Web) | 2 | Nur die zwei neuen Notify-Flags auf `ProfilePage.razor`. Keine Bot-Oberfläche im Web (bewusst). |

## 3. Domänenmodell (Überblick)

```
DcaBotConfig (unveränderlich, versioniert)
 ├─ Identity:  Exchange, Symbol, Direction                                   (nie änderbar)
 ├─ Ladder:    Leverage, MarginMode, StartCondition, BaseOrder, Averaging,   (ab nächstem Zyklus)
 │             CycleCooldownSeconds, EntryGates[]
 └─ Risk:      TakeProfit, StopLoss, Risk{PumpDump, TotalProfitTarget,        (sofort)
               MaxTotalLoss, MaxPrice, MinPrice, ReinvestProfit}

DcaBotState (serialisierbar)                      BotEvent  ──►  DcaEngine.Handle  ──►  BotCommand[]
 ├─ Status, Config, PendingConfig?, Totals        (Zeit immer im Ereignis)              (Place/Cancel/SetStop/
 ├─ GateState (BlockedUntil, Gründe)                                                     Close/Timer/Journal/Status)
 └─ Cycle? (Nr, Phase, Anker, Leiter, Orders[ref], Position Q/A, TP/SL, Trailing-Extrem, PnL)
```

## 4. Konfigurationsmodell

### 4.1 Schema v1 (Beispiel, kanonisches JSON)

```json
{
  "schemaVersion": 1,
  "exchange": "Bybit",
  "symbol": "BTCUSDT",
  "direction": "Long",
  "leverage": 10,
  "marginMode": "Cross",
  "startCondition": { "kind": "Immediate" },
  "baseOrder":  { "margin": 25, "orderType": "Limit", "limitTimeoutSec": 120, "maxReprices": 3 },
  "averaging":  { "margin": 75, "count": 3, "stepPct": 1.5, "stepMultiplier": 1.2, "amountMultiplier": 1.5, "maxActive": 3 },
  "takeProfit": { "mode": "Regular", "pct": 1.0, "reference": "AveragePrice", "orderType": "Limit",
                  "trailingActivationPct": null, "trailingDeviationPct": null },
  "stopLoss":   { "enabled": false, "mode": "Regular", "pct": 5.0, "reference": "MaxWeightedAverage", "afterHit": "StopBot" },
  "risk": {
    "pumpDump": { "enabled": true, "windowMinutes": 15, "thresholdPct": 3.0, "cooldownMinutes": 30 },
    "totalProfitTarget": null,
    "maxTotalLoss": null,
    "maxPrice": null, "minPrice": null,
    "reinvestProfit": false
  },
  "cycleCooldownSeconds": 0,
  "entryGates": []
}
```

- `totalProfitTarget` und `maxTotalLoss` haben die Form `{ "value": 20, "unit": "PercentOfMargin" | "Usdt" }`.
- `entryGates` ist in v1 leer. Ein unbekannter Gate-Typ führt zu einem Validierungsfehler, nie zum stillen Ignorieren. Stufe 3 trägt hier z. B. `{ "kind": "MarketPhase", "allow": ["Accumulation","Range"] }` ein. Das Gate-Konzept ist damit von Anfang an im Schema.
- `symbol` ist das **Perpetual-Symbol der Börse** (z. B. `BTCUSDT`), nicht die Spot-Id `Bybit-BTC-USDT` der Watchlist. Die Abbildung macht der Host (§7.1).
- `InitialMargin` wird nicht gespeichert, sondern abgeleitet: `baseOrder.margin + averaging.margin`.
- `BacktestSettings` sind **nicht** Teil der Konfiguration und auch nicht des Hashs.

### 4.2 Kanonisierung, Hash, Versionen

- **Kanonisches JSON:** camelCase, Eigenschaften in Deklarationsreihenfolge, Dezimalzahlen invariant ohne überflüssige Nullen, `null`-Felder werden geschrieben. `ConfigHash = SHA-256(UTF-8(kanonisches JSON))`, hex, klein geschrieben.
- **`SchemaVersion`:** Jede Feldänderung erhöht sie. `DcaConfigSchema.Upgrade(json)` hebt alte Versionen schrittweise an. Unbekannte, höhere Versionen werden abgelehnt.
- **`DcaEngine.Version`:** SemVer-String, erhöht bei **jeder** Verhaltensänderung der Engine oder des Simulators. Er wird in jedem Backtest-Lauf und jedem Live-Bot gespeichert.
- **Schema v2 (Y1, 28.10.2026):**
  - **Neu:** der optionale Block `dynamics` (DCA-16). Er hat einen Hauptschalter `enabled` und später einen Unterblock je
    Baustein mit eigenem `enabled`. Fehlt er, ist der Bot statisch, und er steht dann nicht im JSON.
  - **Upgrade:** v1 wird ohne Änderung der Felder auf v2 gehoben.
  - **Hashes:** Alle Hashes und Lauf-Schlüssel haben sich damit einmal geändert. Das hat der User freigegeben, weil es
    nur Testläufe gab.
  - **Ältere Leser:** Eine App oder ein Server, der v2 nicht kennt, lehnt v2-Konfigurationen ab, statt Bausteine still
    zu ignorieren.
- **Wirksame Konfiguration:** `DcaDynamics.Effective(config)` lässt ausgeschaltete Bausteine weg. Ohne aktiven Baustein
  ist das genau die statische Konfiguration.
  - Engine (`DcaBotState.Create`, Konfigurationswechsel), Validator und Backtest arbeiten nur mit ihr.
  - Der Lauf-Schlüssel nimmt `DcaDynamics.RunHash` (Hash der wirksamen Konfiguration). Ein ausgeschalteter Baustein
    ergibt daher denselben Lauf wie keiner, er kommt „aus Speicher“.
  - Der `ConfigHash` der gespeicherten Konfiguration enthält ausgeschaltete Bausteine mit ihren Einstellungen (entschieden
    28.10.2026). So erkennt „Speichern“ jede Änderung.
  - `DcaDynamics.ToStatic` liefert den statischen Zwilling: Hauptschalter aus, Einstellungen bleiben (Optimierer, DCA-19).
  - Feldklasse von `dynamics`: Leiter (ab dem nächsten Zyklus). Ein Baustein, der sofort wirken muss, bekommt einen
    eigenen, längeren Eintrag davor.
- **`bots.db` Schema 5:** Die gespeicherten Konfigurationen werden als v2 neu geschrieben und bekommen ihren v2-Hash.
  Läufe und Optimierungs-Jobs behalten die Hashes, mit denen sie liefen, wie nach einem Engine-Wechsel.

### 4.3 Parameter-Katalog (Vorkehrung für Stufe 3, genutzt ab Stufe 1)

`ParameterDescriptor(Path, DisplayName, Unit, Min, Max, Step, DefaultValue, FieldClass, Optimizable, InfoText)` für jedes numerische und jedes Enum-Feld, zentral in `DcaParameterCatalog`. Die UI nimmt daraus Eingabegrenzen, Schrittweiten und ⓘ-Texte. Der Optimierer nimmt daraus den Suchraum. Es gibt nur **eine** Quelle für Grenzen.

## 5. Rechenkern (verbindlich)

**Notation:**
- `dir` = +1 bei Long, −1 bei Short; `L` = Hebel
- `P₀` = Anker = **tatsächlicher** Durchschnitts-Füllpreis der Basisorder (bei der Planung der Referenzpreis)
- `M_B` = Marge Basisorder, `M_A` = Marge aller MOs, `N` = Anzahl MOs
- `s` = Schritt in %, `m_s` = Schritt-Multiplikator, `m_a` = Betrags-Multiplikator
- `MMR` = Maintenance-Margin-Rate

Alle Rechnungen in `decimal`.

### 5.1 Order-Leiter

```
Abstand MO i (i = 1..N) vom Anker, in %:   d_i = s · Σ_{j=0}^{i-1} m_s^j          (m_s = 1 ⇒ d_i = i · s)
Preis MO i:                                P_i = P₀ · (1 − dir · d_i / 100)        → auf PriceStep: Long abrunden, Short aufrunden
Abdeckung:                                 C   = d_N
Marge MO i:                                a_i = a_1 · m_a^{i-1},  a_1 = M_A / Σ_{j=0}^{N-1} m_a^j   (m_a = 1 ⇒ a_1 = M_A / N)
Menge:                                     q_0 = floor_step(M_B · L / P₀),   q_i = floor_step(a_i · L / P_i)
Notional:                                  n_i = q_i · P_i
Gebundene Marge (nach Rundung):            Σ n_i / L   (≤ anfängliche Marge; Differenz = „Rundungsrest", wird angezeigt)
```

- Die Leiter wird **nach dem Basis-Fill neu am echten Anker berechnet**. Die Planung vor dem Start dient nur der Vorschau und Validierung.
- `MaxActiveAveragingOrders = K`: Im Orderbuch liegen nur die nächsten K ungefüllten MOs. Füllt eine, rückt die nächste nach.
- MOs außerhalb von `[MinPrice, MaxPrice]` und MOs hinter einem (Trailing-)SL werden übersprungen bzw. storniert. Das wird im Journal vermerkt.

### 5.2 Presets → Schritt

`s = C / Σ_{j=0}^{N-1} m_s^j` (die Abdeckung `C` stammt aus den Preset-Daten). Basis-Anteil × anfängliche Marge = `M_B`, der Rest ist `M_A`.

### 5.3 Durchschnittspreis, Take Profit

```
Durchschnitt nach gefüllten Stufen:     A = Σ q_i · P̂_i / Σ q_i          (P̂ = echter Füllpreis; Teilfüllungen mit gefüllter Menge)
Max. gewichteter Durchschnitt:          A_max = Durchschnitt, wenn alle N MOs zu P_i gefüllt wären (fix ab Anker)
TP-Referenz:                            R = A (Durchschnittspreis) | P₀ (Basisorderpreis)
TP-Preis (Regulär):                     TP = R · (1 + dir · tp / 100)     → auf Tick: Long aufrunden, Short abrunden
Trailing-TP:   Aktivierung bei          R · (1 + dir · act / 100); danach Extrem E mitführen (Long max, Short min);
               Auslösung bei            Preis ≤ E · (1 − dev/100) (Long) bzw. ≥ E · (1 + dev/100) (Short) → Markt-Close
               Validierung:             0 < dev < act
GuV-Anzeige (Bitsgap, brutto):          Σ q_i · P̂_i · tp / 100;   netto zusätzlich abzüglich geschätzter Gebühren (§5.6)
```

Nach jeder MO-Füllung werden TP-Preis und TP-Menge neu gesetzt (Limit-TP: Cancel + Place mit neuer Revision; Markt-TP: Positions-TP neu setzen).

### 5.4 Stop Loss

```
SL-Referenz:  A_max (Default, Bitsgap „max. gewichteter Durchschnitt", fix ab Anker) | A (wandert mit jeder Füllung)
SL-Preis:     SL = Ref · (1 − dir · sl / 100)     → auf Tick zum Einstand hin runden (Long auf, Short ab)
Trailing-SL:  Start = Regulär-SL; bei neuem günstigen Extrem E:  SL = max(SL, E · (1 − sl/100)) (Long) bzw. min(...) (Short).
              Er wandert nie zurück; MOs hinter dem SL werden storniert.
Ausführung:   immer Markt (live: nativer Positions-Stop an der Börse)
Nach Auslösung: afterHit = StopBot (Default) | NewCycle
```

### 5.5 Liquidationspreis (Schätzung, linearer USDT-Kontrakt)

```
Long:   P_liq = (A · Q − M_pos) / (Q · (1 − MMR))
Short:  P_liq = (A · Q + M_pos) / (Q · (1 + MMR))
Q     = Positionsmenge
M_pos = Isolated: Σ (q_i · P̂_i / L) der gefüllten Orders
        Cross:    Kontokapital (Backtest: BacktestSettings.AccountEquity; live: von der Börse gemeldet) + realisierter Bot-PnL
Prüfpunkt V04 (Planung): alle N MOs gefüllt, Isolated-Formel bzw. Cross mit AccountEquity;
                         P_liq muss mit Puffer (Default 1 %) hinter P_N liegen.
MMR:    aus der Risk-Limit-Stufe der Börse, falls verfügbar; sonst konfigurierbarer Default 1.0 % (konservativ; Bybit BTC = 0.5 %)
```

Plausibilitätscheck: Bei Isolated und einer einzigen Order gilt `M_pos = Q·A/L`. Die Formel wird dann zu `A·(1 − 1/L)/(1 − MMR)`. Die Schätzung vernachlässigt die geschätzte Schließgebühr, die die Börse in die Maintenance Margin einrechnet. Das deckt der Puffer ab. **Live gilt immer der Liquidationspreis, den die Börse meldet.**

### 5.6 PnL, Gebühren, Funding, Kennzahlen

```
Gebühr je Fill:          Notional · (maker | taker)        Limit-Fill = maker; Markt/Stop = taker;
                                                           marktfähige Limit-Order beim Platzieren = taker
Funding je Termin:       −dir · Q · P_mark · rate          (positive Rate: Long zahlt); Termine aus der Funding-Historie (8h/4h/1h je Symbol)
Realisierter Zyklus-PnL: dir · Σ q_exit · (P_exit − A) − Gebühren − Funding
Unrealisiert:            dir · Q · (P − A)
Gesamt-GuV:              Σ realisiert + unrealisiert(aktueller Zyklus)        Bot-Profit = Σ realisiert
Aktueller Wert:          anfängliche Marge + Gesamt-GuV                       Tägl. Mittel = Bot-Profit / Laufzeit in Tagen
Risiko-Anzeige:          |P − P_liq| / P
ROI:                     Netto-Gewinn / anfängliche Marge;   annualisiert (1 + ROI)^(365/Tage) − 1 (erst ab 7 Tagen anzeigen)
Max. Drawdown:           max_t (Peak_t − E_t) / Peak_t,  E_t = Marge + realisiert_t + unrealisiert_t
Profit-Faktor:           Σ Gewinne / |Σ Verluste| über Zyklen
```

### 5.7 Gates (Stufe 1)

```
PumpDumpGate:   auf jedem 1m-Kerzenschluss t:  |Close_t / Close_{t−W} − 1| · 100 ≥ X  ⇒  BlockedUntil = t + Cooldown
                sperrt NUR den Zyklusstart (Bitsgap-Semantik); W/X/Cooldown sind Konfiguration
PriceRangeGate: kein Zyklusstart, wenn Preis > MaxPrice oder < MinPrice
```

### 5.8 Testvektor TV-1 (als Unit-Test übernehmen)

Long BTCUSDT, Anker 80 000, `M_B` 25, `M_A` 75, N 3, s 1.5 %, `m_s` 1.2, `m_a` 1.5, L 10, Tick 0.1, Mengen-Schritt 0.001, MMR 0.5 %, TP 1 % vom Durchschnitt, SL 5 % vom max. gewichteten Durchschnitt:

| Stufe | d_i % | Preis | Marge | Menge | Notional | Ø danach | TP danach |
|---|---|---|---|---|---|---|---|
| Basis | 0 | 80 000.0 | 25.000000 | 0.003 | 240.000 | 80 000.0 | 80 800.0 |
| MO 1 | 1.5 | 78 800.0 | 15.789474 | 0.002 | 157.600 | 79 520.0 | 80 315.2 |
| MO 2 | 3.3 | 77 360.0 | 23.684211 | 0.003 | 232.080 | 78 710.0 | 79 497.1 |
| MO 3 | 5.46 | 75 632.0 | 35.526316 | 0.004 | 302.528 | 77 684.0 | 78 460.9 |

Daraus folgt:
- `A_max` = 77 684.0, SL = 73 799.8.
- Gebundene Marge = 93.2208 bei 100 geplant; der Rundungsrest von 6.78 wird angezeigt.
- `P_liq` (alle gefüllt, Isolated) ≈ 70 266.9. Er liegt hinter P₃ · 0.99 = 74 875.7, also ist V04 erfüllt. SL > `P_liq`, also ist V05 erfüllt.
- GuV-Anzeige bei Füllung nur der Basis: 240 · 1 % = 2.40 brutto. Netto (Maker 0.02 % rein und raus) ≈ 2.30.

## 6. Zyklus-Engine (`DcaEngine`)

### 6.1 Vertrag

```csharp
public interface IBotEngine<TState> {
    string Version { get; }
    (TState State, IReadOnlyList<BotCommand> Commands) Handle(TState state, BotEvent evt);
}
public sealed class DcaEngine : IBotEngine<DcaBotState> { /* rein, zustandslos, thread-safe */ }
```

**Ereignisse (`BotEvent`, jedes mit `Time`):**
- `BotStarted(ReferencePrice)`: Konfiguration, Symbolregeln und Bot-Id stecken bereits im Anfangszustand (`DcaBotState.Create(botId, config, rules)`).
- `CandleClosed(Candle, MarketContext?)`
- `PriceObserved(Price)`
- `OrderAccepted(Ref, ExchangeOrderId)`
- `OrderFilled(Ref, CumFilledQty, AvgFillPrice, CumFee, IsMaker)`: **kumulativ**, dadurch idempotent
- `OrderCanceled(Ref)`
- `OrderRejected(Ref, Reason)`
- `PositionChangedExternally(Qty, AvgPrice, Reason)`: nativer SL, Liquidation, manueller Eingriff
- `FundingApplied(Amount)`
- `TimerElapsed(Tag)`
- `PauseRequested`, `ResumeRequested`
- `StopRequested(Mode: ClosePosition | KeepPosition)`
- `ConfigChangeRequested(NewConfig)`

**Kommandos (`BotCommand`):**
- `EnsureMarketSetup(Leverage, MarginMode, OneWay)`
- `PlaceOrder(Ref, Role, Side, Kind: Limit|Market, Price?, Qty, ReduceOnly)`
- `CancelOrder(Ref)`
- `SetPositionStop(Kind: TakeProfit|StopLoss, TriggerPrice)`, `ClearPositionStop(Kind)`
- `ClosePosition(Ref, Side, Quantity, Reason)`: Seite und Menge sind dabei, damit Venue/Adapter nicht nachrechnen müssen.
- `ScheduleTimer(At, Tag)`: nur ein Hinweis. Die Engine prüft fällige Timer ohnehin bei jedem Ereignis.
- `Journal(Level, EventType, DecisionTrace)`: `DecisionTrace` = deutscher Text + sortierte, invariant formatierte Daten.
- `StatusChanged(Status, Reason, Message)`
- `CycleClosed(CycleSummary)`: in P2 ergänzt. Strukturiertes Zyklusergebnis für die Backtest-Kennzahlen (P4) und die Zyklustabelle des Servers (Stufe 2), statt Journal-Texte zu parsen.

**Umsetzung (P2):** `DcaEngine` ist zustandslos; je Ereignis arbeitet ein interner `DcaEngineStep` die Regeln ab. `DcaBotState` ist unveränderlich mit geordneten `ImmutableList`s (keine hash-sortierten Dictionaries) und wird mit denselben kanonischen JSON-Optionen wie die Konfiguration serialisiert (`DcaBotStateSerializer`). Dezimalzahlen werden überall, wo sie zu Text werden, normalisiert (`DecimalText`). Sonst würde ein aus einem Snapshot wiederhergestellter Bot andere Journal-Texte schreiben (das hat Test S17 aufgedeckt).

`OrderRef` ist deterministisch: `{Cycle}-{Role}{Index}r{Revision}`. Role ist `B` (Basis), `M` (MO), `T` (TP-Limit) oder `C` (Close). Live wird daraus die ClientOrderId `DCA-{botId:x8}-{cycle:x}-{role}{idx}r{rev}` (≤ 36 Zeichen, Bybit-Limit für `orderLinkId`).

### 6.2 Zustände

```
Bot:    Draft → Running ⇄ Paused → Stopping → Stopped(Reason)        Error / RequiresManualSync (live, Flag)
Zyklus: WaitingForStart ──Gates offen──► BaseOrderPending ──Fill──► InPosition ──TP/SL/Trailing/Ziel/Stop──► Closing ──► Closed(Reason)
                ▲                                                                                                │
                └──────────────────────────────── Cooldown abgelaufen, Ziele nicht erreicht ◄────────────────────┘
CloseReason: TakeProfit | TrailingTakeProfit | StopLoss | TrailingStopLoss | ProfitTarget | MaxLoss | Liquidation | BotStop | External
```

### 6.3 Regeln

1. **Zyklusstart** (bei `PriceObserved`/`CandleClosed`, Zustand `WaitingForStart`). Voraussetzungen: Bot `Running`, Cooldown abgelaufen, alle Gates offen (Stufe 1: PumpDump, PriceRange; Stufe 3: weitere aus `entryGates`). Dann:
   - `PendingConfig` übernehmen.
   - Bei Reinvest die Margen mit `(Marge + max(0, Bot-Profit)) / Marge` skalieren.
   - `PlaceOrder(B)` platzieren: Limit zum letzten Preis oder Markt. Für das Limit-Timeout `ScheduleTimer` setzen.
   - Eine gesperrte Gate-Entscheidung wird **einmal je Zustandswechsel** journaliert (nicht je Tick).
2. **Basis-Timeout:** Limit nicht (voll) gefüllt → Cancel, neu bepreisen; nach `maxReprices` als Markt platzieren. Teilfüllung + Timeout → Rest stornieren und mit der gefüllten Menge weitermachen, sofern sie ≥ Mindestmenge ist.
3. **Basis gefüllt:** Anker = Füllpreis, dann:
   - Leiter berechnen und die ersten K MOs platzieren.
   - TP setzen.
   - SL nativ setzen, falls aktiviert.
4. **MO gefüllt** (auch teilweise):
   - Q und A aktualisieren.
   - TP neu setzen (§5.3), SL nur bei Referenz `A`.
   - Die nächste MO nachrücken (Limit K).
5. **TP gefüllt** (Limit; teilweise → Rest-TP bleibt) bzw. **Trailing-TP ausgelöst** (`ClosePosition`):
   - Alle MOs stornieren, Positions-Stops entfernen.
   - PnL realisieren, `Closed(TakeProfit…)`, Cooldown.
6. **SL:**
   - Backtest: Der Venue löst den Positions-Stop aus.
   - Live: `PositionChangedExternally` oder Fill.
   - Danach `Closed(StopLoss)` und `afterHit` anwenden.
7. **Ziel/Max-Verlust** (bei jedem `PriceObserved`, Gesamt-GuV nach §5.6): `ClosePosition` + alles stornieren + `Stopped(ProfitTarget|MaxLoss)`.
8. **Liquidation:**
   - Backtest: Der Venue meldet sie.
   - Live: Erkennung über die Positionsänderung.
   - Danach `Stopped(Liquidation)`.
9. **Stop:**
   - `ClosePosition`: alles stornieren, Position per Markt schließen.
   - `KeepPosition`: MOs und TP stornieren, den **nativen SL belassen**, das im Journal vermerken.
10. **Konfigurationsänderung:**
    - Risikofelder sofort anwenden, TP/SL neu setzen.
    - Leiterfelder als `PendingConfig` ablegen, sie greifen beim nächsten Zyklusstart.
    - Identitätsfelder ändern → Fehler.
11. **Ablehnungen:**
    - Basis abgelehnt → bis zu 3 Wiederholungen am nächsten Kerzenschluss, dann `Error`.
    - MO abgelehnt → MO überspringen, Warnung.
    - TP-Platzierung abgelehnt → Warnung, Nachsetzen beim nächsten `PriceObserved` (der SL schützt weiter).
12. **Nachkauf-Bedingung** (I3, §9.6; nur mit `averaging.condition`), bei jedem `CandleClosed` und bei Regel 3:
    - „Im Buch, solange erfüllt“: Ist die Bedingung nicht erfüllt, werden die ungefüllten MOs storniert (Level wieder
      `Pending`) und keine neuen platziert. Ist sie wieder erfüllt, werden sie mit der nächsten Revision neu
      platziert, wie Regel 3/4 (Limit K). Eine neue Order für ein Level erst, wenn die alte bestätigt storniert ist.
    - „Markt nach Level“: keine MOs im Buch. Schließt die Kerze auf oder hinter Levels (Long: Schluss ≤ Level) und
      ist die Bedingung erfüllt, werden diese Levels in Leiter-Reihenfolge zum Markt gekauft, sonst zurückgehalten.
    - Journal je Wechsel, nicht je Kerze. SL, Liquidation und Planer rechnen weiter mit allen MOs.

### 6.4 Pflicht-Szenariotests

| # | Szenario | Prüft |
|---|---|---|
| S1 | TV-1 Long: Kurs fällt durch MO1+MO2, steigt auf TP | Ø, TP-Neusetzung (Revisionen), PnL netto |
| S2 | TV-1 gespiegelt als Short | Vorzeichen, Rundungsrichtungen |
| S3 | K = 1: MO2 wird erst nach MO1-Fill platziert, füllt in derselben Kerze | Nachrücken innerhalb eines Pfadsegments |
| S4 | TP und MO in derselben Kerze | Intrabar-Reihenfolge, Zählung „mehrdeutig" |
| S5 | SL Regulär (A_max) → StopBot; Variante NewCycle | afterHit |
| S6 | Trailing-TP: Aktivierung, Extrem, Rücklauf | Markt-Close zum richtigen Preis |
| S7 | Trailing-SL zieht nach und storniert MOs dahinter | nie rückwärts |
| S8 | Pump/Dump sperrt den Start, Cooldown läuft ab | Gate + Journal einmalig |
| S9 | Min/Max-Preis: Start gesperrt, MOs außerhalb übersprungen | PriceRangeGate |
| S10 | Gesamtgewinn-Ziel unrealisiert mitten im Zyklus erreicht | Close + Stop |
| S11 | Max-Verlust | Close + Stop |
| S12 | Reinvest skaliert den 2. Zyklus | Margen |
| S13 | Konfigurationsänderung TP sofort, Schritt erst im nächsten Zyklus | Feldklassen |
| S14 | Teilfüllung Basis + Timeout; MO teilweise, dann voll | kumulative Fills |
| S15 | Stop KeepPosition vs. ClosePosition | Kommandos |
| S16 | Gleiche Ereignisfolge zweimal → identischer Zustand (Hash) | Determinismus |
| S17 | Zustand nach jedem Ereignis serialisieren/deserialisieren → gleiches Ergebnis | Snapshot-Fähigkeit (Stufe 2) |
| S18 | Nachkauf-Bedingung „im Buch, solange erfüllt“: Basis ohne RSI gefüllt → MOs zurückgehalten; RSI < 35 → platziert; RSI ≥ 35 → storniert; Docht durch MO 1; wieder erfüllt → neu platziert (r1); TP | Kommandos, Journal einmal je Wechsel, Zähler zurückgehalten 3 / verpasst 1 |
| S19 | Zurückziehen mit Teilfüllung von MO 1 und spät bestätigtem Storno von MO 2, Bedingung inzwischen wieder erfüllt | nie zwei Orders je Level, MO 2 nach der Bestätigung neu, MO 1 übersprungen |
| S20 | „Markt nach Level“: Docht zählt nicht; Schluss unter MO 1 bei RSI ≥ 35 → zurückgehalten; RSI < 35 und Schluss unter MO 2 → MO 1 und 2 zum Markt; Level verlassen → verpasst | Markt-Orders in Leiter-Reihenfolge, einmal je Level, Zähler |
| S21 | Bedingung immer erfüllt (Engine und Backtest) | dieselben Kommandos, Füllungen, Zyklen und Kennzahlen wie ohne Bedingung |

## 7. Ausbaustufe 1 — Backtest & CoinMonsterMaui.Net

### 7.1 Marktdaten

```
IPerpMarketDataSource (Bots/Market, I/O-Abstraktion; umgesetzt in P3)
  IReadOnlyList<string> SupportedExchanges
  Task<IReadOnlyList<PerpSymbolInfo>> GetSymbolsAsync(exchange, ct)                 // alle USDT-Perpetuals, Regeln ohne MMR
  Task<PerpSymbolInfo> GetSymbolAsync(exchange, symbol, ct)                          // ein Symbol komplett: Regeln inkl. MMR + Annahmen
  int GetKlinePageSize(exchange) · int GetFundingPageSize(exchange)                  // Seitenlimit der Börse (SDK-Optionen)
  Task<IReadOnlyList<Candle>> GetKlinesAsync(exchange, symbol, interval, from, to, ct)   // eine Seite, [from, to)
  Task<IReadOnlyList<FundingPoint>> GetFundingHistoryAsync(exchange, symbol, from, to, ct)
  PerpSymbolInfo = (Exchange, Symbol, BaseAsset, QuoteAsset, Rules, ListingTime?, Assumptions[])
                   Assumptions = deutsche Hinweise auf Default-Werte (Gebühren, MMR, Kontraktgröße)

ExchangePerpMarketDataSource (CryptoManager.Net.Trading)  → CryptoClients.Net SharedApis mit TradingMode.PerpetualLinear,
                                                            öffentliche Endpunkte, kein API-Key. Exakte Interface-Namen
                                                            (Kline-, Futures-Symbol-, Funding-Rate-Client) im NuGet-Quellcode
                                                            nachschlagen. Gilt für JEDE Börse, die CryptoClients.Net mit
                                                            USDT-Perpetuals anbietet (entschieden 2026-10-23), nicht nur Bybit.
                                                            MaxLeverage/MMR, falls nicht in SharedApis: Bybit nativ
                                                            (Risk-Limit/Instrument-Info), sonst null → Defaults + Hinweis.

BacktestDataStore (CoinMonsterMaui.Net/Data, SQLite backtest.db, PRAGMA user_version = Schema-Version)
  Tabellen: PerpCandles(Exchange, Symbol, IntervalSec, OpenTime, O, H, L, C, V; PK alle Schlüssel;
                        Preise als TEXT (decimal, invariant) statt REAL → exakter, reproduzierbarer Daten-Fingerprint)
            FundingRates(Exchange, Symbol, Time, Rate) · SymbolRules(Exchange, Symbol, Json, FetchedAt) · SymbolLists(Exchange, Json, FetchedAt)
            Coverage(Exchange, Symbol, Kind, IntervalSec, FromTime, ToTime)   ← erfolgreich abgefragte Bereiche, auch ohne Daten
  EnsureRangeAsync(exchange, symbol, from, to, IProgress, ct, interval?)  → lädt nur Lücken, Fenster ≤ Seitengröße − 1 Intervalle,
                                              jedes Fenster + seine Coverage in EINER Transaktion; Listing-Suche über Tageskerzen
  LoadSeriesAsync(...) → CandleSeries (unveränderlich) · EnsureFundingRangeAsync / LoadFundingAsync
  GetSymbolsAsync / GetSymbolInfoAsync / ResolveWatchlistSymbolAsync (24-h-Cache) · DeleteSymbolAsync · GetStorageInfoAsync
```

- **Getrennt von `candles.db`:** Marktdaten sind löschbar und neu ladbar, `bots.db` (Benutzerdaten) nicht. Muster `EnsureInitializedAsync` + `Task.Run` wie die bestehenden Caches, aber **mit** Schema-Version.
- **Symbol-Mapping:** `Bybit-BTC-USDT` (Watchlist, Spot) → Perpetual über die Symbolliste der Börse (Basis/Quote-Vergleich). Für Präfix-Kontrakte wie `1000PEPEUSDT` in v1 keine Heuristik, sondern der Hinweis „nicht als Perpetual verfügbar".
- **Mengengerüst:** 1m × 365 Tage ≈ 525 600 Zeilen ≈ 45 MB je Symbol (gemessen im Smoke-Test: ca. 83 Byte je Kerze, Preise als TEXT). Das ist der Grund für eine Ansicht „Daten verwalten" (je Symbol löschen) in den Einstellungen.
- **Rate-Limits und Seitengröße je Börse:** Die maximale Kerzenzahl je Request unterscheidet sich je Börse (Bybit 1000, andere teils deutlich weniger). Die Seitengröße kommt deshalb aus den Optionen des SharedApis-Kline-Clients, nicht hart codiert. Geladen wird seitenweise mit kleiner Pause; ein Abbruch hinterlässt nur vollständige Seiten.
- **Alle Börsen, unterschiedlich tiefe Historie:** Wie weit 1m-Kerzen und Funding-Historie zurückreichen, ist je Börse verschieden. Liefert die Börse für den gewählten Zeitraum keine älteren Daten, meldet der Store „Daten erst ab X verfügbar“ und begrenzt den Zeitraum. Er rät nicht und füllt nichts auf.
- **Fehlende Börsen-Metadaten:**
  - MaxLeverage unbekannt → V03 wird zur Warnung „Max-Hebel nicht prüfbar“.
  - MMR unbekannt → Default 1.0 %.
  - Gebühren unbekannt → generischer Default (Maker 0.02 % / Taker 0.06 %) mit Hinweis.
  - Die Defaults sind im Backtest-Ergebnis als Annahmen sichtbar.

**Nachtrag D1 (2026-10-26): Backtest-Kerzen aus dem Binance-Archiv** (Entscheidung §12.1a; in D1 für Konfigurationen mit Börse Binance, D2 erweitert es auf alle Börsen)

```
IPerpArchiveSource (Bots/Market)  ExistsAsync / GetCandlesAsync (1m, Monat oder Tag) / GetFundingAsync (nur Monat) / GetArchiveStart
  ArchiveFile(Kind Month|Day, Start) · ArchivePlanner (rein): PlanFiles, MonthsOf, DaysOf, FindEndAsync, FindFirstAsync
  BinanceArchiveFormat (rein): Pfade, CSV mit/ohne Kopfzeile, ms/µs, Funding, .CHECKSUM
BinanceArchiveSource (Trading)    HttpClient → data.binance.vision, SHA-256-Prüfung (einmal neu laden), 404 → null, Retry bei Netz/5xx
BacktestDataStore                 EnsureArchiveRangeAsync / EnsureArchiveFundingRangeAsync / GetArchiveEndAsync, Schlüssel ArchiveKey = "Binance-Archiv"
```

- **Eigener Speicherschlüssel `Binance-Archiv`:** Die REST-Kerzen des Bot-Charts (Börse „Binance“) und die Archiv-Kerzen mischen sich nie; der Daten-Fingerprint eines Backtests beruht nur auf Zip-Daten. Kein Schema-Wechsel nötig (Spalte `Exchange` trägt den Schlüssel). „Daten verwalten“ zeigt das Archiv als eigene Zeile.
- **Aufteilung:** vergangene Monate als Monatsdatei (immer der ganze Monat, als abgedeckt eingetragen), der laufende Monat als Tagesdateien; fehlt eine Monatsdatei noch (die ersten ~2 Tage eines Monats), deren Tage. Eine Datei = eine Transaktion inkl. Coverage; 404 heißt „noch nicht veröffentlicht“ und wird nie als abgedeckt eingetragen.
- **Zeitgrenzen aus den Dateien:** Ende = Ende der neuesten Tagesdatei (HEAD ab gestern, bis 7 Tage zurück, 30 min gecacht) – Kalender, Chips und „letzte N Tage“ enden dort, die Fußzeile zeigt „Kerzen: Binance-Archiv bis …“. Anfang = erste Monatsdatei (binäre Suche per HEAD, je Symbol einmal pro App-Lauf), davor „covered without data“ → „Daten erst ab …“. BTCUSDT: Listing 2019-09, Archiv ab 2020-01.
- **Funding:** vergangene Monate aus den Funding-Zip-Dateien; es gibt keine Funding-Tagesdateien, der laufende Monat kommt über Binance-REST (eigene Coverage-Art `FundingRest`). Erscheint die Monatsdatei, ersetzt sie den Monat komplett (Abweichungen werden protokolliert).
- **Parallel laden:** Jede Anfrage wartet ~0,7 s auf das erste Byte (gemessen 26.10.2026), eine Monatsdatei (1m, ~1,8 MB) braucht ~2 s. Der Store hält 6 Downloads gleichzeitig offen und speichert der Reihe nach; Zip und `.CHECKSUM` werden parallel geholt. Gemessen: 1 Jahr nacheinander 80 s → 54 Dateien parallel 17 s.
- **Zeitraum bis 5 Jahre** (`BacktestPeriod.MaxDays` 1 826; Chips 7d/30d/90d/180d/1J/2J/3J/5J).
  - **Gemessen (BTCUSDT, Debug-Build der App):** 3 Jahre = 1 576 800 Kerzen, Simulation 7,9 s; 5 Jahre = 2 629 440 Kerzen; Lesen aus SQLite ~5 s.
  - **Arbeitsspeicher:** steigt bei 5 Jahren von ~400 MB auf ~1 GB; Liste und Serie liegen beim Einlesen kurz doppelt im Speicher. Für den Desktop ist das in Ordnung; auf Mobilgeräten ist es nicht geprüft.
  - **Ergebnis in bots.db:** ~1,1 MB je 3-Jahres-Lauf (gzip).
- **Ergebnisansicht:** Die Equity-/Drawdown-Kurven werden je Pixelspalte auf Minimum und Maximum ausgedünnt (≤ 2 000 Punkte statt ~26 000 bei 3 Jahren), einmal je Ergebnis statt bei jedem Rendern.
- **Chart „Zum Zeitraum springen“:** `RevealRangeAsync` meldet jetzt auch `false`, wenn der Bereich mehr Kerzen hat, als der Chart breit ist. Lightweight Charts hält einen Mindestabstand zwischen den Kerzen und zeigt dann nur das Ende; z. B. 5 Jahre auf 4h. Die Seite empfiehlt in dem Fall ein gröberes Intervall (1D).

### 7.2 Backtest-Simulator

```
BacktestRunner.Run(config, CandleSeries 1m, FundingSeries?, rules, BacktestSettings, IMarketContextProvider, IProgress, ct) → BacktestResult

für jede 1m-Kerze c:
  pfad = IntrabarPath(c, model)            // TradingView-Heuristik: liegt H näher an O als L ⇒ O→H→L→C, sonst O→L→H→C
                                           // Pessimistisch: zuerst der für die Position ungünstige Extrempunkt
  für jedes Segment (a → b):
     solange eine aktive Order/Positions-Stop/Liquidation im Rest des Segments liegt:
        nächste Auslösung ab aktuellem Punkt → Fill erzeugen → Engine.Handle(OrderFilled/…) → Kommandos auf Venue anwenden
        → neue Orders sind AB DEM FÜLLPREIS im Rest des Segments auslösbar
     Engine.Handle(PriceObserved(b))
  Funding-Termin überschritten → FundingApplied
  Engine.Handle(CandleClosed(c, ctxProvider.Get(c.CloseTime)))
  Equity-Punkt erfassen (für die Anzeige verdichtet: je Stunde Close/Min/Max)
```

**Fill-Regeln des `SimulatedVenue`** (umgesetzt in P4):
- Eine ruhende Limit-Order füllt zu IHREM Limitpreis als Maker, sobald der Pfad sie erreicht – **auch bei einem Kurssprung** (Gap). Geändert gegenüber dem ersten Entwurf („Gap → Fill zum Open“): Eine ruhende Order wird im Orderbuch zu ihrem eigenen Preis gematcht, ein Fill zum besseren Open wäre zu optimistisch.
- Eine beim Platzieren marktfähige Limit-Order (Kauf über / Verkauf unter dem aktuellen Preis) füllt sofort zum aktuellen Preis als Taker. Eine Limit-Order genau zum aktuellen Preis ruht.
- Markt-Orders und Closes füllen zum Pfadpreis mit nachteiliger Slippage als Taker.
- Native Stops (SL, Markt-TP) lösen bei ihrem Preis aus und füllen dort mit Slippage als Taker; bei einem **Gap** zum ersten Preis nach dem Sprung (Ende des Gap-Segments).
- Liquidation löst am geschätzten Liquidationspreis (§5.5) aus und schließt zum **Bankrottpreis**: Bei Isolated ist die ganze Positionsmarge verloren, bei Cross das ganze Kontoguthaben.
- **Seit D3 (2026-10-26) am Mark-Preis** (`BacktestSettings.LiquidationTrigger = MarkPrice`, jeder neue Lauf; ältere Läufe ohne Feld = Last-Preis): Die 1m-Mark-Kerzen aus dem Binance-Archiv laufen zeitgleich mit dem Last-Pfad – drei Segmente je Kerze, gleiche Reihenfolge der Extreme wie die Kerze selbst (`IntrabarPath.HighFirst`), Kurssprünge zwischen Kerzen auch für den Mark-Preis allein. Je Segment wird der Anteil (0..1) bestimmt, an dem der Mark-Preis den aktuellen Liquidationspreis erreicht (`SimulatedVenue.MarkLiquidationFraction`), und mit den Auslösungen auf dem Last-Pfad nach Zeit verglichen: Liquidation vor jeder Auslösung am gleichen oder späteren Anteil (Gleichstand: Liquidation zuerst, wie bisher); nach jeder Füllung neu (der Liquidationspreis wandert). Ist Mark = Last, ergibt das bitgenau das Last-Preis-Ergebnis (Test). Stop Loss, TP und Limit-Orders bleiben am Last-Preis. Fehlt für eine Kerze der Mark-Preis, wird dort am Last-Preis geprüft (Hinweis mit Anzahl).
- Im Mark-Modus wird die offene Position wie auf der Börse **zum Mark-Preis bewertet** (Equity, Drawdown, offene Position am Ende) und der minimale Liquidationsabstand vom Mark-Preis gemessen – sonst zeigte ein Last-Docht, der nicht liquidiert, einen Drawdown über 100 %.
- Füllungen sind immer vollständig (dokumentierte Vereinfachung). Reduce-only-Orders werden auf die Position begrenzt und bei flacher Position storniert (wie bei Bybit).
- Gleicher Preis: Liquidation vor SL vor TP-Stop vor Limit-Orders.

**Ablaufdetails:**
- Ein Kurssprung zwischen dem Close einer Kerze und dem Open der nächsten wird als eigenes Gap-Segment simuliert.
- Die drei Pfadsegmente einer 1m-Kerze enden nach 20 s, 40 s und 60 s; das sind die Ereigniszeiten für Engine und Timer.
- Funding wird zur Kerze abgerechnet, deren Open-Zeit den Termin erreicht, mit deren Open als Mark-Preis (seit D3 mit dem Open der Mark-Kerze, wenn vorhanden). Der Modus `Constant` rechnet um 00/08/16 UTC ab; ohne historische Daten wird ohne Funding simuliert, mit Hinweis.
- Hält der Bot an (Stopped, oder Error ohne Position), endet der Lauf vorzeitig.

**Mehrdeutige Kerze:** In derselben Kerze gibt es Fills sowohl oberhalb als auch unterhalb des Opens. Solche Kerzen werden gezählt und ausgewiesen.

**Reproduzierbarkeit:** `BacktestRun` speichert:
- Config-JSON + Hash, `SchemaVersion`, `DcaEngine.Version`
- Exchange/Symbol/Zeitraum
- `DataFingerprint` (SHA-256 über Anzahl, Zeitstempel und OHLC aller Kerzen; Funding und – seit D3 – Mark-Kerzen nur, wenn sie benutzt werden)
- `BacktestSettings` (Gebühren, Slippage, Funding-Modus, AccountEquity, Intrabar-Modell)
- Kennzahlen (`BacktestMetrics`, §5.6 + Story DCA-4), Score + Scorer-Version
- Details als gzip-JSON (Zyklen, Fills, Equity-Kurve)

**Performance:**
- `CandleSeries` als Arrays, ohne LINQ im Hot-Path.
- Keine Allokation je Pfadpunkt außer bei Fills.
- Ziel: 30 Tage < 0.5 s, 365 Tage < 5 s. Ein Benchmark-Test misst das (als `[Explicit]` markiert). **Gemessen 2026-10-23 (Release, synthetische Daten): 30 Tage 221 ms, 365 Tage 1 352 ms.**
- `CandleSeries` ist unveränderlich und thread-safe lesbar. Stufe 3 lässt viele Läufe parallel auf **einer** geladenen Serie laufen.
- **Seit O1:** `BacktestRunOptions` (nicht Teil des `RunKey`, ändern keine Kennzahl): `MetricsOnly` (keine Listen, Kennzahlen bitgleich – die Zyklus-Kennzahlen kommen in beiden Modi aus demselben laufenden Summierer), `MaxDrawdownPct` und `StopAtLiquidation` (früher Abbruch nach der Kerze, Endgründe `DrawdownLimit`/`Liquidated`). Messwerte: PLAN_Bot-Optimierer.md §7 – ein Jahr ≈ 1 s je Lauf, 8 parallel ≈ 200 ms je Lauf; die Listen kosten kaum etwas.

### 7.3 Chart-Erweiterung (`CryptoManager.Net.Charts`)

Heute gibt es keine öffentliche API, um Linien oder Marker von außen zu zeichnen:
- `ReferenceLines` werden nur beim Erzeugen gezeichnet.
- Order-Linien hängen fest am `OrderPanel`.
- Marker haben keinen Text.

Neu:

```csharp
public interface IChartOverlaySource { ChartOverlay Current { get; } event Action? Changed; }
public sealed record ChartOverlay(IReadOnlyList<OverlayPriceLine> PriceLines,
                                  IReadOnlyList<OverlaySegment> Segments,
                                  IReadOnlyList<OverlayMarker> Markers) { public static ChartOverlay Empty { get; } }
public sealed record OverlayPriceLine(string Key, decimal Price, string ColorHex, OverlayLineStyle Style, string Title, bool AxisLabel);
public sealed record OverlaySegment(string Key, DateTime From, DateTime To, decimal Price, string ColorHex, OverlayLineStyle Style, string? Label);
public sealed record OverlayMarker(DateTime Time, decimal Price, OverlayMarkerShape Shape, string ColorHex, string? Text);
```

**`TradingChartPage` erhält:**
- `[Parameter] IChartOverlaySource? Overlay`
- `[Parameter] RenderFragment? SidePanel`: rechter Bereich wie das OrderPanel; Platzierung nach dessen Muster
- `[Parameter] EventCallback<string> SymbolChanged`: Chart → Panel (Toolbar/Watchlist-Auswahl)
- `public Task SelectSymbolAsync(string symbol)`: Panel → Chart. Entschieden 2026-10-23: Das Währungspaar ist **in beide Richtungen** gekoppelt. Gleicher Ablauf wie die interne `OnSymbolChangedAsync`; löst `SymbolChanged` nicht erneut aus (keine Schleife).
- `[Parameter] bool WatchlistCollapsible` (Default `false`): Ist er gesetzt, kann die Watchlist-Spalte über einen Knopf eingeklappt werden (umgesetzt in der Toolbar neben „Trade", nicht am Resize-Griff, siehe Umsetzung P5 unten). Der Zustand liegt in `ChartDisplaySettings.WatchlistCollapsed`. Die Bots-Seite setzt den Parameter, weil Chart + OrderPanel (346 px) + Bot-Panel + Watchlist (≥ 260 px) sonst auf einem Laptop zu eng werden. Home bleibt unverändert.
- `public Task RevealRangeAsync(DateTime from, DateTime to)`
- `[Parameter] IReadOnlyList<ChartContextMenuItem>? CandleContextMenu` (nach P8): Einträge des Kontextmenüs auf einer Kerze (siehe §7.4, Nachtrag nach P8)

**Rendering:**
- **PriceLines:** `CreatePriceLine`, diff-basiert über `Key` (Muster `ApplyOrderLevelAsync`).
- **Segments:** Linienserien mit Lücken zwischen den Segmenten, also zeitlich begrenzt und nicht über die ganze Breite (umgesetzt als Bahnen je Stil mit transparenten Endpunkten, siehe Umsetzung P5 unten). Siehe die Erfahrung mit TradingView-Levels, dort ist `CreatePriceLine` für zeitbegrenzte Linien ungeeignet.
- **Markers:** eigenes `SeriesMarkers`-Plugin auf der Kerzenserie, mit Text. Mehrere Plugins auf `_candleSeries` sind bereits erprobt: `SetOrderLevelMarkerAsync` legt je Key ein eigenes Plugin in `_labelMarkerPlugins` an. Das Overlay bekommt einen eigenen Key.

Die Diff-Logik (alt → neu → Add/Update/Remove) ist eine reine, getestete Klasse (`ChartOverlayDiff`, Tests in `CryptoManager.Net.Charts.Tests`). Ohne `Overlay` verhält sich der Chart exakt wie heute, auch in `CryptoManager.Net.UI`.

**Umsetzung P5 (2026-10-24), Abweichungen und Präzisierungen:**

| Thema | Umsetzung |
|---|---|
| `ChartOverlay.Symbol` | Zusätzliche, optionale Eigenschaft (`init`, Default `null` = gilt für jedes Symbol). Zeigt der Chart ein anderes Symbol, zeichnet er nichts. Sonst landet z. B. eine BTC-Leiter während eines Symbolwechsels kurz auf dem ETH-Chart und skaliert die Preisachse um. Die Bots-Seite setzt sie immer. |
| Segmente | **Eine Linienserie je Stil und „Bahn"**, nicht je Stil/Farbe. Die Farbe steht je Datenpunkt (`LineData.Color`). Segmente, die sich zeitlich überschneiden (z. B. eine Order-Leiter: gleiche Zeitspanne, verschiedene Preise), kommen in getrennte Bahnen; nacheinander liegende Zyklen teilen sich eine Bahn. Anzahl Serien = höchstens gleichzeitig sichtbare Segmente je Stil, nicht Anzahl Segmente. |
| Lücken zwischen Segmenten | **Transparenter Endpunkt statt Whitespace-Punkt.** Geprüft im gebündelten lightweight-charts v5.2.0: Whitespace-Daten werden beim Zeichnen übersprungen, die Nachbarpunkte aber verbunden; die Linie reißt also nicht ab. Eine Strecke wird in der Farbe ihres *Start*punkts gezeichnet. Deshalb bekommt jeder Segment-Endpunkt Alpha 0, und die Verbindung zum nächsten Segment derselben Bahn bleibt unsichtbar. |
| Einrasten | Zeiten von Segmenten und Markern rasten auf die geladenen Kerzen ein (letzte Kerze mit `OpenTime ≤ t`), nicht auf ein rechnerisches Intervallraster. Sonst fügt ein Punkt zwischen zwei Kerzen einen eigenen Zeitpunkt ein und verschiebt alle Kerzen dahinter. Vor der ersten Kerze bzw. mehr als eine Kerze nach der letzten wird abgeschnitten bzw. verworfen; die eine Kerze Spielraum deckt die noch offene Live-Kerze ab. Ein Segment ist mindestens zwei Kerzen lang. Logik in `OverlayLayout` (rein, getestet). |
| Segment-`Label` | Textmarker ohne Form (`Size = 0`) in der **Mitte** des Segments, mit `AtPriceTop` über der Linie (live geprüft: `AtPriceMiddle` zeichnet den Text *unter* den Anker). Markertext ist immer auf seinen Anker zentriert; nur in der Mitte ragt er nicht über die Segmentenden hinaus. |
| Neu anwenden | Am Ende von `PushAllDataAsync`. Darüber laufen alle Pfade, die `_candles` ersetzen: Symbol-/Intervallwechsel, ältere/neuere Daten nachladen, Refresh, Abgleich bei Kerzenschluss. Segmente/Marker werden nur neu gesetzt, wenn sie sich geändert haben oder sich die geladenen Kerzen geändert haben (Schlüssel: Intervall, Anzahl, erste/letzte Kerze). |
| Render-Schleifen | Das Anwenden ruft nie `StateHasChanged`. `OnParametersSet` reagiert nur auf eine **andere** Quellinstanz, nicht auf jedes Re-Render des Hosts. `Changed` kann von jedem Thread kommen (Marshalling wie beim Live-Ticker). Läuft gerade ein Anwenden, wird nur ein weiterer Durchlauf vorgemerkt, der dann den neuesten `Current` liest. |
| Watchlist einklappen | **Knopf „Watchlist" in der `ChartToolbar` neben „Trade"**, nicht am Resize-Griff. Der Griff übernimmt in `chartInterop.js` beim Ziehen den Zeiger (`setPointerCapture`) und meldet beim Loslassen die Breite seines Containers. Ein Knopf darin würde mit beidem kollidieren. Eingeklappt = `display:none` für Griff und Spalte, damit die per Id registrierten Drag-Handler gültig bleiben. Nur wirksam mit `WatchlistCollapsible`; ein von `/bots` gespeicherter Zustand blendet die Watchlist auf Home also nicht aus. |
| `SymbolChanged` | Wird auch **einmal nach der initialen Symbolwahl** ausgelöst: Das gespeicherte Symbol gewinnt gegen `InitialSymbol`, der Host weiß also sonst nicht sicher, was angezeigt wird. Bei einem Wechsel aus dem Chart heraus wird es vor dem Laden der Kerzen gestartet, aber erst danach abgewartet. So folgt das Panel schon während des Ladens, und ein langsamer Host-Handler verzögert den Chart nicht. |
| `SelectSymbolAsync` | Läuft über `InvokeAsync`. Ein Aufruf, bevor der Chart sein Startsymbol gewählt hat, wird zum Startsymbol, statt vom gespeicherten Symbol überschrieben zu werden. Das Symbol muss nicht in der Watchlist stehen. `ReloadDataAsync` verwirft zudem das Ergebnis eines Ladevorgangs, der von einem neueren Wechsel überholt wurde. |
| `RevealRangeAsync` | Gibt `Task<bool>` zurück. Puffer: 10 % der Spannweite, mindestens 5 Kerzen. Liegt der Bereich vor den geladenen Kerzen, wird wie beim Linksschwenken nachgeladen, höchstens 20 000 Kerzen zurück (ein Jahr 1m-Kerzen wären 525 000). Weiter zurück liefert `false`; der Aufrufer sollte dann ein gröberes Intervall wählen. `false` auch, wenn der DataProvider für den Bereich keine Kerzen hat. Live gesehen: Der CoinMonsterMaui-Server liefert bei einem Start vor 30 Tagen nur die neuesten 1000 Kerzen. Die Ansicht bleibt dann unverändert; vorher zoomte lightweight-charts auf die ersten zwei Kerzen. |
| Nachladen am Rand während eines Wechsels | **Fehler im bestehenden Code, mit P5 behoben.** War die Ansicht vor einem Symbolwechsel weit in die Vergangenheit geschwenkt, setzte das `SetData` des Wechsels den logischen Bereich kurz auf [0, 1]. Das löste `CheckLoadMoreHistoryAsync` aus; dessen „Bereich merken → nachladen → wiederherstellen" überschrieb danach die frische Ansicht aus `ShowRecentRangeAsync` mit einem Zwei-Kerzen-Zoom, der sich bei jedem weiteren Wechsel wiederholte. Belegt per Mitschnitt der Zeitachsen-Aufrufe. Jetzt pausieren `CheckLoadMoreHistoryAsync`, `CheckLoadNewerDataAsync` und `RevealRangeAsync`, solange ein Symbol-/Intervallwechsel lädt. Ein Nachladevorgang, den ein Wechsel überholt hat, verwirft sein Ergebnis, denn es wären die Kerzen des alten Symbols. Ohne `RevealRangeAsync` trat der Fehler nur nach manuellem weitem Zurückschwenken auf; mit P7 (Zyklus anklicken, dann Symbol wechseln) wäre er der Normalfall. |
| Linien-Darstellung | Preislinien und Marker hängen an der Kerzenserie, sind im Modus „Line" also ausgeblendet. Das gilt heute schon für SL/TP des OrderPanels. |
| Autoscale (Hinweis für P6) | Preislinien gehen **nicht** in die automatische Skalierung der Preisachse ein. Live gesehen: „Demo SL" bei −5 % lag außerhalb der sichtbaren Achse. Segmente (Linienserien) gehen ein. Will die Vorschau in P6 die ganze Leiter inklusive SL/Liquidation sichtbar halten, muss sie das berücksichtigen. |
| Demo | Nur Debug-Builds: `AppFeatures.ChartOverlayDemo` (Default aus) in `AppSettings.json` zeichnet auf Home ein Test-Overlay: 3 Linien (eine bewegt sich alle 3 s), 3 Segmente mit Label (A/B überlappen, C folgt in A's Bahn), 5 Marker. Dazu ein SidePanel mit „Zurück zu …" (`SelectSymbolAsync`) und drei Reveal-Knöpfen, und `WatchlistCollapsible` ist an. Code: `CoinMonsterMaui.Net/Services/ChartAdapters/DemoChartOverlaySource.cs` und `Pages/Home.razor`, komplett in `#if DEBUG`. **Mit P6 wieder entfernt** (2026-10-25). |
| Live-Abnahme (2026-10-24) | CoinMonsterMaui Debug, Bitget, BTCUSDT/ETHUSDT, 15m/1H, per WebView2-DevTools-Protokoll gesteuert und geprüft. Gesehen: Linien mit Achsenlabel, eine Linie wandert alle 3 s; Segmente zeitlich begrenzt, ohne Verbindungsstrich zwischen A und C in derselben Bahn; Marker mit Text; Symbolwechsel in beide Richtungen, das Overlay folgt dem Symbol; Watchlist ein-/ausklappen; `RevealRangeAsync` für −30 h…−6 h und −7 Tage (mit Nachladen) `true`, für −30 Tage `false` bei unveränderter Ansicht; Intervallwechsel rastet neu ein. Ohne Flag: kein Demo-Panel, kein Watchlist-Knopf. |

### 7.4 MAUI-Seite & Komponenten

```
Pages/Bots.razor  (@page "/bots", NavMenu „DCA-Bots")
 ├─ TradingChartPage  DataProvider = PerpChartDataProvider   (Perpetual-Kerzen: 1m aus BacktestDataStore, andere Intervalle
 │                    WatchlistProvider = AppWatchlistProvider  direkt von der Börse + Store; Live-Preis per Poll 5 s)
 │                    IndicatorProvider = AppIndicatorDataProvider (rechnet auf den übergebenen Kerzen)
 │                    Overlay = DcaOverlaySource                SidePanel = <DcaBotPanel/>   SymbolChanged → Panel
 └─ BotListPanel (unter dem Chart, Höhe per Splitter, Tabs: Konfigurationen | Backtests  [+ Stufe 2: Laufende Bots | Verlauf])

Components/Bots/   DcaBotPanel.razor (Kopf, Fehlerbox, Markt, Strategie, Marge+Slider, Presets, Hebel/Margin-Modus,
                   Manuelle Anpassung: BotSettingsSection / TpSlSection / RiskSection, Verfügbar, Fußzeile)
                   BacktestFooter.razor (Zeitraum-Chips 7/30/90/180/365 + Kalender, Status „Durchführbar", Backtest, Speichern)
                   BacktestResultView.razor (Kennzahlen, Zyklusliste → RevealRangeAsync, Equity/Drawdown-Chart)
                   BotListPanel.razor · BacktestCompareDialog.razor · InfoTip.razor
Services/Bots/     BacktestService (Daten sicherstellen → Task.Run(Runner) → speichern → Ereignisse; Fortschritt/Abbruch)
                   PerpChartDataProvider : IChartDataProvider · DcaOverlaySource : IChartOverlaySource (Vorschau | Ergebnis | Live)
                   SymbolRulesCache
Data/              BacktestDataStore (backtest.db, §7.1) · BotStore (bots.db: BotConfigs, BacktestRuns; PRAGMA user_version)
```

- **Kein Rechnen in Razor:** Das Panel bindet an `DcaConfigEditor` aus der Bots-Bibliothek. Der Editor kapselt die Slider-%, die proportionale Verteilung der Marge, die Preset-Anwendung, das Neuberechnen von Leiter und Validierung und das Anwenden von Fixes. Den Debounce (≤ 150 ms) macht die Komponente, der Editor rechnet synchron. Dadurch ist er in `CryptoManager.Net.Bots.Tests` testbar, denn CoinMonsterMaui hat kein Testprojekt.
- **„Verfügbar für die Bot-Nutzung"** bedeutet in Stufe 1 ein editierbares „Backtest-Kapital" (in `AppConfiguration` gespeichert). `DirectExchangeTradingClient.GetBalancesAsync` liefert nur Spot-Guthaben und ist dafür ungeeignet. In Stufe 2 kommt der Wert vom Server (`Futures/apikeys/{id}/balance` → `AvailableMargin`).
- **Mobile:** Unter `Breakpoint.Sm` werden Panel und Chart umgeschaltet (Hauskonvention `MudBreakpointProvider`).
- **DI** (`MauiProgram.cs`):
  - Singletons: `BacktestDataStore`, `BotStore`, `SymbolRulesCache`, `IPerpMarketDataSource → ExchangePerpMarketDataSource`, `BacktestService`.
  - Transient: `PerpChartDataProvider`, `DcaOverlaySource`.

**Umsetzung P6 (2026-10-25), Präzisierungen und Abweichungen:**

| Thema | Umsetzung |
|---|---|
| `DcaConfigEditor` (`Bots/Dca`) | Hält Config, Markt (`DcaEditorMarket`: Referenzpreis + Regeln) und verfügbares Kapital; jede Operation ersetzt die Config und plant/validiert sofort neu (`Evaluation`, `IsFeasible`, `Revision`). **Marge:** `SetInitialMargin` skaliert Basis- und MO-Marge anteilig, Basis auf Cent gerundet, die MOs bekommen den Rest (Summe exakt); von 0 aus gilt die Standardaufteilung 25/75; nie unter dem Katalog-Minimum der Basisorder. **Regler:** `SetMarginPercent` = Anteil am verfügbaren Kapital, auf Cent **abgerundet**, max. 100 %. **Setter:** `SetNumber(path, …)` begrenzt über den Parameterkatalog und rundet auf dessen Schritt. Das Panel kann so keinen V01-Bereichsfehler erzeugen. Ändert sich die MO-Anzahl, bleibt „Limit aktiver Orders" auf „alle", wenn es das war, sonst höchstens die Anzahl; das Limit selbst ist auf die Anzahl begrenzt. **Presets** übernehmen nur, was das Preset definiert (Aufteilung, ganzer MO-Block, TP-%); Hebel, Margin-Modus, Richtung, SL und Risiko bleiben. Rückgängig ist einmal möglich, bis zur nächsten anderen Änderung (Live-Preis-Updates zählen nicht). **Fixes** über `ApplyFix`. **Trailing-TP** bekommt beim Einschalten die Katalog-Defaults, bei Regulär werden die Trailing-Werte entfernt. **Schalter** (`SetEnabled`): optionale Werte starten mit dem Katalog-Default, Min./Max. Preis mit −/+10 % vom aktuellen Preis (auf den Tick gerundet). 33 Tests. |
| `PerpChartDataProvider` | **Alle** Intervalle kommen aus dem `BacktestDataStore` (`EnsureRange` mit Intervall), nicht nur 1m; so sind sie dauerhaft gespeichert. Der Store hält nur geschlossene Kerzen, deshalb wird die offene Kerze direkt von der Börse angehängt. Live-Preis: neueste 1m-Kerze alle 5 s (keine WebSocket-Anbindung in Stufe 1). Die Auflösung Watchlist-Id → Perpetual wird je Instanz gecacht; Netzwerkfehler werden nicht gecacht. **Wirft nie in den Chart:** `TradingChartPage` hat keine Fehlerbehandlung um ihre Ladevorgänge. Kein Perpetual oder ein Börsenfehler ergibt leere Kerzen, und das Panel zeigt den Grund („… nicht als Perpetual verfügbar"). |
| `DcaOverlaySource` | Nur Vorschau-Modus (Ergebnis folgt mit P7, Live mit Stufe 2). Linien: Basis („Basis · Menge"), je MO („MO n · Menge", gestrichelt, **ohne** Achsenlabel, sonst wäre die Preisachse bei vielen MOs zugedeckt), TP nach der Basisorder mit „≈ GuV" (brutto für diese Stufe), SL (alle gefüllt), Liquidation (alle MOs gefüllt, gepunktet). `ChartOverlay.Symbol` = Watchlist-Id des Charts. Farben neu in `AppTheme.TradingColors` (Charts). |
| `SymbolRulesCache` | **Nicht angelegt.** `BacktestDataStore` cacht Symbol- und Regeldaten schon 24 h (auch auf Platte), und `PerpChartDataProvider` hält die Auflösung im Speicher. |
| Seite `/bots` | Eigener Chart-Zustand `AppConfiguration.BotsChartSettings` (`AppBotsChartSettingsStore`), damit `/bots` und Home sich Symbol, Intervall und Layout nicht gegenseitig überschreiben. Beim ersten Besuch startet `/bots` mit dem Zustand von Home (Symbol, Intervall, Indikatoren, Watchlist-Breite); live gesehen schnitt die Standardbreite von 300 px die Watchlist-Spalten ab. „Verfügbar für die Bot-Nutzung" = `AppConfiguration.BotBacktestCapital` (Default 1000 USDT, im Panel per Klick änderbar). Panel 380 px breit, schließbar (Knopf „DCA-Futures Bot erstellen" in der Bot-Liste öffnet es wieder). Die Exchange-Auswahl bietet alle Börsen der Perpetual-Quelle an, nicht nur die der Watchlist. Wählt man im Panel eine andere Börse, bekommt der Chart die Id `{Börse}-{Basis}-{Quote}`, auch wenn sie in der Watchlist nicht vorkommt. Der Preis der Vorschau folgt dem Markt (Poll 5 s). Bot-Liste: Platzhalter, folgt mit P7. „Backtest" und „Speichern" sind sichtbar, aber deaktiviert (P7). |
| Panel | Aufbau, Reihenfolge und Texte nach `bitsgap-01`…`05`. Ergänzt: Hinweisbox für Warnungen (gelb) neben der Fehlerbox, beide mit Fix-Knöpfen; „Rest durch Rundung" unter der Marge (Mengen werden abgerundet); Abdeckung und max. gewichteter Durchschnitt unter den MOs; Stop-Loss-Preis; „Neu bepreisen nach, s" und „Max. Neubepreisungen" bei Limit-Basisorder; Karte „Zyklus" mit der Wartezeit. Hebel öffnet einen Regler (1 … Symbol-Maximum) mit Eingabefeld, der Margin-Modus ein Menü. „Durchführbar" in P6 = Konfiguration fehlerfrei; ob die Kursdaten für den Zeitraum vollständig ladbar sind, prüft erst der Backtest (P7). Eingabefelder entprellt mit 150 ms. Mobile (`Breakpoint.Xs`): Umschalter „Chart \| Bot". |
| Bekannte Einschränkungen | `AppIndicatorDataProvider` holt den VWAP-Basiswert (Monats-/Wochen-VWAP) per Server aus **Spot**-Kerzen derselben Id. Die Indikatoren rechnen sonst auf den Perpetual-Kerzen. Preislinien gehen nicht in die Preisachsen-Skalierung ein (§7.3): Liegen Leiter, SL oder Liquidation außerhalb des sichtbaren Bereichs, muss man die Preisachse ziehen. |
| Debug-Demo aus P5 | Entfernt (`DemoChartOverlaySource`, `AppFeatures.ChartOverlayDemo`, Verdrahtung in `Home.razor`). |
| Validator-Meldungen | V04/V05 zeigen Preise jetzt mit der Tick-Genauigkeit des Symbols. Vorher stand der geschätzte Liquidationspreis mit 8 Nachkommastellen in der Meldung („74’254.69321945", live gesehen). |
| Live-Abnahme (2026-10-25) | CoinMonsterMaui Debug, Bitget/Bybit, BTC/ETH/SOL, 4H und 15m, per Lauf-Skill `run-coinmonstermaui` gesteuert. Gesehen: Home unverändert. `/bots` mit Panel, Vorschau-Linien (Basis, MOs, TP mit GuV, Liquidation), Preis folgt dem Markt. Preset „Mittelfristig" mit „Rückgängig". Marge 500 → 125/375, 50 %, „Rest durch Rundung". Isolated + 50x + „Langfristig" → V04-Fehler mit Fix „Hebel auf 13x reduzieren" → angewendet → „Durchführbar". Watchlist-Klick → Panel folgt. Paar im Panel → Chart folgt. Börse Bybit im Panel → Chart `Bybit-SOL-USDT` mit Bybit-Perpetual-Kerzen. Short spiegelt die Leiter (TP unter, MOs und Liquidation über dem Preis). Watchlist einklappen; Panel schließen und wieder öffnen behält den Zustand. Dabei behoben: Erstbesuch übernimmt Home-Zustand, Paarsuche listet Treffer am Basis-Anfang zuerst („SOL" → SOLUSDT vor RESOLVUSDT), abgebrochene Paarsuche setzt das Feld zurück, Preisformat der Validator-Meldungen. |

**Umsetzung P7 (2026-10-25), Präzisierungen und Abweichungen:**

| Thema | Umsetzung |
|---|---|
| Bots-Bausteine (getestet) | `BacktestRunKey`: SHA-256 über Engine-Version, Config-Hash, Daten-Fingerprint, Annahmen (kanonisches JSON) und die **effektiven** Regeln (Gebühren-Overrides der Annahmen eingerechnet; `BacktestRunner.EffectiveRules`). Gleicher Schlüssel ⇒ bitidentisches Ergebnis. `BacktestRunner.Fingerprint` liefert den Fingerprint **vor** dem Lauf, mit derselben Funding-Regel wie der Lauf (Funding zählt nur bei „historisch" mit Daten). `BacktestResultSerializer`: gzip-JSON mit denselben kanonischen Optionen wie die Konfiguration; Kennzahlen und Annahmen auch einzeln. `BacktestCycleLevels`: je Zyklus und Einstiegs-Füllung Ø-Preis und TP bis zur nächsten Füllung bzw. zum Zyklusende, mit den Preisregeln des Planers (also derselbe TP, den die Engine gesetzt hat). Offene Zyklen laufen bis zum Datenende. 10 Tests. |
| `BotStore` (bots.db) | Tabellen `BotConfigs` und `BacktestRuns` mit allen Feldern aus §7.2, `PRAGMA user_version` = 1, Index (ConfigHash, DataFingerprint) und **eindeutiger** Index auf `RunKey`. Ein bereits gespeicherter Lauf mit gleichem Schlüssel wird nicht doppelt angelegt. Löschen einer Konfiguration lässt ihre Läufe stehen (`ConfigId` → NULL), denn die Läufe tragen ihren eigenen Config-Schnappschuss. Export/Import: JSON mit `format = coinmonster.dca-config`, Name, Notiz und kanonischer Konfiguration. Export unter Windows in den Download-Ordner, sonst über das Teilen-Menü; Import über den Dateidialog. |
| `BacktestService` | Regeln → Kursdaten (`EnsureRange`, Fortschritt „Lade Kursdaten … n/m") → Funding (bei „historisch"; Fehler wird zum Hinweis) → Fingerprint und Lauf-Schlüssel → **gespeicherter identischer Lauf wird direkt zurückgegeben** („aus Speicher") → sonst `Task.Run(BacktestRunner)` mit Fortschritt „Simuliere … n %" → Score (`DefaultBacktestScorer`) → speichern → `RunCompleted`. Hinweise der Datenschicht („Daten erst ab …") und die Annahmen des Symbols (z. B. MMR-Default) landen in den Hinweisen des Ergebnisses. Immer nur ein Lauf gleichzeitig. Annahmen in Stufe 1: Standardwerte von `BacktestSettings` (Börsen-Gebühren, 2 bps Slippage, Funding historisch, Kontokapital = Marge, TradingView-Heuristik). Eine Eingabe dafür gibt es seit P8 (siehe unten). |
| Zeitraum „30d" | Endet an der **letzten vollen UTC-Stunde**, nicht bei „jetzt". Sonst kommt jede Minute eine Kerze dazu, der Fingerprint ändert sich, und ein identischer Lauf würde nie wiedergefunden (live gesehen). Innerhalb derselben Stunde kommt die Wiederholung jetzt aus dem Speicher. |
| Abbruch | Jederzeit über „Abbrechen" in der Fußzeile. Live gesehen: CryptoExchange.Net meldet einen abgebrochenen Request als fehlgeschlagenes Ergebnis statt als Exception, die Meldung lautete deshalb „Kerzen … konnten nicht geladen werden:". Behoben in `ExchangePerpMarketDataSource` (bei abgebrochenem Token `ThrowIfCancellationRequested` vor dem Datenfehler) und zusätzlich auf der Seite (Fehler nach einem Abbruch gilt als Abbruch). Der Store behält nur vollständige Download-Fenster. |
| Ergebnisanzeige | Als Reiter **„Ergebnis"** in der Bot-Liste unter dem Chart (Prompt: „im Panel unter der Fußzeile bzw. als Tab"). Dort gibt es mehr Platz als im 380 px breiten Panel. Inhalt: Kennzahlen-Kacheln (DCA-4 AK3, mit ⓘ wo nötig), Hinweise, Annahmen-Zeile; Equity- und Drawdown-Kurve als einfache **SVG**-Komponente (`EquityChart`, keine neue Chart-Bibliothek); Zyklusliste, ein Klick → `RevealRangeAsync` (zu weit zurück für das Intervall → Hinweis „gröberes Intervall wählen"). Nach einem Lauf springt der Chart auf den Zeitraum. |
| Overlay „Ergebnis" | Marker je Füllung (B, MO n, TP, SL, Liq, Close; Einstiege in Handelsrichtung, Ausstiege umgekehrt) und je Zyklusabschnitt Segmente für Ø-Preis (durchgezogen) und TP (gestrichelt). Bleibt, bis die Konfiguration im Panel geändert wird; dann zurück zur Vorschau. Live-Preis-Updates überschreiben das Ergebnis nicht. Ein Lauf aus der Liste schaltet zuerst den Chart auf sein Paar, die Panel-Konfiguration bleibt. |
| Bot-Liste | Unter dem Chart mit Ziehleiste (`chartInterop.setupRowResize`, Höhe in `AppConfiguration.BotListHeightPx`). Reiter „Konfigurationen" (Spalten nach DCA-7 AK2; Kennzahlen aus dem neuesten Lauf **mit gleichem Config-Hash**; Status „Durchführbar/Fehler" validiert gegen die Regeln aus dem 24-h-Cache und den letzten gespeicherten 1m-Schlusskurs, ohne Börsen-Request) und „Backtests" (plus Zeitraum, Score, Erstellt). Aktionen: Laden ins Panel, Umbenennen, Duplizieren, Löschen (mit Bestätigung), Export, Import; Läufe: anzeigen, Konfiguration laden, umbenennen, löschen; Vergleich von 2–5 markierten Läufen. |
| Vergleich | Dialog mit Kennzahlen-Tabelle (Spalten nach Score absteigend, mit Erstellungszeit) und überlagerten Equity-Kurven als Rendite in % der jeweiligen Marge über „Tage seit Start". So bleiben Läufe mit verschiedener Marge bzw. verschiedenem Zeitraum vergleichbar. |
| Speichern | Namensdialog mit Notiz. Ist eine gespeicherte Konfiguration geladen: „Überschreiben" oder „Als neue Konfiguration"; die Fußzeile zeigt ihren Namen. Ein Lauf wird mit der geladenen Konfiguration verknüpft, solange ihr Hash noch passt. |
| Daten verwalten | Dialog aus der Bot-Liste: Belegung von backtest.db je Börse/Symbol (Kerzen, Funding, Zeitraum, Größe), Löschen je Symbol mit Bestätigung. bots.db bleibt unberührt. |
| Live-Abnahme (2026-10-25) | CoinMonsterMaui Debug, Bitget BTCUSDT, über `run-coinmonstermaui`. 30-Tage-Backtest Ende-zu-Ende: Laden (~20 s beim ersten Mal) → Simulieren → Ergebnis-Reiter, Chart-Overlay, Sprung auf den Zeitraum → Speichern („P7 Test Standard") → in der Liste mit Kennzahlen und „Durchführbar". Erneuter identischer Lauf → „aus Speicher". Zweite Variante („Mittelfristig") → Vergleich zweier Läufe. Laden der gespeicherten Konfiguration ins Panel, Zyklus-Klick springt auf den Zyklus, „Daten verwalten", Abbruch eines 90-/180-Tage-Downloads, Export (JSON geprüft), Löschen mit Bestätigung, Ziehleiste. Die App blieb während des Laufs bedienbar. **Nicht live geprüft:** Import (öffnet den Windows-Dateidialog, den der Treiber nicht bedienen kann). |

**Umsetzung P8 (2026-10-25), Abnahme Stufe 1** – vollständig in [ABNAHME_Stufe1.md](ABNAHME_Stufe1.md):

| Thema | Umsetzung |
|---|---|
| Backtest-Annahmen einstellbar | `BacktestAssumptions` (Bots, getestet): `Normalize` begrenzt Gebühren (Maker −0.1…1 %, Taker 0…1 %), Slippage (0…100 bps) und konstante Funding-Rate (±1 % je 8 h); `Validate` meldet Kontokapital < anfängliche Marge bei Cross als Fehler (blockiert den Lauf); `ForRun` lässt ein wirkungsloses Kontokapital weg (Isolated oder = Marge), damit gleichwertige Annahmen denselben `RunKey` ergeben; `CrossAccountEquity` geht über `DcaConfigEditor.SetAccountEquity` in Vorschau und V04. Eingabe: Karte `BacktestAssumptionsCard`, aufklappbar über den Knopf „Tune“ neben dem Kalender (Punkt bei geänderten Werten, „Standard“ setzt zurück). Gespeichert in `AppConfiguration.BotBacktestSettings`. Die Ergebniszeile nennt die verwendeten Werte (Gebühren aus `Info.Rules`). |
| Fußzeile | Mit geöffneter Karte schob die Fußzeile das Panel in niedrigen Fenstern über die Bot-Liste (live gesehen). Jetzt gibt nur die Karte nach und scrollt; der Panel-Inhalt behält mindestens 80 px. |
| ⓘ | An jedem Feld (DCA-5 AK 5), auch Exchange, Währungspaar, anfängliche Marge, Hebel/Margin-Modus, Auswahlfelder und Umschalter. |
| Füllungsliste | Ergebnis-Reiter mit „Zyklen \| Füllungen“; die Füllungen virtualisiert, Klick zeigt den Zyklus. |
| Funding-Hinweis | Beginnt die Funding-Historie erst im Zeitraum: „Funding-Historie erst ab … – davor ohne Funding simuliert.“ |
| Export/Import | Format jetzt in `Bots/Dca/DcaConfigExport` (getestet, auch der live nicht bedienbare Import); Stufe 2 liest es auf dem Server. |
| Zeitraum ohne Daten | Live gemeldet: Bitget, 01.07.–31.07.2026 (die Datenquelle lieferte keine Kerzen, siehe „Bitget-Daten“) → Lauf mit 0 Kerzen und Zeitraum 01.01.0001 gespeichert → `RevealRangeAsync` warf bei `from − padding`, die Exception im Event-Handler fror die UI ein. Jetzt: ohne Kerzen kein Lauf, sondern eine Meldung (`BacktestService`); `RevealRangeAsync` rechnet sättigend; `Bots.ShowRunAsync` fängt Chart-Fehler ab; `BotFormat` zeigt fehlende Zeiten als „–“. |
| Bitget-Daten | An der öffentlichen API nachgemessen: Der Endpunkt `candles`, den Bitget.Net in den SharedApis nutzt, reicht bei 1m nur ~31 Tage zurück und behandelt den Start exklusiv (jedem Download-Fenster fehlte die erste Kerze). `ExchangePerpMarketDataSource` holt den fehlenden Anfang eines Fensters über `history-candles` (nativer Client, 200 Kerzen je Abfrage). Funding-Historien ohne Zeitfilter (Bitget: Seiten, neueste zuerst, öffentlich max. ~90 Tage) werden zurückgeblättert. Listing-Erkennung: Tageskerzen können vor dem Zeitraum beginnen (Bitget 16:00 UTC), als leer gilt nur, was einen Tag vor der ersten Tageskerze liegt. `backtest.db` Schema 2 vergisst die bisherige Abdeckung, die Daten bleiben. |
| Befund B1 (offen) | Die Basisorder des Folgezyklus nimmt im Backtest den letzten Pfadpreis vor der TP-Füllung, nicht den Füllpreis (ABNAHME_Stufe1.md §4.6). Behebung ändert Ergebnisse → Engine-Version 1.0.1; nicht umgesetzt. |

**Nachtrag nach P8 (2026-10-25): Backtest-Zeitraum per Rechtsklick auf eine Kerze**

| Thema | Umsetzung |
|---|---|
| Wunsch | Rechtsklick auf eine Kerze → „Bot Startzeitpunkt festlegen“ (Open-Zeit der Kerze) / „Bot Endzeitpunkt festlegen“ (Close-Zeit). Entschieden: Die Zeitpunkte setzen den **Backtest-Zeitraum** der Fußzeile, nicht die `DcaBotConfig` (Config und Hash bleiben unverändert, der Zeitraum geht wie bisher mit jedem Lauf in den Speicher). |
| Chart (host-unabhängig) | `TradingChartPage.CandleContextMenu` (Liste von `ChartContextMenuItem(Text, Icon, Selected)`); ohne Einträge bleibt das Kontextmenü des Browsers. Ein Rechtsklick in den Plotbereich (alle Panes, gemeinsame Zeitachse) bestimmt die Kerze über `CoordinateToLogical` (logischer Index = Index in `_candles`, eins dahinter die offene Live-Kerze) und zeigt das Menü an der Mausposition, am Rand nach links bzw. oben geklappt. Rechtsklick über der Preisachse öffnet nichts. Klick daneben schließt. `ChartCandleContext` liefert Symbol, Intervall, Open- und Close-Zeit in UTC (wie die Zeitachse). |
| `BacktestPeriod` | Feste Zeiträume sind jetzt exakte [von, bis) in UTC: ganze Tage aus dem Kalender oder minutengenau aus dem Chart (`Between`, `WithStart`, `WithEnd`). Wird nur eine Grenze gesetzt, bleibt die andere, sofern sie auf der richtigen Seite liegt; sonst behält der Zeitraum seine Länge (das Ende höchstens jetzt). Max. 365 Tage. Anzeige „05.10. 16:00–19.10.2026 00:00 UTC“ in Fußzeile, Ergebnis, Laufliste und Vergleich. |
| Live geprüft | 4h-Chart: Start auf 05.10. 16:00, Ende auf die Kerze 18.10. 20:00 → Zeitraum bis 19.10. 00:00; Backtest mit genau 19 200 1m-Kerzen. Menü am rechten Rand nach links geklappt, kein Menü über der Preisachse und auf der Markets-Seite. |

**Nachtrag nach P8 (2026-10-25): Vergleich „alles zum Start kaufen/verkaufen und halten“**

| Thema | Umsetzung |
|---|---|
| Wunsch | Wie viel Gewinn hätte eine Buy- (Long) bzw. Sell-Order (Short) mit dem gesamten Bot-Kapital zum Startzeitpunkt gebracht, wie groß war ihr maximaler Drawdown, wäre sie liquidiert worden? |
| Rechnung (Bots, getestet) | `HoldBenchmark.Run` – eine zweite, triviale Engine (`HoldEngine`) über den generischen `BacktestRunner.Run<TState>`: beim Start eine Markt-Order über die anfängliche Marge × Hebel (Menge wie beim Bot abgerundet), mit Hebel und Margin-Modus des Bots, danach nichts. Dadurch gelten dieselben Regeln wie für den Bot: Slippage und Taker-Gebühr, Funding, Liquidation (isoliert mit Positionsmarge, Cross mit Kontokapital aus den Annahmen) zum Bankrottpreis, Drawdown inkl. unrealisiert, Bewertung am Ende zum letzten Kurs ohne Ausstiegsgebühr. Ergebnis: Einstieg (Zeit, Preis, Menge), geschätzter Liquidationspreis, Liquidationszeitpunkt, Kennzahlen, Equity-Kurve. 8 Tests (von Hand gerechnet: Gewinn, Drawdown, Liquidation isoliert, Cross mit großem Kontokapital, Short, Slippage, zu wenig Marge, Speicherung). |
| Speicherung | `BacktestResult.Benchmark` (optional), berechnet vom `BacktestService` nach dem Bot-Lauf – nicht im Runner selbst, damit der Optimierer (Stufe 3) ihn nicht für jeden Kandidaten mitrechnet. Teil des gespeicherten Ergebnisses, nicht des `RunKey`. Ältere Läufe bekommen ihn beim Öffnen bzw. bei einem Treffer „aus Speicher“ einmalig nachgerechnet (aus den lokalen Kursdaten, nur wenn die Kerzenzahl noch passt) und gespeichert. |
| Anzeige | Ergebnis-Reiter: Block „Vergleich: alles zum Start kaufen/verkaufen und halten“ mit Netto-Gewinn halten, Bot gegenüber halten (Prozentpunkte), Max. Drawdown halten, Liquidiert (Ja mit Zeitpunkt / Nein mit min. Abstand) und einer Zeile Einstieg/Menge/geschätzter Liquidationspreis (UTC). Equity- und Drawdown-Grafik zeigen „Bot“ und „Halten“ zusammen. |
| Live geprüft | Bitget BTCUSDT, Long 10x Cross: 30 Tage Bot −0.66 % / Halten −48.49 % (Drawdown 72.54 %, nicht liquidiert, min. Abstand 3.04 %); Juli 2026 Bot +38.85 % / Halten +70.87 % (gespeicherter Lauf, Vergleich beim Öffnen nachgerechnet). |

**Nachtrag nach P8 (2026-10-25): Zeiten in UTC, Chart-Fehler beim Intervallwechsel**

| Thema | Umsetzung |
|---|---|
| Zeiten | Entschieden: alle Zeiten der Bot-Seite in UTC wie die Zeitachse des Charts (`BotFormat.Time/Date` ohne Umrechnung, Spaltenköpfe „(UTC)“, Fließtext mit `TimeUtc`, Kalendergrenzen `DateTime.UtcNow.Date`). |
| Gestreckte Zeitachse nach 15m → 1h (gemeldet) | Die Zeitachse ist die Vereinigung aller Serien; Serien mit Zeitpunkten eines anderen Intervalls strecken sie. Zwei Ursachen, beide in `TradingChartPage`/`AppIndicatorDataProvider`: (1) Indikator-Pushes liefen verschränkt (Neuladen und `DataReady` aus dem TradingView-Hintergrund) und legten je eine Serie für denselben Schlüssel an – die erste blieb als Waise mit alten Zeitpunkten im Chart. Jetzt eine Sperre um `PushIndicatorsAndChecksAsync`. (2) Zwischen Intervall-Klick und eintreffenden Kerzen rechnete ein Push „neues Intervall + alte Kerzen“; der Zwischenspeicher des Providers (Schlüssel nur Anzahl + letzte Kerzenzeit) gab das Ergebnis dann auch dem echten Push zurück (401 Kerzen bis 15:00 gibt es in 5m und 1h). Jetzt: Pushes nur, wenn `_candlesFor` zu Symbol/Intervall passt; Provider-Schlüssel mit erster Kerzenzeit. Geprüft mit dem neuen `foreign=`-Zähler des Run-Skills nach schnellen Wechselfolgen auf Bots- und Markets-Seite: 0. |
| Pane-Höhen | Beim Prüfen gefunden: Die gespeicherten Anteile wanderten mit jedem Intervallwechsel (TradingView-Pane 25 → 37 %, RSI bis 3 %) und kamen nach einem Start nicht zurück. `SetHeight` je Pane skaliert die übrigen neu (nur das letzte stimmte), die verteilte Höhe enthielt die Zeitachse, und die 4-s-Abfrage speicherte Zwischenzustände. Jetzt Stretch-Faktoren (`chartInterop.js setPaneStretchFactors`, exakt und reihenfolgeunabhängig) und keine Abfrage, solange nach einem neuen/entfernten Pane die Anteile noch nicht angewendet sind. Geprüft: Start und drei Wechselrunden ohne Abweichung, manuelles Ziehen wird weiterhin gespeichert. |

**Nachtrag D2 (2026-10-26): Binance-Kerzen für jede Börse, Regeln und Gebühren der gewählten Börse** (Entscheidung §12.1a)

| Thema | Umsetzung |
|---|---|
| Datenquelle | `BacktestService.GetDataSourceAsync(exchange, symbol)` → `BacktestDataSource(Exchange "Binance", Symbol, End)`. Kerzen und Funding kommen immer aus dem Binance-Archiv (D1), die Handelsregeln (Tick, Mengenschritt, Mindestmengen, Max-Hebel, Wartungsmarge) und Gebühren über `GetSymbolInfoAsync` von der gewählten Börse. Fee-Überschreibungen der Annahmen wie bisher über `BacktestRunner.EffectiveRules`. Der REST-Weg für Backtest-Kerzen wird nicht mehr benutzt (bleibt für den Chart). |
| Zuordnung | Reine Regeln in `BacktestDataSourceMapping` (Bots): Gegenstück = gleiche Basis/Quote. Präfix-Kontrakte werden nicht zugeordnet (Bitget `PEPEUSDT` ↔ Binance `1000PEPEUSDT`), die Meldung nennt den Präfix-Kontrakt. Preisprüfung: Schlusskurs der neuesten gemeinsamen Stunde (REST, 24 h) beider Börsen, Abweichung > 2 % → Backtest abgelehnt (fängt Präfixe und gleichen Ticker für eine andere Münze). Je Paar einmal pro App-Lauf, nur Erfolge werden gemerkt. Kein Gegenstück → kein Backtest, Meldung in der Fußzeile, „Backtest“ gesperrt. |
| Lauf | `BacktestRunInfo.DataExchange/DataSymbol` = `"Binance-Archiv"`/Binance-Symbol. Der `RunKey` enthält die Daten über den Fingerprint und die Regeln/Gebühren der gewählten Börse; die Quellen-Felder selbst nicht – Läufe von vor D2 (Felder leer = Börse der Konfiguration) behalten ihren Schlüssel und öffnen wie bisher. |
| Anzeige | Ergebnis (Annahmen-Zeile) und Vergleich (Zeile „Kurse / Regeln“): „Kurse: Binance BTCUSDT (Archiv) · Regeln/Gebühren: Bybit“, ältere Läufe „Kurse und Regeln: Bitget“ (`BotFormat.DataSource`). Fußzeile: „Kerzen: Binance BTCUSDT (Archiv) bis …“ mit ⓘ (`DcaInfoTexts.BacktestDataSource`). |
| Chart | Ein Ergebnis wird auf den Kerzen gezeigt, mit denen gerechnet wurde: `PerpChartDataProvider.SetCandleSource(watchlistId, Binance-Perpetual)` liefert für das Symbol (z. B. `Bybit-BTC-USDT`) Binance-REST-Kerzen und -Ticks (gleich den Zip-Daten, D1-Stichprobe); `TradingChartPage.ReloadAsync()` lädt neu, ohne Symbolwechsel und ohne `SymbolChanged` – das Panel bleibt bei Bybit. Ein Streifen über dem Chart sagt „Chart: Kerzen von Binance BTCUSDT – wie im Backtest“. Zurück auf die gewählte Börse, sobald das Overlay wieder die Vorschau zeigt (Konfiguration geändert) oder das Paar wechselt. |
| Bitget (Chart-Vorschau) | Beide Kerzen-Endpunkte lehnen Abfragen über 90 Tage ab (40017) – die 999-Kerzen-Fenster des Charts auf 4h/1D waren länger. `ExchangePerpMarketDataSource` teilt Bitget-Abfragen in ≤ 89 Tage, `history-candles`-Seiten ebenso; liegt ein Fenster hinter dem Horizont von `candles` (≤15m 30 Tage, 1h 50, 4h 180), wird der immer leere `candles`-Aufruf übersprungen. 6h/12h/1D werden als UTC-Intervalle abgefragt (Nachtrag 28.10.2026 unten). |
| Live geprüft | Bybit BTCUSDT 3 Jahre: 1 576 800 Binance-Kerzen, Bybit-Gebühren (Taker 0,055 %) und -Regeln (keine Annahmen-Hinweise mehr), Chart zeigt Binance-Kerzen bei Symbol `Bybit-BTC-USDT` (4h-Abdeckung von Binance aktualisiert), nach einer Änderung der Marge wieder 401 Bybit-Kerzen. Bitget NEARUSDT → Binance NEARUSDT (Preisprüfung bestanden). Bitget PEPEUSDT → „gibt es auf Binance nur als 1000PEPEUSDT (anderer Preis-Faktor) – Backtest nicht möglich“, Knopf gesperrt. Alter Bitget-Lauf öffnet unverändert („Kurse und Regeln: Bitget“). Bitget-4h-Chart lädt jetzt 1 201 Kerzen zurück bis April. |

**Nachtrag D3 (2026-10-26): Liquidation auf dem Mark-Preis** (Entscheidung §12.1a; Regeln in §7.2)

| Thema | Umsetzung |
|---|---|
| Daten | Binance-Mark-Kerzen (`markPriceKlines`, 1m, Volumen 0) über denselben Archiv-Weg wie D1 (`ArchivePrice.Mark`), Speicherschlüssel `"Binance-Archiv-Mark"` – kein Schema-Wechsel nötig, eigene Coverage, eigene Zeile in „Daten verwalten“. Gleiche Zeitgrenzen wie die Kerzen. |
| Unvollständige Monatsdateien | Beim Prüfen gefunden: Binance' Mark-Monatsdatei Juni 2026 enthält den 29. nicht (41 760 statt 43 200 Zeilen), die Tagesdatei schon. Fehlt in einer Monatsdatei nach ihrer ersten Kerze ein ganzer Tag, lädt der Store dessen Tagesdatei nach (`ArchivePlanner.MissingDays`, gilt auch für Last-Kerzen). SOLUSDT 3 Jahre: 1 442 → 2 fehlende Mark-Minuten (12.08.2024 10:02–10:03, auch in der Tagesdatei nicht vorhanden). |
| Lauf | `BacktestAssumptions.ForRun` setzt `LiquidationTrigger = MarkPrice` für jeden neuen Lauf (keine Auswahl im Panel). `BacktestRunner.Run(…, markPrices)` und `HoldBenchmark.Run(…, markPrices)` (gleiche Regel); Funding zum Mark-Open. `RunKey`: Settings mit `liquidationTrigger` (alte Läufe ohne – `WhenWritingNull`), Fingerprint mit den Mark-Kerzen. |
| Anzeige | Annahmen-Zeile „Liquidation am Mark-Preis“ (alte Läufe „… am Last-Preis“), ⓘ von „Min. Abstand Liquidation“ nennt den Mark-Preis, Vergleich mit Zeile „Liquidation geprüft“; Hinweis „Mark-Preis fehlte für n Kerzen – dort wurde die Liquidation am Last-Preis geprüft.“ |
| Gemessen: Docht nur im Last-Preis | DOGEUSDT 07.06.2024 18:05 UTC: Last-Hoch 0,14951 (+7,5 %), Mark-Hoch 0,14211 (+2,2 %). Standard-Konfiguration als **Short 20x**, Start 07.06.2024 17:55, Ende 10.06.2024, Binance-Archiv, ohne Funding – gerechnet mit der Bots-Bibliothek (dasselbe `BinanceArchiveSource`/`BacktestRunner` wie die App; die App bietet keinen Last-Preis-Modus mehr): **Isolated** Last: liquidiert, −53,16 %, 3 Zyklen, Bot gestoppt – Mark: nicht liquidiert, +45,32 %, 6 Zyklen bis Datenende. **Cross** Last: +45,29 %, Drawdown 68,56 %, min. Abstand 0,77 % – Mark: +45,32 %, Drawdown 28,57 %, min. Abstand 5,81 %. Startet derselbe Bot 3 Minuten später oder früher, trifft ihn der Docht nicht mit voller Leiter – beide Modi gleich. |
| Gemessen: ohne Docht | SOLUSDT 3 Jahre Long 10x: +806,52 % (Mark) gegenüber +806,48 % (Last, alter Lauf), gleicher Drawdown 50,55 %, min. Abstand 8,66 % gegenüber 8,05 %. Mark-Download 61 Dateien ~22 s, Simulation 9,8 s. Breite Crashs (12.04.2024 AVAX/LINK, 05.03.2024 DOGE, 10.10.2025) liquidieren 20x-Long in beiden Modi – dort fiel auch der Mark-Preis stark. |

**Nachtrag I2 (2026-10-27): Einstiegsbedingungen mit Indikatoren** (Regeln §9.5)

| Thema | Umsetzung |
|---|---|
| Panel | Bereich „Einstiegsbedingungen (n)“: „+ Bedingung“ legt `rsi(14)@1h < 35` an. Die Karte zeigt Art (Schwelle, Kurs, Kreuzung), Indikator, Intervall, Periode, Vergleich und Wert. Entfernen über den Papierkorb. |
| Ergebnis | Abschnitt „Start gesperrt durch“: je Bedingung Episoden, Dauer und Anteil am Zeitraum. Im Vergleich die Zeilen „Einstiegsbedingungen“ und „Start gesperrt“. |
| Live geprüft (Bitget BTCUSDT Long, 1 Jahr 26.10.2025–25.10.2026, Binance-Archiv, Standard-Konfiguration Cross, Marge 100 USDT) | Siehe Tabelle unten. Mit Bedingung beginnen alle Zyklen zur vollen Stunde (01:00, 16:00, 13:00 …), wie es der 1h-RSI verlangt. Er ändert sich nur zur vollen Stunde. |

| Lauf | Zyklen (gewonnen) | Netto | Max. Drawdown | Zeit im Markt | Liquidiert etwa | Start gesperrt |
|---|---|---|---|---|---|---|
| 10x ohne Bedingung | 6 (5) | −100 % | 100 % | 99,96 % | 04.11.2025 | – |
| 10x mit `rsi(14)@1h < 35` | 7 (6) | −100 % | 100 % | 65,2 % | 20.11.2025 | 7×, 9 T 2 h |
| 3x ohne Bedingung | 6 (5) | −100 % | 100 % | 100 % | 04.02.2026 | – |
| 3x mit `rsi(14)@1h < 35` | 7 (6) | −100 % | 100 % | 95,9 % | 05.06.2026 | 7×, 9 T 2 h |

Folgerung:
- **Beide Varianten werden liquidiert.** Im fallenden Jahr (BTC −28 %, zwischendurch über −40 %) übersteht die
  Long-Leiter ohne Stop Loss keine Variante.
- **Die Bedingung verzögert.** Sie wartet auf Rücksetzer, startet einen Zyklus mehr und verschiebt die Liquidation
  um gut zwei Wochen (10x) bzw. vier Monate (3x).
- **Sie schützt nicht.** Gegen den Trend hilft nur eine Bedingung, die den Abwärtstrend erkennt, z. B. „Kurs über
  ema(200)@4h“, oder ein Stop Loss.

**Nachtrag I3 (2026-10-27): Nachkauf-Bedingung** (Regel 12, §9.6)

| Thema | Umsetzung |
|---|---|
| Panel | Bot-Einstellungen, Karte „Nachkauf-Bedingung“ unter „Mittelwertbildende Orders“. Der Schalter legt `rsi(14)@1h < 35` im Modus „Im Buch, solange erfüllt“ an. Darunter Modus („Im Buch, solange erfüllt“ / „Markt nach Level“), Art, Indikator, Intervall, Periode, Vergleich und Wert wie bei den Einstiegsbedingungen. Gemessen: Die Vorschau zeichnet die MOs gepunktet mit „· bedingt“, ohne Bedingung gestrichelt. |
| Ergebnis | Abschnitt „Nachkauf-Bedingung“ mit „Zurückgehaltene MOs“ und „Verpasste Levels“. Im Vergleich die Zeilen „Nachkauf-Bedingung“ (mit Modus) und „MOs zurückgehalten / verpasst“. „Optimieren“ meldete bis I4: „Der Optimierer berücksichtigt Einstiegs- und Nachkauf-Bedingungen noch nicht …“; seit I4 variiert er ihre Zahlen. |
| Live geprüft (Bitget BTCUSDT Long, 1 Jahr 27.10.2025–26.10.2026, Binance-Archiv, Standard-Konfiguration Cross, Marge 100 USDT, 5 MOs à 1,5 %) | Siehe Tabelle unten. Der Zeitraum beginnt einen Tag später als bei I2 (Daten jetzt bis 26.10.). Darum hat der Lauf ohne Bedingung andere Zyklen als dort. Je Lauf ~6–9 s. |

| Lauf | Zyklen (gewonnen) | Netto | Zyklus 2 bis zur Liquidation | Max. gebundene Marge | Min. Abstand Liquidation | Gebühren | zurückgehalten / verpasst |
|---|---|---|---|---|---|---|---|
| 10x ohne Bedingung | 2 (1) | −100 % | 8 T 10 h (≈ 04.11.2025) | 97,18 USDT | 0,11 % | 0,29 USDT | – |
| 10x `rsi(14)@1h < 35`, im Buch | 2 (1) | −100 % | 8 T 10 h | 96,94 USDT | 0,22 % | 0,41 USDT | 10 / 0 |
| 10x `rsi(14)@1h < 35`, Markt nach Level | 2 (1) | −100 % | 8 T 10 h | 96,93 USDT | 0,22 % | 0,58 USDT | 5 / 0 |
| 3x ohne Bedingung | 2 (1) | −100 % | 99 T 12 h (≈ 03.02.2026) | 93,00 USDT | 0,01 % | 0,08 USDT | – |
| 3x `rsi(14)@1h < 35`, im Buch | 2 (1) | −100 % | 99 T 12 h | 92,81 USDT | 0,15 % | 0,11 USDT | 10 / 0 |
| 3x `rsi(14)@1h < 35`, Markt nach Level | 2 (1) | −100 % | 99 T 12 h | 92,79 USDT | 0,14 % | 0,17 USDT | 5 / 0 |
| 3x „Kurs über ema(200)@4h“, im Buch | 2 (1) | −100 % | 101 T 14 h (≈ 05.02.2026) | 84,69 USDT | 0,02 % | 0,14 USDT | 9 / 0 |

Folgerung:
- **Kein Unterschied im Ergebnis.** Alle Varianten werden im selben Zyklus liquidiert. Die Leiter (7,5 %
  Abdeckung) füllt im Kursrutsch Anfang November ganz, mit und ohne Bedingung (max. MO-Tiefe 5).
- **„RSI < 35“ hält kaum zurück.** Fällt der Kurs durch die Levels, ist der 1h-RSI meist ohnehin unter 35. Die
  zurückgehaltenen MOs wurden alle nachgeholt, kein Level wurde verpasst. Die Nachholung lief jeweils unter dem
  Level-Preis, als Taker beim erneuten Platzieren bzw. zum Markt beim Schluss. Folge: etwas weniger gebundene Marge,
  etwas mehr Abstand zur Liquidation, aber höhere Gebühren (Taker statt Maker).
- **Die Trendbedingung verschiebt nur.** „Kurs über ema(200)@4h“ hält 9 MOs zurück, bindet bis zu 8 USDT weniger Marge
  und verschiebt die Liquidation um gut 2 Tage. Auch hier wurde am Ende jedes Level gekauft.
- **Der Worst Case bleibt.** Er rechnet wie geplant mit „alle MOs gefüllt“. Die Nachkauf-Bedingung ändert Zeitpunkt
  und Preis der Nachkäufe, nicht das Risiko der vollen Leiter. Gegen ein fallendes Jahr helfen nur ein Stop Loss,
  ein kleinerer Hebel oder eine Einstiegsbedingung, die den Trend erkennt.

**Nachtrag O3 (2026-10-27): Optimierer in der App** (PLAN_Bot-Optimierer.md §2 und §8)

| Thema | Umsetzung |
|---|---|
| Daten | `BacktestService.LoadRunDataAsync` lädt Regeln, Kerzen, Funding und Mark-Preise für Backtest und Optimierung gleich (aus `RunCoreAsync` herausgelöst). Deshalb hat die Auswertung eines Kandidaten über den ganzen Zeitraum denselben `RunKey` wie sein Backtest. |
| Dienst | `OptimizationService` (Singleton): ein Job zur Zeit, im Hintergrund (Suche auf eigenem Thread, `ProcessorCount − 1` Threads), abbrechbar. `Current` und `Changed` erlauben es, die Seite zu verlassen und wieder zu öffnen; der Job läuft weiter. Ablauf: Daten laden → Job-Zeile anlegen → Marktmerkmale und „Halten“ der Teile ⅓, ⅔, ganz → Suche. Jeder Batch geht über einen Channel an einen Schreiber (eine Transaktion je Batch), am Ende werden Rang und Pareto gespeichert. Läuft beim App-Start noch ein Job, gilt er als „unterbrochen“. |
| `bots.db` Schema 2 | `OptimizationJobs` (Vorlage, Datenquelle und -bereich, Annahmen, Regeln, Suchraum, Ziel, Grenzen, Bewertungs-Version, Aufwand, Budget, Strategie, Seed, Batch, Threads, Engine, Fingerprint, Status, Dauer, Hinweise), `OptimizationCandidates` (je Job und Config-Hash: kanonisches JSON, Vektor, tatsächliche Parameterwerte, letzter Status mit Grund und Codes, Score über den ganzen Zeitraum, Rang, Pareto, verknüpfter Backtest), `OptimizationEvaluations` (jede Auswertung mit Stufe, Teil, von/bis, `RunKey`, Status, Score, Grund, Endgrund, allen Kennzahlen, Rechenzeit), `OptimizationSegments` (je Teil: Trend, Volatilität, Spanne, Funding-Summe, Kennzahlen von „Halten“). |
| Vollständige Läufe | Nur auf Anforderung für Kandidaten der Rangliste: „Als Backtest speichern“ bzw. „Vergleichen“. Das ist ein normaler `BacktestService`-Lauf mit den Daten, dem Zeitraum und den Annahmen des Jobs. Er wird als „Optimierung #n Rang r“ gespeichert und mit dem Kandidaten verknüpft. Weichen seine Kennzahlen von denen der Rangliste ab, warnt eine Meldung. |
| Dialog „Optimieren“ | Knopf „Optimieren“ in der Fußzeile, rechts neben „Speichern“ unter „Backtest“. Daneben im ersten Zeilenpaar war kein Platz: Ein dritter Knopf schnitt „Backtest“ ab. Eingaben nach PLAN §2: Zeitraum (Chips, Vorgabe Fußzeile), Long/Short und Hebel (Vorgabe Panel), Aufwand mit geschätzter Dauerspanne, Ziel, Grenzen. Fest angezeigt werden Paar, Börse, Marge, Margin-Modus, Kerzenquelle und Annahmen. |
| Reiter „Optimierung“ | Auswahl der Jobs, Status, Fortschritt (Läufe, Restzeit, bester Kandidat), Zusammenfassung mit Hinweisen, Rangliste mit 20 verschiedenen Ergebnissen. Kandidaten mit genau gleichen Kennzahlen zählen als „×n“ beim bestplatzierten. Ihre Unterschiede wirkten im Zeitraum nie (z. B. ein Pump/Dump-Schutz ohne Auslösung). Je Zeile: Kennzahlen, Score, Konfiguration, „Abweichung zur Vorlage“ (`ParameterSpace.Changes`), „Ins Panel übernehmen“, „Als Backtest speichern“ bzw. „Ergebnis anzeigen“, Auswahl für „Vergleichen“. Dazu Export (Job oder alle) und Löschen. |
| Export | `OptimizationExport` (Bots, rein): JSONL (flache Spalten plus `config` und `metrics` als Objekte), CSV (RFC 4180, Konfiguration in `config_json`) und `.schema.json` (Name, Typ, Einheit und Bedeutung je Spalte) nach Downloads. Die Meldung hat „CSV öffnen“. Das CSV-Trennzeichen ist das Listentrennzeichen des Systems, der Dezimalpunkt immer „.“. |
| Nur Desktop | Knopf und Reiter nur auf WinUI und MacCatalyst und nicht unter dem Handy-Breakpoint. |
| Fußzeile (beim Prüfen gefunden) | Die lange Zeile „Kerzen: …“ schrumpfte die Knöpfe, bis „Backtest“ abgeschnitten war. Jetzt gibt nur der Status nach. In niedrigen Fenstern (631 px) lief die Fußzeile über die Bot-Liste und scrollt jetzt in sich. |
| Live geprüft | Bitget BTCUSDT Long 10x, 1 Jahr, „Gründlich“ (Binance-Archiv, Bitget-Regeln). 1 000 Läufe, 1 000 gespeicherte Auswertungen mit Lauf, Suche 2 min 53 s auf 31 Threads. Die App blieb bedienbar: keine Long Tasks, keine Lücke über 1 s in 730 Proben bei sichtbarem Fenster. Seite verlassen und wieder geöffnet: Der Job lief weiter. Abbruch („Schnell“) bei 82/200, alle 82 gespeichert, danach Neustart. Rang 1: +308,46 %, Drawdown 50,67 %, 136 Zyklen. Ins Panel übernommen und als Backtest gespeichert, die Kennzahlen sind identisch. „Vergleichen“ von zwei Kandidaten rechnete den fehlenden Lauf. Der Export öffnet in Excel spaltenrichtig, nachdem die erste Version mit „;“ in einem en-US-Excel alles in eine Spalte schrieb. |

**Nachtrag (2026-10-28): Vergleich mit der eigenen Einstellung, Beste je MO-Anzahl, Bitget-Tageskerzen**

| Thema | Umsetzung |
|---|---|
| „Ihre Einstellung“ | `OptimizationJob.CompareTemplate` (die App setzt es immer): Der Runner rechnet die Vorlage **genau so, wie sie im Panel stand** (nicht ihren Rasterpunkt), als Stufe `Template`. Gerechnet wird auf dem Optimierungsteil und mit Walk-Forward zusätzlich im Prüfabschnitt. Sie läuft vor der Suche und außerhalb des Budgets, deshalb hat auch ein abgebrochener Job den Vergleich. Die Strategie lernt nie davon (die Suche bleibt gleich, getestet). In der Rangliste tritt sie an wie jeder Kandidat. Wird sie Finalist, laufen ihre Prüfungen mit ihrer eigenen Konfiguration (`CandidateRequest.Config`). Ungültig heißt: kein Lauf, der Grund wird angezeigt. `OptimizationResult.Template`/`TemplateTest`. |
| `bots.db` Schema 4 | `OptimizationCandidates.IsTemplate`. Beim Speichern der Auswertungen: `WholeEvaluationId` zeigt bei der Vorlage auch dann auf ihren Lauf im Optimierungsteil, wenn er ausgeschlossen wurde; `TestScore`/`TestEvaluationId` zeigen auf den Lauf im Prüfabschnitt. Ältere Jobs haben keine Vorlagen-Zeile (Hinweis im Reiter). |
| Reiter „Optimierung“ | Oben angeheftete Zeile „Ihre Einstellung“ mit denselben Spalten (Prüfwert, Score, Kennzahlen, „= Vorlage“), Auswahl für „Vergleichen“ und Aktionen. Steht die Vorlage auch in der Rangliste, trägt die Zeile dort ein „Ihre“. Im Streudiagramm ist sie ein gelbes Quadrat, im Fortschritt steht „Ihre Einstellung: Score …“. Als Backtest gespeichert heißt sie „Optimierung #n Ihre Einstellung“. |
| Beste je MO-Anzahl | Gemeldet: „Es gewinnen immer nur MO = 0“. Neue Tabelle über der Rangliste: je Anzahl MOs (0–15, wie versucht) bewertet/versucht/ausgeschlossen und der Beste. Das ist ein platzierter Finalist, sonst der beste Score der Suche, mit Kennzahlen, erreichter MO-Tiefe, Balken für den Netto-Gewinn und Aktionen. `BotStore.GetOptimizationCountSummaryAsync` (`json_extract(ConfigJson, '$.averaging.count')`, `ROW_NUMBER() OVER (PARTITION BY …)`). |
| Filter MO-Anzahl | Auswahl über der Rangliste und Klick auf die Anzahl in der Tabelle. Gefiltert zeigt die Rangliste die besten Kandidaten mit dieser Anzahl auf dem Optimierungsteil, platzierte Finalisten zuerst. Auch Kandidaten ohne Robustheitsprüfung erscheinen, nicht nur Finalisten. |
| Konfiguration laden (gefunden bei Y1) | Seit P7 wechselte „Konfiguration ins Panel laden“ bei einer anderen Paarung weder Chart noch Markt. `LoadIntoPanelAsync` übernahm erst die Konfiguration in den Editor, `ShowSymbolOfAsync` verglich danach mit dem Editor und fand dieselbe Paarung. Folge: BTCUSDT-Konfiguration mit Preis und Regeln von NEAR. Jetzt wird zuerst die Paarung gewechselt, dann geladen. Live geprüft: Chart, Panel und Datenquelle zeigen BTCUSDT. |
| Bitget-Tageskerzen (Chart) | Gemeldet: „Tageskerzen werden nicht geladen“. Bitgets 6h-, 12h- und 1D-Kerzen (die einzigen, die SharedApis abfragt) beginnen um Mitternacht UTC+8, also 16:00 UTC. `CandleSeries.Create` lehnte sie als „nicht ausgerichtet“ ab, der Chart blieb leer, und die Preisskala behielt den Bereich des vorigen Symbols („bleibt bei 80000“). `ExchangePerpMarketDataSource` fragt Bitget dafür nativ mit `SixHourUtc`/`TwelfHourUtc`/`OneDayUtc` ab, auch `history-candles`. Geprüft: NEARUSDT 1001 Tageskerzen, 12h und 6h je 241, alle ausgerichtet, ohne Lücke. `backtest.db` Schema 3 löscht nicht ausgerichtete Kerzen samt Coverage ihrer Reihe, sie werden neu geladen. |

**Nachtrag Y2 (2026-10-28): Bereich Dynamik, Impuls-Trailing am TP**

| Thema | Umsetzung |
|---|---|
| Panel | Akkordeon-Abschnitt „Dynamik · Statisch \| Dynamisch“ nach „Position-TP & -SL“ (`DynamicsSection.razor`). Hauptschalter Statisch/Dynamisch (`dynamics.enabled`, die Einstellungen der Bausteine bleiben), Zeile „Wirksam: …“ (`DcaDynamics.Describe`). Karte „Impuls-Trailing am TP“ mit Schalter, Momentum/Indikator-Bedingung, Feldern aus `DcaParameterCatalog.Dynamics`, Schalter „Max. Ritt-Dauer“ und der Zeile „Boden-Stop nach dem Basis-Fill“. Bei Hauptschalter aus ist die Karte ausgegraut. |
| Vorschau, Ergebnis | TP-Linie „· Impuls-Trailing möglich“. Ergebnis: Marke „Dynamisch: …“, Abschnitt „Impuls-Trailing am TP“ (Ritte, Mehrgewinn, Ausstiege je Auslöser), Grund „Impuls-Ritt · Rücklauf/abgeflacht/Boden/max. Dauer“ in der Zyklenliste, Marker „Ritt“ und „Boden“ im Chart. |
| Listen, Vergleich | Marke „Dynamisch“ in der Bot-Zelle (Tooltip `Describe`). Filter Alle/Statisch/Dynamisch in der Backtest-Liste, sobald ein dynamischer Lauf existiert. Vergleich: Zeilen „Dynamik“ und „Impuls-Ritte / Mehrgewinn“. |
| Optimierer (beim Prüfen gefunden) | Mit aktivem Baustein wäre jeder Kandidat mit Trailing-TP oder mit TP ≤ Boden-Puffer ein V01-Fehler gewesen, also Budget ohne Lauf. `ParameterSpace` macht daraus den regulären TP mit demselben Prozentwert, einen TP am oder unter dem Puffer hebt es auf die nächste Rasterstufe darüber. Der Baustein selbst bleibt wie in der Vorlage (Suchdimensionen erst mit Y4). |
| Live geprüft | Bitget, Binance-Archiv, Vorgaben 15 min / 1,5 % / 0,5 % / 50 % / 0,5 % / 0,3 %. Keine Blazor-Fehler. Ergebnisse unten. |

| Lauf | Netto | Drawdown | Zyklen | Ritte | Mehrgewinn | Ausstiege |
|---|---|---|---|---|---|---|
| BTCUSDT 1 Jahr (28.10.2025–27.10.2026), statisch und dynamisch | −100 % | 100 % | 2 | 0 | – | liquidiert um den 04.11.2025, beide Läufe identisch |
| NEARUSDT 90 Tage (30.07.–27.10.2026), statisch | +787,04 % | 84,43 % | 273 | – | – | Gebühren 41,66 USDT |
| NEARUSDT 90 Tage, dynamisch (Vorgaben) | +752,16 % | 84,01 % | 279 | 73 | −40,52 USDT | Rücklauf 28, abgeflacht 2, Boden 43, max. Dauer 0; Gebühren 56,66 USDT |
| NEARUSDT 90 Tage, Anstieg 3 %, vorbei 1 %, Boden-Puffer 0,6 % | +785,52 % | 84,47 % | 273 | 11 | −1,50 USDT | Rücklauf 9, abgeflacht 1, Boden 1 |

Bewertung: Die BTC-Abnahme nach Prompt Y2 sagt nichts über den Baustein. Die Vorlage liquidiert in der ersten Woche,
bevor ein Ritt möglich ist. Deshalb wurde zusätzlich NEARUSDT gerechnet. Dort sind die Vorgaben schlechter als statisch:
Die meisten Ritte enden am Boden, der Kurs dreht also direkt nach dem TP. Dazu kommen Taker-Gebühren. Strengere Werte
machen den Baustein fast wirkungslos (11 Ritte, −1,50 USDT). Ob eine Einstellung mehr bringt als statisch, soll der
Vergleich im Optimierer zeigen (Y4).

**Nachtrag Y3 (2026-11-01): Wiedereinstieg nach Rücksetzer**

| Thema | Umsetzung |
|---|---|
| Panel | Karte „Wiedereinstieg nach Rücksetzer“ im Bereich Dynamik: Schalter, „Rücksetzer unter/über dem Verkaufspreis, %“, Drehung Prozent/Indikator-Bedingung (Vorgabe der Bedingung: RSI(14) 15m > 40, Short < 60), „Drehung vom Tief/Hoch, %“, Schalter „Nach Wartezeit normal starten“ mit „Wartezeit, min“ (setzt `maxWaitMinutes` und `onTimeout: Start`; aus = weiter warten), Zeile „Rücksetzer-Level nach dem TP“, V01-Fehler an der Karte. |
| Vorschau, Ergebnis | Vorschau: gepunktete Linie „Nach dem TP: Wiedereinstieg erst nach Rücksetzer 2 %“ auf TP × (1 − P). Ergebnis: Abschnitt „Wiedereinstieg nach Rücksetzer“ (Wiedereinstiege, Ø Wartezeit, Starts nach dem Zeitlimit, verpasste Bewegungen, „am Ende noch wartend seit“), im Chart je Wartezeit ein gepunktetes Segment „Rücksetzer“ vom Verkauf bis zum nächsten Zyklus. Vergleich: Zeile „Wiedereinstiege / Ø Wartezeit“. |
| Optimierer (beim Prüfen gefunden, Y2-Lücke) | `ParameterSpace.FeatureUniverse` kannte die Bedingungen der Dynamik-Bausteine nicht. Eine Vorlage mit Impuls-Bedingung hätte ohne Indikator-Daten gerechnet bzw. „Feature … was not computed for this job“ geworfen. Jetzt gehören `IndicatorGates.DynamicsFeatures` (Impuls, Drehung) zum Universum, getestet. |
| Live geprüft | Bitget, Binance-Archiv, Vorgaben 2 % / 0,5 %, weiter warten. Keine Blazor-Fehler. Ergebnisse unten. |

| Lauf | Netto | Drawdown | Zyklen | Wiedereinstiege | Ø Wartezeit | Zeitlimit-Starts | Verpasst | Ende |
|---|---|---|---|---|---|---|---|---|
| BTCUSDT 1 Jahr („BTCUSDT Long 10x 5,5“, 01.11.2025–31.10.2026), statisch | −100 % | 100 % | 2 | – | – | – | – | liquidiert 04.11.2025 |
| dieselbe, nur Wiedereinstieg | −100 % | 100 % | 5 | 4 | 20 h 50 min | 0 | 1 | liquidiert, Zyklus 5 (ab 13.11.) nach 7 Tagen |
| dieselbe, Wiedereinstieg + Impuls-Trailing | −100 % | 100 % | 5 | 4 | 20 h 50 min | 0 | 1 | wie oben, 0 Impuls-Ritte |
| SUIUSDT 90 Tage („SUIUSDT Long 10x 4MO“, 03.08.–31.10.2026), statisch | +355,33 % | 56,41 % | 21 | – | – | – | – | offene Position −251,77 USDT |
| dieselbe, Wiedereinstieg | +120,70 % | 56,41 % | 4 | 3 | 6 T 3 h | 0 | 4 | wartet seit 18.09.2026 |
| dieselbe, Wiedereinstieg mit Start nach 24 h | +117,37 % | 65,50 % | 11 | 8 | 11 h 47 min | 3 | 7 | offene Position −225,81 USDT |
| dieselbe, Drehung als Bedingung RSI(14) 15m > 40 | +171,15 % | 56,41 % | 6 | 5 | 3 T 11 h | 0 | 5 | wartet seit 18.09.2026 |

Bewertung: Bei BTC kaufte der Bot nach dem ersten TP nicht direkt in den Absturz. Zyklus 2 startete erst nach
Rücksetzer und Drehung und schloss nach 5 MOs mit TP; die Liquidation kam statt am 04.11. erst um den 20.11.2025. Im
Aufwärtstrend von SUI kostet der Baustein dagegen viel: Der Kurs setzt selten 2 % zurück, der Bot wartet wochenlang
und verpasst die Bewegung. Mit Zeitlimit startet er wieder öfter, kauft dann aber höher. Wie bei Y2 soll der Vergleich
im Optimierer (Y4) zeigen, wo eine Einstellung mehr bringt als statisch.

Beim Prüfen gesehen (nicht Teil von Y3, behoben 08.11.2026): Nach dem Laden einer Konfiguration mit anderer Paarung
(BTCUSDT → SUIUSDT) stand in der letzten SUI-Kerze ein Hoch von 77 983,2 – ein BTC-Kurs aus dem Live-Ticker. Die
Preisskala des Charts reichte dadurch bis 100 000. Ursache: Ein Tick des alten Abos wartete schon im Dispatcher und lief
erst, nachdem `TradingChartPage` die Live-Kerze für SUI neu aufgesetzt hatte. Jetzt trägt jedes Abo eine Generation;
Ticks eines älteren Abos und Ticks, solange das Abo nicht zum gezeigten Symbol/Intervall gehört, werden verworfen.

**Nachtrag Y6 (2026-11-10): TP am Level, Abnahme BTCUSDT 1 Jahr**

Panel, Vorschau und Ergebnis siehe §9.8 J; UI-Test `e2e/maui/04-level-tp-y6.spec.ts`. Die Abnahme rechnet die
Varianten mit `AcceptanceY6Tests` ([Explicit], Bots.Indicators.Tests) auf den Archivdaten der App-`backtest.db` – dieselbe
Engine, dieselben Daten wie ein Backtest in der App. Entschieden 10.11.: ein **engerer Stop Loss** (Standard-SL mit
Leiter: das Risiko mit der Basis allein ist so groß, dass kein Level RR 2 erreicht).

Lauf: BTCUSDT 10.11.2025–09.11.2026, „Mittelfristig“ 1000 USDT, 2x Cross, Long, **SL 3 % vom aktuellen Durchschnitt,
nach SL neuer Zyklus**, Funding historisch, Liquidation am Mark-Preis. Levels: Wochen-/Monats-VWAP, POC Vortag/Vorwoche,
Mindest-RR 2, sonst Vorgaben.

| Variante | Netto | Max. DD | Zyklen | gewonnen | SL | RR zu klein | Ø RR Start | Prozent-TP-Zyklen | Treffer je Familie | Impuls-Ritte |
|---|---|---|---|---|---|---|---|---|---|---|
| Prozent-TP (1,2 %) | −51,91 % | 66,43 % | 459 | 364 | 95 | – | – | – | – | – |
| Prozent-TP + Impuls | −54,57 % | 69,52 % | 455 | 360 | 95 | – | – | – | – | 14 |
| Level-TP, ohne Level kein Start | −8,51 % | 28,71 % | 36 | 14 | 22 | 21 Episoden, 246 Tage | 2,46 | 3 | Woche 3/7, Monat 4/13, POC Tag 1/4, POC Woche 3/9 | – |
| Level-TP, kein Start + Impuls | −8,78 % | 28,71 % | 36 | 14 | 22 | 21 Episoden, 246 Tage | 2,46 | 3 | wie oben | 1 |
| Level-TP, ohne Level Prozent-TP | −39,85 % | 59,11 % | 292 | 218 | 74 | – | 2,51 | 263 | Woche 3/7, Monat 3/9, POC Tag 1/4, POC Woche 3/9 | – |
| Level-TP, Prozent-TP + Impuls | −36,23 % | 55,94 % | 284 | 212 | 72 | – | 2,48 | 255 | Woche 3/7, Monat 2/8, POC Tag 1/4, POC Woche 4/10 | 9 |

Bewertung: Mit 3 % SL und 1,2 % TP verliert der Prozent-TP im fallenden Jahr deutlich (95 Stops). Der Level-TP mit
„kein Start“ startet nur 36-mal – 246 Tage sperrte „RR zu klein“ –, trifft sein Level in 11 von 33 Zyklen (33 %) und
verliert bei RR ≈ 2,5 wenig (−8,5 %, DD 28,7 %). Am besten trug der Monats-VWAP (4/13) und der POC Vorwoche (3/9), am
schwächsten der POC Vortag (1/4). Mit „Prozent-TP“ als Ersatz bestimmen die Prozent-Zyklen das Ergebnis. Das
Impuls-Trailing ändert am Level-TP fast nichts (1 bzw. 9 Ritte). „Prozent-TP-Zyklen 3“ bei „kein Start“: das Level war
zwischen Startprüfung und Basis-Fill weg (Journal, TP in Prozent). Ein gewinnbringendes Setup ist das nicht – es zeigt,
dass der Level-TP ohne Level-SL (Y7) vor allem Starts aussortiert.

**Nachtrag Y7 (2026-11-10): SL am Level und Einstand, Abnahme BTCUSDT 1 Jahr**

Panel, Vorschau und Ergebnis siehe §9.8 K; UI-Test `e2e/maui/05-level-sl-y7.spec.ts`. Gerechnet mit
`AcceptanceY6Tests.LevelStopAndBreakEven_AgainstStatic_BtcUsdt_OneYear` ([Explicit]) auf den Archivdaten der App.

Lauf: BTCUSDT 10.11.2025–09.11.2026, 1000 USDT, 2x Cross, Long, nach SL neuer Zyklus, Funding historisch, Liquidation
am Mark-Preis. Statisch: SL 3 % vom aktuellen Durchschnitt. Level-SL: Vorgaben (ohne Level kein Start), Einstand ab RR 1.

| Leiter | Variante | Netto | Max. DD | Zyklen | gewonnen | SL | Start gesperrt | Einstand / Ausstiege darauf / Ergebnis |
|---|---|---|---|---|---|---|---|---|
| Mittelfristig | Statisch | −51,91 % | 66,43 % | 459 | 364 | 95 | – | – |
| Mittelfristig | Statisch ohne SL | −49,24 % | 74,98 % | 2 | 2 | 0 | – | – |
| Mittelfristig | SL am Level + Einstand (Prozent-TP) | **+18,72 %** | 17,15 % | 75 | 69 | 6 | Kein SL-Level 254 T | 0 / 0 / 0 |
| Mittelfristig | TP + SL am Level + Einstand (auch mit Impuls, Einstand ab RR 1,5) | 0 | 0 | 0 | 0 | 0 | Kein SL-Level 328 T, RR zu klein 36 T | – |
| Kurzfristig | Statisch | −100 % (liquidiert) | 100 % | 521 | 431 | 89 | – | – |
| Kurzfristig | Statisch ohne SL | −51,93 % | 77,79 % | 3 | 3 | 0 | – | – |
| Kurzfristig | SL am Level + Einstand (Prozent-TP) | −39,87 % | 48,73 % | 297 | 252 | 45 | Kein SL-Level 199 T | 0 / 0 / 0 |
| Kurzfristig | TP + SL am Level + Einstand (± Impuls identisch) | +11,67 % | 7,04 % | 4 | 4 | 2 | Kein SL-Level 253 T, RR zu klein 109 T | 4 / 2 / +6,47 USDT |
| Kurzfristig | dieselbe, Einstand ab RR 1,5 | +30,39 % | 6,09 % | 3 | 3 | 1 | Kein SL-Level 252 T, RR zu klein 108 T | 1 / 1 / +76,10 USDT |

Bewertung: Der Level-SL wirkt vor allem als **Startfilter** – mit der Leiter „Mittelfristig“ startet der Bot nur, wenn
hinter der Leiter innerhalb von 10 % ein Level liegt; das sperrte 254 Tage und drehte das Jahr von −52 % auf +18,7 %
(DD 17 %). Mit der kurzen Leiter liegt der SL näher, er wird öfter getroffen (45 SL) – der Filter allein reicht dort
nicht. TP und SL am Level zusammen starten mit „Mittelfristig“ nie (der SL hinter der langen Leiter macht das RR
zu klein) – das löst erst Y8 (Leiter bis zum Level). Mit „Kurzfristig“ entsteht das gewünschte Einzel-Trade-Bild
(RR ≈ 2,5 beim Start, Einstand greift), aber mit 3–4 Zyklen im Jahr ist die Stichprobe zu klein für eine Aussage;
Einstand ab RR 1,5 statt 1 wirkte hier besser. Prüfen über mehrere Paare und Walk-Forward (Optimierer, Y4).

**Nachtrag Y8 (2026-11-10): Leiter bis zum Level, Abnahme BTCUSDT 1 Jahr, Long und Short**

Gerechnet mit `AcceptanceY6Tests.LadderToLevel_LongAndShort_BtcUsdt_OneYear` ([Explicit]). BTCUSDT 10.11.2025–09.11.2026
(104 588 → 75 327, −28 %), 1000 USDT, 2x Cross, nach SL neuer Zyklus, Funding historisch, Liquidation am Mark-Preis.
Statisch: SL 3 % vom aktuellen Durchschnitt. Level-SL: Vorgaben (Einstand ab RR 1, ohne Level kein Start, Mindestabdeckung 1 %).
Gewonnen zählt Zyklen mit Netto > 0 – Ausstiege am Stop nach dem Einstand sind darin und unter SL.

| Richtung | Leiter | Variante | Netto | Max. DD | Zyklen | gewonnen | SL | Start gesperrt | Ø RR | Leiter bis Level (Zyklen / Ø Abdeckung) | Einstand / Ausstiege / Ergebnis |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Long | Mittelfristig | Statisch | −51,91 % | 66,43 % | 459 | 364 | 95 | – | – | – | – |
| Long | Mittelfristig | SL am Level, fest (Prozent-TP) | +18,72 % | 17,15 % | 75 | 69 | 6 | Kein SL-Level 254 T | – | – | 0 |
| Long | Mittelfristig | SL am Level, bis zum Level (Prozent-TP) | −49,89 % | 50,74 % | 444 | 298 | 151 | Kein SL-Level 89 T, passt nicht 46 T | – | 440 / 2,17 % | 25 / 5 / +13,76 |
| Long | Mittelfristig | TP + SL am Level, fest | 0 | 0 | 0 | 0 | 0 | Kein SL-Level 328 T, RR 36 T | – | – | – |
| Long | Mittelfristig | TP + SL am Level, bis zum Level | −2,98 % | 15,87 % | 71 | 38 | 60 | Kein SL-Level 94 T, passt nicht 72 T, RR 160 T | 2,84 | 70 / 1,28 % | 33 / 27 / +218,07 |
| Long | Kurzfristig | Statisch | −100 % (liquidiert) | 100 % | 521 | 431 | 89 | – | – | – | – |
| Long | Kurzfristig | SL am Level, fest (Prozent-TP) | −39,87 % | 48,73 % | 297 | 252 | 45 | Kein SL-Level 199 T | – | – | 0 |
| Long | Kurzfristig | SL am Level, bis zum Level (Prozent-TP) | −74,11 % | 74,66 % | 630 | 468 | 162 | Kein SL-Level 91 T, passt nicht 46 T | – | 627 / 2,17 % | 0 |
| Long | Kurzfristig | TP + SL am Level, fest | +11,67 % | 7,04 % | 4 | 4 | 2 | Kein SL-Level 253 T, RR 109 T | 2,53 | – | 4 / 2 / +6,47 |
| Long | Kurzfristig | TP + SL am Level, bis zum Level | −5,37 % | 18,49 % | 71 | 37 | 59 | Kein SL-Level 93 T, passt nicht 71 T, RR 159 T | 2,87 | 70 / 1,30 % | 31 / 25 / +247,20 |
| Short | Mittelfristig | Statisch | **+12,05 %** | 25,18 % | 451 | 372 | 79 | – | – | – | – |
| Short | Mittelfristig | SL am Level, fest (Prozent-TP) | +7,16 % | 32,89 % | 131 | 120 | 11 | Kein SL-Level 266 T | – | – | 0 |
| Short | Mittelfristig | SL am Level, bis zum Level (Prozent-TP) | −53,96 % | 69,32 % | 535 | 374 | 163 | Kein SL-Level 71 T, passt nicht 29 T | – | 531 / 2,49 % | 21 / 2 / +18,90 |
| Short | Mittelfristig | TP + SL am Level, fest | 0 | 0 | 0 | 0 | 0 | Kein SL-Level 318 T, RR 47 T | – | – | – |
| Short | Mittelfristig | TP + SL am Level, bis zum Level | −14,87 % | 17,61 % | 70 | 42 | 62 | Kein SL-Level 74 T, passt nicht 50 T, RR 183 T | 2,65 | 67 / 1,25 % | 38 / 34 / +293,23 |
| Short | Kurzfristig | Statisch | −25,11 % | 58,24 % | 775 | 665 | 110 | – | – | – | – |
| Short | Kurzfristig | SL am Level, fest (Prozent-TP) | −28,13 % | 48,17 % | 425 | 365 | 60 | Kein SL-Level 169 T | – | – | 0 |
| Short | Kurzfristig | SL am Level, bis zum Level (Prozent-TP) | −64,70 % | 80,12 % | 730 | 562 | 168 | Kein SL-Level 74 T, passt nicht 31 T | – | 725 / 2,48 % | 0 |
| Short | Kurzfristig | TP + SL am Level, fest | −11,97 % | 12,21 % | 3 | 0 | 3 | Kein SL-Level 234 T, RR 117 T | 2,49 | – | 0 |
| Short | Kurzfristig | TP + SL am Level, bis zum Level | −16,09 % | 19,38 % | 73 | 44 | 63 | Kein SL-Level 75 T, passt nicht 51 T, RR 184 T | 2,85 | 72 / 1,24 % | 38 / 34 / +326,92 |

Bewertung: „Leiter bis zum Level“ löst das Startproblem aus Y7 – TP + SL am Level starten mit der mittelfristigen Leiter jetzt
(≈ 70 Zyklen statt 0, RR beim Start ≈ 2,8). Die Leiter wird dabei aber eng (Ø 1,3 % Abdeckung, das nächste Level ab 1 %), der
Stop entsprechend nah: rund 60 von 70 Zyklen enden am Stop, davon gut die Hälfte nach dem Einstand im Plus (+218 bis +327 USDT).
Unterm Strich leicht negativ (Long −3 % / −5 %, Short −15 % / −16 %) bei kleinem Drawdown (16–19 %). Mit Prozent-TP schadet
die enge Leiter deutlich (der feste TP von 1,2–2 % hat zum nahen Stop ein schlechtes Verhältnis) – dort bleibt „Leiter fest“
besser. Short: im fallenden Jahr verdient „Statisch Mittelfristig“ (+12 %); die Level-Varianten bringen dort nichts dazu.
Kein Baustein dreht beide Richtungen ins Plus. Nächste Hebel: `ladderMinPct` größer (2–3 %, weniger Stop-Treffer) und
Einstand ab RR 1,5 – über den Optimierer mit Walk-Forward, mehrere Paare.

**Nachtrag Y8, Studie mehrere Paare (2026-11-11): Optimierer mit Walk-Forward, Long und Short**

`StudyLadderToLevelPairsTests` ([Explicit], lädt das Binance-Archiv nach `%TEMP%\cm-archive`, Regeln aus `exchangeInfo`).
10.11.2025–09.11.2026, Mittelfristig 1000 USDT 2x Cross. Vorlage: TP + SL am Level, Leiter bis zum Level, Mindestabdeckung
2,5 % (jetzt Optimierer-Dimension 1–4 %), Einstand ab RR 1,5, Ersatz-SL 3 %. Optimierer: Budget 120, mind. 4 Zyklen/Jahr,
Walk-Forward 4 (Prüfabschnitt = letztes Viertel), 5 Finalisten von 15, 2 versetzte Starts, Nachbarn. „Statisch“ = Vorlage
ohne Dynamik. XAUTUSDT: Archiv erst ab 26.03.2026, eigener Lauf (`LadderToLevel_Optimized_WalkForward_Xaut`) ab 28.04.2026, siehe unten.

| Paar | Richtung | Kurs Jahr / Prüf | Vorlage Jahr (Netto / DD / Zyklen) | Statisch Jahr | Bester Finalist Prüf | dessen statischer Zwilling Prüf | Bester Finalist: Bausteine |
|---|---|---|---|---|---|---|---|
| ETH | Long | −40 % / +12 % | +0,2 % / 16,6 % / 17 | −83,7 % | −10,2 % | +10,3 % | Level-TP, bis Level ≥ 2,5 %, Einstand 1,5 |
| ETH | Short | | −20,8 % / 25,6 % / 18 | +11,1 % | −9,8 % (DD 61 %) | – | statisch (TP 3,6 %, SL 11,5 %) |
| SOL | Long | −47 % / +14 % | −5,9 % / 22,2 % / 24 | −100 % liq. | +2,8 % | +11,8 % | Level-TP, bis Level ≥ 2,5 %, Einstand 1,5 |
| SOL | Short | | −3,8 % / 15,6 % / 22 | −41,9 % | kein Finalist (15× liquidiert) | – | – |
| XRP | Long | −53 % / +7 % | −21,6 % / 32,7 % / 12 | −100 % liq. | +20,3 % (DD 6,8 %) | +9,1 % | Level-TP, bis Level ≥ 1 %, Einstand 0,8 |
| XRP | Short | | +15,0 % / 10,1 % / 12 | −19,5 % | +19,3 % (DD 82 %) | – | statisch (TP 3,6 %, SL 10,5 %) |
| NEAR | Long | +19 % / +125 % | −61,1 % / 66,0 % / 77 | −100 % liq. | +51,7 % (DD 16,9 %) | +41,1 % | TP 1,2 %, bis Level ≥ 4 %, Einstand 1,3 |
| NEAR | Short | | −44,6 % / 64,0 % / 68 | −53,3 % | −20,0 % | – | statisch (TP 0,65 %, SL 9,5 %) |
| HYPE | Long | +80 % / +37 % | +32,5 % / 22,4 % / 52 | −52,8 % | +30,4 % | – | statisch (TP 1,2 %, SL 5 %) |
| HYPE | Short | | −50,1 % / 56,6 % / 63 | −100 % liq. | −2,4 % | −19,1 % | Level-TP RR 3, bis Level ≥ 1,5 %, Einstand 0,9 |
| LINK | Long | −33 % / +29 % | −39,4 % / 52,0 % / 32 | −100 % liq. | +1,7 % | +21,9 % | TP 1 %, SL-Level fest, Einstand 1,2 |
| LINK | Short | | +10,0 % / 15,5 % / 23 | −53,3 % | kein Finalist (15× liquidiert) | – | – |

Bewertung: Die Vorlage schlägt ihr statisches Gegenstück übers Jahr in 11 von 12 Fällen – vor allem, weil sie selten startet
und so kaum Kapital verliert (statisch mit SL 3 % viermal liquidiert). Absolut im Plus ist sie aber nur 4-mal (HYPE Long +32,5 %,
XRP Short +15 %, LINK Short +10 %, ETH Long +0,2 %). Der Optimierer findet auf drei Vierteln oft hohe Werte (+38 % bis +186 %),
die im Prüfviertel nicht halten – deutliche Überanpassung. Wo ein Finalist mit Leiter bis zum Level besteht (5 Jobs), schlägt er
seinen statischen Zwilling im Prüfviertel 3-mal (XRP Long, NEAR Long, HYPE Short) und verliert 2-mal (ETH Long, SOL Long). Die
gewählten Werte streuen (Mindestabdeckung 1–4 %, Einstand RR 0,8–1,5) – es gibt keine Einstellung, die über Paare trägt. Bei
Short wählt der Optimierer meist die statische Variante mit weitem SL (9,5–11,5 %), mit großem Drawdown. Die Prüfviertel
haben teils nur 1–15 Zyklen; die Aussagen sind entsprechend unsicher.

XAUTUSDT (28.04.–09.11.2026, Kurs −12 %, im Prüfviertel −5,7 %): Die Vorlage startet kaum – Long 1 Zyklus (+2,5 %, DD 1,3 %),
Short keiner; Gold liegt zu selten mit RR ≥ 2 vor einem Level. Statisch: Long −13,1 % (46 Zyklen), Short +11,5 % (63 Zyklen,
DD 12,7 %). Optimierer: Long kein Finalist (zu wenige Zyklen), Short der statische Finalist mit TP 3,45 %, SL 29 %: im
Prüfviertel +10,5 % bei 3 Zyklen. Für ein ruhiges Paar wie Gold passen die Level-Vorgaben (RR 2, Mindestabdeckung 2,5 %) nicht.

**Nachtrag Y9 (2026-11-11): Einstieg nach Level-Retest, Abnahme BTCUSDT 1 Jahr, Long und Short**

Panel und Ergebnis siehe §9.8 M; UI-Test `e2e/maui/06-level-retest-y9.spec.ts`. Gerechnet mit
`AcceptanceY6Tests.LevelRetest_AgainstImmediateStart_BtcUsdt_OneYear` ([Explicit]). 10.11.2025–09.11.2026, Mittelfristig
1000 USDT 2x Cross, SL 3 % vom aktuellen Durchschnitt, nach SL neuer Zyklus. Retest am Wochen-VWAP, 240 Kerzen, Toleranz 0,1 %.

| Richtung | Variante | Netto | Max. DD | Zyklen | gewonnen | SL | Start gesperrt |
|---|---|---|---|---|---|---|---|
| Long | Einstieg sofort (statisch) | −51,91 % | 66,43 % | 459 | 364 | 95 | – |
| Long | Retest am Wochen-VWAP | −6,01 % | 28,98 % | 169 | 137 | 32 | Kein Retest 214 T |
| Long | Retest, nur impulsiver Durchbruch (1 % in 15 min) | **+2,70 %** | 6,40 % | 15 | 13 | 2 | Kein Retest 359 T |
| Long | TP + SL am Level, Leiter bis zum Level | −2,98 % | 15,87 % | 71 | 38 | 60 | Kein SL-Level 94 T, passt nicht 72 T, RR 160 T |
| Long | dieselbe + Retest | **+6,01 %** | 5,15 % | 9 | 7 | 7 | Kein Retest 358 T |
| Short | Einstieg sofort (statisch) | +12,05 % | 25,18 % | 451 | 372 | 79 | – |
| Short | Retest am Wochen-VWAP | −7,48 % | 29,82 % | 154 | 124 | 30 | Kein Retest 224 T |
| Short | Retest, nur impulsiver Durchbruch | −0,64 % | 6,11 % | 11 | 9 | 2 | Kein Retest 356 T |
| Short | TP + SL am Level, Leiter bis zum Level | −14,87 % | 17,61 % | 70 | 42 | 62 | Kein SL-Level 74 T, passt nicht 50 T, RR 183 T |
| Short | dieselbe + Retest | −9,74 % | 12,24 % | 16 | 8 | 14 | Kein Retest 354 T |

Bewertung: Der Retest am Wochen-VWAP filtert Long stark (169 statt 459 Zyklen) und dreht −52 % auf −6 %, der impulsive
Durchbruch noch stärker (15 Zyklen, +2,7 %, DD 6,4 %). Mit TP + SL am Level wird aus −3 % ein kleines Plus (+6 %, DD 5 %) –
mit 9 Zyklen im Jahr. Short: Im fallenden Jahr ist „sofort“ (+12 %) besser; der Retest nimmt dort Gewinnzyklen weg. Der
Retest wirkt also vor allem als scharfer Startfilter mit kleinem Risiko, mit sehr wenigen Zyklen – die positiven Werte
beruhen auf 9–15 Zyklen und sind entsprechend unsicher.


## 8. Ausbaustufe 2 — Live-Betrieb auf dem Server

### 8.1 Überblick

```
DcaBotsController ──► DcaBotCommandBus ──► DcaBotRunner[botId].Mailbox ◄── BotAccountSession[apiKeyId] (WS-Orders/Positionen, 30-s-Poll)
        │                                         │                    ◄── PriceFeed (Batch-Lastprice 2 s) / KlineFeed (1m)
        │                                         ▼
        │                         DcaEngine.Handle (identisch zu Stufe 1)
        │                                         │
        │                ┌────────────────────────┴───────────────────────────┐
        │                ▼ EINE DB-Transaktion (Outbox)                        ▼ danach
        │   DcaBotStateSnapshot · DcaBotOrder(Intended) · Journal      BotExchangeAdapter → IChildTradingClient (+Erweiterungen)
        │                                                              Ergebnis → OrderAccepted/Rejected → Mailbox
        ▼
DcaBotEngineService (IBackgroundService): 10-s-Abgleich aktive Bots ↔ Runner, Heartbeat
DcaBotReconciliationService (IBackgroundService): Engine-Zustand ↔ Börse, nur Flag RequiresManualSync
```

### 8.2 Datenmodell (`CryptoManager.Net.Database`, Hauskonventionen)

Konventionen: eine Klasse je Datei, `int Id`, Preise/Mengen `[Precision(28,8)]`, Prozent `(9,4)`, Hebel `(9,2)`, Enums als int, JSON in `*Json`-Spalten, UTC. Delete-Verhalten: Cascade von Bot → Zyklus/Order/Journal/Snapshot, Restrict zu User/ApiKey.

| Entity | Felder | Indizes |
|---|---|---|
| `DcaBot` | Id, UserId, UserApiKeyId, Name, Exchange, Symbol, BaseAsset, QuoteAsset, Direction, Status (Draft, Running, Paused, Stopping, Stopped, Error), StopReason?, RequiresManualSync, IsActive (bool, von Code gepflegt), IsPaper, ConfigJson, ConfigSchemaVersion, ConfigHash, CurrentConfigVersion, EngineVersion, CreatedAt, StartedAt?, StoppedAt?, LastError? | **gefilterter Unique-Index (UserApiKeyId, Symbol) WHERE IsActive = 1** (V09 in der DB) |
| `DcaBotConfigVersion` | Id, DcaBotId, Version, ConfigJson, ConfigHash, CreatedAt, AppliedFromCycleNo? | Unique (DcaBotId, Version) |
| `DcaBotCycle` | Id, DcaBotId, CycleNo, ConfigVersion, Status (Open, Closed), CloseReason?, AnchorPrice, AvgEntryPrice, MaxPositionQty, FilledAveragingOrders, TpPrice?, SlPrice?, RealizedPnl?, Fees, Funding, OpenedAt, ClosedAt? | Unique (DcaBotId, CycleNo) |
| `DcaBotOrder` | Id, DcaBotId, DcaBotCycleId, OrderRef, ClientOrderId, ExchangeOrderId?, Role, Index, Revision, Side, Kind, Price?, Qty, ReduceOnly, FilledQty, AvgFillPrice?, Fee?, Status (Intended, Placed, PartiallyFilled, Filled, Canceled, Rejected), RejectReason?, CreatedAt, UpdatedAt | Unique ClientOrderId |
| `DcaBotJournalEntry` | Id, UserId, DcaBotId, DcaBotCycleId?, Timestamp, Level, EventType, MessageJson (inkl. DecisionTrace) | (DcaBotId, Timestamp) |
| `DcaBotStateSnapshot` | DcaBotId (PK), StateJson, EngineVersion, EventSeq, UpdatedAt | – |

`User` erhält `NotifyBotCycleEmail` und `NotifyBotCycleTelegram` (Default `false`). Alerts verwenden die bestehenden `NotifyAlert*`-Flags. Migration `DcaBots`.

### 8.3 Runner, Mailbox, Outbox

- **`DcaBotRunner`** (je Bot):
  - Eine `Channel<BotEvent>` als Mailbox, ein einziger Konsument.
  - Alle Quellen (Account-Session, Preise, Kerzen, Timer, API-Aktionen über `DcaBotCommandBus`) schreiben nur in die Mailbox.
  - Damit gibt es **keinen** Ausführungspfad am Runner vorbei. Das ist eine bewusste Abgrenzung zur Lücke bei Signal-Trading, wo Panic, Close und Approve den Executor außerhalb des Gruppen-Workers aufrufen.
- **Schritt je Ereignis:**
  1. `DcaEngine.Handle`
  2. In **einer** Transaktion speichern: Snapshot (`EventSeq`+1), neue `DcaBotOrder` mit Status `Intended`, Zyklus-Updates, Journal
  3. Kommandos über den Adapter ausführen
  4. Ergebnisse als `OrderAccepted`/`OrderRejected` zurück in die Mailbox
- **Absturz zwischen 2 und 3:** Beim Neustart werden `Intended`-Orders per ClientOrderId an der Börse gesucht. Gefunden → `Placed`, sonst neu platzieren. ClientOrderIds sind deterministisch, deshalb gibt es nie eine Doppelorder.
- **Timer** (Basis-Limit-Timeout) werden als fällige Zeitpunkte im Zustand geführt. Der Runner prüft sie bei jedem Preis-Tick, `System.Threading.Timer` ist nicht nötig.
- **`BackgroundServiceManager`-Regel:** `ExecuteAsync` darf nie werfen. Jeder Runner fängt seine Fehler selbst, setzt den Bot auf `Error` und journaliert.

### 8.4 Exchange-Adapter & Erweiterungen von `IChildTradingClient`

`BotExchangeAdapter` (schmal, Fake-testbar) übersetzt Kommandos auf `IChildTradingClient`.

**Heute vorhanden:**
- Market (Bybit nativ mit `positionIdx`, reduceOnly, 5 % `slippageTolerance`)
- Limit, Cancel, offene Orders, Positionen, `SetPositionTpSlAsync`/`CancelPositionTpSlAsync`
- `SetLeverageAsync`, `GetPositionModeAsync` (nativ je Symbol), `GetAccountBalanceSummaryAsync`, `SymbolRules`, `VolumeCalculator` (Rundung)

**Nötige Erweiterungen** (jeweils in `SdkChildTradingClient`, Simulator, Bitunix und `FakeChildTradingClient`):

| Erweiterung | Grund |
|---|---|
| `PlaceLimitOrderAsync(..., bool reduceOnly = false, bool postOnly = false)` | Limit-TP muss reduce-only sein. Heute ist `reduceOnly` fest `false`. |
| `SymbolRules` + `MaxLeverage`, `MaintenanceMarginRate?` | V03/V04 serverseitig; Bybit nativ (Instrument-Info/Risk-Limit) |
| `GetMarginModeAsync(base, quote)` (nur lesen) | V12. Auf Bybit-UTA ist der Margin-Modus **kontoweit**, deshalb stellt der Bot ihn nicht um, sondern prüft nur. |
| `GetOrderByClientOrderIdAsync(base, quote, clientOrderId)` | Outbox-Wiederanlauf ohne Scan aller offenen Orders |

**SL am Level und Einstand (Y7):** Die Engine verschiebt den Stop Loss während des Zyklus (Level folgt, Einstand bei
RR 1:1, Nachziehen) und meldet jede Änderung als `SetPositionStop(StopLoss, …)`. Der Adapter muss den nativen
Positions-Stop an der Börse jedes Mal nachziehen (`SetPositionTpSlAsync`), sonst schützt im Live-Betrieb nur der alte Stop.

**One-Way-Handhabung:** `positionSide = null`, TP/SL mit `SharedPositionMode.OneWay`. Hinweis: EquityGuard/SignalGuard übergeben auch bei One-Way die `PositionSide`, was auf Bybit abgelehnt werden kann. Für Bots nicht übernehmen; das bestehende Verhalten separat prüfen.

**Fake:** `FakeExchangeState` erhält preisgetriebene Limit-Fills und Positions-/Durchschnittsführung (`AdvancePrice(symbol, price)`). Dafür lohnt es sich zu prüfen, ob `SimulatedVenue` aus der Bots-Bibliothek die Matching-Logik liefern kann. Dann gäbe es dieselbe Fill-Semantik in Backtest und Servertests.

### 8.5 Ereignisquellen

- **`BotAccountSession`** (je API-Key, geteilt von allen Bots dieses Accounts):
  - Nutzt `IMasterEventSourceFactory.Create(...)` / `IExchangeTrackerFactory.CreateUserFuturesDataTracker` wie `MasterTrackerService.StartSessionAsync`: WebSocket plus 30-s-Backup-Poll, eindeutige `userIdentifier`.
  - Order-Updates werden über die ClientOrderId (`DCA-{botId:x8}-…`) dem Bot zugeordnet, Positions-Updates über das Symbol.
  - `ConnectedChanged` löst einen Sofort-Abgleich aus.
  - Achtung: `MasterOrderClassifier` kennt nur `Filled`; Bots werten **auch `PartiallyFilled`** aus (eigene Klassifizierung, kumulative Mengen).
- **`PriceFeed`:** `GetLastPricesAsync` als Batch für alle laufenden Symbole je Börse, alle 2 s, ergibt `PriceObserved`. Ein WebSocket-Ticker ist eine spätere Optimierung. Trailing-Funktionen haben damit ≤ 2 s Latenz (dokumentiert); TP/MO/SL liegen ohnehin an der Börse.
- **`KlineFeed`:** 1m-Klines je Symbol einmal pro Minute, ergibt `CandleClosed`. Beim Start werden die letzten W Kerzen für das Pump/Dump-Gate vorgeladen.
- **Einstiegsbedingungen mit Indikatoren (I2, §9.5) - Sperre für Stufe 2:** Der Validator aus Bots gilt auch auf dem
  Server. Ohne die Host-Fähigkeit `DcaValidationContext.IndicatorsAvailable` sind Indikator-Bedingungen ein V01-Fehler.
  Ein solcher Bot lässt sich dann nicht anlegen oder starten, statt nie einen Zyklus zu beginnen. Der Server setzt die
  Fähigkeit erst, wenn sein Runner jeder `CandleClosed` einen `IndicatorMarketContextProvider` mitgibt. Das heißt:
  - beim Start die Aufwärm-Historie laden (`FeatureDefinition.HistoryStart` für `IndicatorGates.RequiredFeatures`);
  - danach über ein gleitendes Fenster rechnen, mit derselben Aufwärmlänge (§9.4 Parität);
  - `CryptoManager.Net.Bots.Indicators` referenzieren (kein Blazor).

  Bis dahin wird kein Server-Code geändert (vermerkt bei P9 und P11).
- **Nachkauf-Bedingung (I3, §9.6) - zusätzlich für Runner und Adapter:** Dieselbe Sperre (V01 ohne
  `IndicatorsAvailable`). Sobald der Server Indikatoren liefert, muss er außerdem:
  - **Storno und Neuplatzierung bei Kerzenschluss** tragen. Bei jedem Wechsel der Bedingung storniert die Engine bis zu
    K MOs bzw. platziert sie neu, und zwar für alle Bots gleichzeitig, denn alle rechnen beim selben 1m-Schluss.
  - die **Rate-Limits** der Börse je Konto und Symbol einhalten: Die Outbox drosselt und reiht ein, Stornos haben
    Vorrang vor neuen Orders. Batch-Cancel/-Place nutzen, wo die Börse es anbietet. Eine 429-Antwort ist kein
    `OrderRejected` (das würde das Level überspringen), sondern ein späterer neuer Versuch.
  - **`OrderCanceled` verlässlich melden**, auch für Orders, die beim Storno schon weg waren. Erst danach platziert
    die Engine dasselbe Level neu (nie zwei Orders je Level). Füllt eine Order nach dem Storno-Auftrag noch, kommt das
    als `OrderFilled`. Eine Teilfüllung lässt das Level übersprungen.
  - die **ClientOrderId je Revision** eindeutig halten (`…-M1r1`, `…-M1r2`). Viele Wechsel erzeugen viele Revisionen.
  - in „Markt nach Level“ **Markt-Orders beim Kerzenschluss** senden, mit Slippage-Schutz (Bybit nativ
    `slippageTolerance`, §8.4). Die Taker-Gebühr fällt an.
  - in der **Reconciliation** zurückgezogene MOs nicht als fehlende Orders melden (Level `Pending` mit `HeldBack`).
  - `CandleClosed` pünktlich liefern. Bis der Storno ankommt, kann eine MO noch füllen; das ist gewollt und zählt als
    Füllung.
- **Impuls-Trailing am TP (Y2, §9.7 G) - was Runner und Adapter brauchen:** Die Momentum-Variante braucht keine
  Indikatoren, also keine Sperre. Ein Server-Bot könnte sie sofort nutzen. Vorher muss der Live-Pfad Folgendes tragen:
  - **Preisstrom:** Ritt-Beginn am TP und Rücklauf prüft die Engine bei `PriceObserved`. Mit dem 2-s-Poll beginnt und
    endet ein Ritt bis zu 2 s zu spät. Für diesen Baustein lohnt sich der WebSocket-Ticker.
  - **Historie:** Das Momentum liest `RecentCloses`. Beim Start mindestens Fenster + 1 Minuten vorladen
    (`RequiredHistoryMinutes` enthält das schon).
  - **TP aus dem Buch und zurück:** In `Watching` storniert die Engine den Limit-TP. Endet der Impuls, platziert sie ihn
    mit neuer Revision neu (`…-T0r1`). `OrderCanceled` muss verlässlich kommen. Füllt der TP vor dem Storno, ist das ein
    normaler TP-Schluss.
  - **Boden als Positions-Stop:** `SetPositionStop(StopLoss, Boden)` ersetzt den nativen SL der Position, ein höherer SL
    bleibt. Löst er aus, meldet der Adapter `PositionChangedExternally(StopLoss)`. Die Engine wertet das im Ritt als
    `CloseReason.ImpulseTrailing` (Boden), nicht als Stop Loss. Der Boden wandert nicht mit. Eine gedrosselte
    Nachführung (höchstens einmal je Kerze, ab n Ticks) braucht es erst, wenn das später gewünscht wird.
  - **Ausstieg zum Markt:** Rücklauf, Abflachen und maximale Dauer schließen per `ClosePosition`, mit Slippage-Schutz
    (Bybit `slippageTolerance`, §8.4).
  - **Reconciliation und Neustart:** In `Watching` fehlt der Limit-TP absichtlich. In `Riding` ist der native SL der
    Boden (`Cycle.StopLossPrice`), nicht der reguläre SL. Beides darf nicht als Abweichung gemeldet oder „repariert“
    werden. Phase, Ritt und bestes Extrem stehen im Snapshot. Nach einem Neustart rechnet der Bot mit dem Extrem von
    vorher weiter. Lag der Kurs in der Pause unter der Rücklauf-Schwelle, schließt das erste `PriceObserved`.
- **Wiedereinstieg nach Rücksetzer (Y3, §9.7 H):** Die Prozent-Variante braucht keine Indikatoren. Der Live-Pfad muss:
  - **Preisstrom:** Rücksetzer, Extrem und Drehung prüft die Engine bei jedem `PriceObserved`. Mit dem 2-s-Poll kann
    ein kurzer Docht unter das Rücksetzer-Level unbemerkt bleiben; im Backtest zählen die Segmentenden der Kerze.
  - **Zeitlimit:** Es wird nur bei Ereignissen geprüft. Der Runner muss auch ohne Kursbewegung regelmäßig
    `PriceObserved` liefern (der Poll tut das).
  - **Snapshot und Neustart:** `DcaBotState.Reentry` (Verkaufspreis, seit, bereit, Extrem) und `ReentryTotals` stehen im
    Snapshot. Nach einem Neustart wartet der Bot weiter; Kurse aus der Pause sieht er nicht. Ein Rücksetzer in der
    Pause zählt erst, wenn der Kurs noch unter dem Level liegt.
  - **Reconciliation:** Während der Wartezeit gibt es weder Position noch Orders. Das ist kein Fehlerzustand und darf
    keine Warnung „Zyklus fehlt“ auslösen.
  - **Konfiguration:** Eine Änderung gilt beim Warten sofort (`PendingConfig` zählt), ausgeschaltet startet der Bot
    gleich normal.
- **Uhr:** Bybit-Requests nutzen den bestehenden AutoTimestamp-Fix gegen Clock-Drift. Bei neuen Börsen dasselbe prüfen.

### 8.6 Start, Neustart, Reconciliation

- **Start:**
  1. Serverseitige Validierung V01–V12 (gleicher `DcaConfigValidator` + Serverregeln).
  2. `EnsureMarketSetup`: One-Way prüfen bzw. setzen (nur ohne Position und Orders möglich), Hebel setzen, Margin-Modus prüfen.
  3. `BotStarted` mit dem aktuellen Preis.
- **Neustart des Servers:**
  1. Snapshot laden.
  2. Outbox-Abgleich (§8.3).
  3. Offene `DCA-`-Orders und Position der Börse holen, Fills seit dem Snapshot als Ereignisse einspeisen.
  4. Ist der Abgleich eindeutig, läuft der Bot weiter; sonst `RequiresManualSync` + Alert, und der Bot platziert nichts Neues.
- **`DcaBotReconciliationService`** (Default 60 s, Muster `PositionReconciliationService`):
  - Vergleicht Positionsmenge, Durchschnitt, offene Orders und das Vorhandensein des nativen SL.
  - **Nie** automatische Korrektur durch Orders.
  - Fehlender SL ist die Ausnahme: Er wird **einmal** nachgesetzt, weil das risikomindernd ist. Scheitert das → Alert.

### 8.7 Account-Exklusivität & Wechselwirkungen

| Stelle | Änderung |
|---|---|
| `IAccountResolver` | `FindBlockingBotNameAsync(userId, apiKeyId)`; bestehende `FindBlockingCopyGroupNameAsync`/`FindBlockingSignalGroupNameForChildAsync` im Bot-Start nutzen |
| `CopyController`, `SignalController` (Gruppe/Link anlegen) | Account mit aktivem Bot → 409 mit Bot-Namen |
| `ApiKeysController` (Löschen) | Key mit Bot (aktiv oder Verlauf) → 409 |
| `MasterOrderClassifier.IsOwnedByEngine` | `DCA-` ergänzen (bei der Gelegenheit auch das fehlende `SIG-`); Tests in `MasterOrderClassifierTests` erweitern |
| `FuturesController` (close/set-tpsl/trailing-tp) | Bot-Symbol auf dem Account → 409 „Position gehört Bot X", außer mit `force=true`; dann `RequiresManualSync` am Bot |
| `FuturesTrailingTpService` | Bot-Symbole auslassen |
| `BotOrderIds` (neu) | `Build`/`TryParse`/`IsOwnedBy`, ≤ 36 Zeichen, Tests |

### 8.8 API (`DcaBotsController`, Route `/DcaBots`, JWT, UserId-gescoped)

```
GET    /DcaBots?scope=active|history            Liste inkl. Kennzahlen (Aktueller Wert, Gesamt-GuV, Bot-Profit, Tägl. Mittel, Risiko)
GET    /DcaBots/summary                         Summenzeile
POST   /DcaBots/validate                        { apiKeyId, config } → Validierungsergebnis inkl. V09–V12 (nichts wird angelegt)
POST   /DcaBots                                 { apiKeyId, name, config, isPaper } → Draft
GET    /DcaBots/{id}                            Detail + Konfig-Historie
GET    /DcaBots/{id}/live                       Leiter (gefüllt/offen), Ø, TP, SL, Liquidation (Börse), letzte Preise → Chart-Overlay
PUT    /DcaBots/{id}/config                     neue Version; Feldklassen-Regeln (E6)
POST   /DcaBots/{id}/start | /pause | /resume
POST   /DcaBots/{id}/stop                       { mode: ClosePosition | KeepPosition }
POST   /DcaBots/{id}/restart                    neuer Draft-Bot mit Kopie der letzten Konfiguration
DELETE /DcaBots/{id}                            nur Draft/Stopped
GET    /DcaBots/{id}/cycles | /orders?cycleNo= | /journal   (paged)
POST   /DcaBots/kill-switch                     { apiKeyId?, mode }
```

- **Antworten:** `ApiResult`/`ApiResultPaged`, Enums als Strings. Neue `ApiErrors` ab −10074.
- **DTO-Spiegel:** Sie liegen in `CryptoManager.Net.Trading` (`ServerBotRuntimeClient`), weil CoinMonsterMaui dort bereits seine Server-Modelle führt.
- **Push:** CoinMonsterMaui hat heute keinen WebSocket-Client. Deshalb Polling (Liste 10 s, Detail/Live 3 s, nur wenn sichtbar). Später ist `WebsocketManager.PublishUserUpdate(userId, "DcaBots", dto)` möglich (heute privat `SendAuthUpdate`). Entscheidung nach der SignalR-Evaluation.

### 8.9 Notbremsen, Benachrichtigungen, Überwachung

- **Notbremsen je Bot:** max. Orders/Stunde (60), max. Zyklen/Tag (100). Bei Überschreitung → Pause + Alert. Dazu ein Kill-Switch je Account und global.
- **Journal:** `IDcaBotJournal` + Telegram-Decorator (Muster `SignalJournalTelegramDecorator`, ab Warning).
- **Zyklus-Close-Nachricht:** eigener kleiner Helper im Muster `EquityGuardService.NotifyAsync`. Fire-and-forget, try/catch je Kanal. Eine Benachrichtigung darf den Bot nie beeinflussen.
- **Heartbeat:** `ServiceHeartbeatNames.DcaBotEngine` und `DcaBotReconciliation` mit Staleness-Schwellen in `ReliabilityMonitoringOptions`.

### 8.10 Paper-Modus

Der Runner verwendet statt `BotExchangeAdapter` einen `PaperVenueAdapter`. Dieser kapselt `SimulatedVenue` aus der Bots-Bibliothek und wird mit Live-Preisen aus `PriceFeed`/`KlineFeed` gespeist. Tabellen, API und UI sind identisch, nur das Kennzeichen `IsPaper` unterscheidet. Damit gibt es einen Forward-Test ohne Börsenrisiko. Der Copytrading-Simulator ist dafür ungeeignet, weil dort Limit-Orders nie füllen.

### 8.11 CoinMonsterMaui.Net (Stufe 2)

- **Bot-Liste:** Tabs „Laufende Bots"/„Verlauf" nach Bitsgap-Vorbild (`images/bitsgap-01-…`), Summenzeile, Aktionen.
- **„Fortfahren"** im Panel öffnet die Zusammenfassung: API-Key-Auswahl (`GET Futures/apikeys`, Live/Demo-Kennzeichen), `POST /DcaBots/validate`, Echtgeld-Bestätigung bei Live, dann Anlegen + Start.
- **Live-Overlay:** `DcaOverlaySource` im Modus „Live" aus `GET /DcaBots/{id}/live`, mit denselben Overlay-Records wie in Stufe 1.
- **Verfügbarkeit:** Nur im ServerAccount-Modus. Im Standalone-Modus sind die Tabs mit einem Hinweis deaktiviert.

## 9. Vorkehrungen für Ausbaustufe 3

### 9.1 Was schon in Stufe 1/2 entsteht und in Stufe 3 trägt

| Vorkehrung | Wo | Nutzen in Stufe 3 |
|---|---|---|
| Reine, deterministische Engine + allokationsarmer Simulator, unveränderliche `CandleSeries` | Bots | Tausende Backtests parallel (`Parallel.ForEach` auf einer Serie), auf dem Desktop oder in einem Server-/CLI-Worker |
| `ParameterDescriptor`-Katalog (Min/Max/Step/optimierbar) | Bots | Suchraum ohne zweite Definition |
| `BacktestRun` mit Config-Hash, Daten-Fingerprint, Engine-Version, Annahmen, vollständigen Kennzahlen | Bots + `bots.db` | Deduplizieren, Cachen, Vergleichen, Walk-Forward-Auswertung |
| `IBacktestScorer` (Stufe 1: `DefaultBacktestScorer` für die Sortierung) | Bots | Mehrziel-Bewertung austauschbar |
| `IEntryGate` + `entryGates` im Schema + `MarketContext` in `CandleClosed` + `IMarketContextProvider` (Stufe 1: `NullMarketContextProvider`) | Bots | Marktphasen-, Volumen- und KI-Gates docken ohne Engine-Umbau an |
| Feldklassen + `PendingConfig` (Wechsel an der Zyklusgrenze) | Engine | Regime-Policy kann zwischen Konfigurationsvarianten umschalten |
| Konfigurationshistorie (`DcaBotConfigVersion`), Zyklus-Historie, Journal mit `DecisionTrace` | Server-DB | Trainings-/Analysedaten; Live-vs-Backtest-Treue (DCA-12) als Qualitätsmaß für den Optimierer |
| Presets als Daten (JSON) | Bots | Optimierte Presets je Symbol/Phase ersetzen die statischen Werte |
| Schema-versionierte SQLite-Stores | MAUI | Neue Tabellen (Feature-Zeitreihen, Optimierungsjobs) per Migration statt Neuaufbau |

### 9.2 Zielbild Stufe 3 (Skizze, nicht umsetzen)

```
OptimizationJob(ParameterSpace, Datenfenster[], IOptimizationStrategy, IBacktestScorer, Budget)
   └► Strategy schlägt Kandidaten vor (Grid → Random → evolutionär/Bayes)
   └► BacktestBatchRunner: parallel, Cache über (ConfigHash, DataFingerprint, EngineVersion, Settings)
   └► Robustheit: Walk-Forward (IS/OOS), mehrere Startzeitpunkte, Mindestzyklen, Stabilitäts-Strafterm
   └► Ergebnis: Rangliste + Pareto-Front (Gewinn vs. Drawdown/Liquidationsabstand) → „als Konfiguration übernehmen"

IMarketContextProvider
   ├─ Features (nur zum Kerzenschluss bekannt, kein Look-ahead):
   │    VWAP-Lage (Tag/Woche/Monat/ATH), EMA50-Richtung, Volatilitäts-Regime (ATR-Perzentil), Struktur/BOS,
   │    Geldfluss/CVD, Wellenanker-Punkte/Extrem, Liquidation Levels (Abstand), Funding/Open Interest
   ├─ Phase: Accumulation | Markup | Distribution | Markdown | Range | Unknown (+ Konfidenz)
   └─ Speicherung als Feature-Zeitreihen → Backtests spielen exakt dieselben Werte nach

IMarketRegimeAdvisor (KI, anbieterneutral)
   Eingabe: Feature-Snapshot, jüngste Bot-/Backtest-Statistik, Strategie-Regeln (Text)
   Ausgabe (JSON-Schema): Phase, Konfidenz, Begründung, Empfehlung: Continue | PauseNewCycles | SwitchProfile(name) | LowerRisk
   → gespeichert mit Modell-Id, Prompt-Version, Input-Hash (Zeitreihe, nachspielbar)
   → RegimePolicy (Bots, deterministisch): risikomindernd ⇒ automatisch; sonst Freigabe (App/Telegram-Muster); max. Wechsel/Tag;
     KI nicht erreichbar ⇒ keine Änderung
   Rhythmus: höchstens alle 15–60 min je Symbol, nie im Order-Hot-Path
```

Konkretisiert (25.10.2026, nur Planung): [PLAN_Bot-Optimierer.md](PLAN_Bot-Optimierer.md),
[RECHERCHE_TradingView-Indikatordaten.md](RECHERCHE_TradingView-Indikatordaten.md),
[RECHERCHE_Historische-Kursdaten.md](RECHERCHE_Historische-Kursdaten.md).

**Nachtrag O2 (26.10.2026):** Der Kern ist umgesetzt, rein in `CryptoManager.Net.Bots/Optimization`
(PLAN_Bot-Optimierer.md §3–§5 und §8). Abweichungen von der Skizze oben:
- `OptimizationRunner` übernimmt die Rolle des `BacktestBatchRunner`.
- Der Cache-Schlüssel ist der vollständige `BacktestRunKey`, also auch mit den effektiven Regeln.
- Ein Job rechnet auf genau einem Datenfenster. Mehrere Fenster (Walk-Forward, versetzte Starts) kommen mit O4.

**Nachtrag O3 (27.10.2026):** Die App-Seite ist umgesetzt (§7.4 „Nachtrag O3“): `OptimizationService`, `bots.db` Schema 2,
Dialog, Reiter und Export. Abweichungen von der Skizze:
- Vollständige Läufe entstehen nicht automatisch für die Besten. Sie werden erst gerechnet, wenn ein Kandidat gespeichert
  oder verglichen wird.
- Die Pareto-Front ist gespeichert (`IsPareto`), aber noch nicht gezeichnet. Das Streudiagramm kommt mit O4.

### 9.3 Voraussetzungen, die vor Stufe 3 erledigt sein müssen

1. **Spezifikation der Volumen-Strategie:** Welche Signale definieren Phasen, Einstiegs-Freigaben und Sperren? Im Repo gibt es dazu nur das Wellenanker-Handbuch und die TradingView-Anbindung (Wellenanker, Anker Indikator, Liquidation Levels).
2. **TradingView-Historie backtest-tauglich machen.** Bekannte Lücken in `AppTradingViewIndicatorProvider`:
   - Cache-Key `"last"` statt der gespeicherten Version.
   - Bar-Schätzung ab `toUtc` statt ab jetzt.
   - Das jüngere Ende wird nicht aufgefüllt.
   - Server: keine Datumsbereichs-Abfrage, `InputOverrides` nicht exponiert, TV-Kerzen nicht gemappt.
   - Dazu eine Repaint-Prüfung: historische Werte gegen später erneut geladene vergleichen.
3. **Look-ahead-Quellen ausschließen** oder um die Bestätigungsverzögerung verschieben. Beispiele: `SwingAnchoredVwap` (Pivot erst nachträglich bestätigt), Divergenzlinien.
4. ~~**`CryptoManager.Net.Indicators` von `CryptoManager.Net.Charts` entkoppeln**~~ – **erledigt 27.10.2026 (I1):**
   `ChartCandle` liegt in `CryptoManager.Net.Charts.Abstractions` (Type-Forward in Charts), `Indicators` verweist nur noch
   darauf. Server, CLI und Bot rechnen Features ohne Razor-Bibliothek (§9.4).
5. **Spot-Symbol vs. Perpetual:** TradingView-Daten basieren heute auf Spot (`BINANCE:BTCUSDT`) mit Binance-Fallback. Für Futures-Features `.P`-Symbole bzw. die Börse des Bots verwenden.

**Bewusst nicht in Stufe 1/2:**
- keine Optimierer-UI
- kein Feature-Store
- kein KI-Client
- keine Indikator-Startbedingung

Es entstehen nur die oben genannten Schnittstellen.

### 9.4 Indikator-Features für den Bot (I1, 27.10.2026)

Der Bot rechnet Indikatoren selbst, mit derselben Mathematik wie der Chart (`CryptoManager.Net.Indicators`, keine
zweite Implementierung in Bots). Die Brücke ist `CryptoManager.Net.Bots.Indicators`.

| Thema | Regel |
|---|---|
| Feature | `FeatureDefinition`: Indikator, Parameter, Intervall, Ausgabe, stabiler Name als Schlüssel in `MarketContext.Features` und später in der Konfiguration: `close@1d`, `ema(50)@4h`, `dema(20)@15m`, `rsi(14)@1h`, `macd(12,26,9).line/signal/hist@…`, `vwap(day/week/month)@…`, `wavetrend(10,21).wt1/wt2@…` (WaveTrend = offene Formel von LazyBear, nicht „Wellenanker“). |
| Intervalle | 5m, 15m, 1h, 4h und 1d werden aus 1m gebildet (`TimeframeAggregator`). Kerzen beginnen bei Vielfachen ihres Intervalls seit 1970 UTC (Tage um 00:00 UTC, 4h um 00/04/08/… UTC). Fehlende Minuten fehlen in der Kerze, eine Kerze ohne Minute gibt es nicht. |
| Kein Blick in die Zukunft | Ein Wert gilt erst ab dem **Schluss** seiner Kerze (Öffnungszeit + Intervall). Ein 1h-Wert ändert sich nur zu vollen Stunden, zur Stunde hh:00 gilt der Wert der Stunde [hh−1, hh). Getestet: Der Wert zur Zeit T ändert sich nicht, wenn Kerzen nach T fehlen oder hinzukommen. |
| Parität Backtest ↔ Live (E1) | Der Live-Bot rechnet später über ein Fenster der jüngsten Kerzen, der Backtest über die ganze Serie. EMA- und Wilder-Werte hängen vom Startpunkt ab, sein Einfluss klingt geometrisch ab. Feste **Aufwärmlänge** je Definition (Kerzen des Intervalls): EMA 12·p, DEMA 15·p, RSI 20·p, MACD 12·(slow + signal), WaveTrend 12·(2·n1 + n2) + 4, Schlusskurs 1. Eine VWAP setzt zurück und ist exakt, sobald die Daten ihren Tag, ihre Woche bzw. ihren Monat abdecken. Geladen wird je eine Intervall-Kerze mehr (eine angeschnittene erste Kerze). Getestet für 15 Definitionen, auch mit angeschnittener erster Kerze: Wert aus dem Fenster = Wert aus der langen Serie, relative Abweichung < 1e-6 (Maßstab: Kurs bzw. 100 bei RSI und WaveTrend). |
| Nicht verfügbar | Vor Ende der Aufwärmphase fehlt das Feature in `Features`. Ein Gate (ab I2) muss „nicht verfügbar“ behandeln. |
| Backtest | `BacktestService.LoadRunDataAsync(…, features)` lädt ab `FeatureDefinition.HistoryStart` (längste Aufwärmzeit vor dem Start, auf den UTC-Tag abgerundet) aus dem Binance-Archiv. Der `IndicatorMarketContextProvider` rechnet einmal über alles, simuliert wird ab dem Start (`CandleSeries.Slice`). Reicht die Historie nicht (z. B. Listing), entsteht ein Hinweis „erst ab … verfügbar“ bzw. „im ganzen Zeitraum nicht verfügbar“. |
| Lauf-Schlüssel | `IMarketContextProvider.Identity` (Rechenversion `IndicatorFeatures.Version`, Feature-Namen, Fingerprint der ganzen Serie inklusive Historie) geht als `BacktestRunInfo.MarketContextIdentity` in den `BacktestRunKey`, **nur wenn gesetzt**. Läufe ohne Features behalten ihren Schlüssel (getestet gegen die alte Formel). |
| Rechenversion | Jede Änderung, die einen Wert ändern kann (Formel, Aufwärmlänge, Aggregation), erhöht `IndicatorFeatures.Version`. |
| Bewusst offen | Einstiegsbedingungen seit I2 (§9.5); bedingte Nachkäufe kommen mit I3, Optimierer-Parameter mit I4. Datenlücken: EMA/RSI laufen über eine Lücke hinweg weiter (wie im Chart), der letzte Wert vor der Lücke gilt in ihr. |
| Ort (seit I2) | `FeatureDefinition` (Name, Parameter, Aufwärmlänge, Versatz `[k]`) und `IndicatorCatalog` liegen in **Bots** (`Bots/Features`, rein), damit Validator und Gates sie prüfen können. Die Rechnung (`TimeframeAggregator`, `IndicatorFeatures`, Provider) bleibt in `Bots.Indicators`. |

### 9.5 Einstiegsbedingungen mit Indikatoren (I2, 27.10.2026)

Bis zu fünf Bedingungen je Konfiguration in `DcaBotConfig.EntryGates`. Alle müssen bei Kerzenschluss erfüllt sein (UND,
wie Pump/Dump-Schutz und Preisbereich), sonst startet kein neuer Zyklus. Ein laufender Zyklus ist nicht betroffen.

| Art (`kind`) | Einstellungen | Bedeutung |
|---|---|---|
| `IndicatorThreshold` | `feature`, `operator` (`lessThan`/`lessOrEqual`/`greaterThan`/`greaterOrEqual`), `value` | z. B. `rsi(14)@1h < 35` |
| `PriceVsIndicator` | `feature` (nur Schlusskurs, EMA, DEMA, VWAP), `position` (`above`/`below`) | letzter 1m-Schlusskurs unter/über dem Indikator, z. B. „Kurs unter ema(200)@4h“ |
| `IndicatorCross` | `feature`, `direction` (`above`/`below`), `other` (zweiter Indikator, gleiches Intervall, gleiche Größenordnung) **oder** `value`, `validCandles` 1–50 | Kreuzung zwischen zwei Kerzen des Intervalls innerhalb der letzten N, und der Indikator steht noch auf der neuen Seite. „über“ heißt von ≤ nach >. |

| Thema | Regel |
|---|---|
| Typen (Bots, rein) | `IndicatorGateSpec` + `IndicatorThresholdSpec`/`PriceVsIndicatorSpec`/`IndicatorCrossSpec` (Parsen, Prüfen, kanonisches `EntryGateDefinition`), Gates in `Gates/IndicatorGates.cs`. `GateFactory` baut sie, eine unbekannte Art oder ungültige Einstellungen ergeben eine `NotSupportedException` und den Bot-Fehler. |
| Kreuzungen ohne Zustand | Ein Gate bleibt rein und sieht nur den `MarketContext`. Für eine Kreuzung fordert es versetzte Werte an (`macd(12,26,9).line@1h[1]` = eine 1h-Kerze früher, bis `[N]`). Der Provider liefert sie als dieselbe Reihe, verschoben (`IndicatorGates.RequiredFeatures`). |
| Gründe | Stabil, ohne Werte: „rsi(14)@1h < 35: erfüllt / nicht erfüllt / Indikator nicht verfügbar“. Das Journal schreibt wie bisher nur, wenn sich die Menge der sperrenden Gates ändert. Mehrere werden mit „ \| “ verbunden, weil Feature-Namen Kommas enthalten. |
| Nicht verfügbar | Fehlt ein Feature (Aufwärmphase, kein Provider), sperrt die Bedingung. Ohne Daten gibt es keinen Start. |
| Validator (V01) | Katalog `IndicatorCatalog` (Bots/Features) mit Perioden-Bereichen (RSI 2–100, EMA/DEMA 2–500, MACD 2–50/3–100/2–50, WaveTrend 2–50/2–100) und Schwellen-Bereichen (RSI 0–100, WaveTrend ±200). Kein Versatz in der Konfiguration, höchstens 5 Bedingungen. Eine unbekannte Art ist weiter ein V01-Fehler. |
| Host-Fähigkeit | `DcaValidationContext.IndicatorsAvailable`: ohne sie sind Indikator-Bedingungen ein V01-Fehler. Die App setzt sie (`BacktestService.ValidationContext`), der Server nicht vor P11 (§8.5). Der Optimierer setzt sie, wenn sein Job die Merkmale mitbringt (I4, PLAN_Bot-Optimierer.md §3); er variiert dann die Zahlen der Bedingungen. |
| Kanonische Form | `DcaConfigSchema.Deserialize` normalisiert bekannte Bedingungen (Reihenfolge der Schlüssel, Zahlenformat). Zwei Schreibweisen ergeben denselben Config-Hash, Konfigurationen ohne Bedingungen behalten ihren Hash. Export und Import enthalten die Bedingungen. |
| Engine | `DcaEngine.EngineVersion` 1.1.0. Alle Lauf-Schlüssel ändern sich, gespeicherte Läufe werden für gleiche Eingaben neu gerechnet, nicht „aus Speicher“ gezeigt. |
| Backtest | `BacktestService` leitet die Features aus der Konfiguration ab (`IndicatorGates.RequiredFeatures`), lädt die Aufwärm-Historie und übergibt den Provider (§9.4). `BacktestMetrics.GateBlocks` zählt je Gate „Start gesperrt durch …“ (Episoden, Dauer; aus GateBlocked/GateOpened des Journals), auch für Pump/Dump und Preisbereich. Ohne Sperre bleibt das Feld null, und alte Kennzahlen-JSON bleiben gleich. |
| Panel | Bereich „Einstiegsbedingungen“ zwischen Bot-Einstellungen und TP/SL: Karten mit Art, Indikator (Katalog), Perioden, Intervall, Vergleich/Wert bzw. zweitem Indikator, Gültigkeit. Fehler des Validators stehen an der Karte. Bewusst offen: der aktuelle Zustand jeder Bedingung (offen/gesperrt) in der Vorschau. Dafür bräuchte die Vorschau Live-Features. |

### 9.6 Nachkauf-Bedingung (I3, 27.10.2026)

Optional `averaging.condition` = `{ mode, gate }`. `gate` ist eine Bedingung wie in §9.5 (dieselben drei Arten,
dieselbe Prüfung). Die MOs werden nur nachgekauft, solange sie bei Kerzenschluss erfüllt ist. Ohne Bedingung bleibt
alles wie vorher.

| Modus (`mode`) | Im Panel | Verhalten |
|---|---|---|
| `PlaceWhileTrue` (Vorgabe) | „Im Buch, solange erfüllt“ | Die Limit-MOs liegen nur bei erfüllter Bedingung im Buch. Ist sie nicht erfüllt, werden die ungefüllten MOs storniert. Ist sie wieder erfüllt, werden sie neu platziert (nächste Revision, „Limit aktiver Orders“ wie bisher). Liegt der Kurs dann schon hinter einem Level, ist dessen Limit marktfähig: Es füllt sofort zum aktuellen, besseren Kurs (Taker). |
| `MarketAfterLevel` | „Markt nach Level“ | Keine MOs im Buch. Schließt eine Kerze auf oder hinter Levels (Long: Schluss ≤ Level, Short gespiegelt), werden diese in Leiter-Reihenfolge zum Markt gekauft, wenn die Bedingung erfüllt ist. Sonst bleiben sie zurückgehalten, bis eine spätere Kerze erfüllt **und** noch hinter dem Level schließt. Ein Docht allein zählt nicht. |

| Thema | Regel |
|---|---|
| Zeitpunkt | Bei jedem `CandleClosed` nach den Gates und beim Füllen der Basis (Regel 3) mit dem `MarketContext` der letzten geschlossenen Kerze. Fehlt ein Feature (Aufwärmphase, Start vor dem ersten Kerzenschluss), gilt „nicht erfüllt“: Es wird zurückgehalten. |
| Nie zwei Orders je Level | Eine zurückgezogene MO belegt ihr Level, bis `OrderCanceled` kommt. Erst danach wird neu platziert, ggf. aus `OrderCanceled` heraus. Ist sie bis dahin teilweise gefüllt, wird das Level übersprungen („nach dem Zurückziehen teilweise gefüllt“). |
| Journal | `AveragingOrderHeldBack` „MO 1, 2, 3 zurückgehalten (rsi(14)@1h < 35 nicht erfüllt).“ bzw. „MO 1 zurückgehalten (Level erreicht, … nicht erfüllt).“. `AveragingOrderReleased` „Nachkauf-Bedingung erfüllt (…) – MOs werden wieder platziert.“ bzw. „MO 1, 2 zum Markt nachgekauft (Level erreicht, … erfüllt).“. Stabile Texte ohne Werte, einmal je Wechsel bzw. je Level, nicht je Kerze. |
| Worst Case | Planer, Vorschau-Kennzahlen, Validator, SL-Referenz A_max und Liquidation rechnen unverändert mit „alle MOs gefüllt“. Bedingte MOs füllen auf oder hinter ihrem Level. Beim Markt-Nachkauf liegt der Schluss auf oder hinter dem Level, die Füllung höchstens um die Slippage schlechter. |
| Zähler | Je Zyklus `CycleSummary.AveragingHeldBack` (Levels, die mindestens einmal zurückgehalten wurden) und `AveragingMissed` (davon Levels, die der Kurs erreichte, während zurückgehalten wurde, und die im Zyklus nicht mehr füllten). „Erreicht“ heißt im ersten Modus: das Kerzentief (Long) berührt ein platzierbares Level, während die Orders zurückgezogen sind. Im zweiten Modus: der Schluss liegt dahinter. `BacktestMetrics.HeldBackAveragingOrders`/`MissedAveragingLevels` summieren, inklusive eines am Ende offenen Zyklus. Ohne Bedingung bleiben sie null, die Kennzahlen-JSON alter Läufe bleiben gleich. |
| Konfiguration | Feldklasse Leiter (Regel 10: gilt ab dem nächsten Zyklus). `[JsonIgnore(WhenWritingNull)]`: Konfigurationen ohne Bedingung behalten ihren Config-Hash (Test mit den Hashes vor I3). Die Bedingung wird kanonisch normalisiert wie §9.5. „Schnelle Einrichtung“ ersetzt die Leiter, lässt die Bedingung aber stehen. |
| Engine | `DcaEngine.EngineVersion` 1.2.0. Neue Zustandsfelder `LadderLevel.HeldBack`/`ReachedWhileHeldBack` und `DcaCycleState.AveragingWithheld` (ohne Bedingung nie gesetzt, also nicht im Snapshot). |
| Host | Features über `IndicatorGates.RequiredFeatures` (enthält die Bedingung). V01 ohne `IndicatorsAvailable` („… würde der Bot nie nachkaufen“), ebenso wenn keine MOs konfiguriert sind (Fix „Nachkauf-Bedingung entfernen“). Seit I4 variiert der Optimierer auch ihre Zahlen (an/aus, Intervall, Periode, Wert; ohne MOs entfällt sie). Server: §8.5. |
| Panel | Karte „Nachkauf-Bedingung“ in Bot-Einstellungen unter „Mittelwertbildende Orders“: Schalter, Modus, Bedingung. Die Felder der Bedingung teilen sich Einstiegs- und Nachkauf-Bedingung (`IndicatorConditionFields`). In der Vorschau sind bedingte MOs gepunktet („MO 1 · 0.0019 · bedingt“ bzw. „· bedingt, Markt“), ohne Bedingung gestrichelt. Ergebnis: Abschnitt „Nachkauf-Bedingung“ (zurückgehaltene MOs, verpasste Levels). Vergleich: Zeilen „Nachkauf-Bedingung“ und „MOs zurückgehalten / verpasst“. |

### 9.7 Konzept: Impuls-Trailing am Take Profit (umgesetzt in Y2) und Wiedereinstieg nach Rücksetzer (umgesetzt in Y3) (28.10.2026)

A, B, D und E für das Impuls-Trailing sind mit Y2 umgesetzt, C mit Y3. Was davon abweicht und wie die Felder heißen,
steht in G (Impuls-Trailing) und H (Wiedereinstieg).

**Idee (Anfrage 28.10.2026):** Steigt der Kurs impulsiv, soll der Bot beim Erreichen des TP nicht sofort verkaufen. Er
wechselt auf einen Trailing-TP und realisiert erst, wenn der Impuls abflacht. Umgekehrt soll er nach einer
Gewinnmitnahme nicht sofort den nächsten Zyklus starten. Er wartet auf einen Rücksetzer und kauft erst, wenn der Kurs
danach dreht. Beides ist optional. Ohne die neuen Felder verhält sich der Bot wie heute.

**Abgrenzung zum vorhandenen Trailing-TP (§5.3):** `takeProfit.mode = Trailing` trailt in **jedem** Zyklus ab dem
Auslöser und schließt immer per Markt (Taker). Das neue Verhalten bleibt beim **regulären Limit-TP** (Maker, kein
Slippage) und trailt nur, wenn beim Erreichen des TP ein Impuls läuft. Mit `act = tp` lässt sich das alte Verhalten
annähern, aber dann ohne Impuls-Unterscheidung, ohne Gewinn-Boden und ohne Ausstieg bei abflachendem Impuls.

#### A. Impuls erkennen

Rein und deterministisch bei jedem 1m-Kerzenschluss, wie die Gates (§5.7):

| Variante | Regel | Bemerkung |
|---|---|---|
| Momentum (Vorgabe) | Impuls, wenn `dir · (Close_t / Close_{t−W} − 1) · 100 ≥ X` (Anstieg ≥ X % in W Minuten, Short gespiegelt) | Nutzt das vorhandene `DcaBotState.RecentCloses` (wie der Pump/Dump-Schutz). Braucht keine Indikatoren, läuft daher sofort auch auf dem Server. |
| Indikator-Bedingung | Eine `IndicatorGateSpec` wie in §9.5, z. B. `rsi(14)@15m > 70` oder `macd(12,26,9).hist@15m > 0` | Gleiche Typen, Prüfung, Features und Optimierer-Slots (I4) wie Einstiegs- und Nachkauf-Bedingung. |

„Impuls flacht ab“ ist dieselbe Messung mit **Hysterese**: Der Impuls endet erst, wenn das Momentum unter `Y < X` fällt
bzw. die Bedingung nicht mehr erfüllt ist. Sonst würde ein Kurs genau an der Schwelle hin und her schalten.

#### B. Am Take Profit: Limit oder Trailing

Zustand des TP im Zyklus (`DcaCycleState.TakeProfitPhase`):

```
Resting ──Impuls und Kurs in der Annäherungszone──► Watching ──Kurs ≥ TP──► Riding ──Ausstieg──► Closing
   ▲                                                   │                      (Trailing ab TP)
   └─────────────Impuls vorbei, TP noch nicht erreicht◄┘
```

| Phase | Verhalten |
|---|---|
| `Resting` | Wie heute: Limit-TP im Buch (Regel 5). |
| `Watching` | Läuft ein Impuls und liegt der Kurs in der Annäherungszone (näher als `z` % am TP, Vorgabe die Hälfte des TP-Abstands), wird der Limit-TP storniert. Das ist nötig, weil ein Limit beim Berühren sofort füllen würde. Der TP bleibt nur virtuell bestehen. Endet der Impuls, bevor der TP erreicht ist, wird der Limit-TP neu platziert (nächste Revision). |
| `Riding` | Der Kurs erreicht den TP. Ab dann läuft die Mechanik des vorhandenen Trailing-TP (`TrailingTakeProfitArmed`/`Extreme`, §5.3) mit Extrem `E` und Abstand `dev`. Zusätzlich gilt: **Boden** = TP-Preis minus Puffer (Long; Puffer einstellbar, Vorgabe 0,3 %, 0 % = genau am TP; entschieden 28.10.2026). Der native Positions-Stop (bisher SL) wird auf den Boden gezogen (`SetPositionStop(StopLoss, Boden)`, „SL auf Boden am TP nachgezogen“). So ist der Mindestgewinn auch dann geschützt, wenn Preisstrom oder Bot ausfallen. Die ungefüllten MOs werden storniert, denn über dem TP gibt es keinen Nachkauf mehr. |
| Ausstieg | Was zuerst eintritt: (1) Kurs ≤ `E · (1 − dev/100)`, (2) **Impuls abgeflacht** bei Kerzenschluss (Hysterese, siehe A), (3) Boden-Stop an der Börse, (4) maximale Ritt-Dauer `maxRideMinutes`. (1), (2) und (4) schließen per Markt (`ClosePosition`), (3) erledigt die Börse. `CloseReason.ImpulseTrailing` mit Unterscheidung des Auslösers im Journal. |

Optional kann der nachgezogene Stop mitwandern (`max(Boden, E · (1 − dev/100))`). Live dürfen Stop-Änderungen dann nur
gedrosselt erfolgen: erst ab `n` Ticks Bewegung, höchstens einmal je Kerze (API-Limits).

#### C. Wiedereinstieg nach Rücksetzer

Nur nach einem Schluss mit Gewinn (TP, Trailing, Impuls-Trailing). Nach SL, Liquidation oder Stop gilt wie bisher
`afterHit`. Neuer Unterzustand von `WaitingForStart`: `ReentryWatch { ExitPrice, Armed, Extreme, Since }`.

```
Long:  Rücksetzer:  Preis ≤ ExitPrice · (1 − P/100)          → Armed, Extrem = Tief seitdem
       Drehung:     Armed und Preis ≥ Tief · (1 + R/100)     → Zyklusstart (Regel 1, Gates gelten zusätzlich)
       Zeitlimit:   nach maxWaitMinutes ohne Start → weiter warten (Vorgabe, entschieden 28.10.) oder normal starten (einstellbar)
Short gespiegelt.
```

Die Drehung kann statt `R` auch eine Bedingung nach §9.5 sein (z. B. `IndicatorCross rsi(14)@15m über 40`).
Einstiegsbedingungen (I2), Pump/Dump-Schutz und Preisbereich gelten weiterhin zusätzlich. Die Basisorder geht beim
Auslösen zum Markt oder als Limit zum Auslösepreis, wie `baseOrder.orderType`.

#### D. Konfiguration, Engine, Validator

| Thema | Vorschlag |
|---|---|
| Konfiguration | **Seit Y1 im Block `dynamics`** (§4.2): `dynamics.impulseTrailing` und `dynamics.reentry`, je mit `enabled`; die Felder wie folgt. `takeProfit.impulse` = `{ detection: { windowMinutes, risePct, fadePct } \| { gate }, approachPct, deviationPct, maxRideMinutes?, trailFloor: bool }` und `reentry` = `{ pullbackPct, reversalPct \| reversalGate, maxWaitMinutes?, onTimeout: Wait (Vorgabe) \| Start }`. Beides optional mit `[JsonIgnore(WhenWritingNull)]`, sodass Config-Hashes und Lauf-Schlüssel alter Konfigurationen gleich bleiben (wie I3). Feldklasse: Risiko (gilt sofort), `reentry` gilt ab dem nächsten Zyklusende. |
| Validator | `fadePct < risePct`, `0 < deviationPct`, Boden ≥ TP (Long), `reversalPct < pullbackPct`. `takeProfit.mode = Trailing` zusammen mit `impulse` ist V01 (doppelt). Bei einer Indikator-Variante braucht es `IndicatorsAvailable` wie §9.5. |
| Engine | Neue Zustandsfelder `TakeProfitPhase`, `ImpulseActive` und `ReentryWatch`. Ohne Konfiguration nie gesetzt, also nicht im Snapshot. `EngineVersion` wird erhöht. Journal je Wechsel: „Impuls erkannt (…) – TP wird zum Trailing“, „Impuls abgeflacht – Gewinnmitnahme“, „Rücksetzer 2 % erreicht – warte auf Drehung“, „Drehung +0,5 % – neuer Zyklus“. |
| Backtest | Impuls bei 1m-Schluss. Trailing und Boden innerhalb der Kerze mit dem Intrabar-Modell (E5), wie der heutige Trailing-TP. Der Boden-Stop füllt im pessimistischen Modus zum schlechteren Kurs von Stop und Kerze. Neue Kennzahlen: Impuls-Ritte, **Mehrgewinn gegenüber dem regulären TP** (Ausstiegspreis − TP-Preis, abzüglich der Taker-Mehrkosten), Wiedereinstiege nach Rücksetzer, mittlere Wartezeit, Zeitlimit-Starts. |
| Live (Stufe 2) | Impuls auf 1m-Kerzen, Trailing auf `PriceObserved` (WebSocket). Der Boden liegt nativ an der Börse. Nach einem Neustart wird der Stop mit dem Zustand abgeglichen (§8.6). Bitget: Pfade erst live prüfen. |
| Optimierer | Neue Dimensionen nur, wenn die Vorlage die Funktion nutzt (wie die Bedingungs-Slots in I4): `windowMinutes` 5/15/30/60, `risePct` 0,5–5, `deviationPct` 0,2–3, `pullbackPct` 0,5–10, `reversalPct` 0,2–3, `maxWaitMinutes` aus/1 h/6 h/24 h. Das sind Timing-Parameter, sie neigen besonders zur Überanpassung. Daher nur mit Walk-Forward und Nachbarn (O4). Der Vergleich „Ihre Einstellung“ zeigt den Gewinn gegenüber derselben Konfiguration ohne die Funktion. |

#### E. Pflicht-Tests (bei Umsetzung)

1. Kein Impuls → Limit-TP füllt wie heute (identische Ereignisse und Kennzahlen wie ohne Konfiguration).
2. Impuls am TP → Limit storniert, Ritt, Ausstieg bei `dev`, Gewinn > regulärer TP, Taker-Gebühr.
3. Impuls endet vor dem TP → Limit-TP wird neu platziert, nie zwei TP-Orders.
4. Impuls flacht während des Ritts ab → Ausstieg zum Kerzenschluss.
5. Kurssturz durch den Boden (Gap) → Boden-Stop, Ausstieg nie unter dem Stop-Preis (abzüglich Slippage).
6. Wiedereinstieg: kein Rücksetzer → kein Start bis zum Zeitlimit. Rücksetzer und Drehung → Start am Auslösepreis. Short gespiegelt.
7. Snapshot und Wiederherstellung mitten im Ritt und im `ReentryWatch` ergeben dieselben Kommandos.
8. Ohne die Felder: Config-Hash und Lauf-Schlüssel unverändert (Test mit Hashes vor der Änderung).

#### F. Risiken und offene Fragen

- **Gebühren und Slippage:** Ein Ritt endet per Markt (Taker statt Maker). In schnellen Märkten ist die Slippage
  größer. Der Mehrgewinn muss das übersteigen, die Kennzahl oben macht es sichtbar.
- **Abflachen ≠ Drehen:** Ein zu enges `dev` steigt zu früh aus, ein zu weites gibt viel zurück. Der Boden begrenzt
  das Risiko nach unten auf „regulärer TP minus Slippage“.
- **Wiedereinstieg verpasst Rallyes:** Ohne Rücksetzer bleibt der Bot draußen. Mit der Vorgabe „weiter warten“
  begrenzt nichts diese Opportunitätskosten, die Kennzahl „mittlere Wartezeit“ macht sie sichtbar. Ein Rücksetzer kann
  auch der Beginn eines Absturzes sein. Die Drehung `R` mildert das, verhindert es aber nicht.
- **Entschieden (Nutzer, 28.10.2026):**
  - Impuls-Erkennung: **Momentum** ist die Vorgabe. Die Indikator-Bedingung bleibt als Alternative.
  - Zeitlimit des Wiedereinstiegs: **weiter warten** (`onTimeout: Wait` ist die Vorgabe). `Start` bleibt wählbar.
  - MOs beim Ritt: **stornieren**.
  - Boden beim Ritt: **TP minus Puffer**, Puffer einstellbar, Vorgabe 0,3 % (0 % = genau am TP).
- **Umsetzung:** Stories DCA-17/DCA-18, Prompts Y2/Y3 in `CLAUDE_CODE_PROMPTS_Dynamischer-DCA-Bot.md` (28.10.2026).
  Beide Bausteine sind ein- und ausschaltbar (DCA-16), der Optimierer vergleicht statisch gegen dynamisch (DCA-19).
  Live-Adapter nach Stufe 2.

#### G. Umsetzung Impuls-Trailing (Y2, 28.10.2026, Engine 1.3.0)

| Thema | Umgesetzt |
|---|---|
| Konfiguration | `dynamics.impulseTrailing` (`ImpulseTrailingSettings`): `enabled`, `windowMinutes` 15, `risePct` 1,5, `fadePct` 0,5, `condition` (null = Momentum, sonst `EntryGateDefinition` wie §9.5), `approachPct` 50, `deviationPct` 0,5, `floorBufferPct` 0,3, `maxRideMinutes` (optional). Statt `trailFloor: bool` aus D gibt es `floorBufferPct` (Entscheidung 28.10.). Katalog: `DcaParameterCatalog.Dynamics`, Feldklasse Leiter, nicht optimierbar (bis Y4). Registriert in `DcaDynamics.Blocks` als `impulseTrailing`. |
| Validator (V01) | Trailing-TP zusammen mit dem Baustein (mit Korrektur „Take Profit auf Regulär stellen“), Momentum mit `fadePct ≥ risePct`, `floorBufferPct ≥ takeProfit.pct`, Bedingung nicht lesbar oder ohne `IndicatorsAvailable`. Geprüft wird die effektive Konfiguration. |
| Engine | `TakeProfitPhase` Resting → Watching → Riding, `ImpulseActive` (Hysterese), `Ride` (`ImpulseRide`: Start, TP, Boden, Menge, Durchschnitt, realisiert und Gebühren vorher), `RideExit`. Watching beginnt bei Kerzenschluss, wenn der Impuls läuft und der Schlusskurs mindestens `approachPct` des Wegs vom TP-Bezugspreis zum TP zurückgelegt hat. Der Ritt beginnt beim ersten Preis auf oder über dem TP (`PriceObserved`, im Backtest an den drei Segmentenden der Kerze) oder beim Kerzenschluss. Ungefüllte MOs werden storniert und als übersprungen markiert. Der Boden ist `DcaPriceRules.StopLossPrice(TP, floorBufferPct)`, ein höherer SL bleibt. Ausstiege: Rücklauf (`PriceObserved`), Abflachen und maximale Dauer (Kerzenschluss), Boden (Positions-Stop). |
| Abschluss | `CloseReason.ImpulseTrailing` mit `ImpulseExit` Pullback/Fade/Floor/MaxDuration in `CycleSummary`. Der Boden zählt als Gewinnmitnahme: „Nach Stop Loss“ greift nicht. Im Ritt ändert eine Konfigurationsänderung den Stop nicht. Journal: `ImpulseWatching`, `ImpulseRideStarted`, `ImpulseRideEnded`. |
| Mehrgewinn | Netto des Zyklus minus Gegenrechnung „regulärer TP“: die Ritt-Menge zum TP-Preis mit der TP-Gebühr (Maker bei Limit), Funding wie gehabt. Kennzahlen `ImpulseRides` (offener Ritt am Ende zählt mit), `ImpulseExtraPnl`, `ImpulseExits`. Ohne Baustein null, alte Kennzahlen-JSON unverändert. |
| Backtest | Der Boden füllt wie jeder Positions-Stop (`SimulatedVenue`) zum Stop-Preis, bei einer Lücke zum Segmentende, jeweils mit Slippage. |
| Abweichungen von B/D | Kein mitwandernder Boden (B „optional“): Nach oben schützt die Rücklauf-Schwelle, die die Engine selbst prüft. Feldklasse Leiter statt Risiko (`dynamics` → `PendingConfig`): Ein- und Ausschalten und neue Werte greifen ab dem nächsten Zyklus, ein laufender Ritt endet mit seinen Werten. |
| Tests | `ImpulseTrailingTests` (10): E 1–5 und 8, Short gespiegelt, Validator, Katalog, End-to-End-Backtest. E 7: Jedes Szenario läuft durch `VerifyDeterminismAndSnapshots` (Snapshot und Wiederherstellung nach jedem Ereignis). `ParameterSpaceTests`: Vorlage mit Impuls-Trailing, alle Kandidaten gültig, TP bleibt regulär über dem Puffer. |

#### H. Umsetzung Wiedereinstieg (Y3, 01.11.2026, Engine 1.4.0)

| Thema | Umgesetzt |
|---|---|
| Konfiguration | `dynamics.reentry` (`ReentrySettings`): `enabled`, `pullbackPct` 2, `reversalPct` 0,5, `reversalCondition` (null = Prozent, sonst `EntryGateDefinition` wie §9.5; statt `reversalGate`), `maxWaitMinutes` (optional, Vorgabe beim Einschalten 1440), `onTimeout` Wait (Vorgabe) \| Start. Katalog: `DcaParameterCatalog.Dynamics`, Feldklasse Leiter, nicht optimierbar (bis Y4). Registriert in `DcaDynamics.Blocks` als `reentry`. |
| Validator (V01) | Prozent-Variante: `reversalPct ≥ pullbackPct` ist ein Fehler. Bedingung: lesbar und nur mit `IndicatorsAvailable`. Werte > 0 über die Katalog-Bereiche. |
| Engine | `DcaBotState.Reentry` (`ReentryWatch`: `ExitPrice`, `Since`, `Armed`, `Extreme`, `MissedMove`, `TimeLimitPassed`) als Unterzustand von „wartet auf Start“, `DcaBotState.ReentryTotals`. Gesetzt in `CloseCycle` nach TP, Trailing-TP oder Impuls-Ritt (nicht nach SL, Liquidation, Stopp, Ziel; nicht wenn der Bot stoppt), mit dem Preis der schließenden Füllung. `UpdateReentry` bei `PriceObserved` und `CandleClosed`: Rücksetzer um P (Prozent vom Verkaufspreis) → bereit, Extrem folgen, Drehung um R vom Extrem (bzw. Bedingung bei Kerzenschluss) → frei; davor zählt ein Lauf um P über den Verkaufspreis einmal als verpasste Bewegung. Zeitlimit: Start → frei, Wait → einmal journaliert. Danach Regel 1 wie immer (Wartezeit zwischen Zyklen, Gates). `TryStartCycle` blockiert, solange gewartet wird. |
| Konfigurationsänderung | Der Baustein liest die neueste Konfiguration (`PendingConfig ?? Config`): Eine Änderung während eines Zyklus gilt an dessen Ende (D: „gilt ab dem nächsten Zyklusende“), beim Warten sofort. Ausgeschaltet endet die Wartezeit mit „Wiedereinstieg ausgeschaltet – der nächste Zyklus startet normal.“ |
| Journal | `ReentryWaiting` („Verkauf bei 80800 – wartet auf Rücksetzer 1 % (79992).“, verpasste Bewegung, Zeitlimit bei „weiter warten“), `ReentryArmed` („Rücksetzer 1 % erreicht bei 79990 – bereit, wartet auf Drehung 0.5 %.“), `ReentryReleased` („Drehung 0.5 % vom Tief 79600 bei 80000 – neuer Zyklus.“, Zeitlimit-Start, ausgeschaltet). Gate-Wechsel werden während der Wartezeit nicht journaliert. |
| Kennzahlen | `Reentries`, `ReentryTimeLimitStarts`, `AverageReentryWait` (Verkauf bis Freigabe, nur beendete Wartezeiten), `ReentryMissedMoves` (eine offene Wartezeit zählt mit), `ReentryWaitingSince`. Aus `ReentryTotals` und dem Endzustand, deshalb gleich in vollen und Kennzahlen-Läufen. Ohne Baustein null. |
| Abweichungen von C/D | Wartezeit-Kennzahl misst bis zur Freigabe, nicht bis zur Basisorder (Gates können danach noch sperren). „Zeitlimit + weiter warten“ hat nur einen Journal-Eintrag; das Panel bietet deshalb nur „Nach Wartezeit normal starten“. Die Basisorder folgt `baseOrder.orderType` zum aktuellen Kurs. |
| Tests | `ReentryTests` (12): E 6 Long und Short, Zeitlimit warten und starten, verpasste Bewegung, Drehung per Bedingung, kein Einfluss nach SL und Stopp, ausgeschaltet beim Warten, ohne Baustein identisch, Validator, Features für Host und Optimierer, End-to-End-Backtest. Alle Szenarien laufen durch `VerifyDeterminismAndSnapshots` (Snapshot im Wartezustand). |

#### I. Umsetzung Optimierer: statisch gegen dynamisch (Y4, DCA-19, 10.11.2026)

| Thema | Umgesetzt |
|---|---|
| Suchraum | `DynamicsSlot` (`Optimization/DynamicsSearch.cs`) je in der Vorlage wirkendem Baustein, Dimensionen nach denen der Bedingungen: `….enabled` (an/aus), Impuls-Trailing `windowMinutes` (`DcaParameterCatalog.ImpulseWindowChoices` 5/15/30/60), `risePct` 0,5–5 / 0,5 (nur Werte über `fadePct`), `deviationPct` 0,2–3 / 0,2; Wiedereinstieg `pullbackPct` 0,5–10 / 0,5, `reversalPct` 0,2–3 / 0,2, `maxWaitMinutes` (`ReentryMaxWaitChoices` aus/60/360/1440). Der Wert der Vorlage liegt immer auf dem Raster. Mit Bedingung statt Momentum bzw. Prozent entfallen `windowMinutes`/`risePct` bzw. `reversalPct`. Die Bereiche stehen als `Search` an den Katalog-Einträgen (jetzt `Optimizable`). |
| Kandidaten | Ausgeschaltet bleibt der Baustein mit den Zahlen der Vorlage und `enabled: false` stehen – Vektoren, die sich nur dort unterscheiden, ergeben dieselbe Konfiguration. `reversalPct ≥ pullbackPct` wird auf die größte Drehung darunter gesetzt. Trailing-TP und Puffer-Regel aus Y2 gelten nur, wenn Impuls-Trailing im Kandidaten an ist. Eine Vorlage ohne wirkende Bausteine hat genau den Suchraum von vorher (getestet: gleiche Läufe per Lauf-Schlüssel). |
| Zwilling | `StaticTwin` (`Robustness.cs`): `DcaDynamics.ToStatic` auf dem Optimierungsteil, den Walk-Forward-Abschnitten (letzter = Prüfabschnitt) und den versetzten Starts, Stufe `StaticTwin`, ohne Nachbarn, außerhalb des Budgets (Phase Robustness). Nur für platzierte dynamische Finalisten, nach ihren Prüfungen – der Zwilling entscheidet nie, wer Finalist ist. Eine dynamische Vorlage bekommt ihren Zwilling mit ihren eigenen Läufen (Optimierungsteil, Prüfabschnitt) vor der Suche. `CandidateRobustness.Twin`, `FinalistSummary.Twin`, `OptimizationResult.TemplateTwin`. |
| Vergleichswert | `StaticTwinSummary`: Prüfwert (ohne Walk-Forward der Score auf dem Optimierungsteil), schlechtester Start, Netto und Drawdown dort, Ausschlussgrund, Config-Hash. „Dynamik-Vorteil“ = Kandidat minus Zwilling auf demselben Teil. |
| `bots.db` Schema 6 | `OptimizationCandidates`: `Variant` (static/dynamic), `Dynamics` (wirkende Bausteine), `IsTwin`, `TwinValue`, `TwinWorstStartScore`, `TwinNetProfitPct`, `TwinMaxDrawdownPct`, `TwinReason`, `TwinConfigHash`. Die Migration füllt Variante und Bausteine der gespeicherten Kandidaten aus ihrer Konfiguration. Die Läufe des Zwillings sind normale Auswertungen; aus dem Cache kann es die eines gleichen Kandidaten sein (`TwinConfigHash` findet ihn). |
| Reiter „Optimierung“ | Bei dynamischer Vorlage: Karte „Statisch gegen Dynamisch“ (`GetOptimizationVariantSummaryAsync`: je Variante bewertet/versucht und der Beste – platzierter Finalist, sonst bester Score der Suche, nicht der Vorlagen-Lauf), Spalten „Statisch“ (Wert, Netto, Drawdown des Zwillings, „statisch“ für statische Kandidaten, Tooltip mit den Bausteinen, Knopf „mit Zwilling vergleichen“) und „Dynamik-Vorteil“, Filter Alle/Statisch/Dynamisch kombinierbar mit dem MO-Filter. „Ihre Einstellung“ zeigt ihren Zwilling. „Abweichung zur Vorlage“ nennt die Bausteine (`DynamicsSlot.EffectiveValues`). |
| Export | Format `optimization-export-3`: Stufe `StaticTwin`, `cand.variant`, `cand.dynamics`, `cand.twin.*`, `p.dynamics.*`. |
| Dialog | Hinweis, welche Bausteine gesucht werden; die Schätzung rechnet die Zwillinge ein (`OptimizationEfforts.StaticTwinRunEquivalents`). |
| Tests | `StaticVsDynamicOptimizationTests` (14): Dimensionen und Reihenfolge, nicht wirkende Bausteine und Bedingungen, Vorlage als Rasterpunkt, ausgeschalteter Baustein ohne Wirkung, Trailing-TP ohne Impuls, Drehung unter Rücksetzer, Änderungen, gleiche Suche ohne wirkende Bausteine, Zwilling = `ToStatic` auf denselben Teilen, außerhalb des Budgets, 1 und 8 Threads gleich, Export, Katalog-Bereiche. `ParameterSpaceTests` mit einer Vorlage mit beiden Bausteinen (alle Kandidaten gültig, Rundreise stabil). |
| Abnahme | 10.11.2026 automatisiert (`e2e/maui/02-abnahme-y4.spec.ts`, `Run-E2E.ps1 -Maui -Acceptance`), Ergebnis in PLAN_Bot-Optimierer.md §3: BTCUSDT 1 Jahr, kein statischer Kandidat überstand das erste Viertel, bester dynamischer +47 %; alle Finalisten schieden in den Prüfungen aus. Screenshot Hilfe 6.2. |

### 9.8 Konzept: TP und SL an VWAP- und POC-Levels, Einstand bei RR 1:1 (28.10.2026; Levels umgesetzt in Y5)

**Vorlage (Handelsweise des Nutzers, 28.10.2026):**
- Er handelt mit dem Tages-, Wochen- und Monats-VWAP und mit den Anchored VWAPs vom ATH und vom letzten Tief.
- Im Aufwärtstrend wartet er, bis ein VWAP durchbrochen ist, möglichst impulsiv. Dann wartet er auf den Retest von oben.
- In Ranges zeichnet er ein Fixed Range Volume Profile. Dessen POC dient als Ziel oder, wie ein VWAP, als Retest-Level.
- Jeder Trade braucht ein RR von mindestens 2:1. Der SL liegt unter einem VWAP oder POC und darf nicht zu groß sein.

**Wunsch für den Bot:**
1. **TP dynamisch** am nächsten VWAP oder POC statt fest x %.
2. **SL ebenso** an einem Level.
3. **Bei RR 1:1** wird der SL nachgezogen, sodass die Position nicht mehr in den Verlust gehen kann.

Alles optional. Ohne die neuen Felder rechnet der Bot wie heute mit Prozent-TP/-SL.

#### A. Levels: woher sie kommen

Ein **Level** ist ein Preis aus dem `MarketContext` (Features, §9.4), bewertet bei jedem 1m-Kerzenschluss, ohne Blick
in die Zukunft.

| Level | Feature | Stand |
|---|---|---|
| VWAP Tag / Woche / Monat | `vwap(day\|week\|month)@1m` | gibt es (I1) |
| Anchored VWAP vom ATH | neu `avwap(ath)@1h`: Anker = höchstes Hoch der verfügbaren Historie | Chart hat ihn (`AllTimeHighAnchoredVwap`), aber nur über die geladenen Kerzen |
| Anchored VWAP vom letzten Tief (und Hoch) | neu `avwap(swinglow,2)@1h` / `avwap(swinghigh,2)@1h`: Anker = letztes bestätigtes Zickzack-Tief (Gegenbewegung ≥ 2 %) | Chart hat ihn (`SwingAnchoredVwap`), aber **rückblickend**: Die Linie beginnt am Pivot, der erst später feststeht. Der Bot darf den Wert erst ab der **Bestätigungskerze** kennen (gerechnet ab dem Pivot). Im Chart sieht die Linie deshalb früher aus als im Bot. |
| POC Vortag / Vorwoche (zuerst), Vormonat (später) | neu `poc(day\|week\|month)`: Volumenprofil der abgeschlossenen Periode, POC = Preisstufe mit dem meisten Volumen | neu, Tag und Woche zuerst (entschieden 28.10.2026) |
| POC der letzten Range (später) | neu `poc(swing,2)`: Profil zwischen den beiden letzten bestätigten Zickzack-Pivots (die zuletzt abgeschlossene Schwankung) | neu, automatischer Ersatz für das von Hand gezogene FRVP, nach Tag/Woche |

**Volumenprofil (neu, in `CryptoManager.Net.Indicators`, damit der Chart es auch zeigen kann):**
- Rechnung: Jede 1m-Kerze verteilt ihr Volumen gleichmäßig über ihre Spanne Low–High, auf Preisstufen der Breite
  `max(Tick, Spanne/200)`. POC ist die Stufe mit dem meisten Volumen. Bei Gleichstand gilt die Stufe näher am Schluss.
- Wahlweise auch VAH/VAL, die Grenzen der 70-%-Value-Area.
- Deterministisch, eigene `IndicatorFeatures.Version`.

**Clustering:** Levels, die näher als `k` % beieinander liegen (z. B. Tages-VWAP ≈ POC), werden zu einer **Zone**
zusammengefasst. Maßgeblich ist der Rand der Zone, der dem Kurs zugewandt ist. Das verhindert, dass TP oder SL
zwischen zwei fast gleichen Levels springen.

Welche Level-Familien zählen, ist Konfiguration (Häkchen je Familie), z. B. nur Wochen- und Monats-VWAP plus POCs.

#### B. TP am nächsten Level

Long, Short gespiegelt. `A` = aktueller Durchschnittspreis, `SL` = aktueller Stop.

```
Kandidaten:  Levels L mit  A · (1 + minTp/100) ≤ L ≤ A · (1 + maxTp/100)     (minTp deckt Gebühren + Mindestgewinn)
TP:          das nächste L, das RR = (L − A) / (A − SL) ≥ RRmin erfüllt (Vorgabe RRmin = 2), minus Puffer b_tp
             (der Limit-TP liegt knapp VOR dem Level, damit er füllt, bevor der Kurs dort abprallt)
Kein Level:  einstellbar (entschieden 28.10.2026): kein Zyklusstart (Vorgabe, siehe C)  |  fester TP in % wie heute;  rrMin einstellbar
```

| Thema | Regel |
|---|---|
| Neu berechnen | Bei jedem 1m-Schluss, denn VWAPs wandern, sowie nach jeder MO-Füllung, weil `A` sinkt. Der Limit-TP wird nur versetzt, wenn er sich um ≥ `n` Ticks bzw. 0,05 % ändert, höchstens einmal je Kerze (API-Limits live). |
| Sprünge | Der Tages-VWAP setzt um 00:00 UTC neu an und springt. Ein TP folgt einem Level höchstens `j` % je Kerze, oder er wird eingefroren, sobald der Kurs näher als `z` % daran ist. So vermeidet der Bot, einem davonlaufenden TP hinterherzujagen. |
| Mit §9.7 | Läuft am Level-TP ein Impuls, greift das Impuls-Trailing. Der Boden ist dann das Level selbst. Die beiden Konzepte ergänzen sich. |

#### C. SL am Level und Einstieg nur bei RR ≥ 2:1

```
SL-Kandidaten: Levels unter dem Einstieg (Long), SL = Level · (1 − b_sl/100)   („unter VWAP oder POC“)
Gewählt:       das nächste Level hinter der Leiter (siehe unten), mit
               Abstand zu A_max ≤ maxSl %   („nicht zu groß“)   und   vor der Liquidation (V05 wie heute)
Startprüfung:  ein neuer Zyklus startet nur, wenn mit nur der Basis (A = P₀, ungünstigster Fall)
               RR = (TP − P₀) / (P₀ − SL) ≥ RRmin.   Sonst: Gate „RR zu klein“ (wie die Gates in §5.7, journaliert)
Danach:        der SL wandert nur in Gewinnrichtung (nie weiter weg, auch wenn das Level fällt)
```

**DCA-Leiter und Level-SL:** Hier stoßen DCA und der Einzel-Trade zusammen. Heute muss der SL hinter der letzten MO
liegen (V05). Bei 7,5 % Abdeckung ist er also groß. Zwei Wege, **beide wählbar** (entschieden 28.10.2026, Vorgabe
„Leiter fest“):

| Weg | Verhalten | Folge |
|---|---|---|
| **Leiter fest** | Die Abdeckung bleibt wie konfiguriert. Der SL nimmt das erste Level hinter der letzten MO. Liegt keines innerhalb `maxSl`, gibt es keinen Start bzw. den Fallback. | Klassischer DCA, aber der SL ist oft groß und das RR damit klein, sodass seltener gestartet wird. |
| **Leiter bis zum Level** | Die Abdeckung wird je Zyklus an das SL-Level angepasst: `C = Abstand(P₀, SL-Level) − Puffer`. Die MOs liegen in der Zone über der Unterstützung, der SL darunter. Der Schritt folgt aus §5.2 (`s = C / Σ m_s^j`), Validierung V02/V04 beim Zyklusstart. | Entspricht der Handelsweise am ehesten: nachkaufen nur bis zur Unterstützung. Die Leiter ist je Zyklus verschieden, Vorschau und Optimierer müssen das zeigen. |

#### D. Einstand bei RR 1:1, dann nachziehen (entschieden 28.10.2026)

```
Auslöser:    Kurs ≥ A + RR_be · (A − SL)        (Vorgabe RR_be = 1,0, einstellbar; Long, Short gespiegelt)
Einstand:    BE = A · (1 + Gebühren + b_be/100)  („Einstand plus kleiner Puffer“: auch ein Stop-Ausstieg ist kein Verlust)
Neuer SL:    liegt ein brauchbares Level zwischen Einstieg und aktuellem Kurs → SL knapp unter dieses Level
               (unter mehreren: das höchste; „brauchbar“ = über BE und mindestens minGap % unter dem Kurs,
                damit der Stop nicht sofort auslöst)
             sonst → SL = BE
Weiter:      dieselbe Regel bei jedem 1m-Schluss; der SL steigt nur, nie zurück (entschieden 28.10.2026)
Vorgaben:    minGap 0,3 %, b_be 0,1 %
Dazu:        ungefüllte MOs stornieren (sie lägen hinter dem neuen SL - Regel aus §5.1)
             nativer Positions-Stop an der Börse nachgezogen (SetPositionStop(StopLoss, …)),
             Journal „SL unter Wochen-VWAP 2,48 (RR 1:1)“ bzw. „SL auf Einstand (RR 1:1, kein Level dazwischen)“
Am TP:       das Impuls-Trailing aus §9.7 bleibt bestehen - läuft am TP ein Impuls, reitet der Bot weiter und
             realisiert erst, wenn der Impuls abflacht
```

Der Einstand bezieht sich auf `A` zum Zeitpunkt des Auslösers. Da danach keine MOs mehr füllen, bleibt `A` fest.

#### E. Einstieg wie in der Handelsweise (optional, eigene Stufe)

Die Einstiegsbedingungen (I2, §9.5) decken einen Teil schon ab: Trend über `PriceVsIndicator` (Kurs über dem
Wochen-/Monats-VWAP) und den Durchbruch über `IndicatorCross` (Kurs kreuzt einen VWAP). Neu bräuchte es die Art
**`LevelRetest`**:

```
Durchbruch innerhalb der letzten N Kerzen:  Schluss kreuzt L von unten, optional impulsiv (Momentum ≥ X % in W Minuten, §9.7 A)
Retest:                                     danach berührt ein Tief L · (1 + z/100) von oben, und die Kerze schließt über L
→ Gate offen (Zyklusstart, zusammen mit der RR-Prüfung aus C)
```

#### F. Konfiguration, Engine, Daten, Optimierer

| Thema | Vorschlag |
|---|---|
| Konfiguration | **Seit Y1 im Block `dynamics`** (§4.2): `dynamics.levelTakeProfit`, `dynamics.levelStopLoss`, `dynamics.levelRetest`, je mit `enabled`; die Felder wie folgt. `levels` = `{ families: [vwapDay, vwapWeek, vwapMonth, avwapAth, avwapSwingLow, avwapSwingHigh, pocDay, pocWeek, pocMonth, pocSwing], swingPct, clusterPct }`. `takeProfit.mode = Level` mit `{ minPct, maxPct, bufferPct, rrMin, fallback: Percent \| NoStart }`, `stopLoss.mode = Level` mit `{ bufferPct, maxPct, ladder: Fixed \| ToLevel }`, `stopLoss.breakEven` = `{ triggerRr, bufferPct, minGapPct }` (Regel D: unter das höchste brauchbare Level zwischen Einstieg und Kurs, sonst Einstand plus Puffer). Alles optional mit `[JsonIgnore(WhenWritingNull)]`, die Config-Hashes alter Konfigurationen bleiben gleich. |
| Engine | Die Level-Auflösung ist rein: `MarketContext` + Zustand → TP/SL-Preis. Neue Zustandsfelder: gewähltes TP- und SL-Level (Name, Preis), `BreakEvenDone`. `EngineVersion` wird erhöht. Journal „TP am Wochen-VWAP 2,61 (RR 2,3)“, „Start gesperrt: RR 1,4 < 2“. |
| Daten | VWAP Tag/Woche/Monat gibt es. Der ATH-Anker braucht die Historie seit dem ATH. Gerechnet wird auf 1h-Kerzen aus dem Binance-Archiv (Monatsdateien), nicht auf Jahren von 1m-Kerzen. Liegt das ATH vor dem Archivbeginn, gilt das höchste Hoch im Archiv, mit Hinweis. POCs brauchen die Vorperiode (Warmup wie §9.4). |
| Vorschau und Chart | Die Kandidaten-Levels sind dünne Linien. Gewählter TP und SL sind beschriftet („TP · Wochen-VWAP · RR 2,3“). Die Leiter wird bei „Leiter bis zum Level“ je nach aktuellem Level gezeigt. POC-Linien sind ein neues Overlay. |
| Kennzahlen | Je Zyklus das TP- und SL-Level und das RR beim Start. Dazu „Start gesperrt: RR zu klein“ (wie `GateBlocks`), wie oft der Einstand ausgelöst wurde, Ausstiege auf Einstand (Nullrunden) und die Trefferquote je Level-Familie. Daran sieht man, welche Levels tatsächlich tragen. |
| Optimierer | Neue Dimensionen nur bei aktivierter Funktion, wie die Bedingungs-Slots (I4): Familien an/aus, `bufferPct`, `rrMin` 1,5–3, `triggerRr` 0,7–1,5, `maxPct` des SL, `swingPct`. Nur mit Walk-Forward und Nachbarn (O4). „Ihre Einstellung“ zeigt den Vergleich mit Prozent-TP/-SL. |
| Validator | `minTp` deckt die Gebühren, `rrMin > 0`, `0 < bufferPct`, `maxSl` vor der Liquidation. `takeProfit.mode = Level` braucht `levels` und `IndicatorsAvailable` (wie §9.5). |

#### G. Pflicht-Tests (bei Umsetzung)

1. Ohne die Felder: identische Ereignisse, Kennzahlen, Config-Hashes und Lauf-Schlüssel.
2. TP am nächsten Level über `A` mit RR ≥ 2, Puffer davor. Nach einer MO-Füllung sinkt `A`, der TP wird neu gewählt.
3. Kein Level mit RR ≥ 2 → kein Start (Journal) bzw. Fallback-TP.
4. Wanderndes Level: TP-Versatz gedrosselt, kein Hinterherjagen beim Tages-VWAP-Sprung um 00:00 UTC.
5. SL unter dem Level, nie weiter weg. „Leiter bis zum Level“ legt die MOs über das Level und besteht V02/V04.
6. RR 1:1 mit einem Level zwischen Einstieg und Kurs → SL knapp darunter. Ohne brauchbares Level → SL auf Einstand
   plus Puffer. In beiden Fällen sind die MOs storniert, und ein Stop-Ausstieg danach ist ≥ 0 nach Gebühren. Ein Level
   näher als `minGap` am Kurs wird übergangen. Der SL steigt nur.
7. Anchored VWAP vom Swing-Tief erst ab der Bestätigungskerze (kein Blick zurück). POC einer Periode erst nach ihrem Ende.
8. Snapshot und Wiederherstellung nach dem Einstand ergeben dieselben Kommandos.

#### H. Risiken und offene Fragen

- **Einstand zu früh:** Ein Einstand bei RR 1:1 wird oft vom Rauschen ausgestoppt, bevor das Ziel kommt. Der
  Auslöser ist deshalb einstellbar, und die Kennzahl „Ausstiege auf Einstand“ zeigt den Preis dafür.
- **Wandernde Levels:** VWAPs bewegen sich, ein TP am VWAP ist ein bewegliches Ziel. Drosselung und Einfrieren (B)
  begrenzen das.
- **DCA wird zum Level-Bot:** Mit „Leiter bis zum Level“ und Einstand ist das eher ein Swing-Trade mit
  Nachkauf-Zone als klassischer DCA. Das ist gewollt, sollte aber in Vorschau und Ergebnis klar erkennbar sein.
- **FRVP von Hand vs. automatisch:** Eine von Hand gezogene Range ist weder backtest- noch optimierbar. Der
  automatische Ersatz (Vorperiode, letzte Schwankung) trifft nicht immer die Range, die der Nutzer sehen würde.
- **Entschieden (Nutzer, 28.10.2026):**
  1. **POC-Ranges:** Start mit den automatischen Ranges **Tag und Woche** (`poc(day)`, `poc(week)`, jeweils die
     abgeschlossene Vorperiode). POC Vormonat und POC der letzten Schwankung (`poc(swing,…)`) kommen später.
     Von Hand gezogene Ranges vorerst nicht.
  2. **Leiter:** „Leiter bis zum Level“ ist eine **wählbare Option** (`stopLoss.ladder: Fixed | ToLevel`). Die Vorgabe
     bleibt die feste Leiter wie heute.
  3. **RR und kein Level:** `rrMin` ist **einstellbar** (Vorgabe 2). Ohne passendes Level startet **kein Zyklus**
     (Vorgabe). Der Ersatz durch Prozent-TP/-SL ist wählbar (`fallback: NoStart | Percent`).
  4. **Nach dem Einstand:** Liegt ein Level zwischen Einstieg und aktuellem Kurs, kommt der SL unter dieses Level. Ohne
     brauchbares Level dazwischen gilt Einstand plus kleiner Puffer. Das Impuls-Trailing am TP (§9.7) bleibt bestehen
     (Regel in D).
  5. **Fortlaufend:** Die Regel aus 4. gilt auch danach. Überschreitet der Kurs weitere Levels, rückt der SL jeweils
     unter das nächste brauchbare Level nach, nie zurück.
  6. **Werte:** `minGap` 0,3 %, Einstands-Puffer `b_be` 0,1 %.
- **Umsetzung:** Stories DCA-20 bis DCA-24, Prompts Y5–Y9 in `CLAUDE_CODE_PROMPTS_Dynamischer-DCA-Bot.md`
  (28.10.2026). Jeder Baustein ist ein- und ausschaltbar (DCA-16) und trägt seine Optimierer-Dimensionen selbst ein
  (Mechanik aus Y4). Y6/Y7 lassen sich mit den vorhandenen VWAPs schon vor Y5 umsetzen. POC Monat und Schwankung
  kommen später.

#### I. Umsetzung Levels (Y5, DCA-20, 10.11.2026)

- **Volumenprofil** (`CryptoManager.Net.Indicators/VolumeProfile.cs`): Volumen je Kerze gleichmäßig über Low–High,
  Stufen `max(Tick, Spanne/200)`; POC = Stufe mit dem meisten Volumen, Gleichstand → Stufe näher am letzten Schluss;
  Value Area 70 % vom POC aus (jeweils zum Nachbarn mit mehr Volumen, bei Gleichstand nach oben).
  `LastCompletedPeriodPoc` liefert je Zeitpunkt den POC der zuletzt *abgeschlossenen* Periode; eine Periode, die vor
  den Daten begann, zählt nicht.
- **Features:** `poc(day|week)@tf` (aus 1m-Kerzen; Aufwärmen 2 Perioden + Intervall), `avwap(ath)@tf`,
  `avwap(swinglow|swinghigh,p)@tf` (p 1–50 %, Katalog 1–20, Vorgabe 2). Die Anchored VWAPs rechnen auf 1h-Kerzen der
  ganzen Archiv-Historie (`FeatureDefinition.NeedsHourlyHistory`); jedes Intervall liest den Wert der letzten
  abgeschlossenen Stunde. Swing: `IndicatorMath.ConfirmedSwingAnchoredVwap` – Wert erst ab der bestätigenden Kerze
  (die Chart-Variante `SwingAnchoredVwap` bleibt rückblickend). `IndicatorFeatures.Version` = 2. Der Tick ist den
  Features nicht bekannt (Stufen = Spanne/200).
- **Daten:** `ArchiveInterval.OneHour` – Binance-Dateien `klines/<SYM>/1h/<SYM>-1h-YYYY-MM.zip` (Monat), Tagesdateien
  für den laufenden Monat; ~720 Kerzen je Monatsdatei statt ~43 000 (BTCUSDT seit 2020: 91 Dateien in ~15 s).
  Gespeichert unter dem Archiv-Schlüssel mit `IntervalSec = 3600`, eigene Abdeckung. Geladen nur, wenn ein Feature
  sie braucht; die 1h-Reihe geht in die `Identity` (Lauf-Schlüssel) ein. Hinweis im Ergebnis: Das ATH ist das
  höchste Hoch seit Archivbeginn, ein älteres ATH kennt der Bot nicht.
- **Level-Modell** (`Bots/Features/LevelModel.cs`, rein): `LevelFamily` (Vwap, Poc, AvwapAth, AvwapSwing),
  `Level(Family, Name, Price)`, `From(MarketContext, families)`, `Cluster(levels, clusterPct)` → `LevelZone` mit
  `EdgeFacing(price)`; zusammengefasst wird relativ zum ersten Level der Zone (keine Kette). Noch von keiner Engine-Regel
  benutzt (Y6).
- **Chart:** Gruppe „Volumenprofil“ mit „POC - Vortag“ / „POC - Vorwoche“, im Hintergrund aus 1h-Klines (höchstens
  ~60 Tage). Abweichung zum Bot (1m) höchstens etwa eine Preisstufe.
- **Journal:** Feature-Werte erscheinen nicht als Zahl im Journal; sichtbar sind die Bedingungen („Start gesperrt
  durch Kurs über poc(day)@1h“) – die Engine bleibt unverändert.
- **Tests:** `LevelFeatureTests` (kein Blick in die Zukunft für alle neuen Features, POC/VA an Handbeispielen,
  Swing erst ab Bestätigung, ATH, Determinismus/Identität, Namen, Level-Clustering, 1h-Archivpfad); MAUI
  `e2e/maui/03-levels-y5.spec.ts` inkl. Abnahme-Backtest (`@abnahme`). Abnahme 10.11.: 30-Tage-Backtest BTCUSDT mit
  „Kurs über poc(day)@1h“ und „Kurs über avwap(ath)@1h“ – 1h-Archiv geladen, beide Bedingungen unter „Start gesperrt
  durch“, ATH-Hinweis im Ergebnis. Der Vergleich der POC-Linien mit TradingView (Stichprobe) steht noch aus.

#### J. Umsetzung TP am Level (Y6, DCA-21, 10.11.2026, Engine 1.5.0)

- **Konfiguration:** `dynamics.levelTakeProfit` (`LevelTakeProfitSettings`): `families` (Liste aus `LevelFamily`, je
  Feature eine Familie: `VwapDay|VwapWeek|VwapMonth|PocDay|PocWeek|AvwapAth|AvwapSwingLow|AvwapSwingHigh`; Vorgabe
  Woche/Monat-VWAP und POC Tag/Woche), `swingPct` 2, `clusterPct` 0,2, `minPct` 0,5, `maxPct` 10, `bufferPct` 0,1,
  `rrMin` 2, `fallback` `NoStart|Percent` (Vorgabe `NoStart`), Drosselung `minMovePct` 0,05, `maxStepPct` 0,5 je Kerze,
  `freezePct` 0,3. Baustein `levelTakeProfit` in `DcaDynamics.Blocks`; ohne Block bleiben JSON, Hashes und Lauf-Schlüssel
  gleich (Test G1).
- **Auswahl** (`Dca/LevelTakeProfit.cs`, rein): Levels des `MarketContext` → Zonen (`LevelModel.Cluster`), in
  Handelsrichtung die nächste Zone jenseits des Kurses; TP = Rand · (1 − Puffer), gerundet zum Kurs hin; zulässig, wenn
  der TP jenseits des Kurses, ≥ `minPct` und das Level ≤ `maxPct` vom Durchschnitt liegt und RR = (TP − A) / (A − SL)
  ≥ `rrMin`. **Das RR rechnet mit dem Stop Loss des Zyklus** – der Baustein verlangt deshalb den Stop Loss und den
  regulären TP (V01, mit Knopf); `minPct` muss die Gebühren decken (V01, mit Knopf).
- **Engine:** Neu bestimmt nach dem Basis-Fill (`StartLevel`), bei jedem 1m-Schluss und nach jeder Füllung (der Stop
  rückt zuerst nach), nur solange der TP ruht (beim Impuls beobachtet/geritten bleibt er). `Throttle`: eingefroren, wenn
  der Kurs näher als `freezePct` am TP ist; vom Kurs weg höchstens `maxStepPct` je Schritt; kleiner als `minMovePct` = kein
  Versatz; zum Kurs hin sofort. Kein Level mehr → der TP bleibt; kein Level beim Basis-Fill → Prozent-TP (Journal).
  Startprüfung in `EvaluateGates` als zusätzliche Entscheidung **„RR zu klein“** (nur wenn alle anderen Gates offen sind,
  mit dem geplanten SL der Basisorder allein) – erscheint in `GateBlocks`. Mit Impuls-Trailing liegt der Boden unter dem
  Level selbst (nie über dem TP). Journal „Take Profit bei 89910 (Monats-VWAP, RR 2.5).“
- **Kennzahlen:** je Zyklus `CycleSummary.TakeProfitLevel` und `StartRr`; in den Metriken `LevelTakeProfits` (Zyklen und
  Treffer je Familie), `PercentTakeProfitCycles`, `AverageStartRr`.
- **Panel/Chart:** Karte „TP am Level“ (Häkchen je Familie, Mindest-RR, „Ohne Level: kein Start / Prozent-TP“, Puffer,
  Abstände, Drosselung). Vorschau: Levels als dünne Linien, TP beschriftet („TP · Wochen-VWAP · RR 2.3“ bzw. „Kein
  Level mit RR ≥ 2 – kein Start“) – Werte der letzten Archiv-Kerze (`BacktestService.GetLevelContextAsync`, je Paar,
  Familien und Stunde einmal geladen). Im Backtest-Ergebnis entfallen die TP-Segmente (der TP wanderte je Kerze), die
  Zyklen-Liste nennt das Level.
- **Optimierer:** `DynamicsSlot` für den Baustein: an/aus, `bufferPct` 0–0,5, `rrMin` 1,5–3 und je Familie der Vorlage
  an/aus (mindestens eine bleibt an; Deskriptoren `DcaParameterCatalog.LevelFamilies`).
- **Tests:** `LevelTakeProfitTests` (G1–G4: ohne Block identisch; TP vor dem nächsten Level mit RR ≥ 2, nach der MO das
  nähere; kein Level → kein Start bzw. Prozent-TP; Sprung gedrosselt, Einfrieren, Mindest-Versatz; Short gespiegelt;
  Validator; Optimierer; Trefferquote im Backtest). MAUI `e2e/maui/04-level-tp-y6.spec.ts`.
- **Beobachtung (10.11.):** Mit der Leiter „Mittelfristig“ und dem Stop Loss 5 % unter dem max. gewichteten Durchschnitt
  ist das Risiko mit der Basis allein so groß, dass kein Level RR 2 erreicht – 30 Tage BTCUSDT: 6 Zyklen, alle mit
  Prozent-TP (Ersatz „Prozent-TP“). Das ist der in C beschriebene Konflikt DCA ↔ Level-SL; Y7 (SL am Level) und Y8
  (Leiter bis zum Level) lösen ihn. Abnahme über 1 Jahr mit engerem Stop Loss (3 % vom aktuellen Durchschnitt): §7.4,
  Nachtrag Y6.

#### K. Umsetzung SL am Level und Einstand (Y7, DCA-22, 10.11.2026, Engine 1.6.0)

- **Konfiguration:** `dynamics.levelStopLoss` (`LevelStopLossSettings`: `enabled`, `families` – Vorgabe wie beim TP
  Wochen-/Monats-VWAP, POC Vortag/Vorwoche –, `swingPct`, `clusterPct` 0,2, `bufferPct` 0,2, `maxPct` 10, `fallback`
  `NoStart | Percent`, Vorgabe `NoStart`) mit `breakEven` (`BreakEvenSettings`: `enabled`, `triggerRr` 1, `bufferPct` 0,1,
  `minGapPct` 0,3). Nur „Leiter fest“ (C); „Leiter bis zum Level“ folgt mit Y8. Alles optional, alte Config-Hashes bleiben.
- **Rechenkern:** `Dca/LevelStopLoss.cs` (rein). `Select`: die nächste Level-Zone hinter der letzten MO, Stop `bufferPct`
  hinter ihrer Kante, höchstens `maxPct` vom max. gewichteten Durchschnitt und vor der Liquidation. `BreakEvenReached`:
  Kurs ≥ A + `triggerRr` · (A − SL). `BreakEvenPrice`: A plus bezahlte Einstiegsgebühren, Ausstiegsgebühr und Puffer – ein
  Stop dort endet nicht im Minus. `Trail`: das höchste Level zwischen Einstand und Kurs (mindestens `minGapPct` darunter),
  sonst bleibt der Einstand.
- **Engine:** Startprüfung `StartLevelDecisions` – Gate **„Kein SL-Level“** (kein Level innerhalb `maxPct` hinter der
  Leiter, bei `fallback = NoStart`) und, mit TP am Level, „RR zu klein“ gegen den Level-SL statt den Prozent-SL. Beim
  Basis-Fill wird der Level-SL gesetzt (oder mit Journal der Prozent-SL). Bei jedem 1m-Schluss vor dem TP-Update
  (`UpdateLevelStopLoss`): vor dem Einstand folgt der SL dem Level nur in Gewinnrichtung; erreicht der Kurs RR 1:1,
  storniert `SetBreakEven` die offenen MOs und setzt den SL auf den Einstand bzw. unter das brauchbare Level (Journal
  „SL auf Einstand X (RR 1:1, kein Level dazwischen). MO 1, 2, 3 entfallen.“ / „SL unter Wochen-VWAP X (RR 1:1).“);
  danach zieht er nur nach. Nachkäufe und Config-Wechsel rechnen den SL nicht mehr in Prozent neu. Während eines
  Impuls-Ritts ruht der Baustein. Zustand: `StopLossLevel`, `BreakEvenPrice`, `TrailLevel` im Zyklus.
- **Validator:** Familien gewählt, regulärer SL an (mit Fix), `bufferPct > 0`, `triggerRr > 0`, `maxPct` vor der
  Liquidation (Warnung mit Fix), `IndicatorsAvailable`. V05 entfällt bei `fallback = NoStart`.
- **Kennzahlen:** je Zyklus `StopLossLevel` und `BreakEven`; in den Metriken `StopLossLevels` (Zyklen und Ausstopps je
  Familie), `BreakEvens`, `BreakEvenExits`, `BreakEvenExitPnl`.
- **Panel/Chart:** Karte „SL am Level und Einstand“ (Familien, Ohne Level, Puffer, max. Abstand, Einstand an/aus,
  Auslöser-RR, Puffer, Mindestabstand). Vorschau: „SL · Wochen-VWAP“, „Einstand ab RR 1 (nur Basis)“ bzw. „Kein
  SL-Level hinter der Leiter – kein Start“. Ergebnis: Abschnitt SL am Level, Ausstiegsgrund „· Einstand“. Hilfe `#sl-level`.
- **Optimierer:** `DynamicsSlot.LevelStopLoss`: an/aus, Familien, `bufferPct`, `maxPct`, `triggerRr` 0,7–1,5, `minGapPct`.
- **Live (Stufe 2):** Jede SL-Änderung ist ein `SetPositionStop` – der Server muss den nativen Positions-Stop an der
  Börse nachziehen (§8.4), auch beim Einstand.
- **Tests:** `LevelStopLossTests` (G5/G6: SL hinter der Leiter, nur in Gewinnrichtung; Einstand bei RR 1 storniert die
  MOs, Stop unter das höchste brauchbare Level, nicht zu nah am Kurs; Startprüfung, RR gegen den Level-SL; Validator;
  Optimierer; Backtest). MAUI `e2e/maui/05-level-sl-y7.spec.ts`. Abnahme §7.4, Nachtrag Y7.

#### L. Umsetzung Leiter bis zum Level (Y8, DCA-23, 10.11.2026, Engine 1.7.0)

- **Konfiguration:** `dynamics.levelStopLoss.ladder` (`LevelLadder.Fixed` Vorgabe | `ToLevel`) und `ladderMinPct` (Vorgabe 1 %).
- **Rechenkern:** `LevelStopLoss.FitLadder` (rein): die nächste Level-Zone hinter P₀, die mindestens `ladderMinPct` entfernt ist,
  nimmt die Leiter – letzte MO `bufferPct` vor ihrer Kante, `C = Abstand(P₀, Level) − Puffer`, Schritt `s = C / Σ m_s^j` (§5.2;
  Anzahl, Schritt- und Mengen-Multiplikator bleiben), Stop `bufferPct` hinter der Kante. Kein Ergebnis, wenn der Stop weiter als
  `maxPct` vom max. gewichteten Durchschnitt oder hinter der Liquidation läge (V04); V02 hängt nicht am Schritt.
- **Engine:** Startprüfung mit der angepassten Leiter: kein Level innerhalb `maxPct` → „Kein SL-Level“, Levels da, aber
  keine Leiter passt → Gate **„Leiter passt nicht“**; das RR von „TP am Level“ rechnet mit dem näheren Stop. Beim
  Basis-Fill wird mit dem echten Anker neu angepasst (Journal „Basisorder gefüllt bei 80000. Leiter bis zum Level: Abdeckung
  3.56 %, MOs bis 77154 über Wochen-VWAP 77000.“); passt sie dort nicht mehr, gilt die feste Leiter (Journal „Leiter passt
  nicht über das Level – feste Leiter.“). Mit `fallback = Percent` gilt ohne Anpassung die feste Leiter wie in K. Zustand
  `DcaCycleState.LadderCoveragePct`, `CycleSummary.LadderCoveragePct`.
- **Validator:** `ToLevel` braucht MOs (Fix „Feste Leiter“), `0 < ladderMinPct < maxPct`.
- **Kennzahlen:** `LadderToLevelCycles`, `AverageLadderCoveragePct`.
- **Panel/Chart:** Karte „SL am Level und Einstand“: „Leiter fest / Leiter bis zum Level“, „Mindestabdeckung der Leiter“. Die
  Vorschau zeigt die angepasste Leiter („SL · Wochen-VWAP · Leiter bis zum Level 3,6 %“ bzw. „Leiter passt über kein Level –
  kein Start“). Ergebnis: Zeile „Leiter bis zum Level“ (Zyklen, Ø Abdeckung), Zyklen-Liste „MOs · Leiter 3,6 %“. Hilfe `#ladder-level`.
- **Optimierer:** `ladder` als Dimension im Slot „SL am Level“ (Fest/Bis zum Level); mit „Bis zum Level“ in der Vorlage auch
  `ladderMinPct` (1–4 %, Schritt 0,5; bei fester Leiter bleibt der Wert der Vorlage).
- **Tests:** `LadderToLevelTests` (Leiter vollständig über dem Level, Stop darunter; Short gespiegelt; V02/V04 in beiden
  Richtungen; zu nahes Level übersprungen bzw. „Leiter passt nicht“; Prozent-Ersatz; RR mit dem näheren Stop; Validator).
  MAUI `e2e/maui/05-level-sl-y7.spec.ts` (zweiter Test). Abnahme Long und Short §7.4, Nachtrag Y8.

#### M. Umsetzung Einstieg nach Level-Retest (Y9, DCA-24, 11.11.2026, Engine 1.8.0)

- **Konfiguration:** Baustein `dynamics.levelRetest` (`LevelRetestSettings`: `enabled`, `families` – Vorgabe Wochen-VWAP –,
  `swingPct`, `validCandles` 240 (1m), `tolerancePct` 0,1, `impulsePct` (null = jeder Durchbruch), `impulseWindowMinutes` 15).
  Als Baustein schaltbar, damit er im Vergleich statisch/dynamisch und im Optimierer erscheint (statt einer Gate-Art in `entryGates`).
- **Rechenkern:** `Dca/LevelRetest.Next` (rein) bei jedem 1m-Schluss: Durchbruch = Schluss davor ≤ L und Schluss > L (impulsiv:
  Momentum im Fenster ≥ `impulsePct`, wie §9.7 A); Retest = spätere Kerze innerhalb `validCandles` mit Tief ≤ L·(1 + z) und
  Schluss > L → Signal dieses Schlusses; Schluss unter L·(1 − z) oder Fenster vorbei → Durchbruch vergessen. Short gespiegelt.
  L = Wert des Levels beim Schluss.
- **Engine:** `DcaBotState.LevelRetest` (wartende Durchbrüche, Signal). Startprüfung in `EvaluateGates` als Entscheidung
  **„Kein Retest“** (UND mit den Einstiegsbedingungen; die RR-/Level-Prüfungen laufen erst, wenn sie offen ist). Das Signal gilt bis
  zum nächsten Schluss und wird beim Start verbraucht (`DcaCycleState.RetestLevel`, `CycleSummary.RetestLevel`). Journal
  (`BotJournalEventType.LevelRetest`) nur während der Bot auf einen Start wartet: „Durchbruch über Wochen-VWAP bei 80100 – wartet
  240 Kerzen auf den Retest.“, „Retest am Wochen-VWAP 80000 bestätigt – Start frei.“
- **Validator:** Familien gewählt, Fenster > 0, Toleranz ≥ 0, Impuls und Impuls-Fenster > 0, `IndicatorsAvailable`.
- **Kennzahlen:** `LevelRetests` je Familie (gestartete und gewonnene Zyklen); die Wartezeit steht in `GateBlocks` („Kein Retest“).
- **Panel:** Karte „Einstieg nach Level-Retest“ (Familien, Fenster, Toleranz, „Nur impulsiver Durchbruch“ mit Impuls und Fenster).
  Ergebnis: Abschnitt „Einstieg nach Level-Retest“, Zyklen-Liste „· nach Retest“. Hilfe `#retest`, Verweis aus 3.3.
- **Optimierer:** `DynamicsSlot.LevelRetest`: an/aus, `validCandles` 60–720, `tolerancePct` 0–0,5; mit Impuls in der Vorlage
  `impulsePct` 0,5–3.
- **Tests:** `LevelRetestTests` (konstruierte Folgen: Signal genau einmal; keins ohne Durchbruch, ohne Retest, nach Scheitern,
  zu spät, bei Schluss unter dem Level; Short gespiegelt; impulsiver Durchbruch; Engine startet nur am Retest, S16/S17;
  Lauf-Schlüssel ohne Baustein gleich; Validator; Optimierer). MAUI `e2e/maui/06-level-retest-y9.spec.ts`. Abnahme §7.4,
  Nachtrag Y9.

## 10. Risiken & Festlegungen

| Thema | Festlegung |
|---|---|
| Spot- statt Perpetual-Daten verfälschen den Backtest | Eigener Perpetual-Datenpfad (E4); der Chart der Bots-Seite zeigt ebenfalls Perpetual-Kerzen. |
| Intrabar-Reihenfolge unbekannt | Explizites Modell, mehrdeutige Kerzen werden gezählt, pessimistischer Modus wählbar (E5). |
| Liquidationsschätzung ≠ Börse | MMR aus Risk-Limit oder konservativer Default, Puffer in V04; live zählt der gemeldete Liquidationspreis. |
| Funding nicht verfügbar | Ergebnis-Hinweis; konstante Rate wählbar. |
| Bybit-UTA: Margin-Modus kontoweit | Bot stellt ihn nicht um, sondern prüft nur (V12). |
| Positionsmodus je Symbol (Bybit) | One-Way prüfen/setzen beim Start, nur wenn flat; One-Way ⇒ `positionSide = null`. |
| WebSocket-Fills gehen verloren | 30-s-Backup-Poll + Reconciliation + kumulative, idempotente Fill-Ereignisse. |
| Doppelorders nach Absturz | Outbox + deterministische ClientOrderIds + Lookup vor dem Platzieren. |
| Andere Engines greifen in Bot-Positionen ein | Account-Exklusivität (E9), Prefix-Filter, Guards in Futures-Controller/Trailing-TP. |
| Martingale/Liquidation | V04/V08, Notbremsen, Max-Verlust, nativer SL; Live erst nach Paper → Demo. |
| Echtgeld-Konten (LaptopMK) | Nie automatisiert deployen. Keine Risikowerte auf Live-Konten speichern, ohne vorher Position/PnL-Zustand zu prüfen (ein Hintergrunddienst handelt binnen Sekunden). |
| Engine-Versionen MAUI ≠ Server | `EngineVersion` an Bot und Backtest; Server lehnt unbekannte `SchemaVersion` ab; DCA-12 macht Abweichungen sichtbar. |
| Datenmengen `backtest.db` | „Daten verwalten" je Symbol; getrennt von Benutzerdaten. |
| Overfitting (Stufe 3) | Walk-Forward, OOS, mehrere Startzeitpunkte, Stabilitäts-Strafterm. |
| Rechtlicher Rahmen | Nur eigene Accounts des Users (wie Copytrading). |

## 11. Umsetzungsreihenfolge

| Stufe | Reihenfolge |
|---|---|
| **Stufe 1** | DCA-1 (Kern) → DCA-3 (Engine) → DCA-2 (Daten, parallel zu DCA-3 möglich) → DCA-4 (Backtest) → DCA-6a (Chart-Overlay-Infrastruktur) → DCA-5 (Panel + Seite) → DCA-6b/DCA-7 (Visualisierung, Speichern, Vergleich) → Abnahme Stufe 1, inkl. Update von `doc/AI/Architecture.md` |
| **Stufe 2** | DCA-8 (Modell + API) → `IChildTradingClient`-Erweiterungen + Fake → DCA-9 (Runtime, zuerst Paper, dann Testnet/Demo) → DCA-10 (Sicherheitsnetz) → DCA-11 (MAUI-Steuerung) → DCA-12 (Paritäts-Abgleich) → Abnahme Stufe 2 (Demo-Durchstich, dann erster Live-Bot mit Kleinstbetrag, vom User selbst gestartet) |
| **Stufe 3 (Teil): Datenbasis, Optimierer, eigene Indikatoren** (Nachtrag 25.10.2026) | D0 (Kontext & Plan, erledigt 26.10.) → D1 (Binance-Zip-Dateien, Zeitraum bis 5 Jahre) → D2 (Binance-Kerzen für jede Börse, Regeln und Gebühren der gewählten Börse) → D3 (Mark-Preis-Liquidation) → O1 (schnellerer Runner, Suchbereiche) → O2 (Optimierer-Kern) → O3 (App, Speicherung aller Auswertungen, KI-Export) → O4 (Robustheit) → I1 (eigene Indikatoren) → I2 (Einstiegsbedingungen) → I3 (bedingte Nachkauf-Orders) → I4 (Indikatoren im Optimierer) |
| **Stufe 3 (Teil 2): Dynamischer DCA-Bot** (Nachtrag 28.10.2026) | Y0 (Plan, erledigt 28.10.) → Y1 (Bausteine schaltbar, Statisch/Dynamisch, erledigt 28.10.) → Y2 (Impuls-Trailing, erledigt 28.10.) → Y3 (Wiedereinstieg, erledigt 01.11.) → Y4 (Optimierer: statisch gegen dynamisch, erledigt 10.11.) → Y5 (Levels: POC, Anchored VWAP, erledigt 10.11.) → Y6 (TP am Level, RR-Prüfung, erledigt 10.11.) → Y7 (SL am Level, Einstand, erledigt 10.11.) → Y8 (Leiter bis zum Level, erledigt 10.11.) → Y9 (Level-Retest, erledigt 11.11.). Stories DCA-16 bis DCA-24, Prompts in `CLAUDE_CODE_PROMPTS_Dynamischer-DCA-Bot.md`. |

Abhängigkeiten in Stufe 3 (Teil):

```
D0 ─► D1 ─► D2 ─► D3 ─► O1 ─► O2 ─► O3 ─► O4 ─┐
       │                                      ├─► I4
       └──────────► I1 ─► I2 ─► I3 ───────────┘
                          (I4 braucht I2; I3 nur bei Bedarf)
```

- **D3 vor O1:** Die Mark-Preis-Liquidation (entschieden 26.10.) ändert, welche Kandidaten der Optimierer als
  „liquidiert“ aussortiert. Käme sie später, passten frühere Optimierungsergebnisse nicht mehr zu neuen.
- **I1 braucht nur D1.** Sind Einstiegsbedingungen wichtiger als die Optimierung, geht auch: D0 → D1 → D2 → I1 → I2 →
  I3 → O1 → O2 → O3 → O4 → I4. I4 kommt immer zuletzt.
- **Unabhängig von Stufe 2:** Server wird nicht berührt; Engine-Änderungen aus I2/I3 übernimmt Stufe 2 automatisch (E1).
  Die Prompts lassen sich vor, nach oder zwischen P9–P15 umsetzen.

Die Umsetzungs-Prompts stehen in `CLAUDE_CODE_PROMPTS_DCA-Futures-Bot.md` (Stufe 1 und 2) und
`CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md` (Stufe 3, Teil).

## 12. Entscheidungen

### 12.1 Entschieden (2026-10-23, nach P0)

| Thema | Entscheidung |
|---|---|
| Währungspaar ↔ Chart | In beide Richtungen gekoppelt (`SymbolChanged` + `SelectSymbolAsync`), Watchlist auf `/bots` einklappbar (§7.3). |
| Standardwerte | Marge 100 USDT, Hebel 10, Cross, Basisorder 25 % der Marge, Pump/Dump 15 min / 3 % / 30 min Cooldown, Basis-Limit nach 120 s neu bepreisen (höchstens 3-mal, dann Markt), nach Stop Loss den Bot stoppen. |
| MMR-Fallback | 1.0 %, wenn die Börse keine Maintenance-Margin-Rate liefert. |
| Mengenrundung | Immer abrunden auf den Mengen-Schritt; der nicht genutzte Margenrest wird angezeigt. |
| Börsen in Stufe 1 | Alle Börsen, die CryptoClients.Net mit USDT-Perpetuals anbietet, nicht nur Bybit (§7.1). Für Backtest-Kerzen ersetzt durch die Entscheidung vom 26.10.2026 (§12.1a). |

### 12.1a Entschieden (2026-10-26, nach D0)

| Thema | Entscheidung |
|---|---|
| Kerzen für Backtest und Optimierer | Immer Binance (USDⓈ-M-Perpetual), nur aus den Zip-Dateien von data.binance.vision – für jede gewählte Börse. Keine REST-Kerzen im Backtest, keine Gegenprobe mit Kursen anderer Börsen. Der Zeitraum endet mit der letzten veröffentlichten Tagesdatei; Symbole ohne Binance-Perpetual sind nicht backtestbar. |
| Regeln und Gebühren | Von der gewählten Börse (Tick, Mengenschritt, Mindestmengen, Max-Hebel, Wartungsmarge, Gebühren). |
| Funding | Binance; vergangene Monate aus den Zip-Dateien, der laufende Monat über REST (es gibt keine Funding-Tagesdateien). |
| Chart beim Ergebnis | Zeigt die Binance-Kerzen, mit denen gerechnet wurde; Symbol und Panel bleiben bei der gewählten Börse. Die Vorschau zeigt die gewählte Börse. |
| Liquidation im Backtest | Auf dem Mark-Preis (Binance-Mark-Kerzen aus den Zip-Dateien). |
| Indikatoren | `CryptoManager.Net.Indicators` wird von `CryptoManager.Net.Charts` getrennt (§9.3 Punkt 4) und über ein Brückenprojekt vom Bot genutzt; keine zweite Implementierung. |

Umsetzung: `CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md` (D1–D3, I1).

### 12.2 Noch offen

1. **Börsen in Stufe 2 (Live):** Vorschlag: zuerst nur Bybit (gehärtet), Bitget danach (mehrere Pfade sind dort noch `UNVERIFIED LIVE`). Backtests sind davon unabhängig für alle Börsen möglich.
2. **Wo laufen Stufe-3-Optimierungen?** Desktop (MAUI) zuerst; ein Server-/CLI-Worker ist möglich, weil die Bots-Bibliothek portabel ist.
3. **Bot-Ansicht im Web-UI:** Vorschlag nein. Steuerung nur in CoinMonsterMaui.Net; das Web-UI bekommt nur die Notify-Flags.
