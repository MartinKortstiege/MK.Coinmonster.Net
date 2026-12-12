# Recherche: Historische Kursdaten für mehrjährige Backtests

Stand 25.10.2026. Reine Recherche, nichts umgesetzt. Gemessen an den öffentlichen APIs (ohne Schlüssel) und an der App
(Run-Skill, `backtest.db` nur lesend).

Ziel: Backtests über mehrere Jahre mit 1m-Perpetual-Kerzen.

## 1. Bitget

### 1.1 Messungen (BTCUSDT, USDT-FUTURES)

| Endpunkt | Was | Gemessen |
|---|---|---|
| `GET /api/v2/mix/market/candles` (nutzt Bitget.Net in den SharedApis, auch Version 4.10) | Reichweite je Intervall | 1m / 5m / 15m: Daten 30 Tage zurück, 45 Tage nicht mehr · 1H: 52 ja, 60 nein · 4H: 180 ja, 240 nein · 1D: mindestens 3 Jahre |
| | Zeilen je Abfrage | bis 1000 |
| | Zeitspanne je Abfrage | **höchstens 90 Tage**, bei jedem Intervall („startTime and endTime interval cannot be greater than 90 days“) |
| | Startzeit | **exklusiv**, Ende inklusiv (Start 08:00 → erste Kerze 08:01) |
| | Außerhalb der Reichweite | leere Antwort, kein Fehler |
| `GET /api/v2/mix/market/history-candles` | Reichweite 1m | mindestens bis Oktober 2020 (2, 3, 4, 5, 6 Jahre geprüft) |
| | Zeilen je Abfrage | **höchstens 200** („limit should be between 1~200“) |
| | Zeitspanne je Abfrage | **höchstens 90 Tage** (1D: 90 Tage ok, 91 → „Parameter verification failed“) |
| | Startzeit | inklusiv, Ende exklusiv |
| `GET /api/v2/mix/market/history-fund-rate` | Funding | nur Seiten (neueste zuerst, 100 je Seite), öffentlich höchstens 270 Abrechnungen ≈ 90 Tage |

### 1.2 Warum die App nur ~2 Monate liefert

Live nachgestellt (25.10.2026):

- **Backtest über 90 Tage scheitert sofort.** Vor dem Download sucht `BacktestDataStore` den Listing-Tag mit
  Tageskerzen über den ganzen Zeitraum (`FindFirstAvailableDayAsync`, Fenster bis 999 Tage). Bitget lehnt alles über 90
  Tage ab. Meldung bei 180 Tagen: „Backtest fehlgeschlagen: Kerzen von Bitget NEARUSDT konnten nicht geladen werden:
  startTime and endTime interval cannot be greater than 90 days“. Ein 90-Tage-Lauf liegt genau auf der Grenze und
  funktioniert.
- **Chart:** Die Download-Fenster sind „Seitengröße − 1“ Kerzen lang, bei Bitget 999. Bei 4h sind das 166 Tage, bei 1D
  999 Tage – Bitget lehnt ab. Der 4h-Chart zeigt deshalb nur sein Startfenster (401 Kerzen ≈ 2 Monate), Zurückscrollen
  lädt nichts nach. 1h-Fenster (41 Tage) sind erlaubt.
- Die kurze Reichweite von `candles` (1m ~30–45 Tage) fängt die App seit dem 25.10.2026 ab: Fehlt am Anfang eines
  Fensters etwas, holt `ExchangePerpMarketDataSource.GetBitgetHistoryAsync` es über `history-candles` nach.

### 1.3 Lösungsvorschlag

1. Pro Börse eine **maximale Zeitspanne je Abfrage** kennen (Bitget: 90 Tage). Am einfachsten über die Seitengröße:
   `GetKlinePageSize` liefert für Bitget `min(1000, 90 Tage / Intervall)` – 1D → 90, 4H → 540, 1H und kleiner → 1000.
   Daraus schneidet der Store seine Fenster, auch die der Listing-Suche.
2. `history-candles` in Stücken von höchstens 200 Kerzen **und** höchstens 90 Tagen abfragen (betrifft nur 1D).
3. Test: Backtest 180 und 365 Tage, 4h- und 1D-Chart zurückscrollen.

