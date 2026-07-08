$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$serverProj = Join-Path $root "CryptoManager.Net.Server\CryptoManager.Net\CryptoManager.Net.csproj"
$uiProj = Join-Path $root "CryptoManager.Net.UI\CryptoManager.Net.UI.csproj"

if (-not (Test-Path $serverProj)) { Write-Error "Server project not found: $serverProj"; exit 1 }
if (-not (Test-Path $uiProj)) { Write-Error "UI project not found: $uiProj"; exit 1 }

Write-Host "Starting API server (http://localhost:5253)..." -ForegroundColor Cyan
Start-Process powershell -ArgumentList "-NoExit", "-Command", "dotnet run --project `"$serverProj`" --urls `"http://localhost:5253`""

Write-Host "Starting UI (http://localhost:5122)..." -ForegroundColor Cyan
Start-Process powershell -ArgumentList "-NoExit", "-Command", "dotnet run --project `"$uiProj`" --urls `"http://localhost:5122`""

Write-Host "Both projects are starting in separate windows." -ForegroundColor Green
Start-Process "http://localhost:5122"
