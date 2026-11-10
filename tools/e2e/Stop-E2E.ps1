<#
.SYNOPSIS
    Stops and removes the Docker E2E instance (containers, network, database volume).
#>
$ErrorActionPreference = 'Stop'
$composeDir = Join-Path $PSScriptRoot 'docker'
& docker compose --profile tests -f (Join-Path $composeDir 'compose.yml') -f (Join-Path $composeDir 'compose.keep.yml') down -v --remove-orphans
$exitCode = $LASTEXITCODE
if (Test-Path (Join-Path $env:APPDATA 'CoinMonsterMaui.Net\AppSettings.before-e2e.json')) {
    Write-Host 'CoinMonsterMaui.Net still points at the E2E instance - run ./tools/e2e/Use-MauiWithE2E.ps1 -Restore' -ForegroundColor Yellow
}
exit $exitCode