## 2. Andere Börsen

Gemessen 25.10.2026 ca. 18:45–19:00 UTC, BTC/USDT-Perpetual, öffentliche Abfragen. Zusätzlich die aufgelösten
Bibliotheksversionen (CryptoClients.Net 5.1.0) in einem Testprogramm live aufgerufen – „Bibliothek“ ist also geprüft,
nicht nur aus dem Quelltext gelesen. Probe-Skripte und Protokoll: Scratch-Ordner der Sitzung (`research/`).

### 2.1 1m-Kerzen (3 Jahre = 1 578 240 Kerzen)

| Börse | Älteste 1m-Kerze (gemessen) | Endpunkt, Zeilen je Abfrage | Bibliothek kommt so weit? | Aufwand 3 Jahre |
|---|---|---|---|---|
| **Binance** | 2019-09-08 (Listing) | `fapi/v1/klines`, bis 1500, keine Zeitspannen-Grenze | ja (Binance.Net 13.1.0, 1000 je Abfrage) | ~1 600 Abfragen, ~3–4 min |
| **Bybit** | 2020-03-25 | `v5/market/kline`, bis 1000 | ja (Bybit.Net 7.1.0) | ~1 600 Abfragen, ~3 min |
| **OKX** | 2020-01-14 (über `history-candles`; `candles` nur ~24 h) | `market/history-candles`, 300 je Abfrage | ja, aber nur 100 je Abfrage (OKX.Net 5.1.0) | ~16 000 Abfragen ≈ 27 min (nativ mit 300: ~9 min) |
| **Bitget** | 2019-09-30 (über `history-candles`) | `history-candles`, 200 je Abfrage, ≤ 90 Tage | nein – Bibliothek nutzt `candles` (~31 Tage); der App-Rückgriff ist nötig, dazu Abschnitt 1.3 | ~7 900 Abfragen ≈ 13–16 min |
| **HTX** | 2020-10 (Listing) | `linear-swap-ex/market/history/kline`, 2000, Spanne ≤ 2000 Intervalle | ja (HTX.Net 9.1.0, 1000 je Abfrage) | ~1 600 Abfragen, ~3 min |
| KuCoin | 2024-12-15 (**~22 Monate**) | `api/v1/kline/query`, 200 | bis zur Börsengrenze | 3 Jahre nicht möglich; 1m-Daten mit fehlenden Minuten |
| BingX | 2025-08-01 (**~15 Monate**) | `v3/quote/klines`, 1440 | bis zur Börsengrenze | 3 Jahre nicht möglich |
| MEXC | **~30 Tage** | `contract/kline`, ~2000 | bis zur Börsengrenze | nicht möglich |
| Gate | **~7 Tage** (letzte 10 000 Punkte) | `futures/usdt/candlesticks`, 2000 | **nein, jede Abfrage scheitert** (GateIo.Net 4.1.0 schickt `limit` mit `from`/`to`: „cannot be present at the same time“) | über REST nicht möglich |
| CoinEx, BitMart | nicht geprüft (503 bzw. DNS-Fehler aus diesem Netz) | – | – | – |
| WhiteBIT | 2022-10 | `public/kline` | Bibliothek hat keinen gemeinsamen Kerzen-Client (nicht in der App-Börsenliste) | – |

### 2.2 Funding-Historie

| Börse | Paging | Tiefe | Bibliothek |
|---|---|---|---|
| **Binance** | Zeitfilter, 1000 | ≥ 5 Jahre | ok |
| **Bybit** | Zeitfilter, neueste 200 im Bereich | seit 2020-03 | ok (3 Jahre ≈ 17 Seiten, passt unter die App-Grenze von 20 Seiten; 5 Jahre nicht) |
| **BingX** | Zeitfilter, 1000 | seit 2023-01 | ok |
| OKX | Zeit-Cursor | nur ~3 Monate | 0 Zeilen für 1 Jahr |
| Bitget | nur Seitennummer | ~90 Tage (270 Abrechnungen) | seitenbasiert, 0 für 1 Jahr |
| KuCoin | Zeitfilter | seit 2020-10 | **Fehler:** Bibliothek schickt immer `from` = jetzt − 7 Tage → 0 Zeilen für ältere Fenster |
| Gate | Zeitfilter | nur 180 Tage | scheitert darüber |
| MEXC | nur Seitennummer | ~1,5 Jahre | **scheitert:** App schickt von/bis, Client lehnt ab („Time filter is not supported“) |
| HTX | nur Seitennummer | seit 2020-10 | **scheitert** wie MEXC; 3 Jahre bräuchten 66 Seiten (App-Grenze 20) |

