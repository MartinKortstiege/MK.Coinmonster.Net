# Azure-Infrastruktur für CryptoManager.Net

Bicep-Template für die Dev-Umgebung von CryptoManager.Net. Erstellt:

| Ressource | Name | SKU/Tier |
|---|---|---|
| App Service Plan | `plan-cryptomanager-dev-chc` | Free F1 (Windows), gemeinsam für beide Web Apps |
| Web App (API) | `app-cryptomanager-api-dev-chc` | für `CryptoManager.Net.csproj` |
| Web App (UI) | `app-cryptomanager-ui-dev-chc` | für `CryptoManager.Net.UI.csproj` (Blazor WASM, statische Dateien) |
| SQL Server | `sql-cryptomanager-dev-chc` | — |
| SQL Database | `sqldb-cryptomanager-dev-chc` | Serverless Gen5, Azure-Free-Limit (max. 1 pro Subscription) |
| Key Vault | `kv-cryptomanager-dev-chc` | RBAC-basiert, Secrets für API-App per Managed Identity |
| Log Analytics + Application Insights | `log-...` / `appi-...` | Für beide Apps nutzbar |

Alle Ressourcen werden in der Region **Switzerland North** in der bestehenden Resource Group
`rg-cryptomanager-dev-chc` (Subscription `b66b70d1-73fc-4022-9a13-d63c68195e64`) angelegt.

Die Namen folgen dem Muster `<typ>-cryptomanager-<rolle>-<env>-<suffix>` und sind über die
Parameter `baseName` / `environment` / `suffix` steuerbar, falls später z. B. eine `test`- oder
`prod`-Umgebung dazukommen soll.

## Voraussetzungen

- Azure CLI (`az`) mit Bicep-Unterstützung: `az bicep install`
- Rechte auf der Subscription/Resource Group, um Ressourcen und Rollenzuweisungen anzulegen
  (mind. Contributor + User Access Administrator, oder Owner)

## Einmalig: Resource Group anlegen (falls noch nicht vorhanden)

```bash
az account set --subscription b66b70d1-73fc-4022-9a13-d63c68195e64

az group create \
  --name rg-cryptomanager-dev-chc \
  --location switzerlandnorth
```

## Deployment

Secrets werden **nicht** in `main.parameters.json` abgelegt, sondern beim Deployment separat
übergeben, damit nichts davon versehentlich committet wird.

```bash
az deployment group create \
  --resource-group rg-cryptomanager-dev-chc \
  --template-file main.bicep \
  --parameters main.parameters.json \
  --parameters sqlAdminPassword='<starkes-passwort>' \
  --parameters jwtSecret='<zufälliger-string, z.B. openssl rand -base64 32>' \
  --parameters openExchangeRatesApiKey='<optional>' \
  --parameters telegramBotToken='<optional, siehe unten>' \
  --parameters telegramChatId='<optional>'
```

PowerShell-Variante:

```powershell
az deployment group create `
  --resource-group rg-cryptomanager-dev-chc `
  --template-file main.bicep `
  --parameters main.parameters.json `
  --parameters sqlAdminPassword='<starkes-passwort>' `
  --parameters jwtSecret='<zufälliger-string>' `
  --parameters openExchangeRatesApiKey='<optional>' `
  --parameters telegramBotToken='<optional, siehe unten>' `
  --parameters telegramChatId='<optional>'
```

