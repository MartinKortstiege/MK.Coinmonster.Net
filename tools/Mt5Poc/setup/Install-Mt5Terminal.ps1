<#
.SYNOPSIS
    Installs a dedicated MetaTrader 5 terminal instance for the MT5 PoC harness and generates a start.ini
    for headless "/config" startup.

.DESCRIPTION
    Part of Prompt M1 (Phase 0 PoC) - see ../../doc/Feature MT5 Integration/UMSETZUNGSPLAN_MT5_Anbindung.md.
    One terminal instance per broker account is a hard MT5 requirement (not a choice this script makes) -
    running two accounts through one install directory corrupts the terminal's local state. -InstallDir
    should therefore be a fresh, dedicated directory per account for the lifetime of this PoC (and later,
    per Prompt M8, per production account too).

    The MT5 account password is read interactively at runtime (Read-Host -AsSecureString) and is
    deliberately NOT a script parameter - a parameter value is visible in shell history and the process
    list for the lifetime of the session, which a prompt is not.

    KNOWN PLATFORM LIMITATION (not a design choice of this script): MT5's own unattended "/config" startup
    mechanism requires the password as PLAINTEXT inside the generated .ini file - there is no alternative
    MetaQuotes provides for headless start. This script writes that file with a warning banner and leaves
    it exactly where MT5 needs it (InstallDir\start.ini); treat that file as a secret for as long as it
    exists (ACL it, never commit it, delete it when the terminal is decommissioned). This is precisely why
    the later production Gateway (Prompt M3+) does NOT use this mechanism for its own credential handling -
    it keeps broker passwords DPAPI-encrypted in a server-side secrets.json instead. A start.ini's plaintext
    password is only ever acceptable for this kind of short-lived, demo-account-only PoC.

.PARAMETER InstallDir
    Target directory for this terminal instance. Created if missing; must not already contain a different
    account's terminal.dat state (the script refuses to proceed if InstallDir looks already-initialized for
    a different login, to avoid silently corrupting another account's session).

.PARAMETER BrokerServer
    The broker's MT5 server name exactly as shown in the terminal's own server-selection dialog (e.g.
    "MetaQuotes-Demo", "SomeBroker-Server02") - required, no default, since Gate 1's broker choice isn't
    fixed yet.

.PARAMETER Login
    The MT5 account number (long) - the demo account itself must already exist (opened interactively inside
    the terminal or via the broker's own signup flow; MT5 has no scripted account-opening API).

.PARAMETER DownloadUrl
    Defaults to MetaQuotes' own generic terminal installer, which can connect to any broker's MT5 server by
    name - simpler than sourcing a broker-specific installer before the broker is even chosen at Gate 1.

.EXAMPLE
    ./Install-Mt5Terminal.ps1 -InstallDir C:\MT5\PocDemo01 -BrokerServer "MetaQuotes-Demo" -Login 25555555
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$InstallDir,

    [Parameter(Mandatory)]
    [string]$BrokerServer,

    [Parameter(Mandatory)]
    [long]$Login,

    [string]$DownloadUrl = "https://download.mql5.com/cdn/web/metaquotes.software.corp/mt5/mt5setup.exe"
)

$ErrorActionPreference = "Stop"

if (Test-Path $InstallDir) {
    $existingDat = Get-ChildItem -Path $InstallDir -Filter "*.dat" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($existingDat) {
        Write-Error "InstallDir '$InstallDir' already contains terminal state ($($existingDat.Name)). Each MT5 account needs its own fresh install directory - point -InstallDir at an empty/new path instead of reusing one."
        exit 1
    }
}
else {
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
}
$InstallDir = (Resolve-Path $InstallDir).Path

$installerPath = Join-Path $env:TEMP "mt5setup-$([guid]::NewGuid().ToString('N')).exe"
Write-Host "Downloading MT5 terminal installer from $DownloadUrl..." -ForegroundColor Cyan
Invoke-WebRequest -Uri $DownloadUrl -OutFile $installerPath

try {
    Write-Host "Installing to $InstallDir (silent /auto mode)..." -ForegroundColor Cyan
    # /auto = unattended install (no UI); /dir = target path. Both are MetaQuotes' own documented installer
    # switches, not something specific to this script.
    $proc = Start-Process -FilePath $installerPath -ArgumentList "/auto", "/dir:`"$InstallDir`"" -Wait -PassThru
    if ($proc.ExitCode -ne 0) {
        Write-Error "MT5 installer exited with code $($proc.ExitCode)."
        exit 1
    }
}
finally {
    Remove-Item -Path $installerPath -Force -ErrorAction SilentlyContinue
}

$terminalExe = Get-ChildItem -Path $InstallDir -Filter "terminal64.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $terminalExe) {
    Write-Error "terminal64.exe not found under $InstallDir after install - installer layout may have changed; check $InstallDir manually."
    exit 1
}

Write-Host ""
Write-Host "Terminal installed. Enter the account password now - it is read once, used only to write" -ForegroundColor Yellow
Write-Host "start.ini (which MT5 itself requires in plaintext for unattended /config startup - see this" -ForegroundColor Yellow
Write-Host "script's own doc comment), and is never written to a log, script parameter, or shell history." -ForegroundColor Yellow
$securePassword = Read-Host -Prompt "MT5 account $Login password" -AsSecureString
$bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePassword)
try {
    $plainPassword = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr)
}
finally {
    [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}

$startIniPath = Join-Path $InstallDir "start.ini"
# Canonical MT5 unattended-start format (MetaQuotes' own /config convention) - [StartUp] Expert= is left out
# deliberately; this PoC drives the terminal via the bridge (MtApi5 EA / Python API), not a startup EA.
@"
; Generated by Install-Mt5Terminal.ps1 on $(Get-Date -Format o)
; WARNING: contains a plaintext account password - MT5's own /config startup mechanism requires this, see
; this script's doc comment for why. Do not commit this file; delete it when this terminal is decommissioned.
[Common]
Login=$Login
Password=$plainPassword
Server=$BrokerServer
CertPassword=
ProxyEnable=0
NewsEnable=0
"@ | Set-Content -Path $startIniPath -Encoding ASCII

Write-Host ""
Write-Host "Wrote $startIniPath" -ForegroundColor Green
Write-Host ""
Write-Host "Manual steps still required before the harness can trade (cannot be scripted - see setup/README.md):" -ForegroundColor Yellow
Write-Host "  1. Start the terminal once normally (`"$($terminalExe.FullName)`" /config:$startIniPath) and confirm it logs in." -ForegroundColor Yellow
Write-Host "  2. Add the harness/broker WebRequest+Socket allowlist entries under Tools > Options > Expert Advisors." -ForegroundColor Yellow
Write-Host "  3. Enable AlgoTrading (the toolbar toggle) and allow DLL imports if using the MtApi5 EA." -ForegroundColor Yellow
Write-Host ""
Write-Host "Headless start for later runs:" -ForegroundColor Cyan
Write-Host "  `"$($terminalExe.FullName)`" /config:$startIniPath" -ForegroundColor Cyan
