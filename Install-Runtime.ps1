$ErrorActionPreference = "Stop"

# Registers auto-start at logon via the current user's Startup folder (no admin rights needed - Task
# Scheduler registration was tried first but needs elevation this account doesn't have) and starts both
# processes now. Run once, after the first DeployServer.Runtime.ps1 and DeployUi.Runtime.ps1.

$root = $PSScriptRoot
$startRuntimeScript = Join-Path $root "Start-Runtime.ps1"
$startupFolder = [Environment]::GetFolderPath("Startup")
$startupScript = Join-Path $startupFolder "CryptoManagerRuntime.cmd"

if (-not (Test-Path $startRuntimeScript)) { Write-Error "Missing $startRuntimeScript"; exit 1 }

Write-Host "Registering auto-start at logon ($startupScript)..." -ForegroundColor Cyan
$startupContent = @"
@echo off
powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "$startRuntimeScript"
"@
Set-Content -Path $startupScript -Value $startupContent -Encoding ASCII

& $startRuntimeScript

Write-Host ""
Write-Host "Done. Runs now, and will auto-start again at every logon." -ForegroundColor Green
Write-Host "Manage: Start-Runtime.ps1 / Stop-Runtime.ps1 / Uninstall-Runtime.ps1." -ForegroundColor Green