### 2.3 Massendaten-Dateien

Für tiefe Historie gibt es öffentliche Monatsdateien.

**Binance** (geprüft 25.10.2026, Dateien geladen und gelesen): `data.binance.vision/data/futures/um/…`. `um` sind die
USDⓈ-M-Futures; `BTCUSDT` ohne Datumszusatz ist der Perpetual (Quartalskontrakte heißen `BTCUSDT_JJMMTT`).
- Monatsdateien (`monthly/`): `klines`, `markPriceKlines`, `indexPriceKlines`, `premiumIndexKlines` in 15 Intervallen
  (1m, 3m, 5m, 15m, 30m, 1h, 2h, 4h, 6h, 8h, 12h, 1d, 3d, 1w, 1mo); dazu `fundingRate`, `trades`, `aggTrades`,
  `bookTicker`. Tagesdateien (`daily/`) für den laufenden Monat, zusätzlich `metrics` (Open Interest, Long/Short) und
  `bookDepth`.
- BTCUSDT 1m ab 2020-01 (REST hat zusätzlich 2019-09 bis 2019-12). Die Monatsdatei erscheint am ~2. des Folgemonats, die
  Tagesdatei am nächsten Morgen (~08:30 UTC); den Rest bis jetzt liefert REST.
- ZIP mit einer CSV; Zeit in ms UTC (Kerzenbeginn); neuere Dateien mit Kopfzeile, ältere (2020) ohne. Je Datei eine
  `.CHECKSUM` (SHA-256, stimmt).
- Größe 1m: ~1,8 MB je Monat (gezippt) → 3 Jahre ≈ 65 MB; 1h: ~37 KB je Monat.
- Funding: `calc_time, funding_interval_hours, last_funding_rate` – das Intervall steht je Abrechnung drin (wichtig für
  Symbole mit 4h- oder 1h-Funding).
- Stichprobe BTCUSDT 2020-01 und 2026-09, NEARUSDT 2026-09: 44 640 bzw. 43 200 Kerzen, keine Lücke; Mark-Preis-Kerzen
  ebenfalls vollständig.
- Die S3-Auflistung (`s3-ap-northeast-1.amazonaws.com/data.binance.vision?prefix=…`) ist veraltet (endet 2025-01), die
  Dateien selbst sind aktuell → Dateinamen nach Muster bilden statt auflisten.

Weitere (nur HTTP 200 geprüft, Inhalt nicht):
- Bybit: `public.bybit.com/kline_for_metatrader4/BTCUSDT/2023/…csv.gz`
- Gate: `download.gatedata.org/futures_usdt/candlesticks_1m/202310/BTC_USDT-202310.csv.gz` – für Gate der einzige Weg zu
  Jahren an 1m-Daten.

Ein Import solcher Dateien wäre um ein Vielfaches schneller als REST (ein Monat = eine Datei).

### 2.4 Befunde mit Handlungsbedarf in der App

1. **Gate:** Kerzen-Abruf über die Bibliothek scheitert immer → Gate für Backtests sperren oder nativ abfragen (dann nur
   ~7 Tage).
2. **KuCoin-Funding:** Bibliothek ignoriert den gewünschten Start → nativ abfragen.
3. **MEXC/HTX-Funding:** seitenbasiert ohne Zeitfilter → ohne Endzeit absteigend blättern oder nativ abfragen; Seitengrenze
   (`MaxFundingPages = 20`) für mehrere Jahre anheben.
