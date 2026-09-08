# Feature: Gemeinsames Server-Backend (Crypto Seeker ↔ CryptoManager.Net)

**Betrifft:** CryptoManager.Net (Server) und Crypto Seeker (MAUI-App, Console).
Zugehörige Dokumente: `ARCHITEKTUR_CryptoSeeker_CryptoManager_Integration.md`, `CLAUDE_CODE_PROMPTS_CryptoSeeker_Umbau.md`.

## 1. Feature-Beschreibung

Der CryptoManager.Net-Server wird das gemeinsame Backend beider Applikationen. Der Crypto Seeker gibt seine eigene Serverkomponente auf: direkte Exchange-Anbindungen (Binance/Bybit/Bitget/OKX-Clients), lokale API-Key-Verwaltung und eigene Socket-Verbindungen entfallen. Stattdessen konsumiert der Seeker Marktdaten, Konto-Daten und Order-Funktionen über die REST- und WebSocket-API des CryptoManager-Servers.

**Ausdrücklich erhalten bleibt** der lokale JSON-Candle-Cache des Seekers (`RepositoryService`) samt `SymbolDataService`-Logik — der Geschwindigkeitsvorteil beim Backtesten und der Offline-Modus sind Kernanforderungen. Nur die Nachlade-Quelle für fehlende Kerzen wechselt von „Binance direkt" auf den Server.

Nutzenversprechen: eine einzige Stelle für API-Keys und Exchange-Zugriffe (22 Börsen statt 4), zentrales Rate-Limit-Management, weniger Wartung (eine Exchange-Anbindung statt zwei), identische Datenbasis für Trading-UI und Analyse-Tool.

## 2. Abgrenzung

- Kein Umzug der Backtest-Engine, Indikatoren oder Bot-Logik auf den Server (eigene Features, siehe Bot-Framework).
- Die CryptoManager-UI bleibt unverändert; der Server wird nur additiv erweitert (Klines-Endpoint).
- Multi-User: Der Seeker meldet sich als normaler CryptoManager-User an; Mandantentrennung liefert der Server.

---

## 3. User Stories

### SI-1 — Historische Kerzendaten vom Server beziehen
**Als** Seeker-Anwender **möchte ich** historische OHLCV-Daten (Klines) über den CryptoManager-Server laden können, **damit** der Seeker keine eigene Exchange-Anbindung mehr braucht.

Akzeptanzkriterien:
1. Neuer Endpoint `GET /Klines?symbolId&interval&startTime&endTime&limit` liefert Kerzen für alle vom Server unterstützten Börsen (Intervalle mind. 1m/5m/15m/1h/4h/1d).
2. Zeitbereiche über dem Exchange-Limit pro Request werden serverseitig gepaged; Ergebnis lückenlos, aufsteigend sortiert, dedupliziert.
3. Ungültige Symbol-Id/Intervall → sprechender API-Fehler; Limit default 500, max 5000.
4. Bestehende Server-Endpoints und die CryptoManager-UI bleiben unverändert.
*→ Prompt 1 im Prompt-Dokument.*

### SI-2 — Seeker-API-Client mit Login
**Als** Seeker-Anwender **möchte ich** mich im Seeker mit meinem CryptoManager-Konto anmelden, **damit** alle Server-Funktionen (Konto, Orders, Marktdaten) unter meiner Identität laufen.

Akzeptanzkriterien:
1. Login-Maske (E-Mail/Passwort) mit Fehleranzeige; Tokens im MAUI SecureStorage, nie in Konfigurationsdateien.
2. Automatischer Token-Refresh (Refresh-Cookie); bei endgültigem 401 Rückleitung zum Login.
3. Console-App authentifiziert sich über Umgebungsvariablen.
4. Das Client-Projekt kapselt REST (typisierte Methoden, `ApiResult<T>`-Envelope) und das WebSocket-Protokoll des Servers (Subscribe/Unsubscribe/Authenticate, Reconnect + Resubscribe).
5. Symbol-Mapping `ETHUSDT`+Exchange ⇄ `Binance-ETH-USDT` ist getestet.
*→ Prompt 2.*

### SI-3 — Lokaler Candle-Cache bleibt, Quelle wechselt
**Als** Seeker-Anwender **möchte ich**, dass Backtests weiterhin primär aus dem lokalen JSON-Cache laufen und nur fehlende Zeitbereiche vom Server nachgeladen werden, **damit** die Backtest-Geschwindigkeit und der Offline-Modus erhalten bleiben.

Akzeptanzkriterien:
1. Bei vollständigem lokalem Cache erfolgt **kein** Server-Aufruf (testbar per Mock).
2. Fehlende Bereiche werden über `/Klines` geladen, gemerged und lokal gespeichert; Indikator-/Check-Berechnung unverändert.
3. `IsOfflineMode = true` funktioniert komplett ohne Server und ohne Login.
4. Balances, Orders, Trades, Preise und Ticker-Subscriptions laufen über die Server-API; das Verhalten der bestehenden UI-Seiten ändert sich nicht.
5. Bekannter Bug wird mitbehoben: Selbstzuweisung im `BackTestService`-Konstruktor.
*→ Prompt 3.*

### SI-4 — Umstellung der App-Komposition
**Als** Entwickler **möchte ich** die DI-Registrierung von Exchange-Clients auf den Server-Client umstellen, **damit** MAUI-App und Console ohne Exchange-Pakete starten.

Akzeptanzkriterien:
1. `MauiProgram.cs`/Console registrieren den CryptoManager-Client statt Binance/OKX/Bybit/Bitget.
2. `AppConfiguration` enthält Server-URL statt API-Keys (`ApiCredentials` obsolet, Datei bleibt lesbar).
3. App startet im Offline-Modus ohne Server; mit Server: Login → Watchlist/Charts laden Daten.
*→ Prompt 4.*

### SI-5 — Rückbau der alten Exchange-Anbindung
**Als** Entwickler **möchte ich** alle nicht mehr benötigten Exchange-Clients, Contracts und NuGet-Pakete entfernen, **damit** die Codebasis wartbar bleibt und keine toten Pfade enthält.

Akzeptanzkriterien:
1. `RestClients/`, `SocketClients/`, alte `SpotDataService`-Implementierung und referenzlose Exchange-Contracts sind gelöscht.
2. Binance.Net/Bybit.Net/Bitget/OKX-Pakete sind aus allen csproj entfernt; keine CryptoExchange.Net-Typen mehr in Contracts/DomainModel.
3. Alle Tests laufen grün; toter Code (z. B. „Checks - Copy.cs") ist entsorgt.
*→ Prompt 5.*

### SI-6 — End-to-End-Verifikation
**Als** Anwender **möchte ich** einen dokumentierten Nachweis, dass Backtest-Ergebnisse nach dem Umbau unverändert sind und Live-Daten funktionieren, **damit** ich dem neuen Unterbau vertrauen kann.

Akzeptanzkriterien:
1. Dokumentierte E2E-Checkliste: Klines-Paging, Cache-Hit ohne Servercall, Backtest-Kennzahlen identisch zu Vergleichslauf, Ticker-Subscription inkl. Reconnect, Konto-Daten mit Testnet-Keys.
2. Automatisierbare Schritte sind automatisiert; manuelle klar markiert.
*→ Prompt 6.*
