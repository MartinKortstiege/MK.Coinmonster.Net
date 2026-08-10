# API-Exceptions: Stellen, an denen nicht die generische SharedApi genutzt wird

Dieses Dokument listet alle Stellen im Copytrading-Code, an denen **nicht** die exchange-agnostische
`CryptoExchange.Net.SharedApis`-Schicht verwendet wird, sondern entweder direkt der native Bybit-Client
angesprochen wird, oder die SharedApi nur über Bybit-spezifische `ExchangeParameters`/Optionen nutzbar ist.

Ziel: Wenn `CryptoExchange.Net`/`Bybit.Net` diese Lücken irgendwann in der generischen SharedApi schließen
(z. B. per Upstream-PR oder neuer Paketversion), lässt sich hier gezielt nachvollziehen, welcher Workaround
dadurch überflüssig wird und wieder auf die einheitliche, börsenunabhängige API zurückgebaut werden kann.
Aktuell ist die App ohnehin praktisch Bybit-only im Einsatz - die Unterscheidung "SharedApi vs. nativ" wird
erst relevant, sobald eine zweite Börse fürs Copytrading angebunden wird.

## 1. Echte Bypässe: nativer Bybit-Client statt SharedApi

Diese Stellen rufen `_client.Bybit.V5Api...` direkt auf, weil die SharedApi die benötigte Fähigkeit **gar
nicht** abbildet (kein Feld, kein Parameter) - keine Frage von Konfiguration, sondern eine echte Lücke im
gemeinsamen Modell.

### 1.1 `SdkChildTradingClient.PlaceMarketOrderAsync` - Slippage-Toleranz für Market-Orders

- **Datei**: `CryptoManager.Net.Server/CryptoManager.Net/Copytrading/SdkChildTradingClient.cs`
- **Was fehlt in der SharedApi**: `PlaceFuturesOrderRequest` hat kein Feld für Bybits
  `slippageToleranceType`/`slippageTolerance` (native Parameter von `/v5/order/create`, nur für
  Market-Orders). Bybit lehnt Market-Orders sonst mit einer undokumentierten Standardtoleranz ab, wenn die
  geschätzte Ausführung zu weit vom aktuellen Preis abweicht (live bestätigt: `LINKUSDT`/`NEARUSDT`, Fehler
  `30208 "order price is higher/lower than the maximum/minimum buying/selling price"`).
- **Workaround**: Für Bybit wird `_client.PlaceFuturesOrderAsync(...)` komplett übersprungen und stattdessen
  `_client.Bybit.V5Api.Trading.PlaceOrderAsync(..., slippageToleranceType: SlippageToleranceType.Percentage,
  slippageTolerance: 5m, ...)` aufgerufen.
- **Würde entfallen, wenn**: `PlaceFuturesOrderRequest`/`IFuturesOrderRestClient` um ein optionales
  Slippage-Toleranz-Feld erweitert würde, das der Bybit-Adapter dann selbst durchreicht.
- Details/Herleitung: siehe IMPROVEMENTS.md, "Bybit Market orders were rejected by Bybit's own slippage
  protection".

### 1.2 `SdkChildTradingClient.GetPositionModeAsync` - Position-Modus für ein Symbol, das bereits beidseitig (Hedge) gehalten wird

- **Datei**: dieselbe, `GetPositionModeAsync`
- **Was ist kaputt, nicht nur fehlend**: hier liegt kein fehlendes SharedApi-Feld vor, sondern ein Bug in
  Bybit.Net 6.13.0s eigener SharedApi-Implementierung selbst (nicht in unserem Code): die interne
  `IPositionModeRestClient.GetPositionModeAsync` fragt `Trading.GetPositionsAsync(category, symbol, limit:
  1, ...)` ab und ruft danach `result.Data.List.Single()` auf - in der Annahme, `limit: 1` liefere garantiert
  höchstens eine Zeile zurück. Sobald der Child-Account für dieses Symbol bereits **beide** Seiten
  (Long UND Short, Hedge-Modus) hält, liefert Bybits API trotzdem beide Positionszeilen zurück (ignoriert das
  Limit für gepaarte Hedge-Positionen) - `.Single()` wirft dann `"Sequence contains more than one element"`.
  Live bestätigt (per Reflection gegen den exakt installierten Bybit.Net-6.13.0-Quellcode nachvollzogen):
  `MASKUSDT`, Child hatte bereits beide Seiten synchronisiert - jeder weitere `GetPositionModeAsync`-Aufruf
  für dieses Symbol (manueller Sync **und** der automatische Copy-Pfad über
  `ResolveOrderPositionSideAsync`) crashte reproduzierbar.
