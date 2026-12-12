# Smoke-Test: Backtest-Marktdaten (DCA-2 / P3)

Prüft den Perpetual-Datenpfad gegen die echten öffentlichen Börsen-APIs: `ExchangePerpMarketDataSource` (CryptoClients.Net) und `BacktestDataStore` (`backtest.db`). Es braucht keinen API-Key und keinen CryptoManager.Net-Server.

## Ablauf

Der Test läuft am einfachsten als kleine Konsolen-App. Sie bindet `CoinMonsterMaui.Net/Data/BacktestDataStore.cs` per `<Compile Include=…>` ein und referenziert `CryptoManager.Net.Trading`, `CryptoManager.Net.Bots` und `Microsoft.Data.Sqlite`. Der Store hängt bewusst nur von Datenpfad und Datenquelle ab, nicht von MAUI-Typen.

| # | Schritt | Erwartung |
|---|---|---|
| 1 | `ResolveWatchlistSymbolAsync("Bybit-BTC-USDT")` | `BTCUSDT`, Tick 0.1, Mengen-Schritt 0.001, Mindestmenge 0.001, Mindest-Notional 5, Max. Hebel gesetzt, MMR aus dem Bybit-Risk-Limit |
| 2 | `ResolveWatchlistSymbolAsync("Bybit-PEPE-USDT")` | `MarketDataException` „PEPE/USDT ist auf Bybit nicht als Perpetual verfügbar.“ (nur `1000PEPEUSDT` existiert, es wird nicht geraten) |
| 3 | `EnsureRangeAsync` für die letzten 30 Tage, 1m, nach 10 Fenstern abbrechen | `OperationCanceledException`; genau 10 vollständige Fenster gespeichert (10 × 999 Kerzen) |
| 4 | `EnsureRangeAsync` erneut | lädt nur die restlichen Fenster; danach 43 200 Kerzen, `Gaps` leer |
| 5 | `EnsureRangeAsync` ein drittes Mal | 0 Fenster, also kein Request an die Börse |
| 6 | `EnsureFundingRangeAsync` für 30 Tage | ca. 90 Funding-Punkte (8-h-Rhythmus) |
| 7 | `EnsureRangeAsync` 1h vom 01.01.2020 bis 30.04.2020 | Listing-Erkennung über Tageskerzen; Hinweis „Daten erst ab 25.03.2020 … UTC verfügbar.“ |
| 8 | `ResolveWatchlistSymbolAsync("OKX-BTC-USDT")`, 1 Tag laden | `BTC-USDT-SWAP`, Mengen in BTC umgerechnet (Kontraktgröße 0.01), Seitengröße 100; 1 440 Kerzen ohne Lücke |
| 9 | `GetSymbolInfoAsync("Bitget", "BTCUSDT")` | Tick 0.1 (nicht 1) |
| 10 | `GetStorageInfoAsync`, `DeleteSymbolAsync` | Belegung je Symbol; nach dem Löschen ist das Symbol weg |

## Ergebnis 2026-10-23 (durchgeführt von Claude Code, Windows, öffentliche APIs)

| # | Ergebnis |
|---|---|
| 1 | ✅ `BTCUSDT`: Tick 0.10, Mengen-Schritt 0.001, Mindestmenge 0.001, Mindest-Notional 5, Max. Hebel 150, MMR 0.0033 (unterste Bybit-Risk-Limit-Stufe), keine Annahmen nötig |
| 2 | ✅ Fehlermeldung wie erwartet |
| 3 | ✅ Abbruch nach 10/44 Fenstern (6.3 s inkl. Client-Start), 9 990 Kerzen gespeichert |
| 4 | ✅ 34 Fenster nachgeladen (14.1 s); 43 200 Kerzen, 0 Lücken; Laden aus SQLite 62 ms |
| 5 | ✅ 0 Fenster |
| 6 | ✅ 90 Funding-Punkte |
| 7 | ✅ Erste Stunde 25.03.2020 10:00 UTC, Hinweis gesetzt; nur 1 Stunden-Fenster statt des ganzen Zeitraums |
| 8 | ✅ `BTC-USDT-SWAP`: Mengen-Schritt 0.0001 BTC, Mindestmenge 0.0001 BTC, Max. Hebel 100; Annahmen „Kontraktgröße 0.01 …“ und „MMR unbekannt – 1 %“; 1 440 Kerzen, 0 Lücken; Schlusskurs um ca. 3 USDT vom Bybit-Kurs verschieden (plausibel) |
| 9 | ✅ Tick 0.1 |
| 10 | ✅ Belegung ca. 83 Byte je 1m-Kerze; 365 Tage 1m sind also ca. 45 MB je Symbol. Löschen funktioniert. |

