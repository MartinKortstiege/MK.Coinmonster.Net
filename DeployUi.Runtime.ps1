$ErrorActionPreference = "Stop"

$runtimeRoot = "C:\dev\Privat\CryptoTools\CryptoManager-Runtime"
$uiPublishDir = Join-Path $runtimeRoot "ui"
$hostPublishDir = Join-Path $runtimeRoot "ui-host"
$pidFile = Join-Path $hostPublishDir "ui-host.pid"

$root = $PSScriptRoot
$uiProj = Join-Path $root "CryptoManager.Net.UI/CryptoManager.Net.UI.csproj"
$hostProj = Join-Path $root "CryptoManager.Net.UI.LocalHost/CryptoManager.Net.UI.LocalHost.csproj"

if (-not (Test-Path $uiProj)) { Write-Error "UI project not found: $uiProj"; exit 1 }
if (-not (Test-Path $hostProj)) { Write-Error "UI LocalHost project not found: $hostProj"; exit 1 }

if (Test-Path $pidFile) {
    $existingId = Get-Content $pidFile -ErrorAction SilentlyContinue
    if ($existingId -and (Get-Process -Id $existingId -ErrorAction SilentlyContinue)) {
        Write-Host "Stopping running instance (PID $existingId) so the published files aren't locked..." -ForegroundColor Cyan
        Stop-Process -Id $existingId -Force
        Start-Sleep -Seconds 2
    }
    Remove-Item $pidFile -Force -ErrorAction SilentlyContinue
}

Write-Host "Publishing $uiProj (Release) to $uiPublishDir..." -ForegroundColor Cyan
dotnet publish $uiProj -c Release -o $uiPublishDir

Write-Host "Publishing $hostProj (Release) to $hostPublishDir..." -ForegroundColor Cyan
dotnet publish $hostProj -c Release -o $hostPublishDir

# Points the published UI at the local Runtime API instead of whatever wwwroot/appsettings.json was
# committed with (dev's Azure URL) - same manual step DeployUi.ps1/.Prod.ps1 document for their targets,
# just automated here since the Runtime URLs are fixed and known.
#
# Patches BOTH appsettings.json and appsettings.Local.json: wwwroot/index.html picks the config file
# purely by `window.location.hostname.includes("localhost")` (no port check) - since the Runtime UI is
# *also* served from "localhost" (just a different port), a browser on THIS machine loads
# appsettings.Local.json, but a browser reaching it via a LAN hostname/IP from another device loads plain
# appsettings.json instead (that hostname doesn't contain "localhost") - so both need patching, and both need
# the same value. Left at its committed content (hardcoded to the Debug ports 7098/7088), this silently
# pointed the Runtime UI at the Debug API - found live as a CORS error in the browser console ("blocked by
# CORS policy" against localhost:7098 from origin localhost:7301) that looked like a login failure but wasn't
# reaching the server at all. See doc/Local-Runtime.md.
#
# ApiAddress/WSAddress are the SAME_HOST sentinel, not a fixed "https://localhost:7300/" - Program.cs resolves
# that at page-load time to the scheme+hostname the browser actually used, still on port 7300. A fixed
# "localhost" value only ever works when the browser and the Runtime are the same machine; reached from
# another device on the LAN (e.g. https://laptopmk:7301), "localhost:7300" means that OTHER device's own
# loopback - nothing is listening there, so every API call silently fails and the UI loads with an empty
# Dashboard/server version and no visible error (confirmed live).
$uiWwwroot = Join-Path $uiPublishDir "wwwroot"
$runtimeUiConfig = @{
    ApiAddress  = "SAME_HOST"
    WSAddress   = "SAME_HOST"
    AppInsights = "InstrumentationKey=f9d7062d-8058-421d-a96e-5a629499d449;IngestionEndpoint=https://switzerlandnorth-0.in.applicationinsights.azure.com/;LiveEndpoint=https://switzerlandnorth.livediagnostics.monitor.azure.com/;ApplicationId=d17674e4-2007-4168-a5d2-b728b3c26037"
}
foreach ($fileName in @("appsettings.json", "appsettings.Local.json")) {
    $path = Join-Path $uiWwwroot $fileName
    Write-Host "Pointing $path at the local Runtime API (resolved dynamically per-browser)..." -ForegroundColor Cyan
    $runtimeUiConfig | ConvertTo-Json | Set-Content -Path $path -Encoding UTF8
}

Write-Host "Starting..." -ForegroundColor Cyan
& (Join-Path $root "Start-Runtime.ps1")

Write-Host "Done. https://localhost:7301" -ForegroundColor Green
