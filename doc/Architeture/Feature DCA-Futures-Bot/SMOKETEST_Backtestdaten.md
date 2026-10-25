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