**Erkenntnisse aus der Probe der Live-APIs** (auch im Code dokumentiert, `ExchangePerpMarketDataSource`):
- Bybit behandelt das Ende eines Kerzen-Requests exklusiv (Start…Start+999 min liefert 999 Kerzen). Die Fensterregel „höchstens Seitengröße − 1 Intervalle“ funktioniert für inklusive und exklusive Enden.
- Die Seitengrößen sind sehr unterschiedlich: Bybit/Binance/Bitget/BingX 1000, OKX 100, Kucoin 200, GateIo/Mexc 2000.
- Bitget verlangt `ProductType`, GateIo `SettleAsset` als Börsenparameter.

**Nachtrag P8 (25.10.2026), Bitget nachgemessen** – der Smoketest oben hatte nur aktuelle Zeiträume:
- Endpunkt `candles` (den die SharedApis nutzen): 1m nur ~31 Tage zurück; Start **exklusiv**, Ende inklusiv (Start 08:00 → erste Kerze 08:01). Endpunkt `history-candles`: 1m > 400 Tage, Start inklusiv, Ende exklusiv, höchstens 200 Kerzen je Abfrage. `ExchangePerpMarketDataSource` ergänzt fehlende Fensteranfänge aus `history-candles`.
- Tageskerzen beginnen um 16:00 UTC (Mitternacht UTC+8) – relevant für die Listing-Erkennung im Store.
- Funding-Historie: nur Seiten (neueste zuerst, 100 je Seite), öffentlich höchstens 270 Abrechnungen (~90 Tage).
- Juli 2026 (BTCUSDT, 1m): vorher 0 Kerzen, jetzt 44 640 in 45 Fenstern (~80 s Download); Funding ab 27.07.2026.

Im MAUI-App-Kontext (DI, `/bots`-Seite) wird der Store ab P6 benutzt. Dort ist der Test dann als Teil der Abnahme von Stufe 1 (P8) erneut vom User auszuführen.

## Nachtrag D1 (26.10.2026): Binance-Archiv (Zip-Dateien), live in der App

Durchgeführt von Claude Code in der laufenden App (`/bots`, Börse Binance, Long 10x, Standard-Konfiguration).

| # | Schritt | Ergebnis |
|---|---|---|
| 1 | Börse Binance wählen | ✅ Fußzeile „Kerzen: Binance-Archiv bis 25.10.2026“ (neueste Tagesdatei; heute 26.10.) |
| 2 | BTCUSDT „3J“, erster Lauf (Download) | ✅ 27.10.2023–25.10.2026, 1 576 800 Kerzen (= 1 095 × 1 440, keine Lücke), Simulation 7,9 s; gespeichert 1 614 240 Kerzen (Oktober 2023 als ganzer Monat) und 3 363 Funding-Punkte (Monate aus Zip, Oktober 2026 per REST) |
| 3 | denselben Lauf wiederholen | ✅ „aus Speicher“, kein Download |
| 4 | ETHUSDT „1J“ (noch nacheinander geladen) | 37 Dateien ≈ 66 s, Listing-Suche ≈ 8 s, Funding 13 Monate ≈ 15 s – Grund für das parallele Laden. Die Seite blieb bedienbar (keine Long Tasks im Browser). |
| 5 | SOLUSDT „3J“, nach 6/61 Dateien abbrechen | ✅ „Backtest abgebrochen.“, keine Fehlerleiste |
| 6 | SOLUSDT „3J“ erneut | ✅ setzt fort: 54 Dateien in ~17 s (6 parallel), Funding 37 Monate ~4,5 s, Lesen ~3 s, Simulation 7,8 s – gesamt 36 s |
| 7 | BTCUSDT „5J“ | ✅ 26.10.2021–25.10.2026, 2 629 440 Kerzen; 24 neue Monate ~16 s; Arbeitsspeicher der App ~400 MB → ~1 GB |
| 8 | 3-Jahres-Lauf in Ergebnisansicht und Vergleich | ✅ Kurven mit 2 002 statt ~26 000 Punkten; Hinweis „Der Zeitraum passt bei diesem Intervall nicht ganz in den Chart …“ auf 4h |
| 9 | Stichprobe Zip gegen Binance-REST (1m, OHLC) | ✅ BTCUSDT 24.10.2026 und SOLUSDT 20.10.2026: je 1 440 von 1 440 Minuten identisch |

