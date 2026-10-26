# Recherche: Kerzen und Indikatordaten (Wellenanker) von TradingView

Stand 25.10.2026. Reine Recherche, nichts umgesetzt.

Ziel: Kerzen zusammen mit Wellenanker-Werten von TradingView beziehen und speichern, um später Einstiegs- und
Nachkaufbedingungen des DCA-Bots von Indikatoren abhängig zu machen – möglichst über mehrere Jahre.

## 1. Was die bestehende Anbindung kann

- **Protokoll:** Der Server öffnet je Indikator eine kurze Chart-Sitzung über das inoffizielle Websocket-Protokoll
  (`wss://data.tradingview.com/...`): Symbol auflösen → `create_series` → `create_study`
  (`CryptoManager.Net.Server/CryptoManager.Net/TradingView/TradingViewChartSession.cs`). Gesammelt werden Kerzen,
  Indikatorzeilen und gezeichnete Objekte.
- **Mengen:** `bars` Standard 300, höchstens 5 000 (`Controllers/TradingViewController.cs`); `historyBars` bis 200 000,
  nachgeladen in Seiten zu 5 000 über `request_more_data`. Das Nachladen hört still auf, sobald eine Seite kürzer ist –
  „Beginn der Historie“ und „Plan-Grenze erreicht“ sind nicht zu unterscheiden.
- **Kerzen werden verworfen:** `TvStudyResult.Candles` wird gefüllt, die API-Antwort enthält sie nicht.
- **Speicher:** Server-Cache kurzlebig (`tradingview-cache.db`); in der App dauerhaft je Bar (`TradingViewBars` in
  `candles.db`, `TradingViewIndicatorCache`), gefüllt vom Chart und vom noch ungenutzten
  `AppTradingViewIndicatorProvider`.
- **Bekannte Lücken** (schon in ARCHITEKTUR §9.3): Versions-Schlüssel „last“ statt der gespeicherten Version,
  Bar-Schätzung ab `toUtc` statt ab jetzt, jüngeres Ende wird nicht aufgefüllt.
- **Symbole:** Heute Spot (`BINANCE:BTCUSDT`), nicht Perpetual (`BITGET:BTCUSDT.P`).

## 2. Grenzen

### 2.1 Historie je Plan

