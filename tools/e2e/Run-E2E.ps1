<#
.SYNOPSIS
    Builds and starts the Docker E2E instance (tools/e2e/docker), runs the Playwright suite against it and
    tears everything down again. See doc/Testautomatisierung-Empfehlungen.md §5 and §7.2.
.EXAMPLE
    ./tools/e2e/Run-E2E.ps1 -TestArgs tests/01-auth.spec.ts
.EXAMPLE
    ./tools/e2e/Run-E2E.ps1 -KeepRunning     # afterwards http://localhost:7401, stop with Stop-E2E.ps1
.EXAMPLE
    ./tools/e2e/Run-E2E.ps1 -Headed -SlowMo 500 -TestArgs tests/01-auth.spec.ts   # watch the browser
.EXAMPLE
    ./tools/e2e/Run-E2E.ps1 -Maui     # CoinMonsterMaui.Net smoke tests (e2e/maui) against the instance
.EXAMPLE
    ./tools/e2e/Run-E2E.ps1 -Maui -Acceptance -TestArgs 02-abnahme   # an acceptance run (@abnahme, writes into bots.db)
#>
[CmdletBinding()]
param(
    # Folder for HTML/JUnit/JSON reports, traces, videos and logs. Default: e2e/runs/<timestamp>.
    [string]$ReportDir,
    # Leave the instance running and reachable on 127.0.0.1:7400/7401.
    [switch]$KeepRunning,
    # Only start the instance, don't run any test (implies -KeepRunning).
    [switch]$NoTests,
    # Run Playwright on this machine with a visible browser instead of in the container (needs Node and sqlcmd).
    [switch]$Headed,
    # Delay per browser action in ms, to follow a -Headed run by eye.
    [int]$SlowMo = 0,
    # Build CoinMonsterMaui.Net, point it at the instance and run the MAUI tests (e2e/maui) instead of the web suite.
    [switch]$Maui,
    # With -Maui: also the acceptance tests (@abnahme) - they run optimizations and backtests into the real bots.db.
    [switch]$Acceptance,
    # Passed to "playwright test", e.g. a spec file or --grep.
    [string[]]$TestArgs = @()
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$composeDir = Join-Path $PSScriptRoot 'docker'
if ($NoTests) { $KeepRunning = $true }

$composeArgs = @('compose', '--profile', 'tests', '-f', (Join-Path $composeDir 'compose.yml'))
if ($KeepRunning -or $Headed -or $Maui) { $composeArgs += @('-f', (Join-Path $composeDir 'compose.keep.yml')) }

function Invoke-Compose {
    param([string[]]$Arguments)
    & docker @composeArgs @Arguments
    if ($LASTEXITCODE -ne 0) { throw "docker compose $($Arguments -join ' ') failed (exit $LASTEXITCODE)" }
}

# Windows PowerShell turns redirected stderr of a native command into errors, which 'Stop' would make fatal.
function Invoke-Quiet {
    param([scriptblock]$Block)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $Block } finally { $ErrorActionPreference = $previous }
}

function New-RandomHex([int]$Bytes) {
    $buffer = New-Object byte[] $Bytes
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($buffer)
    ($buffer | ForEach-Object { $_.ToString('x2') }) -join ''
}

