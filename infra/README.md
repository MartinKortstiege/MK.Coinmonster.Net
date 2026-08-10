# Azure-Infrastruktur für CryptoManager.Net

Gemeinsames Bicep-Template für die Dev- und Prod-Umgebung von CryptoManager.Net (per `environment`-Parameter
und SKU-Parametern unterschieden - siehe Abschnitt "Prod-Umgebung" unten). Erstellt:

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
  --parameters telegramChatId='<optional>' \
  --parameters sendGridApiKey='<optional, siehe unten>'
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
  --parameters telegramChatId='<optional>' `
  --parameters sendGridApiKey='<optional, siehe unten>'
```

`telegramBotToken`/`telegramChatId` sind optional - leer gelassen bleibt Alerting ein No-Op
(`TelegramNotifier` prüft das selbst). Bot per [@BotFather](https://t.me/BotFather) anlegen
(liefert den Token), dem Bot einmal schreiben, dann `https://api.telegram.org/bot<token>/getUpdates`
aufrufen, um die `chat.id` der eigenen Unterhaltung zu finden.

Wichtig, zwei unterschiedliche Dinge:
- `telegramBotToken` ist der **eine** Bot, den die ganze App für alle Nutzer verwendet, um Nachrichten
  zu verschicken - landet als Key-Vault-Secret, App Setting `Telegram__BotToken`.
- `telegramChatId` ist **nur** die Chat-ID für die systemweiten Admin-Alerts (Start-Benachrichtigung,
  kritische Copytrading-Journal-Einträge) - also deine eigene Chat-ID als Betreiber, nicht die der
  Nutzer. Landet als normaler (nicht geheimer) App Setting `Telegram__ChatId`.
- Jeder einzelne Nutzer trägt seine **eigene** Chat-ID separat in seinem Profil ein (per
  `@userinfobot`-Trick) und braucht dafür keine Server-Konfiguration - das läuft über den bereits
  konfigurierten Bot. Verifizierbar über den "Send test message"-Button im Profil.

Lokal (ohne Azure) landen beide stattdessen direkt in `appsettings.json` unter `Telegram:BotToken`/
`Telegram:ChatId`; für den Token gibt es zusätzlich einen reinen Lokal-Fallback über die Umgebungsvariable
`CRYPTOMANAGER_TELEGRAM_DEV_APIKEY`, falls `Telegram:BotToken` dort leer bleibt.

`sendGridApiKey` ist ebenfalls optional - leer gelassen loggt `SendGridEmailSender` den fertigen
Bestätigungs-/Reset-Link statt ihn zu verschicken (siehe
`doc/Auth-Email-Confirmation-And-Password-Reset.md`). Landet als Key-Vault-Secret, App Setting
`Email__SendGridApiKey`.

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
  `JwtSecret`, `Keys__OpenExchangeRates`, `Telegram__BotToken` und `Email__SendGridApiKey` per Key-Vault-Reference direkt aus dem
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

## Prod-Umgebung

Läuft auf einer **separaten Azure-Subscription** (`8f76793e-56ad-4e01-ae9b-819be7464c38`) - komplett
getrennt von der Dev-Subscription oben, damit ein Fehler/Kostenproblem in `dev` nie das Echtgeld-Setup in
`prod` berühren kann. Gleiches Bicep-Template, andere Parameter (`main.parameters.prod.json`):
**B1 Basic** statt F1 Free (Always On möglich), SQL **ohne Auto-Pause** und **ohne** Free-Limit (das
Free-Limit ist ohnehin nur 1× pro Subscription nutzbar - `prod` soll `dev`s Free-Tier-Kontingent nicht
antasten und braucht die planbare Kapazität). Details/Begründung: `doc/Production-Readiness.md`.

### Einmalig: Resource Group auf der Prod-Subscription anlegen

```bash
az account set --subscription 8f76793e-56ad-4e01-ae9b-819be7464c38

az group create \
  --name rg-cryptomanager-prod-chc \
  --location switzerlandnorth
```

### Infrastruktur deployen

```bash
az deployment group create \
  --resource-group rg-cryptomanager-prod-chc \
  --template-file main.bicep \
  --parameters main.parameters.prod.json \
  --parameters sqlAdminPassword='<starkes-passwort, unabhängig vom dev-Passwort>' \
  --parameters jwtSecret='<neuer, zufälliger-string - NICHT den dev-Wert wiederverwenden>' \
  --parameters openExchangeRatesApiKey='<optional>' \
  --parameters telegramBotToken='<empfohlen für prod, siehe oben>' \
  --parameters telegramChatId='<empfohlen für prod>' \
  --parameters sendGridApiKey='<empfohlen für prod, siehe oben>'
```

Gleiches Prinzip wie bei `dev`: Secrets werden nicht committet, sondern beim Deployment übergeben (oder
über eine nicht committete `main.prod.local.json`, siehe `.gitignore`-Muster oben).

### Applikation deployen

Drei eigene Skripte im Repo-Root, identisch zu den Dev-Skripten aber fest auf die Prod-Subscription/
-Ressourcennamen verdrahtet (`app-cryptomanager-*-prod-chc`, `sql-cryptomanager-prod-chc`) - **kein**
Parameter nötig, um versehentlich in die falsche Umgebung zu deployen:

```powershell
.\UpdateDatabase.Prod.ps1
.\DeployServer.Prod.ps1
.\DeployUi.Prod.ps1
```

Wie bei `DeployUi.ps1`: vor dem ersten Deploy bzw. nach jeder Änderung der API-URL/App-Insights-Ressource
muss `CryptoManager.Net.UI/wwwroot/appsettings.json` auf die **Prod**-Deployment-Outputs (`apiAppUrl`,
`appInsightsConnectionString` aus dem Prod-Deployment) gepflegt werden, bevor `DeployUi.Prod.ps1` läuft.

### Aufräumen (Prod)

```bash
az account set --subscription 8f76793e-56ad-4e01-ae9b-819be7464c38
az group delete --name rg-cryptomanager-prod-chc --yes
```

**Vorsicht**: löscht die Prod-Datenbank inkl. aller Live-Trading-Daten. Nur mit Bedacht ausführen.