Zum Nachtesten: Die Testläufe (BTCUSDT/ETHUSDT/SOLUSDT Long 10x, Binance) liegen in bots.db; das Archiv belegt in backtest.db
eigene Zeilen „Binance-Archiv“ („Daten verwalten“ → löschen, um den Download erneut zu messen).

## Nachtrag D2 (26.10.2026): Binance-Kerzen für jede Börse, live in der App

| # | Schritt | Ergebnis |
|---|---|---|
| 1 | Bitget NEARUSDT wählen | ✅ Fußzeile „Kerzen: Binance NEARUSDT (Archiv) bis 25.10.2026“ (Preisprüfung bestanden) |
| 2 | Bybit BTCUSDT „3J“ | ✅ 1 576 800 Kerzen aus dem Archiv (kein Download nötig), „Kurse: Binance BTCUSDT (Archiv) · Regeln/Gebühren: Bybit“, Taker 0,055 %, keine Hinweise auf unbekannten Hebel/MMR |
| 3 | Chart nach dem Lauf | ✅ Streifen „Chart: Kerzen von Binance BTCUSDT – wie im Backtest“, Chart-Symbol bleibt `Bybit-BTC-USDT`, Panel bei Bybit; 4h-Abdeckung von Binance wurde aktualisiert |
| 4 | Marge ändern | ✅ Streifen weg, Chart wieder 401 Bybit-Kerzen |
| 5 | Bitget PEPEUSDT | ✅ „PEPEUSDT gibt es auf Binance nur als 1000PEPEUSDT (anderer Preis-Faktor) – Backtest nicht möglich.“, Knopf „Backtest“ gesperrt |
| 6 | Alten Bitget-Lauf (NEARUSDT, vor D2) öffnen | ✅ „Kurse und Regeln: Bitget“, kein Streifen, Chart auf Bitget |
| 7 | Vergleich neuer Bybit-Lauf / alter Bitget-Lauf | ✅ Zeile „Kurse / Regeln“ mit beiden Angaben |
| 8 | Bitget 4h-Chart in die Vergangenheit ziehen | ✅ 1 201 Kerzen ab 09.04.2026 (vorher scheiterte jedes Fenster > 90 Tage mit 40017) |

## Nachtrag D3 (26.10.2026): Mark-Preis-Kerzen, live in der App

| # | Schritt | Ergebnis |
|---|---|---|
| 1 | Binance SOLUSDT „3J“ (Last-Kerzen schon vorhanden) | ✅ „Lade Binance-Mark-Preis … 0/61“, 61 Dateien ~22 s, Simulation 9,8 s; Annahmen „Liquidation am Mark-Preis“; Hinweis „Mark-Preis fehlte für 1442 Kerzen“ |
| 2 | Ursache der 1 442 Minuten | Binance' Monatsdatei `markPriceKlines` Juni 2026 enthält den 29.06. nicht, die Tagesdatei schon; 12.08.2024 10:02–10:03 fehlt auch in der Tagesdatei → Nachladen fehlender Tage eingebaut |
| 3 | „Daten verwalten“: Zeile „Binance-Archiv-Mark SOLUSDT“ löschen, Lauf wiederholen | ✅ neu geladen, nur noch „Mark-Preis fehlte für 2 Kerzen“ |
| 4 | Vergleich alter SOL-Lauf (Last) mit neuem (Mark) | ✅ Zeile „Liquidation geprüft: Liquidation am Mark-Preis / … am Last-Preis“; min. Abstand 8,66 % / 8,05 % |
| 5 | Docht-Vergleich Last gegen Mark (DOGEUSDT Short 20x, Start 07.06.2024 17:55) | mit der Bots-Bibliothek gerechnet (Probe-Programm, gleiche Archivquelle): Isolated Last liquidiert −53,16 %, Mark +45,32 % (siehe ARCHITEKTUR §7.4 „Nachtrag D3“) |
