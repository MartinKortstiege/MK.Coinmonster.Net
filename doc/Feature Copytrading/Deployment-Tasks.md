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

## Entschiedene Punkte (Stand: 2026-07-30, umgesetzt im Rahmen von `doc/Production-Readiness.md`)

### 1. `EnabledExchanges` - entschieden: `"Bybit"`, in die Basis-Config übernommen

- **Umgesetzt**: steht jetzt in der **Basis-`appsettings.json`** (`"EnabledExchanges": "Bybit"`) und gilt
  damit überall (lokal, `dev`, `prod`) ohne weiteren Environment-Override. Der bisherige
  `appsettings.Development.json`-Eintrag wurde entfernt (redundant geworden).
- Grund unverändert: ungefiltert wurden Ticker-/Symbol-Abos für **alle** unterstützten Börsen
  (`Exchange.All`) angelegt, inkl. OKX, obwohl aktuell nur Bybit-API-Keys existieren - das hatte die
  Positions-Dashboard-UI lokal eingefroren (siehe IMPROVEMENTS.md, "positions dashboard froze").
- Falls später eine zweite Börse für einen Nutzer hinzukommt, muss dieser Wert erweitert bzw. auf ein
  umgebungsspezifisches Bicep-App-Setting umgestellt werden.

### 2. `Copytrading:DailyLinkTradeLimit` - Produktionswert bewusst gesetzt (Kurskorrektur)

- **Aktuell**: `appsettings.Development.json` behält `10000` (Daily-Limit-Bremse für intensives manuelles
  Testen effektiv deaktiviert - siehe IMPROVEMENTS.md, "DailyLinkTradeLimit safety brake silently paused
  the whole group"). Dieser Wert darf weiterhin **nicht** nach `prod` übernommen werden.
- **Korrektur gegenüber der ursprünglichen Einschätzung unten**: der frühere Stand dieses Dokuments ging
  davon aus, der hartcodierte Code-Default von 50 (`CopyTradeExecutor.CheckAndApplyDailyLimitBrakeAsync`)
  sei für Produktion geeignet. Die spätere Kapazitätsplanung (`doc/Production-Readiness.md`) ergab jedoch
  ein erwartetes Volumen von **50-100 Trades/Bot/Tag** für den Piloten - bei diesem Volumen hätte die
  Default-50-Bremse an einem normalen, aktiven Handelstag ausgelöst und die ganze Gruppe stillgelegt
  (exakt der Vorfall, der in `dev` bereits einmal aufgetreten ist).
- **Umgesetzt**: neue `appsettings.Production.json` setzt `Copytrading:DailyLinkTradeLimit` explizit auf
  **400** - genug Spielraum für einen aktiven Tag plus ein paar manuelle Resyncs, während die Bremse bei
  einem echten Runaway-Order-Szenario weiterhin greift.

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
