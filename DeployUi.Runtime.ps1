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
$uiWwwroot = Join-Path $uiPublishDir "wwwroot"
$uiAppSettings = Join-Path $uiWwwroot "appsettings.json"
Write-Host "Pointing $uiAppSettings at the local Runtime API..." -ForegroundColor Cyan
$runtimeUiConfig = @{
    ApiAddress  = "https://localhost:7300/"
    WSAddress   = "wss://localhost:7300"
    AppInsights = "InstrumentationKey=f9d7062d-8058-421d-a96e-5a629499d449;IngestionEndpoint=https://switzerlandnorth-0.in.applicationinsights.azure.com/;LiveEndpoint=https://switzerlandnorth.livediagnostics.monitor.azure.com/;ApplicationId=d17674e4-2007-4168-a5d2-b728b3c26037"
}
$runtimeUiConfig | ConvertTo-Json | Set-Content -Path $uiAppSettings -Encoding UTF8

Write-Host "Starting..." -ForegroundColor Cyan
& (Join-Path $root "Start-Runtime.ps1")

Write-Host "Done. https://localhost:7301" -ForegroundColor Green
