<#
.SYNOPSIS
    Points CoinMonsterMaui.Net at the Docker E2E instance (ServerUrl http://127.0.0.1:7400, ConnectionMode
    ServerAccount) and back again with -Restore. Orders then go through the E2E server and its DemoOnly guard -
    in Standalone mode they would go straight to the exchange with the locally stored key.
.EXAMPLE
    ./tools/e2e/Run-E2E.ps1 -NoTests; ./tools/e2e/Use-MauiWithE2E.ps1
.EXAMPLE
    ./tools/e2e/Use-MauiWithE2E.ps1 -Restore
#>
param(
    [switch]$Restore
)

$ErrorActionPreference = 'Stop'
$settingsDir = Join-Path $env:APPDATA 'CoinMonsterMaui.Net'
$settings = Join-Path $settingsDir 'AppSettings.json'
$backup = Join-Path $settingsDir 'AppSettings.before-e2e.json'
# Not "localhost": it resolves to ::1 first, where the published Docker ports don't listen (requests hang).
$serverUrl = 'http://127.0.0.1:7400'

# The app rewrites AppSettings.json on close - a change made while it runs would be overwritten.
if (Get-Process -Name 'CoinMonsterMaui.Net' -ErrorAction SilentlyContinue) {
    throw 'CoinMonsterMaui.Net is running - quit it first.'
}

if ($Restore) {
    if (-not (Test-Path $backup)) { throw "No backup found ($backup) - nothing to restore." }
    Copy-Item -Path $backup -Destination $settings -Force
    Remove-Item -Path $backup
    Write-Host 'Original settings restored (server and connection mode as before).' -ForegroundColor Green
    return
}

if (Test-Path $backup) { throw "Already pointing at E2E ($backup exists) - run with -Restore first." }
if (-not (Test-Path $settings)) { throw "$settings not found - start CoinMonsterMaui.Net once first." }

try {
    Invoke-WebRequest -Uri "$serverUrl/system/reliability" -UseBasicParsing -TimeoutSec 5 | Out-Null
}
catch {
    # Any HTTP answer (503 until all heartbeats ran) means the instance is up; no answer means it isn't.
    if (-not $_.Exception.Response) {
        throw "E2E instance not reachable on $serverUrl - start it with ./tools/e2e/Run-E2E.ps1 -NoTests"
    }
}

Copy-Item -Path $settings -Destination $backup

# Edited with node rather than ConvertTo-Json: Windows PowerShell would reformat values the app reads back.
$js = @'
const fs = require('fs');
const file = process.argv[1];
const s = JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
s.ServerUrl = process.argv[2];
s.ConnectionMode = 1;
s.ServerApiKeyId = null;
s.ServerApiKeyExchange = null;
fs.writeFileSync(file, JSON.stringify(s, null, 2));
'@
& node -e $js $settings $serverUrl
if ($LASTEXITCODE -ne 0) {
    Copy-Item -Path $backup -Destination $settings -Force
    Remove-Item -Path $backup
    throw 'Could not edit AppSettings.json - left unchanged.'
}

Write-Host "CoinMonsterMaui.Net now uses the E2E instance ($serverUrl, ServerAccount)." -ForegroundColor Green
Write-Host 'Start the app, log in on the Account page with an E2E user (register at http://localhost:7401) and pick its demo key.'
Write-Host 'Afterwards: quit the app, ./tools/e2e/Use-MauiWithE2E.ps1 -Restore, ./tools/e2e/Stop-E2E.ps1' -ForegroundColor Yellow
