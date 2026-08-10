$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
& (Join-Path $root "Stop-Runtime.ps1")

$startupFolder = [Environment]::GetFolderPath("Startup")
$startupScript = Join-Path $startupFolder "CryptoManagerRuntime.cmd"
if (Test-Path $startupScript) {
    Remove-Item $startupScript -Force
    Write-Host "Removed auto-start-at-logon entry." -ForegroundColor Cyan
}

Write-Host "Done. Published files and the CryptoManager-Runtime database were NOT deleted." -ForegroundColor Green
