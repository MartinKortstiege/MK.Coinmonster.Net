# Deployment-Tasks: Config-Änderungen, die vor einem Production-Deployment geprüft werden müssen

Dieses Dokument sammelt Konfigurationswerte, die während der lokalen Entwicklung/Tests nur in
`CryptoManager.Net.Server/CryptoManager.Net/appsettings.Development.json` gesetzt wurden - und deshalb
**nicht automatisch** in die Azure-`dev`-Umgebung (oder eine spätere `prod`-Umgebung) gelangen, wenn dort
nichts Entsprechendes ergänzt wird.

## Warum das nicht automatisch passiert

Laut [`doc/Deployment.md`](../Deployment.md) läuft die App in Azure mit `ASPNETCORE_ENVIRONMENT=Production`
fest gesetzt (`infra/main.bicep`). ASP.NET Core lädt Konfiguration in Schichten:
`appsettings.json` (Basis) → `appsettings.{ASPNETCORE_ENVIRONMENT}.json` (Override) → App Settings
(Umgebungsvariablen, in Azure per Bicep/Key Vault gesetzt).

Es existiert **keine** `appsettings.Production.json` im Repo, und `main.bicep`s `appSettings`-Liste enthält
nur sicherheitsrelevante Werte (Connection String, JWT-Secret, OpenExchangeRates-Key, CORS, AppInsights) -
siehe die Tabelle in `Deployment.md`. Jeder Wert, der nur in `appsettings.Development.json` steht, gilt also
**ausschließlich lokal** - in Azure fällt die App entweder auf den Wert aus der Basis-`appsettings.json`
zurück, oder, falls auch dort nichts steht, auf den hartcodierten Default im jeweiligen Code
(`configuration.GetValue<T>("Key") ?? default`).

**Faustregel für zukünftige Änderungen**: wird ein Wert in `appsettings.Development.json` gesetzt, immer
kurz überlegen (und hier notieren), ob derselbe Wert auch in der Zielumgebung sinnvoll/nötig ist - und wenn
ja, ihn in die Basis-`appsettings.json` (gilt überall) oder als eigenes Bicep-App-Setting (gilt nur dort,
überschreibbar ohne Code-Deployment) übernehmen.

## Offene Punkte (Stand: 2026-07-30)

### 1. `EnabledExchanges` - Entscheidung nötig

- **Aktuell**: nur in `appsettings.Development.json` auf `"Bybit"` gesetzt (siehe IMPROVEMENTS.md,
  "positions dashboard froze" - Ticker-/Symbol-Abos wurden bisher ungefiltert für **alle** unterstützten
  Börsen (`Exchange.All`) angelegt, inkl. OKX, obwohl aktuell nur Bybit-API-Keys existieren).
- **In der Azure-`dev`-Umgebung fehlt dieser Wert komplett** → dort läuft weiterhin die ungefilterte
  Variante (alle Börsen), inklusive derselben OKX-Verbindungsinstabilität, die lokal die UI eingefroren
  hat (`TickerPublishService`/`SymbolPublishService`/`UserSubscriptionService` betroffen).
- **Empfehlung**: falls die App auch in `dev`/`prod` weiterhin nur mit Bybit-Konten genutzt wird, den Wert
  in die **Basis-`appsettings.json`** übernehmen (gilt dann überall, auch lokal ohne Development-Override
  nötig). Nur falls später eine zweite Börse für einen Nutzer hinzukommt, wäre stattdessen ein
  Bicep-App-Setting (umgebungsspezifisch, ohne Code-Redeploy änderbar) die bessere Wahl.
- **Aktion**: noch nicht umgesetzt - offen, bis entschieden ist, ob/wo der Wert für `dev` übernommen wird.

### 2. `Copytrading:DailyLinkTradeLimit` - bewusst NICHT für Produktion übernehmen

- **Aktuell**: nur in `appsettings.Development.json` auf `10000` gesetzt (explizite Anfrage, um die
  Daily-Limit-Sicherheitsbremse beim intensiven manuellen Testen praktisch zu deaktivieren - siehe
  IMPROVEMENTS.md, "DailyLinkTradeLimit safety brake silently paused the whole group").
- **Kein Deployment-Handlungsbedarf**: in `dev`/`prod` fehlt der Wert ebenfalls, wodurch der
  **hartcodierte Code-Default von 50** greift (`CopyTradeExecutor.CheckAndApplyDailyLimitBrakeAsync`) - das
  ist genau der sichere, gewollte Wert für eine Umgebung mit echtem Geld auf dem Master-Account. Der
  Development-Override darf **nicht** kopiert werden.
- **Aktion**: keine. Absichtlich hier dokumentiert, damit niemand den Dev-Wert versehentlich in eine
  Basis-Config oder ein Bicep-App-Setting überträgt.

## Code-Änderungen ohne Config-Bezug (zur Vollständigkeit, kein Handlungsbedarf)

Die übrigen Fixes aus derselben Session sind reine Code-Änderungen (kein `appsettings`-Bezug) und werden mit
jedem normalen Deployment automatisch in jede Umgebung mit ausgeliefert - keine gesonderte
Deployment-Aktion nötig:

- UI-HttpClient-Timeout 45s → 90s (`CryptoManager.Net.UI/Program.cs`)
- Aggregation der "Websocket auth subscription restored/interrupted"-Events pro Exchange statt pro
  Tracker-Typ (`UserSubscriptionService.cs`)
- Re-Render-Throttling auf der Copytrading-Positionsseite (`CopytradingPositionsPage.razor`)
- Symbol-Scroller-Kopfzeile ausgeblendet auf `/copytrading`-Routen (`MainLayout.razor`)
- Dialog-Breiten, Notification-/Detail-Format-Vereinheitlichung (`PositionHistoryDialog.razor`,
  `MessageDialog.razor`, `CopytradingPositionsPage.razor`)