TradingView liefert je Intervall höchstens so viele Bars, wie der Plan erlaubt
([Support](https://www.tradingview.com/support/solutions/43000480679), [Preise](https://www.tradingview.com/pricing/)).
Das Konto des Servers ist Premium.

| Plan (Bars) | 1m | 5m | 15m | 1h | 4h |
|---|---|---|---|---|---|
| Basic (5 000) | 3,5 Tage | 17 Tage | 52 Tage | 208 Tage | 2,3 Jahre |
| Essential/Plus (10 000) | 6,9 Tage | 35 Tage | 104 Tage | 1,1 Jahre | 4,6 Jahre |
| **Premium (20 000)** | **13,9 Tage** | **69 Tage** | **208 Tage** | **2,3 Jahre** | **9,1 Jahre** |
| Ultimate (40 000) | 28 Tage | 139 Tage | 1,1 Jahre | 4,6 Jahre | 18 Jahre |

- `request_more_data` kommt nach Berichten aus der Community nicht über diese Grenze
  ([TradingView-API Issue #50](https://github.com/Mathieu2301/TradingView-API/issues/50)). **Nicht live verifiziert.**
- „Deep Backtesting“ (bis 2 Mio. Bars) gibt es nur für Pine-Strategien im Strategy Tester, nicht für Indikatoren
  ([Support](https://www.tradingview.com/support/solutions/43000666265-how-deep-backtesting-works/)).

**Folge:** Mehrere Jahre 1m-Kerzen von TradingView sind nicht möglich. Wellenanker-Werte über Jahre gibt es nur auf
1h (≈ 2,3 Jahre) oder 4h (≈ 9 Jahre).

### 2.2 Wellenanker

- **Nur auf Einladung, kein lesbarer Quelltext.** Das Repo speichert nur den kompilierten Code (`PineFacadeClient`:
  `ilTemplate`, Eingaben, Plot-Stile).
- Pine v6, nutzt `request.security` (Daten anderer Zeitrahmen), eine Eingabe steht auf „Auto (Chart-TF entscheidet)“ –
  die Werte hängen also vom Chart-Intervall ab.
- Ein exakter Nachbau in C# ist nur mit dem Quelltext oder der Formel des Autors (BitBull/Trademania) möglich. Die
  Plot-Namen (Welle, Signallinie, Geldfluss, Punkte, Extrem, Divergenz) ähneln dem offenen WaveTrend (LazyBear /
  VuManChu Cipher B) – eine Annäherung wäre möglich und gegen die TradingView-Werte prüfbar (Vermutung).

### 2.3 Nutzungsbedingungen

[Terms of Use](https://www.tradingview.com/policies/):

- Abschnitt 3: Marktdaten (auch Charts, Alerts, Webhooks) nur zur Anzeige; „non-display usage“ verboten, ausdrücklich
  automatisierter Handel und maschinelle Verarbeitung.
- Abschnitt 18: Sperre ohne Vorwarnung möglich. Abschnitt 23: kommerzielle Nutzung von Invite-only-Skripten kann zur
  sofortigen Sperre führen.
- Risiko: Verlust des Premium-Kontos und der gekauften Skripte. Gilt schon für die bestehende Anbindung
  (`TradingViewOptions.cs`, `doc/TradingView-Indikatoren-POC-Plan.md`).
- Offizielle Wege: Chart-CSV-Export (nur geladene Bars, gleiche Grenze); Pine-Strategie mit Wellenanker als externe
  Eingabe + Deep Backtesting + Export der Trade-Liste (DCA-Logik müsste in Pine nachgebaut werden; ob Invite-only-Linien
  als Eingabe gehen, ist nicht verifiziert); Alerts → Webhook (nur live, nicht für Backtests).

### 2.4 TradingView-Kerzen gegen Börsenkerzen

Ob die Perp-Kerzen von TradingView exakt den REST-Kerzen der Börse entsprechen, ist nicht belegt. Prüfbar, sobald die
API die Kerzen mitliefert (Abschnitt 1).

## 3. Empfehlung

1. **Kerzen weiter von der Börse.** Füllungen müssen auf den Kursen der Börse beruhen; 1m von TradingView reicht ohnehin
   nur ~14 Tage.
2. **Wellenanker-Werte auf 1h bzw. 4h von TradingView**, gespeichert je Symbol, Intervall, Skript-Version und
   **Kerzenschluss** (Wert gilt erst ab Schluss der Kerze, sonst sieht der Backtest die Zukunft). Perp-Symbole (`.P`).
   Prüfung auf nachträgliche Änderung (später erneut laden und vergleichen); „Extrem“/„Divergenz“ als mögliche
   Look-ahead-Quellen behandeln.
3. **Ab sofort laufend mitschreiben** (1m/5m/15m/1h): Das 20 000-Bar-Fenster wandert, die gespeicherte Historie wächst.
4. **Offene Indikatoren lokal rechnen** (RSI, MACD, EMA, VWAP sind in `CryptoManager.Net.Indicators` vorhanden): beliebig
   lange Historie, keine Abhängigkeit von TradingView im Live-Bot.
5. **Den Autor nach Quelltext/Lizenz fragen** – dann Wellenanker lokal auf Börsenkerzen.
6. Das ToS-Risiko bewusst entscheiden.

## 4. Anbindung an den Bot

| Baustein | Stand | Nötig |
|---|---|---|
| Einstiegsbedingung | vorbereitet: `IEntryGate`, `DcaBotConfig.EntryGates`, `MarketContext` in jedem `CandleClosed`, `IMarketContextProvider` | Gate je Indikator-Regel; `GateFactory`/V01 freischalten; Konfiguration im Panel |
| Nachkaufbedingung | fehlt: Nachkauf-Orders liegen heute als Limit im Orderbuch | „bedingte MO“: Limit erst platzieren bzw. beim Erreichen nur ausführen, wenn die Bedingung gilt. Engine-Änderung (Backtest und Live gleich), neue `EngineVersion`, Szenario-Tests |
| Indikatordaten | `TradingViewIndicatorCache` (Werte je Bar) | als Feature-Zeitreihe je Symbol/Intervall/Indikator/Version mit Kerzenschluss-Zeit; `MarketContextProvider` liest sie für den Backtest |
| Wiederholbarkeit | `BacktestRunKey` aus Kerzen, Funding, Annahmen | Fingerprint der Indikatordaten in den Lauf-Schlüssel |
| Optimierer | siehe [PLAN_Bot-Optimierer.md](PLAN_Bot-Optimierer.md) | Indikator-Schwellen als zusätzliche Parameter |

## 5. Nicht verifiziert

- `request_more_data` endet an der Plan-Grenze (starke Hinweise, kein Live-Test).
- TradingView-Perp-Kerzen = Börsenkerzen.
- Invite-only-Linien als Eingabe einer eigenen Pine-Strategie.
- Wie streng die Nutzungsbedingungen durchgesetzt werden.