`telegramBotToken`/`telegramChatId` sind optional - leer gelassen bleibt Alerting ein No-Op
(`TelegramNotifier` prüft das selbst). Bot per [@BotFather](https://t.me/BotFather) anlegen
(liefert den Token), dem Bot einmal schreiben, dann `https://api.telegram.org/bot<token>/getUpdates`
aufrufen, um die `chat.id` der eigenen Unterhaltung zu finden.

Tipp: Zum lokalen Testen kann eine **nicht committete** `main.local.json` mit den Secrets
angelegt werden (Muster `infra/*.local.json` ist bereits in `.gitignore`), dann reicht:

```bash
az deployment group create \
  --resource-group rg-cryptomanager-dev-chc \
  --template-file main.bicep \
  --parameters main.parameters.json main.local.json
```

## Was das Template konkret macht

- **App Service Plan (F1/Free)** wird von API- und UI-Web-App gemeinsam genutzt. Free-Tier-
  Limits: kein "Always On", kein Deployment-Slot, ~60 CPU-Minuten/Tag, 1 GB RAM.
- **API-Web-App** bekommt eine System-Assigned Managed Identity und liest `ConnectionStrings__Tracker`,
  `JwtSecret`, `Keys__OpenExchangeRates` und `Telegram__BotToken` per Key-Vault-Reference direkt aus dem
  Key Vault (Rolle *Key Vault Secrets User*, RBAC-basiert). `CorsOrigins` wird automatisch auf die URL der
  UI-App gesetzt (plus optional `additionalCorsOrigin`, z. B. für lokale Entwicklung). `Telegram__ChatId`
  ist kein Secret und wird direkt als App Setting gesetzt.
- **UI-Web-App** dient nur dem Ausliefern der statischen Blazor-WASM-Dateien (kein Secret-Zugriff
  nötig). Die `wwwroot/appsettings.json` der UI muss nach dem Deployment weiterhin manuell/über
  die Build-Pipeline mit `ApiAddress`/`WSAddress` der ausgegebenen `apiAppUrl` gepflegt werden,
  ebenso `AppInsights` mit dem Output `appInsightsConnectionString`.
- **SQL-Datenbank** nutzt das Azure-SQL-**Free-Limit**-Angebot (Serverless General Purpose,
  autopausierend nach 60 Min. Inaktivität, `freeLimitExhaustionBehavior: AutoPause` – die DB
  pausiert statt Kosten zu verursachen, sobald das monatliche Freikontingent aufgebraucht ist).
  **Wichtig:** Pro Subscription ist nur **eine** Datenbank mit Free-Limit zulässig.
  Die SQL-Firewallregel erlaubt aktuell "Allow Azure services" (0.0.0.0/0.0.0.0); für produktive
  Umgebungen sollte das auf die tatsächlich benötigten IPs eingeschränkt werden.
- **Key Vault** ist RBAC-autorisiert (kein Access-Policy-Modell). Purge Protection wird bewusst
  **nicht** gesetzt (nicht explizit `false`, sondern schlicht weggelassen) – manche Tenants lehnen
  eine explizite `false`-Angabe per Policy ab ("Enabling purge protection is an irreversible
  action"). Ohne die Property bleibt Purge Protection deaktiviert, der Vault kann bei Bedarf sauber
  gelöscht werden.

## Nach dem Infrastruktur-Deployment

Outputs auslesen (`apiAppUrl`, `uiAppUrl`, `sqlServerFqdn`, `appInsightsConnectionString`):

```bash
az deployment group show \
  --resource-group rg-cryptomanager-dev-chc \
  --name main \
  --query properties.outputs
```

Für den eigentlichen Applikations-Rollout gibt es drei PowerShell-Skripte im Repo-Root (siehe
nächster Abschnitt).

## Applikation deployen

Im Repo-Root liegen drei Skripte, die den kompletten Rollout auf die in diesem Bicep-Template
angelegten Ressourcen übernehmen. Voraussetzung: `az login` wurde einmal ausgeführt, `dotnet-ef`
ist als globales Tool installiert (`dotnet tool install --global dotnet-ef`), und die Infrastruktur
wurde bereits deployed.

### 1. `UpdateDatabase.ps1` – EF-Core-Migrationen auf die Azure-SQL-DB anwenden

```powershell
.\UpdateDatabase.ps1
```

Fragt interaktiv (maskiert, `Read-Host -AsSecureString`) nach dem SQL-Admin-Passwort und wendet
alle ausstehenden Migrationen aus `CryptoManager.Net.Database` gegen
`sqldb-cryptomanager-dev-chc` auf `sql-cryptomanager-dev-chc.database.windows.net` an
(Startup-Projekt `CryptoManager.Net`, liefert die Design-Time-Factory/`Microsoft.EntityFrameworkCore.Design`).
Login-Name kann per Parameter überschrieben werden: `.\UpdateDatabase.ps1 -SqlAdminLogin sqladmin`.

Bei jedem Schema-Update (neue Migration) erneut ausführen.

### 2. `DeployServer.ps1` – API deployen

```powershell
.\DeployServer.ps1
```

Setzt die Subscription, führt `dotnet publish` für `CryptoManager.Net.csproj` (Release) nach
`artifacts\server` aus, zippt den Output nach `artifacts\server.zip` und deployed ihn per
`az webapp deploy` (Zip-Deploy) auf `app-cryptomanager-api-dev-chc`. App Settings/Secrets sind
bereits über die Bicep-Key-Vault-References gesetzt, hier muss nichts manuell gepflegt werden.

### 3. `DeployUi.ps1` – UI deployen

**Vor dem ersten Deploy bzw. nach jeder Änderung der API-URL oder der App-Insights-Ressource**
muss [`CryptoManager.Net.UI/wwwroot/appsettings.json`](../CryptoManager.Net.UI/wwwroot/appsettings.json)
auf die aktuellen Deployment-Outputs gepflegt werden:

```json
{
  "ApiAddress": "<apiAppUrl>",
  "WSAddress": "wss://<Host-Teil von apiAppUrl, ohne https://>",
  "AppInsights": "<appInsightsConnectionString>"
}
```

Diese Datei wird zur Laufzeit im Browser per `fetch` geladen (kein Build-Secret), muss also vor
dem `dotnet publish` der UI stimmen. `wwwroot/appsettings.Local.json` ist die separate Variante
für rein lokale Entwicklung (nur aktiv, wenn die Env-Var `environment=Local` gesetzt ist, siehe
`CryptoManager.Net.UI/Program.cs:13`) und wird von diesem Deployment-Flow nicht angefasst.

```powershell
.\DeployUi.ps1
```

Publisht `CryptoManager.Net.UI.csproj` nach `artifacts\ui`. Blazor WASM erzeugt dabei ein
`web.config` im Publish-Root, das per IIS-Rewrite alle Requests nach `wwwroot\` durchreicht
(inkl. SPA-Fallback) – deshalb wird der **gesamte** `artifacts\ui`-Ordner (nicht nur `wwwroot`)
gezippt und per `az webapp deploy` auf `app-cryptomanager-ui-dev-chc` deployed.

### Empfohlene Reihenfolge bei einem kompletten Rollout

```powershell
.\UpdateDatabase.ps1
.\DeployServer.ps1
.\DeployUi.ps1
```

(Reine Code-Änderungen ohne neue Migration: nur `DeployServer.ps1`/`DeployUi.ps1` je nach
betroffenem Projekt erneut ausführen.)

## Aufräumen

```bash
az group delete --name rg-cryptomanager-dev-chc --yes
```

Löscht **alle** Ressourcen inkl. SQL-Datenbank und Key Vault (Soft-Delete für den Key Vault ist
aktiv, d. h. der Name bleibt danach noch einige Tage reserviert/wiederherstellbar).