function Write-Summary([string]$Dir, [int]$ExitCode) {
    $resultsFile = Join-Path $Dir 'results.json'
    $lines = @("# E2E-Lauf $(Split-Path $Dir -Leaf)", '')
    if (-not (Test-Path $resultsFile)) {
        $lines += "Kein results.json - Playwright ist nicht gelaufen (Exit-Code $ExitCode)."
    }
    else {
        $results = Get-Content $resultsFile -Raw | ConvertFrom-Json
        $s = $results.stats
        $lines += "**Status:** $(if ($ExitCode -eq 0) { 'bestanden' } else { 'fehlgeschlagen' })"
        $lines += "**Umfang:** bestanden $($s.expected) | fehlgeschlagen $($s.unexpected) | instabil $($s.flaky) | uebersprungen $($s.skipped) | Dauer $([math]::Round($s.duration / 1000)) s"
        $failed = New-Object System.Collections.Generic.List[string]
        $walk = {
            param($suite, $prefix)
            foreach ($spec in @($suite.specs)) {
                foreach ($t in @($spec.tests)) {
                    if ($t.status -eq 'unexpected') {
                        $msg = (@($t.results) | Select-Object -Last 1).error.message
                        if ($msg) { $msg = ($msg -split "`n")[0] }
                        $failed.Add("- ``$($spec.file):$($spec.line)`` $prefix$($spec.title): $msg")
                    }
                }
            }
            foreach ($child in @($suite.suites)) { if ($child) { & $walk $child "$prefix$($child.title) > " } }
        }
        foreach ($suite in @($results.suites)) { & $walk $suite '' }
        if ($failed.Count -gt 0) { $lines += @('', '## Fehlgeschlagen') + $failed }
        $lines += @('', 'Bericht: `html/index.html`, Videos je Spec: `videos/`, Server-Log: `api.log`')
    }
    $lines | Set-Content -Path (Join-Path $Dir 'summary.md') -Encoding UTF8
}

Invoke-Quiet { docker info --format '{{.ServerVersion}}' *> $null }
if ($LASTEXITCODE -ne 0) { throw 'Docker is not running - start Docker Desktop (or the Docker Engine) first.' }

if (Invoke-Quiet { docker compose -p cm-e2e ps -q 2>$null }) { throw 'The E2E instance (cm-e2e) is already running - stop it with tools/e2e/Stop-E2E.ps1 first.' }

$useMaui = Join-Path $PSScriptRoot 'Use-MauiWithE2E.ps1'
if ($Maui) {
    if (Get-Process -Name 'CoinMonsterMaui.Net' -ErrorAction SilentlyContinue) { throw 'CoinMonsterMaui.Net is running - quit it first.' }
    if (Test-Path (Join-Path $env:APPDATA 'CoinMonsterMaui.Net\AppSettings.before-e2e.json')) { throw 'CoinMonsterMaui.Net still points at E2E - run tools/e2e/Use-MauiWithE2E.ps1 -Restore first.' }
    Write-Host 'Building CoinMonsterMaui.Net...' -ForegroundColor Cyan
    & dotnet build (Join-Path $repoRoot 'CoinMonsterMaui.Net\CoinMonsterMaui.Net.csproj') -f net10.0-windows10.0.22621.0 -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'CoinMonsterMaui.Net build failed' }
}
$mauiSwitched = $false

