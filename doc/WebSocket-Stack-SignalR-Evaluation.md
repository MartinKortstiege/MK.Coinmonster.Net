# WebSocket-Stack: mögliche Umstellung auf SignalR

Stand: 2026-09-20 — **offen, keine Entscheidung getroffen**

## Betroffener Umfang

**Umzustellen wäre:** alles im Namespace `CryptoManager.*` und `CoinMonster*` —
also der Server, die Blazor-Web-UI und die MAUI-App.

**Ausdrücklich nicht betroffen:** `Mko.CryptoSeeker.*`. Der Cryptoseeker ist eine
reine POC-Anwendung und wird nie produktiv eingesetzt. Sein
`CryptoManagerWebSocketClient` darf so bleiben, wie er ist; eine Umstellung dort wäre
verschwendete Arbeit.

**Ebenfalls nicht betroffen:** die TradingView-Anbindung (siehe
[TradingView-Indikatoren-POC-Plan.md](TradingView-Indikatoren-POC-Plan.md)). SignalR
ist kein Transport, sondern ein Protokoll *auf* WebSockets und setzt einen
SignalR-Server auf der Gegenseite voraus. TradingView betreibt keinen — dort ist
`ClientWebSocket` mit deren eigenem `~m~`-Framing die einzige Möglichkeit. Diese
Entscheidung ist von der hier beschriebenen völlig unabhängig.

## Ist-Zustand

Kein SignalR im Repository. Der Stack ist vollständig handgeschrieben:

| Stelle | Umfang | Aufgabe |
|--------|--------|---------|
| `CryptoManager.Net/Program.cs:317` | — | `app.UseWebSockets`, KeepAlive 30 s / Timeout 10 s |
| `CryptoManager.Net/Websockets/WebsocketManager.cs` | 607 Zeilen | Endpunkt `/ws`, eigenes Nachrichtenformat (`Action`/`Id`), Abos für Ticker, Trades, OrderBook und Userdaten |
| `CryptoManager.Net.UI/Services/Stream/StreamService.cs` | 392 Zeilen | Blazor-Client, `ClientWebSocket`, Resubscribe nach Reconnect |
| `Mko.CryptoSeeker.Services.CryptoManagerClient/CryptoManagerWebSocketClient.cs` | 190 Zeilen | zweiter Client (POC, bleibt) |

Der Stack funktioniert und hat bereits Resubscribe-Logik nach Verbindungsabbruch.

## Konkrete Schwächen gegenüber SignalR

- **`StreamService.cs:134` wartet fest 5 Sekunden** zwischen Verbindungsversuchen —
  kein exponentielles Backoff, kein Jitter. Bei einem längeren Serverausfall versuchen
  es alle Clients im Gleichtakt erneut.
- **Reconnect-Logik existiert doppelt** (Blazor-UI und CryptoSeeker-Client), leicht
  unterschiedlich implementiert. Zwei Stellen, die auseinanderdriften können.
- **Breite `catch (Exception)`-Blöcke** an mehreren Stellen: ein Protokollfehler ist
  von einem Netzwerkabriss nicht zu unterscheiden.
- **Kein Transport-Fallback.** Werden WebSockets unterwegs blockiert (Firmennetze,
  manche Proxies), gibt es keinen Weg zurück auf Server-Sent Events oder Long Polling.
  Das ist der Punkt, an dem SignalR im Feld tatsächlich rettet.

Was SignalR mitbrächte: automatischer Reconnect mit konfigurierbarem Backoff
(`WithAutomaticReconnect`), Transport-Fallback, Ping/Keep-alive in beide Richtungen,
Serialisierung (JSON oder MessagePack), Hub-Methoden statt eigenem Dispatch, Gruppen
und gezielte Sends.

Wichtig zur Einordnung: **auf Transportebene ist SignalR nicht stabiler** — es benutzt
dieselben WebSockets. Der Gewinn liegt in den fertigen Bausteinen drumherum.

## Empfohlenes Vorgehen

1. **Erst messen.** Treten im Betrieb tatsächlich Verbindungsabbrüche auf, und wo —
   Blazor-UI, MAUI-App, beides? Ohne Befund wäre eine Migration eine Lösung auf der
   Suche nach einem Problem.
2. **Falls ja, zuerst die billigen Treffer:** exponentielles Backoff mit Jitter statt
   der festen 5 Sekunden, und die doppelte Reconnect-Logik in eine gemeinsame Klasse
   ziehen. Schätzung: ein halber Tag, deckt den häufigsten Fall ab.
3. **SignalR erst dann,** wenn Transport-Fallback gebraucht wird oder der eigene Stack
   durch weitere Topics unübersichtlich wird. Aufwand: Server-Manager plus Clients,
   realistisch mehrere Tage.
