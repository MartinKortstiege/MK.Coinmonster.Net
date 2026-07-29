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

### 1.2 `SdkChildTradingClient.GetPositionMarginModesAsync` - Cross/Isolated-Margin-Modus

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