- **Workaround**: `_client.Bybit.V5Api.Trading.GetPositionsAsync(Category.Linear, symbol: ..., ct: ct)` ohne
  Limit direkt aufgerufen; der Modus wird selbst hergeleitet (irgendeine Zeile mit `PositionIdx !=
  OneWayMode` → Hedge, sonst OneWay) statt sich auf eine einzelne Zeile zu verlassen.
- **Würde entfallen, wenn**: Bybit.Net seine eigene `GetPositionModeAsync`-Implementierung fixt (z. B.
  `FirstOrDefault()`/eine Modus-Ableitung über alle zurückgegebenen Zeilen statt `Single()`) - das ist ein
  Upstream-Bug in der SDK, kein SharedApi-Lückenfall wie die anderen Einträge hier.

### 1.3 `SdkChildTradingClient.GetPositionMarginModesAsync` - Cross/Isolated-Margin-Modus

- **Datei**: dieselbe, `GetPositionMarginModesAsync`
- **Was fehlt in der SharedApi**: `SharedPosition` (Rückgabetyp von `GetPositionsAsync`) hat kein Feld für
  den Margin-Modus (Cross/Isolated) - der SharedApi-Bybit-Adapter liest Bybits `TradeMode`-Wert zwar
  serverseitig aus, mappt ihn aber nirgends in ein SharedApi-Feld, das nach außen sichtbar wäre.
- **Workaround**: `_client.Bybit.V5Api.Trading.GetPositionsAsync(Category.Linear, settleAsset: "USDT", ...)`
  direkt aufgerufen, `position.TradeMode` ausgelesen und in ein eigenes
  `IReadOnlyDictionary<(Symbol, Side), SharedMarginMode>` gemappt.
- **Würde entfallen, wenn**: `SharedPosition` um ein `MarginMode`-Feld erweitert würde (exchange-agnostisch
  abbildbar, die meisten Futures-Börsen kennen Cross/Isolated).
- Nur für die Anzeige im Positionen-Dashboard genutzt, nie für Order-Placement/Sizing-Entscheidungen.

### 1.4 `SdkChildTradingClient.GetMaxMarketOrderQuantityAsync` - maximale Market-Order-Größe pro Symbol

- **Datei**: dieselbe, `GetMaxMarketOrderQuantityAsync`
- **Was fehlt in der SharedApi**: `SymbolRules` kennt nur `MinTradeQuantity`/`MinNotionalValue`/
  `QuantityStep`, aber keine Obergrenze. Bybit begrenzt Market-Orders zusätzlich über ein eigenes,
  engeres Feld (`LotSizeFilter.MaxMarketOrderQuantity`, typischerweise deutlich kleiner als
  `MaxOrderQuantity`, das nur für Limit-Orders gilt) - live bestätigt: `MASKUSDT`, Fehler `10001 "The
  number of contracts exceeds maximum limit allowed: too large, order_qty:1300550000000 >
  max_qty:1200000000000"` beim manuellen Sync eines 5x-Links mit entsprechend großer Master-Position.
- **Workaround**: `_client.Bybit.V5Api.ExchangeData.GetLinearInverseSymbolsAsync(Category.Linear, symbol:
  ..., ct: ct)` direkt aufgerufen, `LotSizeFilter.MaxMarketOrderQuantity` ausgelesen.
  `CopyTradeExecutor.SyncChildToMasterAsync` splittet ein zu großes Delta anhand dieses Werts in mehrere
  sequenzielle Market-Orders statt eine einzelne, zu große Order zu senden und scheitern zu lassen.
- **Würde entfallen, wenn**: `SymbolRules` um ein optionales `MaxMarketOrderQuantity`-Feld erweitert würde.
- Details/Herleitung: siehe IMPROVEMENTS.md, "manual sync failed outright when the required delta exceeded
  Bybit's max Market order size".

### 1.5 `SdkChildTradingClient.GetPositionsAsync` - Pagination bei vielen offenen Positionen

- **Datei**: dieselbe, `GetPositionsAsync`/`GetBybitPositionsAsync`
- **Was ist kaputt, nicht nur fehlend**: `GetPositionsRequest` (SharedApi) hat überhaupt keinen
  Limit-/Cursor-Parameter, und Bybit.Net 6.13.0s eigene SharedApi-Implementierung
  (`IFuturesOrderRestClient.GetPositionsAsync` in `BybitRestClientApiShared.cs`, per Quellcode am exakt
  installierten Tag verifiziert) ruft den nativen Endpunkt ohne `limit` und ohne Cursor-Folgelogik auf -
  dadurch bricht Bybits serverseitiger Standard-Seitengröße (20) die Liste faktisch ab. Live bestätigt: 68
  reale offene Positionen auf dem Master-Account "Bybit CT02", im Dashboard aber nur 20 sichtbar.
