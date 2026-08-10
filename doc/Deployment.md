# Deployment nach Azure

Diese Anleitung beschreibt das Deployment von CryptoManager.Net nach Azure — die (einmalige)
Infrastruktur-Bereitstellung, die automatische CI/CD-Pipeline für laufende Code-Änderungen, und das
manuelle Deployment über dieselben PowerShell-Skripte (z. B. für einen Hotfix außerhalb der Pipeline, oder
zur Fehlersuche).

**Automatisch** (siehe [CI/CD-Pipeline](#cicd-pipeline) unten, `.github/workflows/dotnet.yml`): jeder Pull
Request nach `main` durchläuft Build + alle Unit-Tests als Pflicht-Check. Erst nach dem tatsächlichen Merge
nach `main` (nicht schon bei jedem Push auf den PR-Branch) läuft automatisch die Datenbank-Migration und
das Deployment von API und UI in die `dev`-Umgebung — ungereviewter/ungemergter Code erreicht die
Umgebung nie automatisch. Die Pipeline ruft dafür exakt dieselben Skripte auf, die auch für ein manuelles
Deployment verwendet werden (siehe unten) — ein Deployment funktioniert also identisch, egal ob durch die
Pipeline oder von Hand ausgelöst.

## Architektur-Überblick

Definiert in [`infra/main.bicep`](../infra/main.bicep), Resource Group `rg-cryptomanager-dev-chc`
(Region `switzerlandnorth`):

| Ressource | Zweck |
|---|---|
| `app-cryptomanager-api-dev-chc` (App Service, Windows) | Backend-API (`CryptoManager.Net.Server/CryptoManager.Net`, ASP.NET Core) |
| `app-cryptomanager-ui-dev-chc` (App Service, Windows) | Blazor-WASM-UI (`CryptoManager.Net.UI`), als statische Dateien ausgeliefert |
| `plan-cryptomanager-dev-chc` (App Service Plan, **F1/Free**) | Wird von beiden Web Apps geteilt |
| `sql-cryptomanager-dev-chc` / `sqldb-cryptomanager-dev-chc` (Azure SQL, serverless Free-Tier) | Datenbank für die API |
| `kv-cryptomanager-dev-chc` (Key Vault) | Speichert `SqlAdminPassword`, `JwtSecret`, `OpenExchangeRatesApiKey`, `SqlConnectionString` |
| `appi-cryptomanager-dev-chc` / `log-cryptomanager-dev-chc` (Application Insights / Log Analytics) | Monitoring |

Die API-App liest Secrets zur Laufzeit per **Key-Vault-Referenz** (`@Microsoft.KeyVault(SecretUri=...)`)
über ihre System-Assigned Managed Identity — es liegt kein Secret im Klartext in den App Settings oder im
Repo. Die UI ist eine reine statische Blazor-WASM-Anwendung; die URL der API ist bereits fest in
[`CryptoManager.Net.UI/wwwroot/appsettings.json`](../CryptoManager.Net.UI/wwwroot/appsettings.json)
eingetragen (`ApiAddress`/`WSAddress` zeigen auf `app-cryptomanager-api-dev-chc.azurewebsites.net`) — für
ein Deployment in dieselbe (dev-)Umgebung muss dort nichts angepasst werden.

## CI/CD-Pipeline

Definiert in [`.github/workflows/dotnet.yml`](../.github/workflows/dotnet.yml), zwei Jobs:

1. **`build-and-test`** — läuft bei jedem Push nach `main` **und** bei jedem Pull Request nach `main`.
   Baut `CryptoManager.Net.Server.sln` (enthält Server, Datenbank-Projekt und die UI als Referenz) und
   führt alle Unit-Tests aus (`dotnet test`, ohne die `[Explicit]`-markierten Live-Tests gegen echte
   Bybit-Testnet-Accounts — die laufen nie automatisch). Als Pflicht-Check am PR eingerichtet, blockiert
   also den Merge bei einem roten Build/Test.
2. **`deploy-dev`** — läuft **nur**, wenn `build-and-test` erfolgreich war **und** der auslösende Event ein
   Push nach `main` ist (also: nach einem tatsächlichen Merge, nicht bei jedem PR-Push). Reihenfolge:
   Azure-Login → temporäre SQL-Firewall-Regel für die Runner-IP öffnen → `UpdateDatabase.ps1` (Migration)
   → Firewall-Regel wieder schließen (auch bei Fehlschlag der Migration, via `if: always()`) →
   `DeployServer.ps1` → Server-Zip als Workflow-Artefakt hochladen → `DeployUi.ps1` → UI-Zip als
   Workflow-Artefakt hochladen. Jeder Schritt bricht den Job bei Fehler ab (kein Deployment auf Basis
   fehlgeschlagener Migration).

Die temporäre SQL-Firewall-Regel ist nötig, weil `sqlFirewallAllowAzure` in `main.bicep` nur *andere Azure
Ressourcen* durchlässt (die App Services), nicht beliebige GitHub-Actions-Runner-IPs — die Migration
verbindet sich aber direkt per SQL-Auth (TDS), nicht über die Azure-Management-API.

### Einmaliges Setup (muss vor dem ersten `deploy-dev`-Lauf von Hand gemacht werden)

Dieses Setup kann **nicht** von der Pipeline selbst oder von mir übernommen werden — es erfordert
Berechtigungen auf Azure-AD-/Subscription-Ebene sowie Schreibzugriff auf die GitHub-Repo-Secrets. Einmalig,
lokal mit bereits eingeloggtem `az` und `gh` ausführen:

```powershell
$subscriptionId = "b66b70d1-73fc-4022-9a13-d63c68195e64"
$resourceGroup  = "rg-cryptomanager-dev-chc"
$repo           = "<owner>/<repo>"   # z.B. MartinKortstiege/CryptoManager.Net

# 1. App-Registrierung für GitHub Actions anlegen
$appId = (az ad app create --display-name "github-cryptomanager-deploy" --query appId -o tsv)
az ad sp create --id $appId

# 2. Contributor auf die Resource Group vergeben (App Services, SQL-Firewall-Regeln)
az role assignment create --assignee $appId --role Contributor `
  --scope "/subscriptions/$subscriptionId/resourceGroups/$resourceGroup"

# 3. Federated Credential: vertraut GitHub Actions ausschließlich für Läufe auf dem main-Branch dieses Repos
#    (kein Client-Secret nötig/gespeichert - OIDC-Token-Austausch bei jedem Lauf neu)
az ad app federated-credential create --id $appId --parameters (@{
  name      = "github-main-branch"
  issuer    = "https://token.actions.githubusercontent.com"
  subject   = "repo:$repo`:ref:refs/heads/main"
  audiences = @("api://AzureADTokenExchange")
} | ConvertTo-Json)

# 4. GitHub-Secrets setzen (gh CLI, benötigt Admin-Zugriff auf das Repo)
gh secret set AZURE_CLIENT_ID --repo $repo --body $appId
gh secret set AZURE_TENANT_ID --repo $repo --body (az account show --query tenantId -o tsv)
gh secret set AZURE_SUBSCRIPTION_ID --repo $repo --body $subscriptionId
gh secret set SQL_ADMIN_PASSWORD --repo $repo --body "<das SQL-Admin-Passwort>"
```

Optional, aber empfohlen: im GitHub-Repo unter *Settings → Environments* ein Environment namens `dev`
anlegen (der Workflow referenziert es bereits via `environment: dev`) und dort z. B. einen Required
Reviewer eintragen — dann pausiert `deploy-dev` nach jedem Merge und wartet auf eine manuelle Freigabe,
bevor tatsächlich nach Azure deployt wird (zusätzliche Sicherheitsstufe on top vom "nur nach Merge"-Trigger).

### Workflow-Artefakte

Nach jedem erfolgreichen `deploy-dev`-Lauf liegen `server.zip`/`ui.zip` als herunterladbare Artefakte
(30 Tage Aufbewahrung) am Workflow-Run in GitHub — die exakten Bytes, die tatsächlich deployt wurden, für
Nachvollziehbarkeit/Debugging, unabhängig vom aktuellen App-Service-Zustand.

## Voraussetzungen (für manuelles Deployment)

- **Azure CLI** installiert und eingeloggt (`az login`) mit Zugriff auf die Subscription
  `b66b70d1-73fc-4022-9a13-d63c68195e64` "Visual Studio Professional Subscribtion"
- **.NET 10 SDK** installiert (`dotnet --version`).
- **EF Core Tools** global installiert, für die Datenbank-Migration:
  ```powershell
  dotnet tool install --global dotnet-ef
  ```
- PowerShell (Windows PowerShell oder pwsh) — alle Skripte liegen im Repository-Root und werden von dort
  ausgeführt (sowohl lokal als auch von der CI/CD-Pipeline).
- Für die einmalige Infrastruktur-Bereitstellung zusätzlich: das SQL-Admin-Passwort und ein
  JWT-Signing-Secret bereithalten (siehe unten).

## 1. Infrastruktur bereitstellen (nur einmalig / bei Änderungen an `main.bicep`)

Nur nötig, wenn die Ressourcen noch nicht existieren oder sich `infra/main.bicep` geändert hat — für ein
reines Code-Deployment (der Normalfall) direkt zu **Abschnitt 2** springen.

1. Resource Group anlegen, falls noch nicht vorhanden (`main.bicep` setzt sie als existierend voraus):
   ```powershell
   az account set --subscription b66b70d1-73fc-4022-9a13-d63c68195e64
   az group create --name rg-cryptomanager-dev-chc --location switzerlandnorth
   ```
2. Bicep-Template deployen. Die als `@secure()` markierten Parameter (`sqlAdminPassword`, `jwtSecret`,
   `openExchangeRatesApiKey`) **niemals** in `main.parameters.json` einchecken — interaktiv oder per
   Umgebungsvariable übergeben:
   ```powershell
   az deployment group create `
     --resource-group rg-cryptomanager-dev-chc `
     --template-file infra/main.bicep `
     --parameters infra/main.parameters.json `
     --parameters sqlAdminPassword=<SQL-Admin-Passwort> `
     --parameters jwtSecret=<z.B. Ausgabe von `openssl rand -base64 32`> `
     --parameters openExchangeRatesApiKey=<optional, leer lassen wenn nicht genutzt>
   ```
3. Ergebnis prüfen — die Outputs enthalten die URLs sowie Key-Vault-/SQL-Server-Namen:
   ```powershell
   az deployment group show --resource-group rg-cryptomanager-dev-chc --name main --query properties.outputs
   ```
4. **Wichtig, einmalig nach dem ersten Deployment**: Da `main.bicep` selbst noch keine Datenbankschema
   anlegt, muss direkt danach einmal die Migration ausgeführt werden (Abschnitt 3), bevor die API-App zum
   ersten Mal erfolgreich startet.

Das Free-Tier der Azure SQL-Datenbank (`useFreeLimit: true`) ist **pro Subscription nur einmal verfügbar**
— ein zweites Deployment mit `useFreeLimit: true` in derselben Subscription schlägt fehl, falls bereits
eine andere Free-Tier-Datenbank existiert.

## 2. Anwendung manuell deployen

Normalerweise übernimmt die CI/CD-Pipeline (oben) das nach jedem Merge automatisch — dieser Abschnitt ist
für einen manuellen Eingriff (Hotfix, Deployment aus einem Nicht-`main`-Branch, oder wenn die Pipeline
gerade nicht nutzbar ist). Dieselben Skripte, die auch die Pipeline aufruft; sie funktionieren identisch
lokal (Windows PowerShell/pwsh) wie in der Pipeline (pwsh unter Linux) — die Pfade in den Skripten nutzen
deshalb bewusst `/` statt `\`.

Reihenfolge: **zuerst Datenbank-Migration** (falls sich das Schema geändert hat), **dann API**, **dann
UI**. Die UI hat keine Laufzeit-Abhängigkeit vom API-Deployment-Zeitpunkt (sie ruft die API nur zur
Laufzeit im Browser auf), aber ein frisches API-Schema sollte immer vor dem zugehörigen API-Code-Deployment
stehen, damit die neue Version nicht gegen ein veraltetes Schema läuft.

### 2.1 Datenbank-Migration

```powershell
.\UpdateDatabase.ps1
```

Fragt interaktiv nach dem SQL-Admin-Passwort (`-AsSecureString`, kein Klartext im Terminal-Verlauf) und
führt `dotnet ef database update` gegen `sql-cryptomanager-dev-chc.database.windows.net` aus. Nur nötig,
wenn seit dem letzten Deployment neue EF-Core-Migrationen hinzugekommen sind (`CryptoManager.Net.Database`
Projekt, Ordner `Migrations`) — bei reinen Code-Änderungen ohne Migration kann dieser Schritt übersprungen
werden.

### 2.2 API deployen

```powershell
.\DeployServer.ps1
```

Das Skript (`DeployServer.ps1`):
1. setzt die Azure-Subscription,
2. `dotnet publish` im Release-Modus nach `artifacts/server`,
3. zippt das Ergebnis nach `artifacts/server.zip`,
4. deployt per `az webapp deploy --type zip` auf `app-cryptomanager-api-dev-chc`.

Danach erreichbar unter `https://app-cryptomanager-api-dev-chc.azurewebsites.net`.

### 2.3 UI deployen

```powershell
.\DeployUi.ps1
```

Analog zu `DeployServer.ps1`, nur für `CryptoManager.Net.UI` → `app-cryptomanager-ui-dev-chc`. Da
`appsettings.json` der UI die API-URL bereits fest enthält (siehe oben), ist kein zusätzlicher
Build-Parameter nötig.

Danach erreichbar unter `https://app-cryptomanager-ui-dev-chc.azurewebsites.net`.

## 3. Nach dem Deployment prüfen

- API: `https://app-cryptomanager-api-dev-chc.azurewebsites.net/swagger` (falls Swagger aktiv) oder einen
  bekannten Endpunkt (z. B. `/health`, falls vorhanden) aufrufen — HTTP 200 erwartet.
- UI: `https://app-cryptomanager-ui-dev-chc.azurewebsites.net` öffnen, Login/Dashboard prüfen.
- Logs bei Fehlern:
  ```powershell
  az webapp log tail --resource-group rg-cryptomanager-dev-chc --name app-cryptomanager-api-dev-chc
  ```
  Zusätzlich läuft serverseitig Serilog mit Datei-Sink (`logs/copymanager-*.log`, 14 Tage Aufbewahrung,
  siehe `appsettings.json`) sowie Application Insights (`APPLICATIONINSIGHTS_CONNECTION_STRING`, als App
  Setting per Bicep gesetzt) — für Live-Diagnose eignet sich der Application-Insights-"Live Metrics"-Blick
  im Portal am schnellsten.
- Ein häufiger erster Fehler nach einem frischen Infrastruktur-Deployment: API startet nicht, weil die
  Datenbank-Migration (Abschnitt 2.1) noch nicht gelaufen ist — in den Logs erscheint dann ein SQL-Fehler
  über eine fehlende Tabelle.

## Konfiguration / App Settings der API

Alle sicherheitsrelevanten Werte kommen aus dem Key Vault, referenziert über App Settings (siehe
`main.bicep`, Abschnitt `apiApp.siteConfig.appSettings`) — nichts davon muss beim Code-Deployment
angefasst werden:

| App Setting | Quelle | Entspricht in `appsettings.json` |
|---|---|---|
| `ConnectionStrings__Tracker` | Key-Vault-Secret `SqlConnectionString` | `ConnectionStrings:Tracker` |
| `JwtSecret` | Key-Vault-Secret `JwtSecret` | `JwtSecret` |
| `Keys__OpenExchangeRates` | Key-Vault-Secret `OpenExchangeRatesApiKey` | `Keys:OpenExchangeRates` |
| `CorsOrigins` | aus der UI-App-URL berechnet (+ optional `additionalCorsOrigin`) | `CorsOrigins` |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | Application-Insights-Ressource | — |
| `ASPNETCORE_ENVIRONMENT` | fest `Production` | — |

Änderungen an diesen Werten erfolgen über ein erneutes `az deployment group create` (Abschnitt 1) mit
angepassten Parametern — **nicht** manuell im Portal editieren, sonst weicht der tatsächliche Zustand vom
Bicep-Template ab (Drift).

## Rollback

Es gibt kein automatisiertes Rollback. Im Fehlerfall:
- **Code**: den vorherigen funktionierenden Commit auschecken und `DeployServer.ps1`/`DeployUi.ps1` erneut
  ausführen (überschreibt den aktuellen Deployment-Stand vollständig).
- **Datenbank**: `dotnet ef database update <VorherigeMigration> --project ... --connection ...` (gleiche
  Verbindung wie in `UpdateDatabase.ps1`), um gezielt auf eine ältere Migration zurückzugehen — nur tun,
  wenn die Migration tatsächlich sicher rückwärtskompatibel ist (Datenverlust bei destruktiven Migrationen
  möglich).

## Andere Umgebung / zweite Instanz deployen

Die Skripte und `main.parameters.json` sind aktuell hart auf die `dev`-Umgebung (`environment=dev`,
`suffix=chc`) gemünzt. Für eine zweite Umgebung (z. B. `prod`):
1. Eigene Resource Group anlegen.
2. `main.bicep` mit anderem `environment`-/`suffix`-Parameter deployen (erzeugt komplett neue,
   eindeutig benannte Ressourcen).
3. `DeployServer.ps1`/`DeployUi.ps1`/`UpdateDatabase.ps1` kopieren und `$resourceGroup`/`$webAppName`/
   `$sqlServerFqdn`/`$sqlDatabaseName` auf die neuen Namen anpassen.
4. In `CryptoManager.Net.UI/wwwroot/appsettings.json` `ApiAddress`/`WSAddress` auf die neue API-URL
   umstellen, **bevor** die UI für diese Umgebung gebaut/deployt wird (oder einen zusätzlichen
   `appsettings.<Environment>.json` + Build-Umschaltung analog zu `appsettings.Local.json` einführen, statt
   die geteilte `appsettings.json` zu verändern).