if (-not $ReportDir) { $ReportDir = Join-Path $repoRoot ("e2e\runs\" + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
New-Item -ItemType Directory -Force -Path $ReportDir | Out-Null
$ReportDir = (Resolve-Path $ReportDir).Path

# Per-run secrets, only ever as environment variables of this process and its docker children.
$env:E2E_SA_PASSWORD = 'E2e!' + (New-RandomHex 16)
$env:E2E_JWT_SECRET = New-RandomHex 32
$env:E2E_REPORT_DIR = $ReportDir

$exitCode = 1
try {
    Write-Host "Building images (first run takes a while)..." -ForegroundColor Cyan
    Invoke-Compose @('build')

    Write-Host "Starting sql, api, web..." -ForegroundColor Cyan
    Invoke-Compose @('up', '-d', '--wait', '--wait-timeout', '300', 'web')

    $apiLog = (Invoke-Quiet { & docker @composeArgs logs --no-color api 2>$null }) -join "`n"
    if ($apiLog -notmatch [regex]::Escape('E2E: nur Demo/Simulator')) {
        throw 'The API did not report "E2E: nur Demo/Simulator" - Testing:DemoOnly is not active, refusing to run any test.'
    }
    Write-Host 'DemoOnly guard active.' -ForegroundColor Green

    if ($NoTests) {
        $exitCode = 0
    }
    elseif ($Maui) {
        & $useMaui
        $mauiSwitched = $true

        # The app migrates bots.db on start and the tests may write into it - one copy per day before that.
        $botsDb = Join-Path $env:APPDATA 'CoinMonsterMaui.Net\bots.db'
        $botsBackup = Join-Path $env:APPDATA ("CoinMonsterMaui.Net\bots.before-e2e-{0}.db" -f (Get-Date -Format 'yyyyMMdd'))
        if ((Test-Path $botsDb) -and -not (Test-Path $botsBackup)) {
            Copy-Item -Path $botsDb -Destination $botsBackup
            Write-Host "bots.db backed up to $botsBackup"
        }
        if ($Acceptance) { $env:E2E_MAUI_ACCEPTANCE = '1' }

        # The app's watchlist comes from the server's symbol import, which keeps growing for a while after startup.
        Write-Host 'Waiting for the Binance symbol import...' -ForegroundColor Cyan
        $deadline = (Get-Date).AddMinutes(5)
        $previous = -1
        do {
            Start-Sleep -Seconds 10
            $total = 0
            try { $total = (Invoke-RestMethod 'http://127.0.0.1:7400/symbols?page=1&pageSize=1&exchange=Binance&quoteAsset=USDT' -TimeoutSec 10).total } catch { }
            $stable = $total -gt 0 -and $total -eq $previous
            $previous = $total
        } until ($stable -or (Get-Date) -gt $deadline)
        Write-Host "Binance USDT symbols: $total"

        Write-Host "Running MAUI tests $($TestArgs -join ' ')..." -ForegroundColor Cyan
        Push-Location (Join-Path $repoRoot 'e2e')
        try {
            if (-not (Test-Path 'node_modules')) { & npm ci; if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' } }
            & npx playwright test -c playwright.maui.config.ts @TestArgs
            $exitCode = $LASTEXITCODE
        }
        finally { Pop-Location }
    }
    elseif ($Headed) {
        Write-Host "Running Playwright on this machine (visible browser) $($TestArgs -join ' ')..." -ForegroundColor Cyan
        $hostEnv = @{
            E2E_BASE_URL = 'http://localhost:7401'
            E2E_DB_SERVER = '127.0.0.1,14330'
            E2E_DB_NAME = 'CryptoManager-E2E'
            E2E_DB_USER = 'sa'
            SQLCMDPASSWORD = $env:E2E_SA_PASSWORD
            E2E_HEADED = '1'
            E2E_SLOWMO = "$SlowMo"
        }
        foreach ($key in $hostEnv.Keys) { Set-Item -Path "Env:\$key" -Value $hostEnv[$key] }
        Push-Location (Join-Path $repoRoot 'e2e')
        try {
            if (-not (Test-Path 'node_modules')) { & npm ci; if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' } }
            & npx playwright install chromium
            & npx playwright test @TestArgs
            $exitCode = $LASTEXITCODE
        }
        finally {
            Pop-Location
            foreach ($key in $hostEnv.Keys) { Remove-Item -Path "Env:\$key" -ErrorAction SilentlyContinue }
        }
    }
    else {
        Write-Host "Running Playwright $($TestArgs -join ' ')..." -ForegroundColor Cyan
        & docker @composeArgs run --rm tests @TestArgs
        $exitCode = $LASTEXITCODE
    }
}
finally {
    if ($mauiSwitched) {
        try { & $useMaui -Restore } catch { Write-Warning "MAUI settings not restored: $($_.Exception.Message) - run Use-MauiWithE2E.ps1 -Restore by hand." }
    }
    Invoke-Quiet { & docker @composeArgs logs --no-color api 2>$null } | Set-Content -Path (Join-Path $ReportDir 'api.log') -Encoding UTF8
    if (-not $NoTests) { Write-Summary $ReportDir $exitCode }

    if ($KeepRunning) {
        Write-Host 'Instance keeps running: UI http://localhost:7401, API http://localhost:7400 - stop with tools/e2e/Stop-E2E.ps1' -ForegroundColor Yellow
    }
    else {
        Invoke-Quiet { & docker @composeArgs down -v --remove-orphans *> $null }
    }
    Remove-Item Env:\E2E_SA_PASSWORD, Env:\E2E_JWT_SECRET, Env:\E2E_REPORT_DIR, Env:\E2E_MAUI_ACCEPTANCE -ErrorAction SilentlyContinue
}

Write-Host "Reports: $ReportDir" -ForegroundColor Cyan
exit $exitCode
