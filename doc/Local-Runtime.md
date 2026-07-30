# Local Runtime ("CryptoManager-Runtime")

A third, always-on local deployment of CryptoManager.Net, separate from the Debug (IDE/`dotnet run`)
session used for development. Published Release binaries run from
`C:\dev\Privat\CryptoTools\CryptoManager-Runtime` (outside the repo), on their own ports, against their own
database - so rebuilding/debugging in this repo never disrupts it, and a redeploy is an explicit,
deliberate step instead of an accidental side effect of building the Debug config.

## Why a separate database

Cloned once from the dev database (`Cryptomanager`) via SQL Server backup/restore into a new local database
called `CryptoManager-Runtime`, rather than sharing `dev`'s database. Keeps a Debug-session EF migration,
test data change, etc. from disturbing whatever the Runtime instance has live, and vice versa.

**Both instances can hold real Bybit API keys and run Copytrading independently.** If you ever run the
Debug session and the Runtime instance at the same time, make sure they aren't both acting on the same
Copy Group - two independent processes reacting to the same Master's trades would each place their own
order, risking duplicated real trades. This is a manual discipline, not something the app enforces.

## Ports (chosen to not collide with the Debug launch profiles)

| | Debug (IDE/`dotnet run`) | Runtime |
|---|---|---|
| API | `https://localhost:7098` / `http://localhost:5253` | `https://localhost:7300` / `http://localhost:5300` |
| UI | `https://localhost:7088` / `http://localhost:5122` | `https://localhost:7301` / `http://localhost:5301` |

## Components

- **API**: `CryptoManager.Net` published Release, `ASPNETCORE_ENVIRONMENT=Runtime` (new
  `appsettings.Runtime.json` - own connection string, own `JwtSecret`, `Copytrading:DailyLinkTradeLimit=400`
  for the same reason as `appsettings.Production.json`, see `doc/Production-Readiness.md`).
- **UI**: `CryptoManager.Net.UI` (Blazor WASM) published Release - static files only, need a host to serve
  them with SPA fallback.
- **UI host** (`CryptoManager.Net.UI.LocalHost`, new minimal project, not part of any `.sln`): a ~15-line
  ASP.NET Core app (`UseBlazorFrameworkFiles`/`UseStaticFiles`/`MapFallbackToFile`) that serves the
  published UI's `wwwroot` from wherever `--WebRoot` points it. Exists only because a standalone Blazor
  WASM publish output is just static files and needs *something* to serve them outside of IIS (which Azure
  provides for the `dev`/`prod` deployments, but a plain local folder doesn't have).

## One-time setup

```powershell
.\DeployServer.Runtime.ps1
.\DeployUi.Runtime.ps1
.\UpdateDatabase.Runtime.ps1   # only needed again after a new EF migration
.\Install-Runtime.ps1
```

`Install-Runtime.ps1` starts both processes immediately and registers a `.cmd` in the current user's
Startup folder (`shell:startup`) so they relaunch automatically at every logon - **not** a Windows Service
or a Scheduled Task: registering a Scheduled Task was tried first but needs elevation this account doesn't
have, and the Startup-folder approach needs no admin rights at all.

## Redeploying

```powershell
.\DeployServer.Runtime.ps1   # stops the running server, republishes, restarts it
.\DeployUi.Runtime.ps1       # same for the UI + its host
```

Both scripts track their process via a `.pid` file (`server\server.pid`, `ui-host\ui-host.pid`) next to the
published output, stop that specific process before publishing (so the files aren't locked), then restart
it - the *other* component (if already running) is left untouched.

## Managing it directly

```powershell
.\Start-Runtime.ps1     # (re)start whichever of the two isn't already running
.\Stop-Runtime.ps1       # stop both
.\Uninstall-Runtime.ps1  # stop both + remove the Startup-folder auto-start entry (keeps files/DB)
```

Logs: `CryptoManager-Runtime\server\logs\copymanager-*.log` (same Serilog file sink as every other
environment).

## Bug found and fixed while setting this up

`Program.cs` registered Azure Monitor OpenTelemetry for **any** Release build (`#if !DEBUG`), regardless of
whether `APPLICATIONINSIGHTS_CONNECTION_STRING` was actually configured. `AzureMonitorTransmitter` throws
in its constructor when none is found, which crashed the host before it could even start listening - hit
immediately on the very first Runtime start (no connection string configured locally, unlike `dev`/`prod`
where Bicep always sets one). Fixed by additionally gating the registration on the connection string
actually being present - `dev`/`prod` behavior is unchanged (they always set it), but a local Release run
without one now just skips telemetry instead of crashing. See `Program.cs`.
