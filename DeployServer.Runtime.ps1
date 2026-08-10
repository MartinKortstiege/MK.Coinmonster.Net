$ErrorActionPreference = "Stop"

$runtimeRoot = "C:\dev\Privat\CryptoTools\CryptoManager-Runtime"
$publishDir = Join-Path $runtimeRoot "server"
$pidFile = Join-Path $publishDir "server.pid"

$root = $PSScriptRoot
$serverProj = Join-Path $root "CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj"

if (-not (Test-Path $serverProj)) { Write-Error "Server project not found: $serverProj"; exit 1 }

if (Test-Path $pidFile) {
    $existingId = Get-Content $pidFile -ErrorAction SilentlyContinue
    if ($existingId -and (Get-Process -Id $existingId -ErrorAction SilentlyContinue)) {
        Write-Host "Stopping running instance (PID $existingId) so the published files aren't locked..." -ForegroundColor Cyan
        Stop-Process -Id $existingId -Force
        Start-Sleep -Seconds 2
    }
    Remove-Item $pidFile -Force -ErrorAction SilentlyContinue
}

Write-Host "Publishing $serverProj (Release) to $publishDir..." -ForegroundColor Cyan
dotnet publish $serverProj -c Release -o $publishDir

Write-Host "Starting..." -ForegroundColor Cyan
& (Join-Path $root "Start-Runtime.ps1")

Write-Host "Done. https://localhost:7300" -ForegroundColor Green