- **Workaround**: für Bybit + `PerpetualLinear` wird `_client.Bybit.V5Api.Trading.GetPositionsAsync(...)`
  direkt aufgerufen, mit `limit: 200` und einer Schleife über `NextPageCursor`, bis keine weitere Seite mehr
  folgt - zusätzlich für beide Settle-Assets (`USDT`/`USDC`, siehe 2.1) durchlaufen.
- **Würde entfallen, wenn**: Bybit.Net seine eigene SharedApi-Implementierung um Cursor-Pagination
  erweitert (Upstream-Bug/-Lücke, kein SharedApi-Modell-Problem wie 1.1/1.3).
- Details/Herleitung: siehe IMPROVEMENTS.md, "positions dashboard only ever showed 20 of 68 real Master
  positions on Bybit".

## 2. SharedApi wird genutzt, aber nur mit Bybit-spezifischen `ExchangeParameters`

Diese Stellen rufen weiterhin die generische SharedApi auf - brauchen dafür aber einen
`ExchangeParameter`, der nur für Bybit existiert/nötig ist. Kein voller Bypass, aber ebenfalls ein Grund,
warum das Verhalten zwischen Börsen aktuell nicht identisch ist.

### 2.1 `SettleAsset`-Parameter beim Auflisten von Futures-Symbolen/-Positionen/-Orders ohne Symbolfilter

- **Wo**: `SdkChildTradingClient.GetAllSymbolRulesAsync`, `SdkChildTradingClient.GetPositionsAsync`,
  `SdkMasterEventSource` (`BuildFuturesExchangeParameters`), `CopytradingLiveTests`
  (eigene, identische Kopie des Helpers)
- **Warum**: Bybits V5-API verlangt beim Abfragen aller Futures-Symbole/-Positionen ohne konkreten
  Symbolfilter entweder `Symbol` oder `SettleAsset` als Parameter - andere Börsen brauchen das nicht.
- **Zusätzliche Komplikation**: Bybit Linear-Perpetuals können in USDT **oder** USDC besichert sein; ein
  einzelner `SettleAsset`-Aufruf liefert immer nur eine der beiden Gruppen zurück. `GetPositionsAsync`
  fragt deshalb für Bybit beide Settle-Assets ab und merged die Ergebnisse (früher fix auf `"USDT"`
  hartkodiert - hat USDC-besicherte Positionen komplett übersehen, siehe IMPROVEMENTS.md).
- **Würde entfallen, wenn**: Bybits SharedApi-Adapter selbst intern beide Settle-Assets abfragen und
  mergen würde (oder generell keinen Pflichtparameter für die symbollose Abfrage verlangen würde).

## 3. Bybit-spezifische Client-Konfiguration (kein Request-Bypass, aber exchange-spezifisch)

### 3.1 `AutoTimestamp`

- **Wo**: `CryptoManager.Net.Server/CryptoManager.Net/Program.cs` (`AddCryptoClients(..., bybitOptions:
  options => { options.Rest.AutoTimestamp = true; })`), gleiches nochmal in
  `CopytradingLiveTests.CreateBybitRestClient`
- **Warum**: `AutoTimestamp` ist zwar ein generischer `CryptoExchange.Net`-Options-Pfad (jede Börse hat ihn),
  aber er ist **standardmäßig `false`** und wurde bisher nur für Bybit explizit aktiviert - andere Börsen
  laufen also weiterhin ohne automatischen Uhrzeit-Ausgleich, bis dort dieselbe Drift auffällt.
- Kein API-Shape-Problem wie oben, sondern reine Konfigurationslücke - separat dokumentiert in der
  Memory-Notiz `bybit-autotimestamp-fix`, hier nur der Vollständigkeit halber gelistet, da es genau in
  dasselbe "pro Börse einzeln nachziehen" Muster fällt.

## Nicht hier gelistet (bewusst)

Antworterhalten-Konventionen wie "Bybit meldet TP/SL als 0 statt null" (`MasterOrderClassifier`,
`PositionReconciliationService`) oder "Bybit merkt sich auch gecancelte ClientOrderIds" (`CopyOrderIds`)
sind **Verhaltens-Eigenheiten einzelner Börsen**, die über die SharedApi hinweg schon konsistent
funktionieren (die App normalisiert sie selbst) - dort wird die SharedApi ganz normal genutzt, es gibt
keinen Bypass oder Sonderparameter zu dokumentieren. Sie sind im Code an den jeweiligen Stellen mit
`confirmed: Bybit`-Kommentaren markiert, falls das für eine zweite Börse relevant wird.