4. **OKX:** nativ 300 statt 100 Kerzen je Abfrage → Download ~3× schneller.
5. **Bitget:** bei alten Zeiträumen den immer leeren `candles`-Aufruf überspringen (spart ~1 580 Abfragen für 3 Jahre);
   Fenster auf 90 Tage begrenzen (Abschnitt 1.3).
6. **Datenlücken:** KuCoin liefert bei 1m einzelne fehlende Minuten (keine Null-Volumen-Kerzen) – die Lückenmeldung im
   Ergebnis zeigt das bereits an.

## 3. Grenzen der App für mehrere Jahre

| Punkt | Heute | Für mehrere Jahre |
|---|---|---|
| Zeitraum | höchstens 365 Tage (`BacktestPeriod.MaxDays`, Kalendergrenze) | anheben, z. B. 5 Jahre; Kalender und Chips anpassen |
| Download Bitget 1m | 200 Kerzen je Abfrage, 100 ms Pause zwischen Fenstern | ~2 600 Abfragen je Jahr ≈ 10–15 min je Symbol-Jahr, einmalig (danach Cache, Lücken werden nachgeladen) |
| Platz in `backtest.db` | ~83 Byte je Kerze (Smoketest) | ~45 MB je Symbol-Jahr, 3 Jahre ≈ 130 MB |
| Arbeitsspeicher | `CandleSeries` ~90 Byte je Kerze (decimal-Arrays) | 3 Jahre ≈ 1,6 Mio. Kerzen ≈ 140 MB; Desktop ok, Mobilgeräte knapp |
| Rechenzeit | 30 Tage 221 ms, 365 Tage 1 352 ms (Release, ARCHITEKTUR §7.2) | 3 Jahre ≈ 4 s je Lauf |
| Chart „Zum Zeitraum springen“ | höchstens 20 000 Bars zurück (`RevealMaxBars`) | bei langen Läufen gröberes Intervall wählen |
| Funding | Bitget öffentlich ~90 Tage | für Jahre „Funding konstant“ wählen oder eine Börse mit langer Funding-Historie |

## 4. Empfehlung

1. **Für mehrjährige Backtests Binance oder Bybit** (alternativ HTX): 1m-Kerzen seit 2019/2020, schneller Download
   (~3 min für 3 Jahre), Funding über Jahre verfügbar. Bitget und OKX liefern die Kerzen ebenfalls, aber langsamer und
   ohne Funding-Historie über ~3 Monate hinaus („Funding konstant“ als Ersatz).
2. Bitget-Fenster auf 90 Tage begrenzen (Abschnitt 1.3) – kleiner Eingriff, behebt Backtest und Chart.
3. Zeitraum-Grenze anheben und die Ladezeit im Fortschritt sichtbar machen (Download einmalig, danach Cache).
4. Die Befunde aus Abschnitt 2.4 je nach genutzter Börse beheben; Gate, MEXC, BingX und KuCoin (über ~22 Monate) für
   mehrjährige Backtests nicht anbieten oder mit Hinweis „Historie der Börse reicht nur bis …“.
5. Import der Binance-Monatsdateien (Abschnitt 2.3) – siehe Abschnitt 5.

## 5. Idee: Backtests nur mit Binance-Daten und eigenen Indikatoren

Gemessen: September 2026, Binance-Monatsdatei gegen Bybit-REST (Bybit ist laut Vorschlag in ARCHITEKTUR die erste
Live-Börse). 1 bp = 0,01 %.

| | BTCUSDT | NEARUSDT |
|---|---|---|
| Abweichung Schlusskurs je Minute (Median / p99 / max) | 0,5 / 2,0 / 4,5 bp | 3,9 / 12 / 21 bp |
| Abweichung Tief je Minute (Median / p99 / max) | 0,5 / 2,7 / 13 bp | 3,7 / 14 / 85 bp |
| Minuten mit Tief-Abweichung > 20 bp | 0 von 43 200 | 117 von 43 200 |
| Monats-Tief Binance / Bybit | 74 909,4 / 74 919,6 | 1,826 / 1,823 |
| Funding-Summe (90 Abrechnungen) Binance / Bybit | 0,453 % / 0,390 % | 0,566 % / 0,527 % |

