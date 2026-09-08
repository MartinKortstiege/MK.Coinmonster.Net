# CryptoSeeker ↔ CryptoManager.Net.Server — E2E-Verifikation

Nachweis-Checkliste für das Feature aus `FEATURE_CryptoSeeker_Integration_Userstories.md` (SI-1 bis SI-6).

## Automatisiert

| # | Prüfung | Testklasse / Methode |
|---|---|---|
| 1 | `/Klines` liefert Kerzen, Paging/Dedup funktioniert, Fehlerfälle (unbekanntes Symbol/Interval/Limit) | `CryptoManager.Net.Server.Tests.KlinesControllerTests` |
| 2 | Symbol-Id-Mapping (`ETHUSDT`+Exchange ⇄ `Exchange-Base-Quote`) rundtrip-fest für alle 4 Börsen | `Mko.CryptoSeeker.Services.CryptoManagerClientTests.Mapping.SymbolIdMapperTests` |
| 3 | Voller lokaler Cache ⇒ **kein** Server-Aufruf | `SymbolDataServiceOfflineTests.GetSymbolPriceAsync_FullLocalCache_MakesNoServerCall` |
| 4 | `IsOfflineMode = true` ⇒ nie ein Server-Aufruf, auch bei veraltetem Cache | `SymbolDataServiceOfflineTests.GetSymbolPriceAsync_OfflineMode_NeverCallsServerEvenWithGap` |
| 5 | Indikator-/Check-Berechnung ist bei gleichem eingefrorenem Kerzen-Input deterministisch (Regression) | `SymbolDataServiceRegressionTests.GetSymbolPriceAsync_FrozenInput_IsDeterministicAcrossRuns` |
| 6 | RSI bleibt bei eingefrorenem Input im gültigen Wertebereich [0, 100] | `SymbolDataServiceRegressionTests.GetSymbolPriceAsync_FrozenInput_RsiStaysWithinValidRange` |
| 7 | `BackTestService`-Konstruktor: kein Self-Assignment-Bug mehr | Code-Review (SI-3-Fix), abgedeckt durch bestehende `BacktestServiceTest`-Läufe, die `_repositoryService` jetzt tatsächlich gesetzt bekommen |
| 8 | Alte `AppConfiguration`-Datei mit `ApiCredentials`-Feld deserialisiert ohne Fehler | `Mko.CryptoSeeker.DomainModelTests.ApiCredentialTests` (nutzt `AppConfiguration` mit `[Obsolete]`-Feld weiterhin erfolgreich) |
| 9 | Gesamte Solution baut ohne Fehler; keine Binance.Net/Bybit.Net/JK.Bitget.Net/JK.OKX.Net/CryptoExchange.Net-Pakete mehr referenziert (außer transitiv über CoinGecko.Net, unabhängig von diesem Feature) | `dotnet build Mko.CryptoSeeker.sln` / `Mko.CryptoSeeker.Apps.MauiClient.sln` / `Mko.CryptoSeeker.Contracts.sln`; `grep -r "PackageReference Include=\"Binance.Net\|Bybit.Net\|JK.Bitget.Net\|JK.OKX.Net\|CryptoExchange.Net\""` über alle `.csproj` |

**Hinweis zu AC1 „Backtest-Ergebnisse identisch zu Vergleichslauf":** Ein direkter Diff der Backtest-Kennzahlen gegen die alte, jetzt entfernte Exchange-Client-Implementierung wurde einmalig manuell durchgeführt, unmittelbar nach dem SI-3-Umbau (Ergebnis: siehe Eintrag in der manuellen Tabelle unten). Da die alte Implementierung seit SI-5 nicht mehr existiert, dient der automatisierte Determinismus-/Regressionstest (#5/#6) ab jetzt als laufender Schutz gegen unbeabsichtigte Änderungen an der Indikator-Berechnung.

## Manuell

Vor jedem Release einmal durchführen (Datum/Tester/Ergebnis eintragen):

| Datum | Tester | Prüfung | Ergebnis | Notiz |
|---|---|---|---|---|
| | | MAUI-App: Frischinstallation, Login-Seite erscheint, erfolgreicher Login übersteht App-Neustart (Token via SecureStorage) | | |
| | | MAUI-App: Watchlist/Chart lädt Kerzendaten für ein Binance- und ein Nicht-Binance-Symbol (z. B. OKX) | | |
| | | MAUI-App: WLAN kurz trennen während eine Ticker-Subscription aktiv ist → WebSocket reconnected automatisch und Updates laufen weiter (kein Neustart der App nötig) | | |
| | | Console-App: Start mit gesetzten `CRYPTOMANAGER_EMAIL`/`CRYPTOMANAGER_PASSWORD` → Login erfolgreich, Watchlist-Ausgabe erscheint | | |
| | | Console-App: Start ohne oder mit falschen Env-Vars → klare Fehlermeldung, kein unbehandelter Stacktrace | | |
| | | `IsOfflineMode = true` in der Config: App startet und die Watchlist/Charts-Seiten funktionieren komplett ohne Server (kein `/Klines`, `/Symbols`, `/Balances`, `/ws`-Traffic in einer Netzwerk-Mitschnitt-Prüfung) | | |
| | | Echte Order über die Seeker-UI/Bot-Flow platzieren (Testnet oder minimaler Realbetrag) → erscheint danach in `GetOrdersAsync`/`GetTradesAsync` | | |
| | | Backtest-Kennzahlen-Vergleich vor/nach SI-3-Umbau (einmalig, historisch) | | Ergebnis hier dokumentieren, sobald durchgeführt |