Bei NEAR entspricht 1 Tick (0,001) etwa 2–5 bp; der Median ist also rund ein Tick.

**Bewertung:**
- Kurse: Für BTC praktisch gleich. Bei Altcoins im Mittel ~1 Tick, einzelne Dochte bis ~0,85 %. Bei Nachkauf-Abständen von
  1–3 % und TP ab 0,5 % ändert das die Rangliste des Optimierers kaum; einzelne Füllungen genau an einer Grenze können
  anders ausfallen.
- Funding: 7–16 % Unterschied, gleiche Richtung. Bei 10x Hebel und voller Position ~0,4–0,6 % der Marge je Monat.
- Vorteile: eine Datenquelle, schnell (Massendateien), lückenlos, unveränderlich (Checksummen → wiederholbare Läufe),
  Funding über Jahre, dazu Mark-Preis-Kerzen. Börsen liquidieren auf dem Mark-Preis; `SimulatedVenue` prüft die
  Liquidation heute auf den normalen Kerzen – mit Mark-Kerzen wäre das realistischer (Dochte im Last-Preis lösen dann
  keine Liquidation aus, die es live nicht gegeben hätte).
- Grenzen: Symbole, die es auf Binance nicht gibt oder die dort später gelistet wurden. Handelsregeln (Tick,
  Mengenschritt, Hebel- und Wartungsmargen-Stufen) und Gebühren gelten je Börse → mit Binance-Kursen, aber den Regeln und
  Gebühren der Live-Börse rechnen und das im Ergebnis ausweisen („Kurse: Binance, Regeln: Bybit“).
- Eigene Indikatoren: beliebig lange Historie, keine Abhängigkeit von TradingView (Grenzen, Nutzungsbedingungen), Backtest
  und Live rechnen gleich (E1). Vorhanden in `CryptoManager.Net.Indicators`: EMA, DEMA, RSI, MACD-Prüfungen, VWAP
  (periodisch, ATH-verankert). Höhere Intervalle aus 1m bilden (nur geschlossene Kerzen) oder die 1h/4h-Dateien direkt
  nutzen (Aufwärmphase über Jahre in wenigen KB). Wellenanker entfällt bzw. nur als Annäherung über den offenen WaveTrend
  ([RECHERCHE_TradingView-Indikatordaten.md](RECHERCHE_TradingView-Indikatordaten.md)).

**Entschieden 25./26.10.2026:** Backtest und Optimierer nehmen **immer** Binance-Kerzen, **nur aus den
Zip-Dateien**, für jede gewählte Börse; Regeln und Gebühren von der gewählten Börse; Liquidation auf dem Mark-Preis.
Eine Gegenprobe mit Kursen anderer Börsen gibt es nicht (die Empfehlung unten ist insoweit überholt). Umsetzung über
die Prompts D1–D3 in
[CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md](CLAUDE_CODE_PROMPTS_Datenbasis-Optimierer-Indikatoren.md).

**Stand 26.10.2026:** D1 umgesetzt – Binance-Konfigurationen rechnen nur mit Zip-Daten (Zeitraum bis 5 Jahre, gemessen
in ARCHITEKTUR §7.1 „Nachtrag D1“ und SMOKETEST_Backtestdaten.md). Stichprobe Zip gegen Binance-REST: identisch. Neu
gemessen: Jede Anfrage an data.binance.vision wartet ~0,7 s auf das erste Byte, daher werden 6 Dateien parallel geladen.

**Empfehlung:** Tragfähig. Binance als Standard-Datenquelle für Backtest und Optimierer; die übrigen Börsen nur noch für
kurze Gegenproben auf der Live-Börse (z. B. letzte 30 Tage). Nötig wären: Import der Monats- und Tagesdateien (Kerzen,
Funding, optional Mark-Preis) in `backtest.db`, REST nur für den laufenden Tag; Regeln und Gebühren der Live-Börse
wählbar; Indikator-Bedingungen nur auf Basis von `CryptoManager.Net.Indicators`.
